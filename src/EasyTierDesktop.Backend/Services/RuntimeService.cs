using System.Runtime.ExceptionServices;
using System.Text;
using System.Text.Json;
using EasyTierDesktop.Backend.Domain;
using EasyTierDesktop.Backend.Interop;
using EasyTierDesktop.Backend.Storage;
using EasyTierDesktop.Contracts.Dto;
using EasyTierDesktop.Contracts.Protocol;

namespace EasyTierDesktop.Backend.Services;

public sealed class RuntimeService
{
    private const int MaxLogLines = 1000;
    private static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(15);
    private const string StartTimedOutMessage = "Start timed out";
    private const string InstanceMissingMessage = "Instance is no longer running";
    private const string LogSource = "runtime";

    private readonly IFfiRuntime _ffi;
    private readonly ConfigRepository _configs;
    private readonly ReconnectCacheRepository _reconnect;
    private readonly LogService _log;
    private readonly Func<AppSettings> _settings;
    private readonly Func<DateTimeOffset> _now;

    private readonly SemaphoreSlim _opLock = new(1, 1);
    private readonly object _sync = new();
    private readonly Dictionary<string, TrackedEntry> _tracked = new(StringComparer.Ordinal);

    private readonly object _monitorSync = new();
    private CancellationTokenSource? _monitorCts;
    private Task? _monitorTask;

    public RuntimeService(
        IFfiRuntime ffi,
        ConfigRepository configs,
        ReconnectCacheRepository reconnect,
        LogService log,
        Func<AppSettings> settings,
        Func<DateTimeOffset>? now = null)
    {
        _ffi = ffi ?? throw new ArgumentNullException(nameof(ffi));
        _configs = configs ?? throw new ArgumentNullException(nameof(configs));
        _reconnect = reconnect ?? throw new ArgumentNullException(nameof(reconnect));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _now = now ?? (() => DateTimeOffset.UtcNow);
    }

    public event Action<RuntimeStateChange>? StateChanged;

    public event Action<string>? LogsChanged;

    public event Action<string>? SnapshotChanged;

    public RunState GetState(string instanceName)
    {
        lock (_sync)
        {
            return _tracked.TryGetValue(instanceName, out var entry) ? entry.State : RunState.Stopped;
        }
    }

    public async Task<RunState> StartAsync(string instanceName)
    {
        var changes = new List<RuntimeStateChange>();
        var logChanges = new List<string>();
        var result = RunState.Stopped;
        Exception? failure = null;

        await _opLock.WaitAsync().ConfigureAwait(false);
        try
        {
            lock (_sync)
            {
                if (_tracked.TryGetValue(instanceName, out var existing) && existing.IsRemote)
                {
                    throw new DomainException(
                        ErrorCodes.ReadonlyInstance,
                        $"Config Server instance is read-only: {instanceName}");
                }
            }

            var config = _configs.Get(instanceName);
            if (config is null)
            {
                throw new DomainException(ErrorCodes.NotFound, $"Config not found: {instanceName}");
            }

            lock (_sync)
            {
                if (_tracked.TryGetValue(instanceName, out var existing) &&
                    !existing.IsRemote &&
                    existing.State is RunState.Starting or RunState.Running)
                {
                    throw new DomainException(
                        ErrorCodes.AlreadyRunning,
                        $"Instance is already running: {instanceName}");
                }
            }

            var toml = NetworkConfigToml.Write(config, includeInstanceName: true);
            try
            {
                await _ffi.RunNetworkInstanceAsync(toml).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _log.Error(LogSource, $"Failed to start instance '{instanceName}': {ex.Message}");
                lock (_sync)
                {
                    if (_tracked.TryGetValue(instanceName, out var existing) && !existing.IsRemote)
                    {
                        _tracked.Remove(instanceName);
                        if (existing.State != RunState.Stopped)
                        {
                            changes.Add(new RuntimeStateChange
                            {
                                InstanceName = instanceName,
                                State = RunState.Stopped,
                                StateMessage = null,
                            });
                        }
                    }
                }

                failure = ex;
                result = RunState.Stopped;
                goto Finish;
            }

            var configJson = JsonSerializer.Serialize(config, ProtocolJson.Options);
            _reconnect.Put(instanceName, configJson);

            lock (_sync)
            {
                _tracked[instanceName] = new TrackedEntry
                {
                    Name = instanceName,
                    IsRemote = false,
                    State = RunState.Starting,
                    StateMessage = null,
                    StartedAt = _now(),
                };
                changes.Add(new RuntimeStateChange
                {
                    InstanceName = instanceName,
                    State = RunState.Starting,
                    StateMessage = null,
                });
            }

            _log.Info(LogSource, $"Starting instance '{instanceName}'.");
            result = RunState.Starting;
        }
        catch (Exception ex)
        {
            failure = ex;
        }
        finally
        {
            _opLock.Release();
        }

    Finish:
        Raise(changes, logChanges);
        if (failure is not null)
        {
            ExceptionDispatchInfo.Capture(failure).Throw();
        }

        return result;
    }

    public async Task StopAsync(string instanceName)
    {
        var changes = new List<RuntimeStateChange>();
        var logChanges = new List<string>();
        Exception? failure = null;

        await _opLock.WaitAsync().ConfigureAwait(false);
        try
        {
            TrackedEntry entry;
            RunState previousState;
            lock (_sync)
            {
                if (!_tracked.TryGetValue(instanceName, out entry!) || entry.State == RunState.Stopped)
                {
                    throw new DomainException(
                        ErrorCodes.NotRunning,
                        $"Instance is not running: {instanceName}");
                }

                if (entry.IsRemote)
                {
                    throw new DomainException(
                        ErrorCodes.ReadonlyInstance,
                        $"Config Server instance is read-only: {instanceName}");
                }

                previousState = entry.State;
                entry.State = RunState.Stopping;
                entry.StateMessage = null;
                changes.Add(new RuntimeStateChange
                {
                    InstanceName = instanceName,
                    State = RunState.Stopping,
                    StateMessage = null,
                });
            }

            try
            {
                await _ffi.DeleteNetworkInstancesAsync(new[] { instanceName }).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _log.Error(LogSource, $"Failed to stop instance '{instanceName}': {ex.Message}");
                _reconnect.Remove(instanceName);
                if (previousState == RunState.Error)
                {
                    // A failed instance may already be absent from the FFI manager;
                    // explicit stop always clears the tracked entry so delete can proceed.
                    lock (_sync)
                    {
                        if (_tracked.TryGetValue(instanceName, out var current) &&
                            ReferenceEquals(current, entry))
                        {
                            _tracked.Remove(instanceName);
                        }

                        changes.Add(new RuntimeStateChange
                        {
                            InstanceName = instanceName,
                            State = RunState.Stopped,
                            StateMessage = null,
                        });
                    }

                    goto Finish;
                }

                lock (_sync)
                {
                    entry.State = RunState.Error;
                    entry.StateMessage = ex.Message;
                    changes.Add(new RuntimeStateChange
                    {
                        InstanceName = instanceName,
                        State = RunState.Error,
                        StateMessage = ex.Message,
                    });
                }

                failure = ex;
                goto Finish;
            }

            _reconnect.Remove(instanceName);
            lock (_sync)
            {
                if (_tracked.TryGetValue(instanceName, out var current) &&
                    ReferenceEquals(current, entry))
                {
                    _tracked.Remove(instanceName);
                }

                changes.Add(new RuntimeStateChange
                {
                    InstanceName = instanceName,
                    State = RunState.Stopped,
                    StateMessage = null,
                });
            }

            _log.Info(LogSource, $"Stopped instance '{instanceName}'.");
        }
        catch (Exception ex)
        {
            failure = ex;
        }
        finally
        {
            _opLock.Release();
        }

    Finish:
        Raise(changes, logChanges);
        if (failure is not null)
        {
            ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }

    public async Task StopAllAsync()
    {
        List<string> names;
        lock (_sync)
        {
            names = _tracked
                .Where(kv => !kv.Value.IsRemote && kv.Value.State != RunState.Stopped)
                .Select(kv => kv.Key)
                .ToList();
        }

        foreach (var name in names)
        {
            try
            {
                await StopAsync(name).ConfigureAwait(false);
            }
            catch (DomainException ex) when (ex.Code == ErrorCodes.NotRunning)
            {
                // Already stopped (or stopped concurrently).
            }
            catch (Exception ex)
            {
                try
                {
                    _log.Warning(LogSource, $"Failed to stop instance '{name}' during shutdown: {ex.Message}");
                }
                catch
                {
                    // Shutdown cleanup must never throw.
                }
            }
        }
    }

    public async Task ReconcileAsync()
    {
        var changes = new List<RuntimeStateChange>();
        var logChanges = new List<string>();
        var snapshotChanges = new List<string>();
        var cacheRemovals = new List<string>();
        var logWrites = new List<(LogLevel Level, string Message)>();
        Exception? failure = null;

        await _opLock.WaitAsync().ConfigureAwait(false);
        try
        {
            var infos = await _ffi.CollectNetworkInfosAsync().ConfigureAwait(false);
            var infoByName = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var info in infos)
            {
                infoByName[info.Name] = info.Json;
            }

            var now = _now();
            lock (_sync)
            {
                foreach (var entry in _tracked.Values)
                {
                    var present = infoByName.TryGetValue(entry.Name, out var infoJson);
                    if (present)
                    {
                        var (running, error) = RuntimeParsing.ParseState(infoJson!);
                        if (!string.IsNullOrWhiteSpace(error))
                        {
                            if (entry.State != RunState.Error || entry.StateMessage != error)
                            {
                                entry.State = RunState.Error;
                                entry.StateMessage = error;
                                changes.Add(StateChange(entry));
                                logWrites.Add((LogLevel.Error, $"Instance '{entry.Name}' error: {error}"));
                                if (!entry.IsRemote)
                                {
                                    cacheRemovals.Add(entry.Name);
                                }
                            }
                        }
                        else if (running)
                        {
                            if (entry.State != RunState.Running || entry.StateMessage is not null)
                            {
                                entry.State = RunState.Running;
                                entry.StateMessage = null;
                                changes.Add(StateChange(entry));
                                logWrites.Add((LogLevel.Info, $"Instance '{entry.Name}' is running."));
                            }
                        }
                        else if (entry.State == RunState.Starting &&
                                 now - entry.StartedAt >= StartTimeout)
                        {
                            entry.State = RunState.Error;
                            entry.StateMessage = StartTimedOutMessage;
                            changes.Add(StateChange(entry));
                            logWrites.Add((LogLevel.Error, $"Instance '{entry.Name}' start timed out."));
                            if (!entry.IsRemote)
                            {
                                cacheRemovals.Add(entry.Name);
                            }
                        }

                        var infoChanged = !string.Equals(entry.InfoJson, infoJson, StringComparison.Ordinal);
                        entry.InfoJson = infoJson;
                        UpdateLogBuffer(entry, infoJson!, logChanges);
                        if (infoChanged && !logChanges.Contains(entry.Name, StringComparer.Ordinal))
                        {
                            snapshotChanges.Add(entry.Name);
                        }
                    }
                    else
                    {
                        if (entry.State == RunState.Running)
                        {
                            entry.State = RunState.Error;
                            entry.StateMessage = InstanceMissingMessage;
                            changes.Add(StateChange(entry));
                            logWrites.Add((LogLevel.Error, $"Instance '{entry.Name}' is no longer running."));
                            if (!entry.IsRemote)
                            {
                                cacheRemovals.Add(entry.Name);
                            }
                        }
                        else if (entry.State == RunState.Starting &&
                                 now - entry.StartedAt >= StartTimeout)
                        {
                            entry.State = RunState.Error;
                            entry.StateMessage = StartTimedOutMessage;
                            changes.Add(StateChange(entry));
                            logWrites.Add((LogLevel.Error, $"Instance '{entry.Name}' start timed out."));
                            if (!entry.IsRemote)
                            {
                                cacheRemovals.Add(entry.Name);
                            }
                        }

                        entry.InfoJson = null;
                    }
                }
            }

            foreach (var name in cacheRemovals)
            {
                _reconnect.Remove(name);
            }

            foreach (var (level, message) in logWrites)
            {
                if (level == LogLevel.Error)
                {
                    _log.Error(LogSource, message);
                }
                else
                {
                    _log.Info(LogSource, message);
                }
            }
        }
        catch (Exception ex)
        {
            failure = ex;
        }
        finally
        {
            _opLock.Release();
        }

        Raise(changes, logChanges, snapshotChanges);
        if (failure is not null)
        {
            ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }

    public void StartMonitor(TimeSpan? interval = null)
    {
        var delay = interval ?? TimeSpan.FromSeconds(2);
        if (delay <= TimeSpan.Zero)
        {
            delay = TimeSpan.FromMilliseconds(1);
        }

        lock (_monitorSync)
        {
            if (_monitorTask is { IsCompleted: false })
            {
                return;
            }

            _monitorCts?.Dispose();
            var cts = new CancellationTokenSource();
            _monitorCts = cts;
            _monitorTask = Task.Run(() => MonitorLoopAsync(delay, cts.Token));
        }
    }

    public async Task StopMonitorAsync()
    {
        CancellationTokenSource? cts;
        Task? task;
        lock (_monitorSync)
        {
            cts = _monitorCts;
            task = _monitorTask;
            _monitorCts = null;
            _monitorTask = null;
        }

        if (cts is null && task is null)
        {
            return;
        }

        try
        {
            cts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }

        if (task is not null)
        {
            try
            {
                await task.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
            catch
            {
                // Monitor loop never surfaces failures.
            }
        }

        cts?.Dispose();
    }

    public async Task<RuntimeSnapshot> GetSnapshotAsync(string instanceName)
    {
        TrackedEntry? snapshot;
        string? infoJson;
        List<RuntimeLogLine> logs;
        lock (_sync)
        {
            if (_tracked.TryGetValue(instanceName, out var entry))
            {
                snapshot = entry;
                infoJson = entry.InfoJson;
                logs = CloneLogs(entry.LogBuffer);
            }
            else
            {
                snapshot = null;
                infoJson = null;
                logs = new List<RuntimeLogLine>();
            }
        }

        if (snapshot is null)
        {
            if (_configs.Get(instanceName) is null)
            {
                throw new DomainException(ErrorCodes.NotFound, $"Config not found: {instanceName}");
            }

            return new RuntimeSnapshot
            {
                InstanceName = instanceName,
                State = RunState.Stopped,
                StateMessage = null,
            };
        }

        if (infoJson is null)
        {
            try
            {
                await ReconcileAsync().ConfigureAwait(false);
            }
            catch
            {
                // Snapshot still returns the tracked state when collection fails.
            }

            lock (_sync)
            {
                if (_tracked.TryGetValue(instanceName, out var refreshed))
                {
                    infoJson = refreshed.InfoJson;
                    logs = CloneLogs(refreshed.LogBuffer);
                    snapshot = refreshed;
                }
                else
                {
                    snapshot = null;
                }
            }

            if (snapshot is null)
            {
                return new RuntimeSnapshot
                {
                    InstanceName = instanceName,
                    State = RunState.Stopped,
                    StateMessage = null,
                };
            }
        }

        var hideServerNodes = false;
        try
        {
            hideServerNodes = _settings().HideServerNodes;
        }
        catch
        {
            hideServerNodes = false;
        }

        RunState state;
        string? stateMessage;
        lock (_sync)
        {
            state = snapshot.State;
            stateMessage = snapshot.StateMessage;
        }

        var nodes = infoJson is null
            ? new List<NodeInfo>()
            : RuntimeParsing.ParseNodes(infoJson, hideServerNodes).ToList();
        var listeners = infoJson is null
            ? new List<string>()
            : RuntimeParsing.ParseListeners(infoJson).ToList();
        var proxyCidrs = infoJson is null
            ? new List<string>()
            : RuntimeParsing.ParseProxyCidrs(infoJson).ToList();

        return new RuntimeSnapshot
        {
            InstanceName = instanceName,
            State = state,
            StateMessage = stateMessage,
            Listeners = listeners,
            ProxyCidrs = proxyCidrs,
            Nodes = nodes,
            Logs = logs,
        };
    }

    public async Task<string> ExportLogsAsync(string instanceName, string path)
    {
        List<RuntimeLogLine> logs;
        string? infoJson;
        bool tracked;
        lock (_sync)
        {
            tracked = _tracked.TryGetValue(instanceName, out var entry);
            infoJson = tracked ? entry!.InfoJson : null;
            logs = tracked ? CloneLogs(entry!.LogBuffer) : new List<RuntimeLogLine>();
        }

        if (!tracked)
        {
            if (_configs.Get(instanceName) is null)
            {
                throw new DomainException(ErrorCodes.NotFound, $"Config not found: {instanceName}");
            }
        }
        else if (infoJson is null)
        {
            try
            {
                await ReconcileAsync().ConfigureAwait(false);
            }
            catch
            {
                // Export whatever log lines are buffered.
            }

            lock (_sync)
            {
                if (_tracked.TryGetValue(instanceName, out var refreshed))
                {
                    logs = CloneLogs(refreshed.LogBuffer);
                }
            }
        }

        var builder = new StringBuilder();
        foreach (var line in logs)
        {
            builder.Append('[')
                .Append(line.Timestamp)
                .Append("] [")
                .Append(LevelName(line.Level))
                .Append("] ")
                .Append(line.Message)
                .Append('\n');
        }

        try
        {
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            File.WriteAllText(path, builder.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }
        catch (ArgumentException ex)
        {
            throw new DomainException(ErrorCodes.ValidationFailed, $"Invalid log export path: {ex.Message}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            throw new DomainException(ErrorCodes.IoError, $"Failed to export logs: {ex.Message}");
        }

        return path;
    }

    public async Task ReconnectCachedAsync()
    {
        var changes = new List<RuntimeStateChange>();
        var logChanges = new List<string>();
        var logWrites = new List<(LogLevel Level, string Message)>();

        await _opLock.WaitAsync().ConfigureAwait(false);
        try
        {
            var entries = _reconnect.LoadAll();
            foreach (var (name, cachedJson) in entries)
            {
                try
                {
                    lock (_sync)
                    {
                        if (_tracked.TryGetValue(name, out var existing) &&
                            !existing.IsRemote &&
                            existing.State is RunState.Starting or RunState.Running)
                        {
                            continue;
                        }
                    }

                    NetworkConfig? config;
                    try
                    {
                        config = _configs.Get(name);
                    }
                    catch (DomainException ex)
                    {
                        _reconnect.Remove(name);
                        logWrites.Add((LogLevel.Error, $"Removed reconnect cache entry for unreadable config '{name}': {ex.Message}"));
                        continue;
                    }

                    if (config is null)
                    {
                        _reconnect.Remove(name);
                        logWrites.Add((LogLevel.Warning, $"Removed reconnect cache entry for missing config '{name}'."));
                        continue;
                    }

                    try
                    {
                        var cached = JsonSerializer.Deserialize<NetworkConfig>(cachedJson, ProtocolJson.Options);
                        if (cached is null)
                        {
                            throw new JsonException("Reconnect cache entry is empty.");
                        }
                    }
                    catch (JsonException ex)
                    {
                        _reconnect.Remove(name);
                        logWrites.Add((LogLevel.Error, $"Removed malformed reconnect cache entry '{name}': {ex.Message}"));
                        continue;
                    }

                    string toml;
                    try
                    {
                        toml = NetworkConfigToml.Write(config, includeInstanceName: true);
                    }
                    catch (Exception ex)
                    {
                        _reconnect.Remove(name);
                        logWrites.Add((LogLevel.Error, $"Failed to serialize reconnect config '{name}': {ex.Message}"));
                        continue;
                    }

                    try
                    {
                        await _ffi.RunNetworkInstanceAsync(toml).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        _reconnect.Remove(name);
                        lock (_sync)
                        {
                            if (_tracked.TryGetValue(name, out var tracked) && !tracked.IsRemote)
                            {
                                _tracked.Remove(name);
                                if (tracked.State != RunState.Stopped)
                                {
                                    changes.Add(new RuntimeStateChange
                                    {
                                        InstanceName = name,
                                        State = RunState.Stopped,
                                        StateMessage = null,
                                    });
                                }
                            }
                        }

                        logWrites.Add((LogLevel.Error, $"Failed to reconnect instance '{name}': {ex.Message}"));
                        continue;
                    }

                    lock (_sync)
                    {
                        _tracked[name] = new TrackedEntry
                        {
                            Name = name,
                            IsRemote = false,
                            State = RunState.Starting,
                            StateMessage = null,
                            StartedAt = _now(),
                        };
                        changes.Add(new RuntimeStateChange
                        {
                            InstanceName = name,
                            State = RunState.Starting,
                            StateMessage = null,
                        });
                    }

                    logWrites.Add((LogLevel.Info, $"Reconnected instance '{name}'."));
                }
                catch (Exception ex)
                {
                    try
                    {
                        _reconnect.Remove(name);
                    }
                    catch
                    {
                        // Cache cleanup after an entry failure is best effort.
                    }

                    logWrites.Add((LogLevel.Error, $"Removed reconnect cache entry '{name}' after error: {ex.Message}"));
                }
            }
        }
        catch (Exception ex)
        {
            try
            {
                _log.Error(LogSource, $"Reconnect cache processing failed: {ex.Message}");
            }
            catch
            {
                // Startup reconnect is best effort.
            }
        }
        finally
        {
            _opLock.Release();
        }

        foreach (var (level, message) in logWrites)
        {
            try
            {
                if (level == LogLevel.Error)
                {
                    _log.Error(LogSource, message);
                }
                else if (level == LogLevel.Warning)
                {
                    _log.Warning(LogSource, message);
                }
                else
                {
                    _log.Info(LogSource, message);
                }
            }
            catch
            {
                // Never fail startup reconnect because logging failed.
            }
        }

        Raise(changes, logChanges);
    }

    public void RegisterRemote(string instanceName, string instanceId, string networkName)
    {
        TryRegisterRemote(instanceName, instanceId, networkName);
    }

    public bool TryRegisterRemote(string instanceName, string instanceId, string networkName)
    {
        if (_configs.Exists(instanceName))
        {
            return false;
        }

        RuntimeStateChange? change;
        lock (_sync)
        {
            if (!TryRegisterRemoteLocked(instanceName, instanceId, networkName, out change))
            {
                return false;
            }
        }

        if (change is not null)
        {
            Raise(new List<RuntimeStateChange> { change }, new List<string>());
        }

        return true;
    }

    public async Task<bool> TryRegisterRemoteAsync(
        string instanceName,
        string instanceId,
        string networkName)
    {
        RuntimeStateChange? change;
        await _opLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_configs.Exists(instanceName))
            {
                return false;
            }

            lock (_sync)
            {
                if (!TryRegisterRemoteLocked(instanceName, instanceId, networkName, out change))
                {
                    return false;
                }
            }
        }
        finally
        {
            _opLock.Release();
        }

        if (change is not null)
        {
            Raise(new List<RuntimeStateChange> { change }, new List<string>());
        }

        return true;
    }

    private bool TryRegisterRemoteLocked(
        string instanceName,
        string instanceId,
        string networkName,
        out RuntimeStateChange? change)
    {
        change = null;
        if (_tracked.TryGetValue(instanceName, out var existing))
        {
            if (!existing.IsRemote)
            {
                // Local instances always win name collisions.
                return false;
            }

            existing.InstanceId = instanceId ?? "";
            existing.NetworkName = networkName ?? "";
            if (existing.State == RunState.Error)
            {
                existing.State = RunState.Starting;
                existing.StateMessage = null;
                existing.StartedAt = _now();
                change = StateChange(existing);
            }

            return true;
        }

        var entry = new TrackedEntry
        {
            Name = instanceName,
            IsRemote = true,
            InstanceId = instanceId ?? "",
            NetworkName = networkName ?? "",
            State = RunState.Starting,
            StateMessage = null,
            StartedAt = _now(),
        };
        _tracked[instanceName] = entry;
        change = StateChange(entry);
        return true;
    }

    public void RemoveRemote(string instanceName)
    {
        RuntimeStateChange? change = null;
        lock (_sync)
        {
            if (_tracked.TryGetValue(instanceName, out var entry) && entry.IsRemote)
            {
                _tracked.Remove(instanceName);
                change = new RuntimeStateChange
                {
                    InstanceName = instanceName,
                    State = RunState.Stopped,
                    StateMessage = null,
                };
            }
        }

        if (change is not null)
        {
            Raise(new List<RuntimeStateChange> { change }, new List<string>());
        }
    }

    public void ClearRemote()
    {
        var changes = new List<RuntimeStateChange>();
        lock (_sync)
        {
            var remoteNames = _tracked
                .Where(kv => kv.Value.IsRemote)
                .Select(kv => kv.Key)
                .ToList();
            foreach (var name in remoteNames)
            {
                _tracked.Remove(name);
                changes.Add(new RuntimeStateChange
                {
                    InstanceName = name,
                    State = RunState.Stopped,
                    StateMessage = null,
                });
            }
        }

        if (changes.Count > 0)
        {
            Raise(changes, new List<string>());
        }
    }

    private async Task MonitorLoopAsync(TimeSpan interval, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await Task.Delay(interval, ct).ConfigureAwait(false);
                try
                {
                    await ReconcileAsync().ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                }
                catch
                {
                    // Next tick retries; FFI errors are reported by callers that care.
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void UpdateLogBuffer(TrackedEntry entry, string infoJson, List<string> logChanges)
    {
        var parsed = RuntimeParsing.ParseLogs(infoJson);
        if (parsed.Count == 0)
        {
            return;
        }

        if (SameLogList(entry.LastParsedLogs, parsed))
        {
            return;
        }

        var newLines = ComputeNewLines(entry.LastParsedLogs, parsed);
        if (newLines.Count > 0)
        {
            entry.LogBuffer.AddRange(newLines);
            if (entry.LogBuffer.Count > MaxLogLines)
            {
                entry.LogBuffer.RemoveRange(0, entry.LogBuffer.Count - MaxLogLines);
            }

            logChanges.Add(entry.Name);
        }

        entry.LastParsedLogs = parsed.ToList();
    }

    private static List<RuntimeLogLine> ComputeNewLines(
        List<RuntimeLogLine> previous,
        IReadOnlyList<RuntimeLogLine> current)
    {
        if (previous.Count == 0)
        {
            return current.Select(CloneLog).ToList();
        }

        if (previous.Count <= current.Count)
        {
            var isPrefix = true;
            for (var i = 0; i < previous.Count; i++)
            {
                if (!SameLog(previous[i], current[i]))
                {
                    isPrefix = false;
                    break;
                }
            }

            if (isPrefix)
            {
                return current.Skip(previous.Count).Select(CloneLog).ToList();
            }
        }

        var last = previous[^1];
        for (var i = current.Count - 1; i >= 0; i--)
        {
            if (SameLog(current[i], last))
            {
                return current.Skip(i + 1).Select(CloneLog).ToList();
            }
        }

        return current.Select(CloneLog).ToList();
    }

    private static bool SameLogList(
        List<RuntimeLogLine> left,
        IReadOnlyList<RuntimeLogLine> right)
    {
        if (left.Count != right.Count)
        {
            return false;
        }

        for (var i = 0; i < left.Count; i++)
        {
            if (!SameLog(left[i], right[i]))
            {
                return false;
            }
        }

        return true;
    }

    private static bool SameLog(RuntimeLogLine left, RuntimeLogLine right)
    {
        return left.Level == right.Level &&
               string.Equals(left.Timestamp, right.Timestamp, StringComparison.Ordinal) &&
               string.Equals(left.Message, right.Message, StringComparison.Ordinal);
    }

    private static RuntimeLogLine CloneLog(RuntimeLogLine line)
    {
        return new RuntimeLogLine
        {
            Timestamp = line.Timestamp,
            Level = line.Level,
            Message = line.Message,
        };
    }

    private static List<RuntimeLogLine> CloneLogs(List<RuntimeLogLine> logs)
    {
        return logs.Select(CloneLog).ToList();
    }

    private static RuntimeStateChange StateChange(TrackedEntry entry)
    {
        return new RuntimeStateChange
        {
            InstanceName = entry.Name,
            State = entry.State,
            StateMessage = entry.StateMessage,
        };
    }

    private static string LevelName(LogLevel level)
    {
        return level switch
        {
            LogLevel.Error => "ERROR",
            LogLevel.Warning => "WARNING",
            _ => "INFO",
        };
    }

    private void Raise(
        List<RuntimeStateChange> changes,
        List<string> logChanges,
        List<string>? snapshotChanges = null)
    {
        var stateHandler = StateChanged;
        if (stateHandler is not null)
        {
            foreach (var change in changes)
            {
                try
                {
                    stateHandler(change);
                }
                catch
                {
                    // Subscriber failures must not break runtime operations.
                }
            }
        }

        var logHandler = LogsChanged;
        if (logHandler is not null)
        {
            foreach (var name in logChanges)
            {
                try
                {
                    logHandler(name);
                }
                catch
                {
                    // Subscriber failures must not break runtime operations.
                }
            }
        }

        var snapshotHandler = SnapshotChanged;
        if (snapshotHandler is not null && snapshotChanges is not null)
        {
            foreach (var name in snapshotChanges)
            {
                try
                {
                    snapshotHandler(name);
                }
                catch
                {
                    // Subscriber failures must not break runtime operations.
                }
            }
        }
    }

    private sealed class TrackedEntry
    {
        public required string Name { get; init; }
        public bool IsRemote { get; init; }
        public string InstanceId { get; set; } = "";
        public string NetworkName { get; set; } = "";
        public RunState State { get; set; }
        public string? StateMessage { get; set; }
        public DateTimeOffset StartedAt { get; set; }
        public string? InfoJson { get; set; }
        public List<RuntimeLogLine> LogBuffer { get; } = new();
        public List<RuntimeLogLine> LastParsedLogs { get; set; } = new();
    }
}
