using System.Globalization;
using System.Runtime.ExceptionServices;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using EasyTierDesktop.Backend.Domain;
using EasyTierDesktop.Backend.Interop;
using EasyTierDesktop.Contracts.Dto;

namespace EasyTierDesktop.Backend.Services;

public sealed class ConfigServerService : IAsyncDisposable
{
    private const string LogSource = "config-server";
    private const string RedactedUrl = "<config-server-url>";
    private const string RedactedSchemeUrl = "$1://<redacted>";

    private static readonly Regex UrlPattern = new(
        @"(udp|tcp|ws|wss)://[^\s""'<>]+",
        RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private readonly IFfiRuntime _ffi;
    private readonly SettingsService _settings;
    private readonly RuntimeService _runtime;
    private readonly LogService _log;
    private readonly TimeSpan _pollInterval;

    private readonly SemaphoreSlim _opLock = new(1, 1);
    private readonly object _sync = new();
    private readonly Dictionary<string, RemoteEntry> _remotes = new(StringComparer.Ordinal);
    private readonly Channel<QueuedConfigServerEvent> _channel = Channel.CreateUnbounded<QueuedConfigServerEvent>(
        new UnboundedChannelOptions
        {
            SingleReader = false,
            SingleWriter = false,
        });

    private ConfigServerState _state = ConfigServerState.Disconnected;
    private bool _connected;
    private string _url = "";
    private string _hostname = "";
    private string _machineId = "";
    private bool _secureMode;
    private bool _autoConnect;
    private string? _lastError;
    private long _generation;

    private readonly object _monitorSync = new();
    private CancellationTokenSource? _monitorCts;
    private Task? _monitorTask;
    private bool _subscribed;
    private bool _initialized;
    private bool _disposed;

    public ConfigServerService(
        IFfiRuntime ffi,
        SettingsService settings,
        RuntimeService runtime,
        LogService log,
        TimeSpan? pollInterval = null)
    {
        _ffi = ffi ?? throw new ArgumentNullException(nameof(ffi));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _pollInterval = pollInterval ?? TimeSpan.FromSeconds(1);

        try
        {
            var loaded = _settings.Load();
            lock (_sync)
            {
                ApplySettingsLocked(loaded.ConfigServer);
            }
        }
        catch
        {
            // Defaults apply when settings cannot be loaded.
        }
    }

    public event Action<ConfigServerStatus>? StateChanged;

    public event Action<IReadOnlyList<RemoteSummary>>? InstancesChanged;

    public event Action<string>? ErrorOccurred;

    public async Task InitializeAsync()
    {
        bool alreadyStarted;
        lock (_monitorSync)
        {
            alreadyStarted = _initialized || _disposed;
            if (!alreadyStarted)
            {
                _initialized = true;
                if (!_subscribed)
                {
                    _ffi.ConfigServerEvent += OnFfiConfigServerEvent;
                    _subscribed = true;
                }

                var cts = new CancellationTokenSource();
                _monitorCts = cts;
                var interval = _pollInterval <= TimeSpan.Zero
                    ? TimeSpan.FromMilliseconds(1)
                    : _pollInterval;
                _monitorTask = Task.Run(() => MonitorLoopAsync(interval, cts.Token));
            }
        }

        if (alreadyStarted)
        {
            return;
        }

        ConfigServerSettings saved;
        try
        {
            saved = _settings.Load().ConfigServer ?? new ConfigServerSettings();
        }
        catch
        {
            saved = new ConfigServerSettings();
        }

        ConfigServerState currentState;
        lock (_sync)
        {
            ApplySettingsLocked(saved);
            currentState = _state;
        }

        if (!saved.AutoConnect ||
            string.IsNullOrWhiteSpace(saved.Url) ||
            currentState != ConfigServerState.Disconnected)
        {
            return;
        }

        try
        {
            await ConnectAsync().ConfigureAwait(false);
        }
        catch (DomainException ex) when (ex.Code == ErrorCodes.ConfigServerActive)
        {
            // Another caller connected first; auto-connect is a no-op.
        }
        catch (Exception ex)
        {
            var message = Redact(ex.Message, saved.Url);
            LogWarning($"Config Server auto-connect failed: {message}");
            RaiseErrorOccurred(message);
        }
    }

    public async Task<ConfigServerStatus> GetStatusAsync()
    {
        return await BuildStatusAsync().ConfigureAwait(false);
    }

    public async Task<ConfigServerStatus> UpdateSettingsAsync(ConfigServerSettings serverSettings)
    {
        if (serverSettings is null)
        {
            throw new DomainException(ErrorCodes.ValidationFailed, "Config Server settings are required.");
        }

        ConfigServerStatus status;
        var notifications = new List<ConfigNotification>();

        await _opLock.WaitAsync().ConfigureAwait(false);
        try
        {
            lock (_sync)
            {
                if (_state != ConfigServerState.Disconnected)
                {
                    throw new DomainException(
                        ErrorCodes.ConfigServerActive,
                        $"Config Server settings cannot be changed while {_state}.");
                }
            }

            var machineId = string.IsNullOrWhiteSpace(serverSettings.MachineId)
                ? Guid.NewGuid().ToString()
                : serverSettings.MachineId;

            AppSettings app;
            try
            {
                app = _settings.Load();
            }
            catch
            {
                app = new AppSettings();
            }

            app.ConfigServer = new ConfigServerSettings
            {
                Url = serverSettings.Url ?? "",
                Hostname = serverSettings.Hostname ?? "",
                MachineId = machineId,
                SecureMode = serverSettings.SecureMode,
                AutoConnect = serverSettings.AutoConnect,
            };

            AppSettings saved;
            try
            {
                saved = _settings.Save(app);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
            {
                throw new DomainException(ErrorCodes.IoError, "Failed to save Config Server settings.");
            }

            var savedConfigServer = saved.ConfigServer ?? app.ConfigServer;
            lock (_sync)
            {
                if (_state != ConfigServerState.Disconnected)
                {
                    throw new DomainException(
                        ErrorCodes.ConfigServerActive,
                        $"Config Server settings cannot be changed while {_state}.");
                }

                ApplySettingsLocked(savedConfigServer);
                _lastError = null;
            }

            LogInfo("Config Server settings updated.");
            status = BuildStatusSnapshot();
            notifications.Add(new StateNotification(status));
        }
        finally
        {
            _opLock.Release();
        }

        RaiseNotifications(notifications);
        return status;
    }

    public async Task<ConfigServerStatus> ConnectAsync()
    {
        ConnectOutcome outcome;
        await _opLock.WaitAsync().ConfigureAwait(false);
        try
        {
            outcome = await ConnectCoreAsync().ConfigureAwait(false);
        }
        finally
        {
            _opLock.Release();
        }

        RaiseNotifications(outcome.Notifications);
        if (outcome.Error is not null)
        {
            ExceptionDispatchInfo.Capture(outcome.Error).Throw();
        }

        return outcome.Status!;
    }

    public async Task<ConfigServerStatus> DisconnectAsync()
    {
        var notifications = new List<ConfigNotification>();
        var runtimeRemovals = new List<string>();
        string? errorMessage = null;
        ConfigServerStatus result;

        await _opLock.WaitAsync().ConfigureAwait(false);
        try
        {
            ConfigServerState currentState;
            lock (_sync)
            {
                currentState = _state;
            }

            if (currentState == ConfigServerState.Disconnected)
            {
                DrainChannel();
                return BuildStatusSnapshot();
            }

            List<string> trackedNames;
            lock (_sync)
            {
                _state = ConfigServerState.Stopping;
                _connected = false;
                _generation++;
                trackedNames = _remotes.Keys.ToList();
            }

            LogInfo("Stopping Config Server client.");
            notifications.Add(new StateNotification(BuildStatusSnapshot()));

            Exception? stopError = null;
            try
            {
                await _ffi.StopConfigServerClientAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                stopError = ex;
            }

            DrainChannel();

            errorMessage = stopError is null ? null : Redact(stopError.Message, GetSavedUrl());
            lock (_sync)
            {
                _remotes.Clear();
                _state = ConfigServerState.Disconnected;
                _connected = false;
                _lastError = errorMessage;
            }

            runtimeRemovals = trackedNames;
            if (errorMessage is not null)
            {
                LogError($"Failed to stop Config Server client: {errorMessage}");
            }
            else
            {
                LogInfo("Config Server client stopped.");
            }

            notifications.Add(new InstancesNotification(new List<RemoteSummary>()));
            result = BuildStatusSnapshot();
            notifications.Add(new StateNotification(result));
            if (errorMessage is not null)
            {
                notifications.Add(new ErrorNotification(errorMessage));
            }
        }
        finally
        {
            _opLock.Release();
        }

        RaiseNotifications(notifications);

        foreach (var name in runtimeRemovals)
        {
            try
            {
                _runtime.RemoveRemote(name);
            }
            catch
            {
                // Runtime cleanup during disconnect is best effort.
            }
        }

        if (errorMessage is not null && runtimeRemovals.Count > 0)
        {
            try
            {
                await _ffi.DeleteNetworkInstancesAsync(runtimeRemovals).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                var cleanupMessage = Redact(ex.Message, GetSavedUrl());
                LogWarning($"Config Server cleanup failed: {cleanupMessage}");
            }
        }

        return result;
    }

    public bool ContainsRemote(string instanceName)
    {
        if (instanceName is null)
        {
            return false;
        }

        lock (_sync)
        {
            return _remotes.ContainsKey(instanceName);
        }
    }

    public RemoteSummary? FindRemote(string instanceName)
    {
        if (instanceName is null)
        {
            return null;
        }

        RemoteEntry? entry;
        lock (_sync)
        {
            if (!_remotes.TryGetValue(instanceName, out entry))
            {
                return null;
            }

            entry = CloneEntry(entry);
        }

        var state = _runtime.GetState(entry.InstanceName);
        return ToSummary(entry, state, null);
    }

    public async ValueTask DisposeAsync()
    {
        CancellationTokenSource? cts;
        Task? task;
        lock (_monitorSync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            if (_subscribed)
            {
                try
                {
                    _ffi.ConfigServerEvent -= OnFfiConfigServerEvent;
                }
                catch
                {
                    // Unsubscribe is best effort during dispose.
                }

                _subscribed = false;
            }

            cts = _monitorCts;
            task = _monitorTask;
            _monitorCts = null;
            _monitorTask = null;

            try
            {
                cts?.Cancel();
            }
            catch
            {
                // Cancellation is best effort during dispose.
            }

            _channel.Writer.TryComplete();
        }

        if (task is not null)
        {
            try
            {
                await task.ConfigureAwait(false);
            }
            catch
            {
                // The monitor loop never surfaces failures.
            }
        }

        cts?.Dispose();

        ConfigServerState state;
        List<string> names;
        lock (_sync)
        {
            state = _state;
            names = _remotes.Keys.ToList();
        }

        if (state != ConfigServerState.Disconnected)
        {
            try
            {
                await _ffi.StopConfigServerClientAsync().ConfigureAwait(false);
            }
            catch
            {
                // Dispose must not throw when the native stop fails.
            }
        }

        lock (_sync)
        {
            _generation++;
            _remotes.Clear();
            _state = ConfigServerState.Disconnected;
            _connected = false;
            _lastError = null;
        }

        foreach (var name in names)
        {
            try
            {
                _runtime.RemoveRemote(name);
            }
            catch
            {
                // Runtime cleanup during dispose is best effort.
            }
        }
    }

    private async Task<ConnectOutcome> ConnectCoreAsync()
    {
        var outcome = new ConnectOutcome();

        lock (_sync)
        {
            if (_state != ConfigServerState.Disconnected)
            {
                outcome.Error = new DomainException(
                    ErrorCodes.ConfigServerActive,
                    $"Config Server is already active ({_state}).");
                return outcome;
            }
        }

        // Discard events left over from any previous session before starting a new one.
        DrainChannel();

        AppSettings app;
        try
        {
            app = _settings.Load();
        }
        catch
        {
            app = new AppSettings();
        }

        var saved = app.ConfigServer ?? new ConfigServerSettings();
        lock (_sync)
        {
            ApplySettingsLocked(saved);
        }

        var rawUrl = saved.Url ?? "";
        var validationError = ValidateUrl(rawUrl);
        if (validationError is not null)
        {
            outcome.Error = new DomainException(ErrorCodes.ValidationFailed, validationError);
            return outcome;
        }

        if (string.IsNullOrWhiteSpace(saved.MachineId))
        {
            var generated = Guid.NewGuid().ToString();
            var updated = new ConfigServerSettings
            {
                Url = saved.Url ?? "",
                Hostname = saved.Hostname ?? "",
                MachineId = generated,
                SecureMode = saved.SecureMode,
                AutoConnect = saved.AutoConnect,
            };
            app.ConfigServer = updated;

            try
            {
                var saveResult = _settings.Save(app);
                updated = saveResult.ConfigServer ?? updated;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
            {
                outcome.Error = new DomainException(ErrorCodes.IoError, "Failed to save Config Server machine ID.");
                return outcome;
            }

            lock (_sync)
            {
                ApplySettingsLocked(updated);
            }
        }

        DrainChannel();

        string effectiveUrl;
        string hostname;
        string machineId;
        bool secureMode;
        lock (_sync)
        {
            if (_state != ConfigServerState.Disconnected)
            {
                outcome.Error = new DomainException(
                    ErrorCodes.ConfigServerActive,
                    $"Config Server is already active ({_state}).");
                return outcome;
            }

            _generation++;
            _state = ConfigServerState.Starting;
            _connected = false;
            _lastError = null;
            effectiveUrl = (_url ?? "").Trim();
            hostname = _hostname;
            machineId = _machineId;
            secureMode = _secureMode;
        }

        LogInfo("Starting Config Server client.");
        outcome.Notifications.Add(new StateNotification(BuildStatusSnapshot()));

        try
        {
            await _ffi.StartConfigServerClientAsync(effectiveUrl, hostname, machineId, secureMode).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            var code = ex is DomainException domain ? domain.Code : ErrorCodes.FfiError;
            var message = Redact(ex.Message, GetSavedUrl());
            lock (_sync)
            {
                _state = ConfigServerState.Disconnected;
                _connected = false;
                _lastError = message;
            }

            LogError($"Failed to start Config Server client: {message}");
            var failedStatus = BuildStatusSnapshot();
            outcome.Notifications.Add(new StateNotification(failedStatus));
            outcome.Status = failedStatus;
            outcome.Error = new DomainException(code, message);
            return outcome;
        }

        lock (_sync)
        {
            _state = ConfigServerState.Connecting;
            _connected = false;
            _lastError = null;
        }

        LogInfo("Config Server client started; connecting.");
        var status = BuildStatusSnapshot();
        outcome.Notifications.Add(new StateNotification(status));
        outcome.Status = status;
        return outcome;
    }

    private void OnFfiConfigServerEvent(ConfigServerEvent evt)
    {
        try
        {
            var generation = Volatile.Read(ref _generation);
            _channel.Writer.TryWrite(new QueuedConfigServerEvent(generation, evt));
        }
        catch
        {
            // The native callback must never fail or block.
        }
    }

    private async Task MonitorLoopAsync(TimeSpan interval, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await Task.Delay(interval, ct).ConfigureAwait(false);
                if (ct.IsCancellationRequested)
                {
                    break;
                }

                try
                {
                    await ProcessTickAsync(ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    var message = Redact(ex.Message, GetSavedUrl());
                    LogWarning($"Config Server monitor error: {message}");
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task ProcessTickAsync(CancellationToken ct)
    {
        ConfigServerState state;
        long generation;
        lock (_sync)
        {
            state = _state;
            generation = _generation;
        }

        if (state is ConfigServerState.Disconnected or ConfigServerState.Stopping)
        {
            DrainChannel();
            return;
        }

        if (state == ConfigServerState.Starting)
        {
            return;
        }

        while (_channel.Reader.TryRead(out var queued))
        {
            lock (_sync)
            {
                state = _state;
                generation = _generation;
            }

            if (state is ConfigServerState.Disconnected or ConfigServerState.Stopping)
            {
                DrainChannel();
                return;
            }

            if (state == ConfigServerState.Starting)
            {
                return;
            }

            if (queued.Generation != generation)
            {
                continue;
            }

            if (state is not (ConfigServerState.Connecting or ConfigServerState.Connected))
            {
                continue;
            }

            await ProcessEventAsync(queued.Event, generation).ConfigureAwait(false);
        }

        lock (_sync)
        {
            state = _state;
            generation = _generation;
        }

        if (state is ConfigServerState.Connecting or ConfigServerState.Connected)
        {
            await PollConnectionAsync(generation, ct).ConfigureAwait(false);
        }
    }

    private async Task PollConnectionAsync(long generation, CancellationToken ct)
    {
        bool isConnected;
        try
        {
            isConnected = await _ffi.IsConfigServerClientConnectedAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            var message = Redact(ex.Message, GetSavedUrl());
            LogWarning($"Config Server connection poll failed: {message}");
            return;
        }

        ConfigServerState? transition = null;
        lock (_sync)
        {
            if (_generation != generation)
            {
                return;
            }

            if (_state == ConfigServerState.Connecting && isConnected)
            {
                _state = ConfigServerState.Connected;
                _connected = true;
                transition = ConfigServerState.Connected;
            }
            else if (_state == ConfigServerState.Connected && !isConnected)
            {
                _state = ConfigServerState.Connecting;
                _connected = false;
                transition = ConfigServerState.Connecting;
            }
            else if (_state == ConfigServerState.Connecting)
            {
                _connected = false;
            }
        }

        if (transition is not null)
        {
            LogInfo(transition == ConfigServerState.Connected
                ? "Config Server client connected."
                : "Config Server client connection lost; reconnecting.");
            var status = BuildStatusSnapshot();
            if (IsSessionActive(generation))
            {
                RaiseStateChanged(status);
            }
        }
    }

    private async Task ProcessEventAsync(ConfigServerEvent evt, long generation)
    {
        if (string.Equals(evt.Event, "run_network_instance", StringComparison.OrdinalIgnoreCase))
        {
            await ProcessRunEventAsync(evt, generation).ConfigureAwait(false);
        }
        else if (string.Equals(evt.Event, "delete_network_instance", StringComparison.OrdinalIgnoreCase))
        {
            await ProcessDeleteEventAsync(evt, generation).ConfigureAwait(false);
        }
    }

    private async Task ProcessRunEventAsync(ConfigServerEvent evt, long generation)
    {
        var savedUrl = GetSavedUrl();
        if (evt.Success && string.IsNullOrEmpty(evt.Error))
        {
            if (string.IsNullOrWhiteSpace(evt.InstanceName) || string.IsNullOrWhiteSpace(evt.InstanceId))
            {
                if (IsSessionActive(generation))
                {
                    const string malformed = "Config Server run event is missing instance identity.";
                    LogError(malformed);
                    RaiseErrorOccurred(malformed);
                }

                return;
            }

            if (!IsSessionActive(generation))
            {
                return;
            }

            bool accepted;
            try
            {
                accepted = await _runtime
                    .TryRegisterRemoteAsync(evt.InstanceName, evt.InstanceId, evt.NetworkName ?? "")
                    .ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                var message = Redact(ex.Message, savedUrl);
                LogWarning($"Failed to register remote instance '{evt.InstanceName}': {message}");
                return;
            }

            if (!accepted)
            {
                var collision = Redact(
                    $"Config Server instance '{evt.InstanceName}' ignored because a local configuration or instance owns the name.",
                    savedUrl);
                LogWarning(collision);
                return;
            }

            bool sessionActive;
            lock (_sync)
            {
                sessionActive = _generation == generation &&
                    _state is ConfigServerState.Connecting or ConfigServerState.Connected;
                if (sessionActive)
                {
                    if (_remotes.TryGetValue(evt.InstanceName, out var existing))
                    {
                        existing.InstanceId = evt.InstanceId;
                        existing.NetworkName = evt.NetworkName ?? "";
                    }
                    else
                    {
                        _remotes[evt.InstanceName] = new RemoteEntry
                        {
                            InstanceId = evt.InstanceId,
                            InstanceName = evt.InstanceName,
                            NetworkName = evt.NetworkName ?? "",
                            AddedAt = DateTimeOffset.UtcNow,
                        };
                    }
                }
            }

            if (!sessionActive)
            {
                try
                {
                    _runtime.RemoveRemote(evt.InstanceName);
                }
                catch
                {
                    // Undo of a stale remote registration is best effort.
                }

                return;
            }

            try
            {
                await _runtime.GetSnapshotAsync(evt.InstanceName).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                var message = Redact(ex.Message, savedUrl);
                LogWarning($"Failed to refresh remote instance '{evt.InstanceName}': {message}");
            }

            if (!IsSessionActive(generation))
            {
                return;
            }

            LogInfo($"Config Server instance '{evt.InstanceName}' is available.");
            var list = await BuildRemoteListAsync().ConfigureAwait(false);
            if (!IsSessionActive(generation))
            {
                return;
            }

            RaiseInstancesChanged(list);
            return;
        }

        string errorText;
        if (!string.IsNullOrWhiteSpace(evt.Error))
        {
            errorText = evt.Error!;
        }
        else if (!string.IsNullOrWhiteSpace(evt.InstanceName))
        {
            errorText = $"Config Server failed to run instance '{evt.InstanceName}'";
        }
        else
        {
            errorText = "Config Server failed to run an instance";
        }

        errorText = Redact(errorText, savedUrl);

        string? removedName = null;
        lock (_sync)
        {
            if (_generation != generation ||
                _state is not (ConfigServerState.Connecting or ConfigServerState.Connected))
            {
                return;
            }

            var key = FindRemoteKeyLocked(evt.InstanceName, evt.InstanceId);
            if (key is not null)
            {
                _remotes.Remove(key);
                removedName = key;
            }
        }

        if (!IsSessionActive(generation))
        {
            if (removedName is not null)
            {
                try
                {
                    _runtime.RemoveRemote(removedName);
                }
                catch
                {
                    // Runtime cleanup on failure event is best effort.
                }
            }

            return;
        }

        LogError(errorText);
        RaiseErrorOccurred(errorText);
        if (removedName is not null)
        {
            var list = await BuildRemoteListAsync().ConfigureAwait(false);
            if (!IsSessionActive(generation))
            {
                try
                {
                    _runtime.RemoveRemote(removedName);
                }
                catch
                {
                    // Runtime cleanup on failure event is best effort.
                }

                return;
            }

            RaiseInstancesChanged(list);
            try
            {
                _runtime.RemoveRemote(removedName);
            }
            catch
            {
                // Runtime cleanup on failure event is best effort.
            }
        }
    }

    private async Task ProcessDeleteEventAsync(ConfigServerEvent evt, long generation)
    {
        var savedUrl = GetSavedUrl();
        if (evt.Success && string.IsNullOrEmpty(evt.Error))
        {
            string? removedName = null;
            lock (_sync)
            {
                if (_generation != generation ||
                    _state is not (ConfigServerState.Connecting or ConfigServerState.Connected))
                {
                    return;
                }

                removedName = FindRemoteKeyLocked(evt.InstanceName, evt.InstanceId);
                if (removedName is not null)
                {
                    _remotes.Remove(removedName);
                }
            }

            if (!IsSessionActive(generation))
            {
                if (removedName is not null)
                {
                    try
                    {
                        _runtime.RemoveRemote(removedName);
                    }
                    catch
                    {
                        // Runtime cleanup on delete event is best effort.
                    }
                }

                return;
            }

            LogInfo(removedName is null
                ? "Config Server instance deletion confirmed."
                : $"Config Server instance '{removedName}' deleted.");
            var list = await BuildRemoteListAsync().ConfigureAwait(false);
            if (!IsSessionActive(generation))
            {
                if (removedName is not null)
                {
                    try
                    {
                        _runtime.RemoveRemote(removedName);
                    }
                    catch
                    {
                        // Runtime cleanup on delete event is best effort.
                    }
                }

                return;
            }

            RaiseInstancesChanged(list);
            if (removedName is not null)
            {
                try
                {
                    _runtime.RemoveRemote(removedName);
                }
                catch
                {
                    // Runtime cleanup on delete event is best effort.
                }
            }

            return;
        }

        string errorText;
        if (!string.IsNullOrWhiteSpace(evt.Error))
        {
            errorText = evt.Error!;
        }
        else if (!string.IsNullOrWhiteSpace(evt.InstanceName))
        {
            errorText = $"Config Server failed to delete instance '{evt.InstanceName}'";
        }
        else
        {
            errorText = "Config Server failed to delete an instance";
        }

        errorText = Redact(errorText, savedUrl);
        if (!IsSessionActive(generation))
        {
            return;
        }

        LogError(errorText);
        RaiseErrorOccurred(errorText);
    }

    private bool IsSessionActive(long generation)
    {
        lock (_sync)
        {
            return _generation == generation &&
                _state is ConfigServerState.Connecting or ConfigServerState.Connected;
        }
    }

    private string? FindRemoteKeyLocked(string? instanceName, string? instanceId)
    {
        if (!string.IsNullOrWhiteSpace(instanceName) && _remotes.ContainsKey(instanceName))
        {
            return instanceName;
        }

        if (!string.IsNullOrWhiteSpace(instanceId))
        {
            foreach (var pair in _remotes)
            {
                if (string.Equals(pair.Value.InstanceId, instanceId, StringComparison.Ordinal))
                {
                    return pair.Key;
                }
            }
        }

        return null;
    }

    private ConfigServerStatus BuildStatusSnapshot()
    {
        ConfigServerState state;
        bool connected;
        string url;
        string hostname;
        string machineId;
        bool secureMode;
        bool autoConnect;
        string? lastError;
        List<RemoteEntry> entries;
        lock (_sync)
        {
            state = _state;
            connected = _connected;
            url = _url;
            hostname = _hostname;
            machineId = _machineId;
            secureMode = _secureMode;
            autoConnect = _autoConnect;
            lastError = _lastError;
            entries = _remotes.Values
                .Select(CloneEntry)
                .OrderBy(entry => entry.AddedAt)
                .ThenBy(entry => entry.InstanceName, StringComparer.Ordinal)
                .ToList();
        }

        var remote = new List<RemoteSummary>(entries.Count);
        foreach (var entry in entries)
        {
            remote.Add(ToSummary(entry, _runtime.GetState(entry.InstanceName), null));
        }

        return new ConfigServerStatus
        {
            State = state,
            Connected = connected,
            Url = url,
            Hostname = hostname,
            MachineId = machineId,
            SecureMode = secureMode,
            AutoConnect = autoConnect,
            Remote = remote,
            LastError = lastError,
        };
    }

    private async Task<ConfigServerStatus> BuildStatusAsync()
    {
        ConfigServerState state;
        bool connected;
        string url;
        string hostname;
        string machineId;
        bool secureMode;
        bool autoConnect;
        string? lastError;
        List<RemoteEntry> entries;
        lock (_sync)
        {
            state = _state;
            connected = _connected;
            url = _url;
            hostname = _hostname;
            machineId = _machineId;
            secureMode = _secureMode;
            autoConnect = _autoConnect;
            lastError = _lastError;
            entries = _remotes.Values
                .Select(CloneEntry)
                .OrderBy(entry => entry.AddedAt)
                .ThenBy(entry => entry.InstanceName, StringComparer.Ordinal)
                .ToList();
        }

        return new ConfigServerStatus
        {
            State = state,
            Connected = connected,
            Url = url,
            Hostname = hostname,
            MachineId = machineId,
            SecureMode = secureMode,
            AutoConnect = autoConnect,
            Remote = await BuildRemoteSummariesAsync(entries).ConfigureAwait(false),
            LastError = lastError,
        };
    }

    private async Task<IReadOnlyList<RemoteSummary>> BuildRemoteListAsync()
    {
        List<RemoteEntry> entries;
        lock (_sync)
        {
            entries = _remotes.Values
                .Select(CloneEntry)
                .OrderBy(entry => entry.AddedAt)
                .ThenBy(entry => entry.InstanceName, StringComparer.Ordinal)
                .ToList();
        }

        var summaries = await BuildRemoteSummariesAsync(entries).ConfigureAwait(false);
        return summaries;
    }

    private async Task<List<RemoteSummary>> BuildRemoteSummariesAsync(List<RemoteEntry> entries)
    {
        var result = new List<RemoteSummary>(entries.Count);
        foreach (var entry in entries)
        {
            var state = _runtime.GetState(entry.InstanceName);
            string? stateMessage = null;
            try
            {
                var snapshot = await _runtime.GetSnapshotAsync(entry.InstanceName).ConfigureAwait(false);
                state = snapshot.State;
                stateMessage = snapshot.StateMessage;
            }
            catch
            {
                state = _runtime.GetState(entry.InstanceName);
            }

            result.Add(ToSummary(entry, state, stateMessage));
        }

        return result;
    }

    private static string? ValidateUrl(string? rawUrl)
    {
        if (string.IsNullOrWhiteSpace(rawUrl))
        {
            return "Config Server URL is required.";
        }

        var trimmed = rawUrl.Trim();
        foreach (var ch in trimmed)
        {
            if (char.IsWhiteSpace(ch))
            {
                return "Config Server URL must not contain whitespace.";
            }
        }

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
        {
            return "Config Server URL is not valid.";
        }

        if (uri.Scheme is not ("udp" or "tcp" or "ws" or "wss"))
        {
            return "Config Server URL must use udp, tcp, ws, or wss.";
        }

        if (string.IsNullOrWhiteSpace(uri.Host))
        {
            return "Config Server URL must include a host.";
        }

        var schemeSeparator = trimmed.IndexOf("://", StringComparison.Ordinal);
        var afterScheme = schemeSeparator >= 0 ? trimmed[(schemeSeparator + 3)..] : trimmed;
        var authorityEnd = afterScheme.IndexOfAny(new[] { '/', '?', '#' });
        var rawAuthority = authorityEnd >= 0 ? afterScheme[..authorityEnd] : afterScheme;
        var userInfoEnd = rawAuthority.LastIndexOf('@');
        var hostPort = userInfoEnd >= 0 ? rawAuthority[(userInfoEnd + 1)..] : rawAuthority;
        if (hostPort.Length == 0)
        {
            return "Config Server URL must include a host.";
        }

        int colon;
        if (hostPort[0] == '[')
        {
            var closeBracket = hostPort.IndexOf(']');
            if (closeBracket < 0 || closeBracket + 1 >= hostPort.Length || hostPort[closeBracket + 1] != ':')
            {
                return "Config Server URL must include an explicit port.";
            }

            colon = closeBracket + 1;
        }
        else
        {
            colon = hostPort.LastIndexOf(':');
            if (colon <= 0)
            {
                return "Config Server URL must include an explicit port.";
            }
        }

        var portText = hostPort[(colon + 1)..];
        if (portText.Length == 0)
        {
            return "Config Server URL must include a valid port.";
        }

        foreach (var ch in portText)
        {
            if (ch < '0' || ch > '9')
            {
                return "Config Server URL must include a valid port.";
            }
        }

        if (!int.TryParse(portText, NumberStyles.None, CultureInfo.InvariantCulture, out var port) ||
            port < 1 ||
            port > 65535)
        {
            return "Config Server URL port must be between 1 and 65535.";
        }

        return null;
    }

    private static string Redact(string? message, string? url)
    {
        var text = message ?? "";
        if (text.Length == 0)
        {
            return text;
        }

        if (!string.IsNullOrWhiteSpace(url))
        {
            var trimmedUrl = url.Trim();
            if (trimmedUrl.Length > 0)
            {
                text = text.Replace(trimmedUrl, RedactedUrl, StringComparison.OrdinalIgnoreCase);
            }
        }

        return UrlPattern.Replace(text, RedactedSchemeUrl);
    }

    private string GetSavedUrl()
    {
        lock (_sync)
        {
            return _url;
        }
    }

    private void ApplySettingsLocked(ConfigServerSettings? settings)
    {
        settings ??= new ConfigServerSettings();
        _url = settings.Url ?? "";
        _hostname = settings.Hostname ?? "";
        _machineId = settings.MachineId ?? "";
        _secureMode = settings.SecureMode;
        _autoConnect = settings.AutoConnect;
    }

    private void DrainChannel()
    {
        while (_channel.Reader.TryRead(out _))
        {
        }
    }

    private void RaiseNotifications(List<ConfigNotification> notifications)
    {
        foreach (var notification in notifications)
        {
            switch (notification)
            {
                case StateNotification state:
                    RaiseStateChanged(state.Status);
                    break;
                case InstancesNotification instances:
                    RaiseInstancesChanged(instances.Remote);
                    break;
                case ErrorNotification error:
                    RaiseErrorOccurred(error.Message);
                    break;
            }
        }
    }

    private void LogInfo(string message)
    {
        try
        {
            _log.Info(LogSource, Redact(message, GetSavedUrl()));
        }
        catch
        {
            // Logging failures must not break Config Server handling.
        }
    }

    private void LogWarning(string message)
    {
        try
        {
            _log.Warning(LogSource, Redact(message, GetSavedUrl()));
        }
        catch
        {
            // Logging failures must not break Config Server handling.
        }
    }

    private void LogError(string message)
    {
        try
        {
            _log.Error(LogSource, Redact(message, GetSavedUrl()));
        }
        catch
        {
            // Logging failures must not break Config Server handling.
        }
    }

    private void RaiseStateChanged(ConfigServerStatus status)
    {
        var handler = StateChanged;
        if (handler is null)
        {
            return;
        }

        foreach (var subscriber in handler.GetInvocationList())
        {
            try
            {
                ((Action<ConfigServerStatus>)subscriber)(status);
            }
            catch
            {
                // Subscriber failures must not break Config Server operations.
            }
        }
    }

    private void RaiseInstancesChanged(IReadOnlyList<RemoteSummary> remote)
    {
        var handler = InstancesChanged;
        if (handler is null)
        {
            return;
        }

        foreach (var subscriber in handler.GetInvocationList())
        {
            try
            {
                ((Action<IReadOnlyList<RemoteSummary>>)subscriber)(remote);
            }
            catch
            {
                // Subscriber failures must not break Config Server operations.
            }
        }
    }

    private void RaiseErrorOccurred(string message)
    {
        var handler = ErrorOccurred;
        if (handler is null)
        {
            return;
        }

        var redacted = Redact(message, GetSavedUrl());
        foreach (var subscriber in handler.GetInvocationList())
        {
            try
            {
                ((Action<string>)subscriber)(redacted);
            }
            catch
            {
                // Subscriber failures must not break Config Server operations.
            }
        }
    }

    private static RemoteEntry CloneEntry(RemoteEntry entry)
    {
        return new RemoteEntry
        {
            InstanceId = entry.InstanceId,
            InstanceName = entry.InstanceName,
            NetworkName = entry.NetworkName,
            AddedAt = entry.AddedAt,
        };
    }

    private static RemoteSummary ToSummary(RemoteEntry entry, RunState state, string? stateMessage)
    {
        return new RemoteSummary
        {
            InstanceId = entry.InstanceId,
            InstanceName = entry.InstanceName,
            NetworkName = entry.NetworkName,
            State = state,
            StateMessage = stateMessage,
            AddedAt = entry.AddedAt,
        };
    }

    private readonly record struct QueuedConfigServerEvent(long Generation, ConfigServerEvent Event);

    private abstract record ConfigNotification;

    private sealed record StateNotification(ConfigServerStatus Status) : ConfigNotification;

    private sealed record InstancesNotification(IReadOnlyList<RemoteSummary> Remote) : ConfigNotification;

    private sealed record ErrorNotification(string Message) : ConfigNotification;

    private sealed class ConnectOutcome
    {
        public ConfigServerStatus? Status { get; set; }
        public DomainException? Error { get; set; }
        public List<ConfigNotification> Notifications { get; } = new();
    }

    private sealed class RemoteEntry
    {
        public string InstanceId { get; set; } = "";
        public string InstanceName { get; set; } = "";
        public string NetworkName { get; set; } = "";
        public DateTimeOffset AddedAt { get; set; }
    }
}
