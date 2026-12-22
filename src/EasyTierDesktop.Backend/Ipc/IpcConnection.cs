using System.Net.Sockets;
using System.Text.Json;
using System.Threading.Channels;
using EasyTierDesktop.Contracts.Dto;
using EasyTierDesktop.Contracts.Protocol;

namespace EasyTierDesktop.Backend.Ipc;

internal sealed class IpcConnection
{
    internal const int OutboundCapacity = 32;

    private const int ReadBufferSize = 8192;
    private static readonly TimeSpan WriterDrainGrace = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan WriterCancelGrace = TimeSpan.FromSeconds(1);

    private readonly Stream _stream;
    private readonly CommandRouter _router;
    private readonly Channel<byte[]> _outbound = Channel.CreateBounded<byte[]>(
        new BoundedChannelOptions(OutboundCapacity)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.Wait,
        });
    private readonly CancellationTokenSource _cts;
    private readonly Task _writerTask;
    private volatile bool _authenticated;
    private int _queuedFrames;
    private long _droppedEvents;

    public IpcConnection(Stream stream, CommandRouter router, CancellationToken serverToken)
    {
        _stream = stream ?? throw new ArgumentNullException(nameof(stream));
        _router = router ?? throw new ArgumentNullException(nameof(router));
        _cts = CancellationTokenSource.CreateLinkedTokenSource(serverToken);
        _writerTask = Task.Run(WriterLoopAsync);
    }

    public bool IsAuthenticated => _authenticated;

    internal int QueuedFrameCount => Volatile.Read(ref _queuedFrames);

    internal long DroppedEventCount => Interlocked.Read(ref _droppedEvents);

    public void EnqueueEvent(byte[] frame)
    {
        if (!_authenticated)
        {
            return;
        }

        if (_outbound.Writer.TryWrite(frame))
        {
            Interlocked.Increment(ref _queuedFrames);
            return;
        }

        // Events are best-effort: drop when the client's bounded outbound queue is full.
        Interlocked.Increment(ref _droppedEvents);
    }

    public async Task RunAsync()
    {
        try
        {
            await ReadLoopAsync(_cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (IOException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        catch (SocketException)
        {
        }
        catch
        {
            // A failing connection must never take down the server.
        }
        finally
        {
            await CloseCoreAsync().ConfigureAwait(false);
        }
    }

    public void Abort()
    {
        AbortFromFailure();
    }

    private async Task ReadLoopAsync(CancellationToken ct)
    {
        var reader = new FrameReader();
        var buffer = new byte[ReadBufferSize];
        while (!ct.IsCancellationRequested)
        {
            int read;
            try
            {
                read = await _stream.ReadAsync(buffer.AsMemory(), ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (IOException)
            {
                return;
            }
            catch (ObjectDisposedException)
            {
                return;
            }
            catch (SocketException)
            {
                return;
            }

            if (read <= 0)
            {
                return;
            }

            reader.Append(buffer.AsSpan(0, read));
            while (true)
            {
                var status = reader.TryRead(out var payload);
                if (status == FrameReadStatus.NeedMoreData)
                {
                    break;
                }

                if (status == FrameReadStatus.Invalid)
                {
                    // Zero-length or oversized frame: close only this client.
                    return;
                }

                if (!await ProcessFrameAsync(payload, ct).ConfigureAwait(false))
                {
                    return;
                }
            }
        }
    }

    private async Task<bool> ProcessFrameAsync(byte[] payload, CancellationToken ct)
    {
        RequestEnvelope? request;
        try
        {
            using var document = JsonDocument.Parse(payload);
            request = document.RootElement.Deserialize<RequestEnvelope>(ProtocolJson.Options);
        }
        catch (JsonException)
        {
            return false;
        }
        catch (NotSupportedException)
        {
            return false;
        }

        if (request is null)
        {
            return false;
        }

        if (!_authenticated)
        {
            if (!string.Equals(request.Kind, "req", StringComparison.Ordinal) ||
                !string.Equals(request.Op, Operations.SystemHello, StringComparison.Ordinal))
            {
                _ = EnqueueResponse(new ResponseEnvelope
                {
                    Kind = "res",
                    Id = request.Id,
                    Ok = false,
                    Error = new ErrorPayload
                    {
                        Code = ErrorCodes.ProtocolMismatch,
                        Message = "The first request must be system.hello.",
                    },
                });
                return false;
            }

            var helloResponse = await _router.HandleAsync(request, ct).ConfigureAwait(false);
            if (!EnqueueResponse(helloResponse))
            {
                return false;
            }

            if (!helloResponse.Ok)
            {
                return false;
            }

            _authenticated = true;
            return true;
        }

        var response = await _router.HandleAsync(request, ct).ConfigureAwait(false);
        return EnqueueResponse(response);
    }

    private bool EnqueueResponse(ResponseEnvelope response)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(response, ProtocolJson.Options);
        var frame = FrameCodec.Encode(json);
        if (_outbound.Writer.TryWrite(frame))
        {
            Interlocked.Increment(ref _queuedFrames);
            return true;
        }

        // A client that cannot keep up with responses is disconnected rather than buffering forever.
        AbortFromFailure();
        return false;
    }

    private async Task WriterLoopAsync()
    {
        try
        {
            var reader = _outbound.Reader;
            while (await reader.WaitToReadAsync(_cts.Token).ConfigureAwait(false))
            {
                while (reader.TryRead(out var frame))
                {
                    Interlocked.Decrement(ref _queuedFrames);
                    await _stream.WriteAsync(frame, _cts.Token).ConfigureAwait(false);
                }
            }
        }
        catch
        {
            // Write failures, cancellation, or disposed streams tear down the whole connection.
            AbortFromFailure();
        }
    }

    private void AbortFromFailure()
    {
        try
        {
            _cts.Cancel();
        }
        catch
        {
            // Cancellation is best effort during teardown.
        }

        try
        {
            _stream.Dispose();
        }
        catch
        {
            // Stream disposal is best effort during teardown.
        }
    }

    private async Task CloseCoreAsync()
    {
        _authenticated = false;
        _outbound.Writer.TryComplete();

        // Allow already-queued frames (such as a handshake error response) to flush,
        // but never let a blocked slow client keep the connection task alive.
        var drained = await Task.WhenAny(_writerTask, Task.Delay(WriterDrainGrace)).ConfigureAwait(false) == _writerTask;
        if (!drained)
        {
            AbortFromFailure();
            await Task.WhenAny(_writerTask, Task.Delay(WriterCancelGrace)).ConfigureAwait(false);
        }

        try
        {
            _cts.Cancel();
        }
        catch
        {
            // Cancellation is best effort during cleanup.
        }

        try
        {
            await _stream.DisposeAsync().ConfigureAwait(false);
        }
        catch
        {
            // Stream disposal is best effort during cleanup.
        }

        try
        {
            _cts.Dispose();
        }
        catch
        {
            // CTS disposal is best effort during cleanup.
        }
    }
}
