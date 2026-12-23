using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Pipes;
using System.Net.Sockets;
using System.Text.Json;
using EasyTierDesktop.Contracts.Dto;
using EasyTierDesktop.Contracts.Platform;
using EasyTierDesktop.Contracts.Protocol;

namespace EasyTierDesktop.App.Services;

public sealed class BackendClient : IBackendClient
{
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan HandshakeTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan StartupWait = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan InitialConnectWait = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan LaunchRetryInterval = TimeSpan.FromMilliseconds(150);

    private readonly BackendEndpoint _endpoint;
    private readonly object _connectionSync = new();
    private readonly CancellationTokenSource _lifetimeCts = new();
    private readonly SemaphoreSlim _connectGate = new(1, 1);
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private readonly ConcurrentDictionary<long, TaskCompletionSource<ResponseEnvelope>> _pending = new();
    private Stream? _stream;
    private CancellationTokenSource? _connectionCts;
    private Task? _readLoopTask;
    private long _connectionGeneration;
    private long _nextRequestId;
    private SystemInfo? _systemInfo;
    private volatile bool _connected;
    private volatile string? _lastError;
    private int _disposedFlag;

    public BackendClient(BackendEndpoint endpoint)
    {
        _endpoint = endpoint ?? throw new ArgumentNullException(nameof(endpoint));
    }

    private bool IsDisposed => Volatile.Read(ref _disposedFlag) != 0;

    public event Action<string, JsonElement>? EventReceived;

    public event Action? ConnectionLost;

    public bool IsConnected => _connected;

    public string? LastError => _lastError;

    public Task EnsureConnectedAsync(CancellationToken ct = default) =>
        ConnectCoreAsync(ct, autoLaunch: false, InitialConnectWait);

    public Task StartBackendAndConnectAsync(CancellationToken ct = default) =>
        ConnectCoreAsync(ct, autoLaunch: true, StartupWait);

    private async Task ConnectCoreAsync(CancellationToken ct, bool autoLaunch, TimeSpan waitDuration)
    {
        if (IsDisposed)
        {
            throw CreateDisposedException();
        }

        if (_connected)
        {
            return;
        }

        using var waitCts = CancellationTokenSource.CreateLinkedTokenSource(ct, _lifetimeCts.Token);
        try
        {
            await _connectGate.WaitAsync(waitCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            if (IsDisposed || _lifetimeCts.IsCancellationRequested)
            {
                throw CreateDisposedException();
            }

            throw;
        }

        try
        {
            if (_connected)
            {
                return;
            }

            if (IsDisposed)
            {
                throw CreateDisposedException();
            }

            await ConnectWithRetryAsync(ct, autoLaunch, waitDuration).ConfigureAwait(false);
        }
        finally
        {
            _connectGate.Release();
        }
    }

    public async Task<SystemInfo> HelloAsync(CancellationToken ct = default)
    {
        if (!_connected || _systemInfo is null)
        {
            await EnsureConnectedAsync(ct).ConfigureAwait(false);
        }

        var info = _systemInfo;
        if (!_connected || info is null)
        {
            throw new DomainException(ErrorCodes.IoError, "Not connected to backend.");
        }

        return info;
    }

    public async Task StopBackendAsync(CancellationToken ct = default)
    {
        await SendCoreAsync(Operations.SystemStop, null, ct).ConfigureAwait(false);
    }

    public Task<ConfigListResult> ConfigListAsync(CancellationToken ct = default) =>
        RequestAsync<ConfigListResult>(Operations.ConfigList, null, ct);

    public Task<NetworkConfig> ConfigGetAsync(string instanceName, CancellationToken ct = default) =>
        RequestAsync<NetworkConfig>(
            Operations.ConfigGet,
            new ConfigFileRequest { InstanceName = instanceName },
            ct);

    public Task<InstanceNameResult> ConfigCreateAsync(string? locale = null, CancellationToken ct = default) =>
        RequestAsync<InstanceNameResult>(
            Operations.ConfigCreate,
            new ConfigCreateRequest { Locale = locale },
            ct);

    public async Task ConfigSaveAsync(NetworkConfig config, CancellationToken ct = default)
    {
        await SendCoreAsync(
            Operations.ConfigSave,
            new ConfigSaveRequest { Config = config },
            ct).ConfigureAwait(false);
    }

    public async Task ConfigRenameAsync(string instanceName, string displayName, CancellationToken ct = default)
    {
        await SendCoreAsync(
            Operations.ConfigRename,
            new ConfigRenameRequest { InstanceName = instanceName, DisplayName = displayName },
            ct).ConfigureAwait(false);
    }

    public async Task ConfigDeleteAsync(string instanceName, CancellationToken ct = default)
    {
        await SendCoreAsync(
            Operations.ConfigDelete,
            new ConfigFileRequest { InstanceName = instanceName },
            ct).ConfigureAwait(false);
    }

    public Task<NetworkConfig> ConfigResetAsync(string instanceName, CancellationToken ct = default) =>
        RequestAsync<NetworkConfig>(
            Operations.ConfigReset,
            new ConfigFileRequest { InstanceName = instanceName },
            ct);

    public Task<InstanceNameResult> ConfigImportFileAsync(string path, CancellationToken ct = default) =>
        RequestAsync<InstanceNameResult>(
            Operations.ConfigImportFile,
            new ConfigImportFileRequest { Path = path },
            ct);

    public Task<PathResult> ConfigExportFileAsync(string instanceName, string path, CancellationToken ct = default) =>
        RequestAsync<PathResult>(
            Operations.ConfigExportFile,
            new ConfigFileRequest { InstanceName = instanceName, Path = path },
            ct);

    public Task<InstanceStateResult> NetworkStartAsync(string instanceName, CancellationToken ct = default) =>
        RequestAsync<InstanceStateResult>(
            Operations.NetworkStart,
            new ConfigFileRequest { InstanceName = instanceName },
            ct);

    public Task<InstanceStateResult> NetworkStopAsync(string instanceName, CancellationToken ct = default) =>
        RequestAsync<InstanceStateResult>(
            Operations.NetworkStop,
            new ConfigFileRequest { InstanceName = instanceName },
            ct);

    public Task<RuntimeSnapshot> RuntimeSnapshotAsync(string instanceName, CancellationToken ct = default) =>
        RequestAsync<RuntimeSnapshot>(
            Operations.RuntimeSnapshot,
            new ConfigFileRequest { InstanceName = instanceName },
            ct);

    public Task<PathResult> RuntimeExportLogsAsync(string instanceName, string path, CancellationToken ct = default) =>
        RequestAsync<PathResult>(
            Operations.RuntimeExportLogs,
            new ConfigFileRequest { InstanceName = instanceName, Path = path },
            ct);

    public Task<ConfigServerStatus> ConfigServerGetStateAsync(CancellationToken ct = default) =>
        RequestAsync<ConfigServerStatus>(Operations.ConfigServerGetState, null, ct);

    public Task<ConfigServerStatus> ConfigServerUpdateSettingsAsync(
        ConfigServerSettings settings,
        CancellationToken ct = default) =>
        RequestAsync<ConfigServerStatus>(Operations.ConfigServerUpdateSettings, settings, ct);

    public Task<ConfigServerStatus> ConfigServerConnectAsync(CancellationToken ct = default) =>
        RequestAsync<ConfigServerStatus>(Operations.ConfigServerConnect, null, ct);

    public Task<ConfigServerStatus> ConfigServerDisconnectAsync(CancellationToken ct = default) =>
        RequestAsync<ConfigServerStatus>(Operations.ConfigServerDisconnect, null, ct);

    public Task<List<AppLogEntry>> LogListAsync(
        string level = "all",
        int? limit = null,
        CancellationToken ct = default) =>
        RequestAsync<List<AppLogEntry>>(
            Operations.LogList,
            new LogListRequest { Level = level, Limit = limit },
            ct);

    public async Task LogClearAsync(CancellationToken ct = default)
    {
        await SendCoreAsync(Operations.LogClear, null, ct).ConfigureAwait(false);
    }

    public Task<AppSettings> SettingsGetAsync(CancellationToken ct = default) =>
        RequestAsync<AppSettings>(Operations.SettingsGet, null, ct);

    public Task<AppSettings> SettingsUpdateAsync(AppSettings settings, CancellationToken ct = default) =>
        RequestAsync<AppSettings>(
            Operations.SettingsUpdate,
            new SettingsUpdateRequest { Settings = settings },
            ct);

    public Task<JsonElement> SendAsync(string op, object? payload = null, CancellationToken ct = default) =>
        SendCoreAsync(op, payload, ct);

    public async ValueTask DisposeAsync()
    {
        Stream? stream;
        CancellationTokenSource? cts;
        Task? readLoop;
        lock (_connectionSync)
        {
            if (IsDisposed)
            {
                return;
            }

            Interlocked.Exchange(ref _disposedFlag, 1);
            stream = _stream;
            cts = _connectionCts;
            readLoop = _readLoopTask;
            _stream = null;
            _connectionCts = null;
            _readLoopTask = null;
            _connectionGeneration++;
        }

        try
        {
            _lifetimeCts.Cancel();
        }
        catch
        {
            // Cancellation is best effort during disposal.
        }

        _connected = false;
        _systemInfo = null;

        try
        {
            cts?.Cancel();
        }
        catch
        {
            // Cancellation is best effort during disposal.
        }

        try
        {
            stream?.Dispose();
        }
        catch
        {
            // Disposal is best effort during disposal.
        }

        try
        {
            cts?.Dispose();
        }
        catch
        {
            // Disposal is best effort during disposal.
        }

        FailAllPending("Backend connection closed.");
        EventReceived = null;
        ConnectionLost = null;

        if (readLoop is not null)
        {
            try
            {
                await Task.WhenAny(readLoop, Task.Delay(TimeSpan.FromSeconds(1))).ConfigureAwait(false);
            }
            catch
            {
                // Read loop shutdown is best effort.
            }
        }
    }

    private async Task ConnectWithRetryAsync(
        CancellationToken callerCt,
        bool autoLaunch,
        TimeSpan waitDuration)
    {
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(callerCt, _lifetimeCts.Token);
        var ct = linkedCts.Token;
        var deadline = Environment.TickCount64 + (long)waitDuration.TotalMilliseconds;
        string? launchError = null;
        var attemptedLaunch = false;
        Exception? lastConnectError = null;

        while (true)
        {
            ThrowIfCanceledOrDisposed(callerCt, ct);

            Stream? stream = null;
            try
            {
                stream = await ConnectTransportAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested || IsDisposed)
            {
                ThrowIfCanceledOrDisposed(callerCt, ct);
                throw;
            }
            catch (Exception ex) when (ex is SocketException or IOException or TimeoutException or UnauthorizedAccessException or PlatformNotSupportedException or ArgumentException)
            {
                if (IsDisposed || ct.IsCancellationRequested)
                {
                    ThrowIfCanceledOrDisposed(callerCt, ct);
                }

                lastConnectError = ex;
                if (autoLaunch && !attemptedLaunch)
                {
                    attemptedLaunch = true;
                    Process? process;
                    lock (_connectionSync)
                    {
                        if (IsDisposed || ct.IsCancellationRequested)
                        {
                            ThrowIfCanceledOrDisposed(callerCt, ct);
                        }

                        process = BackendLauncher.StartDetached(_endpoint, out launchError);
                    }

                    if (IsDisposed || ct.IsCancellationRequested)
                    {
                        ThrowIfCanceledOrDisposed(callerCt, ct);
                    }

                    if (process is null)
                    {
                        var message = $"Unable to connect to backend at '{_endpoint.SocketPath}': {launchError ?? ex.Message}";
                        _lastError = message;
                        throw new DomainException(ErrorCodes.IoError, message);
                    }
                }

                if (Environment.TickCount64 >= deadline)
                {
                    break;
                }

                var remaining = deadline - Environment.TickCount64;
                var delayInterval = attemptedLaunch ? LaunchRetryInterval : RetryInterval;
                var delayMs = (int)Math.Min(delayInterval.TotalMilliseconds, Math.Max(1, remaining));
                try
                {
                    await Task.Delay(delayMs, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    ThrowIfCanceledOrDisposed(callerCt, ct);
                    throw;
                }

                continue;
            }

            try
            {
                var info = await HandshakeAsync(stream, ct).ConfigureAwait(false);
                lock (_connectionSync)
                {
                    if (IsDisposed || _lifetimeCts.IsCancellationRequested)
                    {
                        // Dispose won the race with handshake completion; never report connected.
                        break;
                    }

                    _systemInfo = info;
                    _lastError = null;
                    _connected = true;
                    return;
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested || IsDisposed)
            {
                await CloseCurrentConnectionAsync(null, failPending: true).ConfigureAwait(false);
                ThrowIfCanceledOrDisposed(callerCt, ct);
                throw;
            }
            catch (DomainException ex) when (ex.Code == ErrorCodes.ProtocolMismatch)
            {
                var message =
                    $"Protocol mismatch with backend at '{_endpoint.SocketPath}'. " +
                    "Another client or an older backend may own this socket. " +
                    "Stop the stale backend process, restart it if needed, and retry.";
                await CloseCurrentConnectionAsync(message, failPending: true).ConfigureAwait(false);
                throw new DomainException(ErrorCodes.ProtocolMismatch, message);
            }
            catch (Exception ex)
            {
                await CloseCurrentConnectionAsync(null, failPending: true).ConfigureAwait(false);
                if (IsDisposed || ct.IsCancellationRequested)
                {
                    ThrowIfCanceledOrDisposed(callerCt, ct);
                }

                lastConnectError = ex;
                if (Environment.TickCount64 >= deadline)
                {
                    break;
                }

                var remaining = deadline - Environment.TickCount64;
                var delayInterval = attemptedLaunch ? LaunchRetryInterval : RetryInterval;
                var delayMs = (int)Math.Min(delayInterval.TotalMilliseconds, Math.Max(1, remaining));
                try
                {
                    await Task.Delay(delayMs, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    ThrowIfCanceledOrDisposed(callerCt, ct);
                    throw;
                }
            }
        }

        await CloseCurrentConnectionAsync(null, failPending: true).ConfigureAwait(false);
        ThrowIfCanceledOrDisposed(callerCt, ct);

        var detail = launchError ?? lastConnectError?.Message;
        var waitSuffix = waitDuration > TimeSpan.Zero
            ? $" after {waitDuration.TotalSeconds:0.#} seconds"
            : "";
        var finalMessage = $"Unable to connect to backend at '{_endpoint.SocketPath}'{waitSuffix}." +
            (string.IsNullOrWhiteSpace(detail) ? "" : $" {detail}");
        _lastError = finalMessage;
        throw new DomainException(ErrorCodes.IoError, finalMessage);
    }

    private async Task<Stream> ConnectTransportAsync(CancellationToken ct)
    {
        var isPipe = _endpoint.IsWindowsPipe || BackendEndpoint.IsPipePath(_endpoint.SocketPath);
        if (isPipe)
        {
            var pipeName = WindowsPipeIdentity.NormalizePipeName(_endpoint.SocketPath);
            var pipe = new NamedPipeClientStream(
                ".",
                pipeName,
                PipeDirection.InOut,
                PipeOptions.Asynchronous);
            try
            {
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeoutCts.CancelAfter(ConnectTimeout);
                await pipe.ConnectAsync(timeoutCts.Token).ConfigureAwait(false);
                return pipe;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                pipe.Dispose();
                throw new TimeoutException($"Timed out connecting to backend pipe '{_endpoint.SocketPath}'.");
            }
            catch
            {
                pipe.Dispose();
                throw;
            }
        }

        var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(ConnectTimeout);
            await socket.ConnectAsync(new UnixDomainSocketEndPoint(_endpoint.SocketPath), timeoutCts.Token)
                .ConfigureAwait(false);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            socket.Dispose();
            throw new TimeoutException($"Timed out connecting to backend at '{_endpoint.SocketPath}'.");
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private async Task<SystemInfo> HandshakeAsync(Stream stream, CancellationToken ct)
    {
        long generation;
        var disposed = false;
        lock (_connectionSync)
        {
            if (IsDisposed || _lifetimeCts.IsCancellationRequested)
            {
                disposed = true;
                generation = 0;
            }
            else
            {
                _stream = stream;
                _connectionCts = new CancellationTokenSource();
                generation = ++_connectionGeneration;
                var loopCts = _connectionCts;
                _readLoopTask = Task.Run(() => ReadLoopAsync(stream, generation, loopCts.Token));
            }
        }

        if (disposed)
        {
            try
            {
                stream.Dispose();
            }
            catch
            {
            }

            throw CreateDisposedException();
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(HandshakeTimeout);

        try
        {
            var payload = await SendCoreAsync(
                Operations.SystemHello,
                new HelloRequest
                {
                    Protocol = Protocol.ProtocolVersion,
                    Client = "app",
                    Version = AppVersion.Current,
                },
                timeoutCts.Token,
                requireConnected: false).ConfigureAwait(false);

            var info = ProtocolJson.FromElement<SystemInfo>(payload)
                ?? throw new DomainException(ErrorCodes.IoError, "Backend returned an empty system.hello response.");
            if (info.Protocol != Protocol.ProtocolVersion)
            {
                throw new DomainException(
                    ErrorCodes.ProtocolMismatch,
                    $"Protocol mismatch: backend protocol {info.Protocol}, client protocol {Protocol.ProtocolVersion}.");
            }

            return info;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new DomainException(
                ErrorCodes.IoError,
                $"Backend handshake timed out at '{_endpoint.SocketPath}'.");
        }
    }

    private async Task<T> RequestAsync<T>(string op, object? payload, CancellationToken ct)
    {
        var element = await SendCoreAsync(op, payload, ct).ConfigureAwait(false);
        return ProtocolJson.FromElement<T>(element)
            ?? throw new DomainException(ErrorCodes.IoError, $"Backend returned an empty response for '{op}'.");
    }

    private async Task<JsonElement> SendCoreAsync(
        string op,
        object? payload,
        CancellationToken ct,
        bool requireConnected = true)
    {
        if (IsDisposed)
        {
            throw CreateDisposedException();
        }

        if (requireConnected && !_connected)
        {
            throw new DomainException(ErrorCodes.IoError, "Not connected to backend.");
        }

        Stream? stream;
        lock (_connectionSync)
        {
            stream = _stream;
        }

        if (stream is null)
        {
            throw new DomainException(ErrorCodes.IoError, "Not connected to backend.");
        }

        var id = Interlocked.Increment(ref _nextRequestId);
        var tcs = new TaskCompletionSource<ResponseEnvelope>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = tcs;

        using var cancellationRegistration = ct.Register(() =>
        {
            if (_pending.TryRemove(id, out var pending))
            {
                pending.TrySetCanceled(ct);
            }
        });

        try
        {
            var request = new RequestEnvelope
            {
                Kind = "req",
                Id = id,
                Op = op,
                Payload = payload switch
                {
                    null => ProtocolJson.EmptyObject.Clone(),
                    JsonElement element when element.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null =>
                        ProtocolJson.EmptyObject.Clone(),
                    JsonElement element => element.Clone(),
                    _ => ProtocolJson.ToElement(payload),
                },
            };
            var frame = FrameCodec.Encode(JsonSerializer.SerializeToUtf8Bytes(request, ProtocolJson.Options));

            await _writeGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                await stream.WriteAsync(frame, ct).ConfigureAwait(false);
                await stream.FlushAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or SocketException or NotSupportedException)
            {
                var message = $"Failed to send request to backend: {ex.Message}";
                _pending.TryRemove(id, out _);
                HandleConnectionFailure(stream, "Backend connection closed.");
                throw new DomainException(ErrorCodes.IoError, message);
            }
            finally
            {
                _writeGate.Release();
            }

            var response = await tcs.Task.WaitAsync(ct).ConfigureAwait(false);
            if (!response.Ok)
            {
                var error = response.Error;
                var code = string.IsNullOrWhiteSpace(error?.Code) ? ErrorCodes.InternalError : error!.Code;
                var message = string.IsNullOrWhiteSpace(error?.Message) ? "Backend request failed." : error!.Message;
                throw new DomainException(code, message);
            }

            if (response.Payload is { } responsePayload &&
                responsePayload.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null))
            {
                return responsePayload.Clone();
            }

            return ProtocolJson.EmptyObject.Clone();
        }
        catch (OperationCanceledException)
        {
            _pending.TryRemove(id, out _);
            throw;
        }
        finally
        {
            _pending.TryRemove(id, out _);
        }
    }

    private async Task ReadLoopAsync(Stream stream, long generation, CancellationToken ct)
    {
        var reader = new FrameReader();
        var buffer = new byte[8192];
        var reason = "Backend connection closed.";

        try
        {
            while (!ct.IsCancellationRequested)
            {
                int read;
                try
                {
                    read = await stream.ReadAsync(buffer.AsMemory(), ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (IOException)
                {
                    break;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch (SocketException)
                {
                    break;
                }

                if (read <= 0)
                {
                    break;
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
                        reason = "Backend sent an invalid frame.";
                        return;
                    }

                    if (!ProcessFrame(payload))
                    {
                        reason = "Backend sent a malformed frame.";
                        return;
                    }
                }
            }
        }
        catch
        {
            reason = "Backend connection closed.";
        }
        finally
        {
            OnReadLoopClosed(generation, reason);
        }
    }

    private bool ProcessFrame(byte[] payload)
    {
        try
        {
            using var document = JsonDocument.Parse(payload);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            var kind = root.TryGetProperty("kind", out var kindElement) &&
                kindElement.ValueKind == JsonValueKind.String
                ? kindElement.GetString()
                : null;

            if (string.Equals(kind, "res", StringComparison.Ordinal))
            {
                var response = root.Deserialize<ResponseEnvelope>(ProtocolJson.Options);
                if (response is null)
                {
                    return false;
                }

                if (response.Payload is { } responsePayload)
                {
                    response.Payload = responsePayload.Clone();
                }

                if (_pending.TryRemove(response.Id, out var pending))
                {
                    pending.TrySetResult(response);
                }

                return true;
            }

            if (string.Equals(kind, "evt", StringComparison.Ordinal))
            {
                var envelope = root.Deserialize<EventEnvelope>(ProtocolJson.Options);
                if (envelope is null)
                {
                    return false;
                }

                var eventPayload = envelope.Payload.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null
                    ? ProtocolJson.EmptyObject.Clone()
                    : envelope.Payload.Clone();
                DispatchEvent(envelope.Topic ?? "", eventPayload);
                return true;
            }

            return false;
        }
        catch (JsonException)
        {
            return false;
        }
        catch (NotSupportedException)
        {
            return false;
        }
    }

    private void DispatchEvent(string topic, JsonElement payload)
    {
        var handlers = EventReceived;
        if (handlers is null)
        {
            return;
        }

        foreach (var handler in handlers.GetInvocationList())
        {
            try
            {
                ((Action<string, JsonElement>)handler)(topic, payload);
            }
            catch
            {
                // Subscriber failures must not break the read loop.
            }
        }
    }

    private void OnReadLoopClosed(long generation, string reason)
    {
        Stream? stream;
        CancellationTokenSource? cts;
        lock (_connectionSync)
        {
            if (generation != _connectionGeneration)
            {
                return;
            }

            stream = _stream;
            cts = _connectionCts;
            _stream = null;
            _connectionCts = null;
            _readLoopTask = null;
            _connectionGeneration++;
        }

        _connected = false;
        _systemInfo = null;
        _lastError = reason;

        try
        {
            stream?.Dispose();
        }
        catch
        {
        }

        try
        {
            cts?.Dispose();
        }
        catch
        {
        }

        FailAllPending(reason);
        RaiseConnectionLost();
    }

    private void HandleConnectionFailure(Stream stream, string reason)
    {
        Stream? current;
        CancellationTokenSource? cts;
        lock (_connectionSync)
        {
            if (!ReferenceEquals(_stream, stream))
            {
                return;
            }

            current = _stream;
            cts = _connectionCts;
            _stream = null;
            _connectionCts = null;
            _readLoopTask = null;
            _connectionGeneration++;
        }

        _connected = false;
        _systemInfo = null;
        _lastError = reason;

        try
        {
            cts?.Cancel();
        }
        catch
        {
        }

        try
        {
            current?.Dispose();
        }
        catch
        {
        }

        try
        {
            cts?.Dispose();
        }
        catch
        {
        }

        FailAllPending(reason);
        RaiseConnectionLost();
    }

    private void RaiseConnectionLost()
    {
        if (IsDisposed || _lifetimeCts.IsCancellationRequested)
        {
            return;
        }

        var handlers = ConnectionLost;
        if (handlers is null)
        {
            return;
        }

        foreach (var handler in handlers.GetInvocationList())
        {
            try
            {
                ((Action)handler)();
            }
            catch
            {
                // Subscriber failures must not break connection teardown.
            }
        }
    }

    private async Task CloseCurrentConnectionAsync(string? lastError, bool failPending)
    {
        Stream? stream;
        CancellationTokenSource? cts;
        Task? readLoop;
        lock (_connectionSync)
        {
            stream = _stream;
            cts = _connectionCts;
            readLoop = _readLoopTask;
            _stream = null;
            _connectionCts = null;
            _readLoopTask = null;
            _connectionGeneration++;
        }

        _connected = false;
        _systemInfo = null;
        if (lastError is not null)
        {
            _lastError = lastError;
        }

        try
        {
            cts?.Cancel();
        }
        catch
        {
        }

        try
        {
            stream?.Dispose();
        }
        catch
        {
        }

        try
        {
            cts?.Dispose();
        }
        catch
        {
        }

        if (failPending)
        {
            FailAllPending(lastError ?? "Backend connection closed.");
        }

        if (readLoop is not null)
        {
            try
            {
                await Task.WhenAny(readLoop, Task.Delay(TimeSpan.FromMilliseconds(500))).ConfigureAwait(false);
            }
            catch
            {
            }
        }
    }

    private static DomainException CreateDisposedException() =>
        new(ErrorCodes.IoError, "Backend client is disposed.");

    private void ThrowIfCanceledOrDisposed(CancellationToken callerCt, CancellationToken linkedCt)
    {
        if (IsDisposed || _lifetimeCts.IsCancellationRequested)
        {
            throw CreateDisposedException();
        }

        if (callerCt.IsCancellationRequested)
        {
            throw new OperationCanceledException(callerCt);
        }

        if (linkedCt.IsCancellationRequested)
        {
            throw new OperationCanceledException(linkedCt);
        }
    }

    private void FailAllPending(string message)
    {
        foreach (var pair in _pending)
        {
            if (_pending.TryRemove(pair.Key, out var pending))
            {
                pending.TrySetException(new DomainException(ErrorCodes.IoError, message));
            }
        }
    }
}
