using System.IO.Pipes;
using System.Net.Sockets;
using System.Text.Json;
using EasyTierDesktop.Contracts.Platform;
using EasyTierDesktop.Contracts.Protocol;

namespace EasyTierDesktop.Backend.Ipc;

public sealed record IpcEndpoint(string Path, bool IsWindowsPipe = false)
{
    public static IpcEndpoint FromPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException("IPC endpoint path is required.", nameof(path));
        }

        return new IpcEndpoint(
            path,
            path.StartsWith(WindowsPipeIdentity.PipePrefix, StringComparison.OrdinalIgnoreCase));
    }

    public static IpcEndpoint ForCurrentPlatform(AppPaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        return FromPath(paths.SocketPath);
    }
}

public sealed class IpcServer : IEventPublisher, IAsyncDisposable
{
    private readonly IpcEndpoint _endpoint;
    private readonly CommandRouter _router;
    private readonly SocketPermissions _permissions;
    private readonly WindowsPipeAclOptions? _pipeAcl;
    private readonly object _lifecycleSync = new();
    private readonly object _sync = new();
    private readonly HashSet<IpcConnection> _connections = new();
    private readonly List<Task> _connectionTasks = new();
    private readonly TaskCompletionSource<bool> _shutdownTcs =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private CancellationTokenSource? _stopCts;
    private CancellationTokenRegistration _ctRegistration;
    private Socket? _listener;
    private Task? _acceptTask;
    private bool _started;
    private bool _stopping;
    private bool _disposed;
    private bool _socketBound;

    public IpcServer(
        IpcEndpoint endpoint,
        CommandRouter router,
        SocketPermissions? permissions = null,
        WindowsPipeAclOptions? pipeAcl = null)
    {
        _endpoint = endpoint ?? throw new ArgumentNullException(nameof(endpoint));
        _router = router ?? throw new ArgumentNullException(nameof(router));
        _permissions = permissions ?? SocketPermissions.Default;
        _pipeAcl = pipeAcl;
    }

    public Task StartAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        lock (_lifecycleSync)
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(IpcServer));
            }

            if (_started)
            {
                throw new InvalidOperationException("IPC server is already started.");
            }

            _started = true;
            _stopCts = new CancellationTokenSource();
            if (ct.CanBeCanceled)
            {
                _ctRegistration = ct.Register(
                    static state =>
                    {
                        try
                        {
                            ((IpcServer)state!).StopAccepting();
                        }
                        catch
                        {
                            // Cancellation is best effort during shutdown.
                        }
                    },
                    this);
            }
        }

        try
        {
            if (_endpoint.IsWindowsPipe)
            {
                PipeSecurity? pipeSecurity = null;
                if (_pipeAcl is not null)
                {
                    if (!OperatingSystem.IsWindows())
                    {
                        throw new PlatformNotSupportedException("Windows pipe ACLs are only supported on Windows.");
                    }

                    pipeSecurity = _pipeAcl.CreatePipeSecurity();
                }

                _acceptTask = Task.Run(() => AcceptWindowsPipeLoopAsync(_stopCts!.Token, pipeSecurity));
            }
            else
            {
                var listener = BindUnixListener(_endpoint.Path, _permissions);
                _listener = listener;
                _socketBound = true;
                _acceptTask = Task.Run(() => AcceptUnixLoopAsync(listener, _stopCts!.Token));
            }
        }
        catch
        {
            lock (_lifecycleSync)
            {
                _started = false;
            }

            try
            {
                _ctRegistration.Dispose();
            }
            catch
            {
                // Cleanup is best effort.
            }

            _ctRegistration = default;
            try
            {
                _stopCts?.Dispose();
            }
            catch
            {
                // Cleanup is best effort.
            }

            _stopCts = null;
            throw;
        }

        return Task.CompletedTask;
    }

    public Task WaitForShutdownAsync()
    {
        lock (_lifecycleSync)
        {
            if (!_started || _disposed)
            {
                return Task.CompletedTask;
            }
        }

        return _shutdownTcs.Task;
    }

    internal int ActiveConnectionCount
    {
        get
        {
            lock (_sync)
            {
                return _connections.Count;
            }
        }
    }

    internal int QueuedFrameCount
    {
        get
        {
            lock (_sync)
            {
                var total = 0;
                foreach (var connection in _connections)
                {
                    total += connection.QueuedFrameCount;
                }

                return total;
            }
        }
    }

    internal long DroppedEventCount
    {
        get
        {
            lock (_sync)
            {
                long total = 0;
                foreach (var connection in _connections)
                {
                    total += connection.DroppedEventCount;
                }

                return total;
            }
        }
    }

    public void Publish(string topic, object payload)
    {
        try
        {
            var envelope = new EventEnvelope
            {
                Kind = "evt",
                Topic = topic ?? "",
                Payload = payload switch
                {
                    null => ProtocolJson.EmptyObject,
                    JsonElement element => element.Clone(),
                    _ => ProtocolJson.ToElement(payload),
                },
            };
            var bytes = JsonSerializer.SerializeToUtf8Bytes(envelope, ProtocolJson.Options);
            var frame = FrameCodec.Encode(bytes);

            List<IpcConnection> snapshot;
            lock (_sync)
            {
                snapshot = _connections.ToList();
            }

            foreach (var connection in snapshot)
            {
                try
                {
                    connection.EnqueueEvent(frame);
                }
                catch
                {
                    // Event delivery is best effort.
                }
            }
        }
        catch
        {
            // Event publication must never break backend operations.
        }
    }

    public async ValueTask DisposeAsync()
    {
        lock (_lifecycleSync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
        }

        try
        {
            _ctRegistration.Dispose();
        }
        catch
        {
            // Cleanup is best effort.
        }

        _ctRegistration = default;

        List<IpcConnection> connections;
        List<Task> tasks;
        Task? acceptTask;
        lock (_sync)
        {
            _stopping = true;
            connections = _connections.ToList();
            tasks = _connectionTasks.ToList();
            acceptTask = _acceptTask;
        }

        try
        {
            _stopCts?.Cancel();
        }
        catch
        {
            // Cancellation is best effort during shutdown.
        }

        try
        {
            _listener?.Dispose();
        }
        catch
        {
            // Listener disposal is best effort during shutdown.
        }

        foreach (var connection in connections)
        {
            try
            {
                connection.Abort();
            }
            catch
            {
                // Connection abort is best effort during shutdown.
            }
        }

        if (acceptTask is not null)
        {
            try
            {
                await acceptTask.ConfigureAwait(false);
            }
            catch
            {
                // Accept loop failures are expected during shutdown.
            }
        }

        foreach (var task in tasks)
        {
            try
            {
                await task.ConfigureAwait(false);
            }
            catch
            {
                // Connection failures are expected during shutdown.
            }
        }

        List<Task> remaining;
        lock (_sync)
        {
            remaining = _connectionTasks.ToList();
        }

        foreach (var task in remaining)
        {
            try
            {
                await task.ConfigureAwait(false);
            }
            catch
            {
                // Connection failures are expected during shutdown.
            }
        }

        _shutdownTcs.TrySetResult(true);

        if (_socketBound && !_endpoint.IsWindowsPipe)
        {
            try
            {
                if (File.Exists(_endpoint.Path))
                {
                    File.Delete(_endpoint.Path);
                }
            }
            catch
            {
                // Socket cleanup is best effort.
            }

            _socketBound = false;
        }

        CancellationTokenSource? cts;
        lock (_lifecycleSync)
        {
            cts = _stopCts;
            _stopCts = null;
        }

        try
        {
            cts?.Dispose();
        }
        catch
        {
            // Cleanup is best effort.
        }
    }

    private void StopAccepting()
    {
        try
        {
            _stopCts?.Cancel();
        }
        catch
        {
            // Cancellation is best effort.
        }

        Socket? listener;
        lock (_sync)
        {
            listener = _listener;
        }

        try
        {
            listener?.Dispose();
        }
        catch
        {
            // Listener disposal is best effort.
        }
    }

    private static Socket BindUnixListener(string path, SocketPermissions permissions)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            var created = !Directory.Exists(directory);
            Directory.CreateDirectory(directory);
            if (!OperatingSystem.IsWindows() && (created || permissions.DirectoryModeExplicit))
            {
                File.SetUnixFileMode(directory, permissions.DirectoryMode);
            }
        }

        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }

        var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            listener.Bind(new UnixDomainSocketEndPoint(path));
            listener.Listen(128);
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(path, permissions.FileMode);
            }

            return listener;
        }
        catch
        {
            try
            {
                listener.Dispose();
            }
            catch
            {
                // Listener disposal is best effort.
            }

            throw;
        }
    }

    private async Task AcceptUnixLoopAsync(Socket listener, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                Socket accepted;
                try
                {
                    accepted = await listener.AcceptAsync(ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch (SocketException) when (ct.IsCancellationRequested)
                {
                    break;
                }
                catch (SocketException)
                {
                    if (ct.IsCancellationRequested)
                    {
                        break;
                    }

                    continue;
                }
                catch
                {
                    break;
                }

                StartConnection(new NetworkStream(accepted, ownsSocket: true));
            }
        }
        finally
        {
            try
            {
                listener.Dispose();
            }
            catch
            {
                // Listener disposal is best effort.
            }

            _shutdownTcs.TrySetResult(true);
        }
    }

    private async Task AcceptWindowsPipeLoopAsync(CancellationToken ct, PipeSecurity? pipeSecurity)
    {
        if (!OperatingSystem.IsWindows())
        {
            _shutdownTcs.TrySetResult(true);
            return;
        }

        var pipeName = WindowsPipeIdentity.NormalizePipeName(_endpoint.Path);
        try
        {
            while (!ct.IsCancellationRequested)
            {
                NamedPipeServerStream pipe;
                try
                {
                    pipe = pipeSecurity is null
                        ? new NamedPipeServerStream(
                            pipeName,
                            PipeDirection.InOut,
                            NamedPipeServerStream.MaxAllowedServerInstances,
                            PipeTransmissionMode.Byte,
                            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly)
                        : NamedPipeServerStreamAcl.Create(
                            pipeName,
                            PipeDirection.InOut,
                            NamedPipeServerStream.MaxAllowedServerInstances,
                            PipeTransmissionMode.Byte,
                            PipeOptions.Asynchronous,
                            0,
                            0,
                            pipeSecurity);
                }
                catch (IOException)
                {
                    break;
                }
                catch (UnauthorizedAccessException)
                {
                    break;
                }
                catch (PlatformNotSupportedException)
                {
                    break;
                }

                try
                {
                    await pipe.WaitForConnectionAsync(ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    pipe.Dispose();
                    break;
                }
                catch (ObjectDisposedException)
                {
                    pipe.Dispose();
                    break;
                }
                catch (IOException)
                {
                    pipe.Dispose();
                    continue;
                }
                catch
                {
                    pipe.Dispose();
                    break;
                }

                StartConnection(pipe);
            }
        }
        finally
        {
            _shutdownTcs.TrySetResult(true);
        }
    }

    private void StartConnection(Stream stream)
    {
        lock (_sync)
        {
            if (_stopping || _stopCts is null)
            {
                try
                {
                    stream.Dispose();
                }
                catch
                {
                    // Stream disposal is best effort.
                }

                return;
            }

            var connection = new IpcConnection(stream, _router, _stopCts.Token);
            _connections.Add(connection);
            var task = connection.RunAsync();
            _connectionTasks.Add(task);
            _ = task.ContinueWith(
                completed =>
                {
                    lock (_sync)
                    {
                        _connections.Remove(connection);
                        _connectionTasks.Remove(completed);
                    }
                },
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }
    }
}
