using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using EasyTierDesktop.App.Services;
using EasyTierDesktop.Contracts.Dto;
using EasyTierDesktop.Contracts.Protocol;
using WireProtocol = EasyTierDesktop.Contracts.Protocol.Protocol;

namespace EasyTierDesktop.Tests.Fakes;

public sealed class FakeBackendClient : IBackendClient
{
    public event Action<string, JsonElement>? EventReceived;

    public event Action? ConnectionLost;

    public bool IsConnected { get; set; } = true;

    public string? LastError { get; set; }

    public Exception? EnsureConnectedException { get; set; }

    public Exception? StopBackendException { get; set; }

    public bool StopBackendSimulatesConnectionLost { get; set; } = true;

    public Queue<Exception?> EnsureConnectedFailures { get; } = new();

    public Func<string, Exception?>? BeforeRequest { get; set; }

    public Func<string, Task<NetworkConfig>>? ConfigGetHandler { get; set; }

    public Func<ConfigServerSettings, Task<ConfigServerStatus>>? ConfigServerUpdateHandler { get; set; }

    public SystemInfo SystemInfo { get; set; } = new()
    {
        BackendVersion = "1.3.0",
        Protocol = WireProtocol.ProtocolVersion,
        FfiVersion = "2.7.2",
        FfiLoaded = true,
        Privileged = false,
        SocketPath = "/tmp/fake-backend.sock",
    };

    public List<NetworkConfig> LocalConfigs { get; } = new();

    public List<RemoteSummary> RemoteConfigs { get; } = new();

    public Dictionary<string, RuntimeSnapshot> RuntimeSnapshots { get; } = new(StringComparer.Ordinal);

    public AppSettings Settings { get; set; } = new();

    public List<AppLogEntry> Logs { get; } = new();

    public ConfigServerStatus ConfigServerStatus { get; set; } = new();

    public string? NextCreatedInstanceName { get; set; }

    public string? NextImportedInstanceName { get; set; }

    public RunState StartState { get; set; } = RunState.Starting;

    public RunState StopState { get; set; } = RunState.Stopped;

    public int EnsureConnectedCalls { get; private set; }
    public int StartBackendAndConnectCalls { get; private set; }
    public int HelloCalls { get; private set; }
    public int StopBackendCalls { get; private set; }

    public Exception? StartBackendAndConnectException { get; set; }
    public int ConfigListCalls { get; private set; }
    public int ConfigGetCalls { get; private set; }
    public int ConfigCreateCalls { get; private set; }
    public int ConfigSaveCalls { get; private set; }
    public int ConfigRenameCalls { get; private set; }
    public int ConfigDeleteCalls { get; private set; }
    public int ConfigResetCalls { get; private set; }
    public int ConfigImportCalls { get; private set; }
    public int ConfigExportCalls { get; private set; }
    public int NetworkStartCalls { get; private set; }
    public int NetworkStopCalls { get; private set; }
    public int RuntimeSnapshotCalls { get; private set; }
    public int RuntimeExportLogsCalls { get; private set; }
    public int ConfigServerStateCalls { get; private set; }
    public int ConfigServerUpdateCalls { get; private set; }
    public int ConfigServerConnectCalls { get; private set; }
    public int ConfigServerDisconnectCalls { get; private set; }
    public int LogListCalls { get; private set; }
    public int LogClearCalls { get; private set; }
    public int SettingsGetCalls { get; private set; }
    public int SettingsUpdateCalls { get; private set; }
    public int SendCalls { get; private set; }

    public List<NetworkConfig> SavedConfigs { get; } = new();
    public List<string> ConfigGetRequests { get; } = new();
    public List<string> CreatedLocaleHints { get; } = new();
    public List<(string InstanceName, string DisplayName)> RenameRequests { get; } = new();
    public List<string> DeletedNames { get; } = new();
    public List<string> ResetNames { get; } = new();
    public List<string> ImportPaths { get; } = new();
    public List<(string InstanceName, string Path)> ExportRequests { get; } = new();
    public List<string> StartedNames { get; } = new();
    public List<string> StoppedNames { get; } = new();
    public List<string> RuntimeSnapshotRequests { get; } = new();
    public List<(string InstanceName, string Path)> RuntimeExportRequests { get; } = new();
    public List<ConfigServerSettings> ConfigServerUpdateRequests { get; } = new();
    public List<string> CallOrder { get; } = new();
    public List<string> LogListLevels { get; } = new();
    public List<AppSettings> SettingsUpdateRequests { get; } = new();
    public List<(string Op, JsonElement Payload)> SentRequests { get; } = new();

    public Func<string, JsonElement, JsonElement>? SendHandler { get; set; }

    public void AddLocal(NetworkConfig config)
    {
        LocalConfigs.RemoveAll(c => string.Equals(c.InstanceName, config.InstanceName, StringComparison.Ordinal));
        LocalConfigs.Add(config);
    }

    public void SetLocalState(string instanceName, RunState state, string? message = null)
    {
        if (RuntimeSnapshots.TryGetValue(instanceName, out var existing))
        {
            existing.State = state;
            existing.StateMessage = message;
            return;
        }

        RuntimeSnapshots[instanceName] = new RuntimeSnapshot
        {
            InstanceName = instanceName,
            State = state,
            StateMessage = message,
        };
    }

    public void RaiseEvent(string topic, object payload) =>
        RaiseEventElement(topic, payload is JsonElement element ? element.Clone() : ProtocolJson.ToElement(payload));

    public void RaiseEvent(string topic, JsonElement payload) =>
        RaiseEventElement(topic, payload.ValueKind == JsonValueKind.Undefined ? ProtocolJson.EmptyObject : payload.Clone());

    private void RaiseEventElement(string topic, JsonElement payload)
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
                // Event subscribers isolate their own failures.
            }
        }
    }

    public void SimulateConnectionLost(string? reason = null)
    {
        IsConnected = false;
        LastError = reason ?? "Backend connection closed.";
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
                // Event subscribers isolate their own failures.
            }
        }
    }

    public Task EnsureConnectedAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        EnsureConnectedCalls++;
        var failure = EnsureConnectedFailures.Count > 0
            ? EnsureConnectedFailures.Dequeue()
            : EnsureConnectedException;
        if (failure is not null)
        {
            IsConnected = false;
            LastError = failure.Message;
            throw failure;
        }

        ThrowIfBefore(Operations.SystemHello);
        IsConnected = true;
        LastError = null;
        return Task.CompletedTask;
    }

    public Task StartBackendAndConnectAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        StartBackendAndConnectCalls++;
        ThrowIfBefore(Operations.SystemHello);
        if (StartBackendAndConnectException is not null)
        {
            IsConnected = false;
            LastError = StartBackendAndConnectException.Message;
            return Task.FromException(StartBackendAndConnectException);
        }

        IsConnected = true;
        LastError = null;
        return Task.CompletedTask;
    }

    public Task<SystemInfo> HelloAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        HelloCalls++;
        ThrowIfBefore(Operations.SystemHello);
        return Task.FromResult(Clone(SystemInfo));
    }

    public Task StopBackendAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        StopBackendCalls++;
        ThrowIfBefore(Operations.SystemStop);
        if (StopBackendException is not null)
        {
            return Task.FromException(StopBackendException);
        }

        if (StopBackendSimulatesConnectionLost)
        {
            SimulateConnectionLost("Backend stopped.");
        }
        else
        {
            IsConnected = false;
        }

        return Task.CompletedTask;
    }

    public Task<ConfigListResult> ConfigListAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        ConfigListCalls++;
        ThrowIfBefore(Operations.ConfigList);

        var local = new List<ConfigSummary>();
        foreach (var config in LocalConfigs)
        {
            var state = RunState.Stopped;
            string? stateMessage = null;
            if (RuntimeSnapshots.TryGetValue(config.InstanceName, out var snapshot))
            {
                state = snapshot.State;
                stateMessage = snapshot.StateMessage;
            }

            local.Add(new ConfigSummary
            {
                InstanceName = config.InstanceName,
                DisplayName = config.DisplayName,
                Source = ConfigSource.Local,
                State = state,
                StateMessage = stateMessage,
            });
        }

        return Task.FromResult(new ConfigListResult
        {
            Local = local,
            Remote = RemoteConfigs.Select(Clone).ToList(),
        });
    }

    public Task<NetworkConfig> ConfigGetAsync(string instanceName, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        ConfigGetCalls++;
        ConfigGetRequests.Add(instanceName);
        ThrowIfBefore(Operations.ConfigGet);
        EnsureLocal(instanceName);
        if (ConfigGetHandler is not null)
        {
            return ConfigGetHandler(instanceName);
        }

        return Task.FromResult(Clone(LocalConfigs.First(c => c.InstanceName == instanceName)));
    }

    public Task<InstanceNameResult> ConfigCreateAsync(string? locale = null, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        ConfigCreateCalls++;
        CreatedLocaleHints.Add(locale ?? "");
        ThrowIfBefore(Operations.ConfigCreate);

        var name = NextCreatedInstanceName;
        if (string.IsNullOrWhiteSpace(name))
        {
            var index = LocalConfigs.Count + 1;
            do
            {
                name = $"ET-{Guid.NewGuid():N}"[..11];
            }
            while (LocalConfigs.Any(c => c.InstanceName == name));
        }

        NextCreatedInstanceName = null;
        var chinese = (locale ?? "").TrimStart().StartsWith("zh", StringComparison.OrdinalIgnoreCase);
        var config = new NetworkConfig
        {
            InstanceName = name,
            DisplayName = chinese ? "新配置 1" : "New Configuration 1",
        };
        LocalConfigs.Add(config);
        return Task.FromResult(new InstanceNameResult { InstanceName = name });
    }

    public Task ConfigSaveAsync(NetworkConfig config, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        ConfigSaveCalls++;
        SavedConfigs.Add(Clone(config));
        ThrowIfBefore(Operations.ConfigSave);
        if (IsRemote(config.InstanceName))
        {
            throw new DomainException(ErrorCodes.ReadonlyInstance, $"Config Server instance is read-only: {config.InstanceName}");
        }

        var index = LocalConfigs.FindIndex(c => c.InstanceName == config.InstanceName);
        if (index < 0)
        {
            throw new DomainException(ErrorCodes.NotFound, $"Config not found: {config.InstanceName}");
        }

        LocalConfigs[index] = Clone(config);
        return Task.CompletedTask;
    }

    public Task ConfigRenameAsync(string instanceName, string displayName, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        ConfigRenameCalls++;
        RenameRequests.Add((instanceName, displayName));
        ThrowIfBefore(Operations.ConfigRename);
        EnsureLocal(instanceName);
        LocalConfigs.First(c => c.InstanceName == instanceName).DisplayName = displayName;
        return Task.CompletedTask;
    }

    public Task ConfigDeleteAsync(string instanceName, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        ConfigDeleteCalls++;
        DeletedNames.Add(instanceName);
        ThrowIfBefore(Operations.ConfigDelete);
        EnsureLocal(instanceName);
        LocalConfigs.RemoveAll(c => c.InstanceName == instanceName);
        RuntimeSnapshots.Remove(instanceName);
        return Task.CompletedTask;
    }

    public Task<NetworkConfig> ConfigResetAsync(string instanceName, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        ConfigResetCalls++;
        ResetNames.Add(instanceName);
        ThrowIfBefore(Operations.ConfigReset);
        EnsureLocal(instanceName);
        var existing = LocalConfigs.First(c => c.InstanceName == instanceName);
        var reset = new NetworkConfig
        {
            InstanceName = existing.InstanceName,
            DisplayName = existing.DisplayName,
        };
        LocalConfigs[LocalConfigs.IndexOf(existing)] = reset;
        return Task.FromResult(Clone(reset));
    }

    public Task<InstanceNameResult> ConfigImportFileAsync(string path, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        ConfigImportCalls++;
        ImportPaths.Add(path);
        ThrowIfBefore(Operations.ConfigImportFile);

        var name = NextImportedInstanceName;
        if (string.IsNullOrWhiteSpace(name))
        {
            do
            {
                name = $"ET-{Guid.NewGuid():N}"[..11];
            }
            while (LocalConfigs.Any(c => c.InstanceName == name));
        }

        NextImportedInstanceName = null;
        LocalConfigs.Add(new NetworkConfig
        {
            InstanceName = name,
            DisplayName = "Imported Configuration",
        });
        return Task.FromResult(new InstanceNameResult { InstanceName = name });
    }

    public Task<PathResult> ConfigExportFileAsync(string instanceName, string path, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        ConfigExportCalls++;
        ExportRequests.Add((instanceName, path));
        ThrowIfBefore(Operations.ConfigExportFile);
        if (IsRemote(instanceName))
        {
            throw new DomainException(ErrorCodes.ReadonlyInstance, $"Config Server instance is read-only: {instanceName}");
        }

        EnsureLocal(instanceName);
        var finalPath = path.EndsWith(".toml", StringComparison.OrdinalIgnoreCase) ? path : path + ".toml";
        return Task.FromResult(new PathResult { Path = finalPath });
    }

    public Task<InstanceStateResult> NetworkStartAsync(string instanceName, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        NetworkStartCalls++;
        StartedNames.Add(instanceName);
        ThrowIfBefore(Operations.NetworkStart);
        if (IsRemote(instanceName))
        {
            throw new DomainException(ErrorCodes.ReadonlyInstance, $"Config Server instance is read-only: {instanceName}");
        }

        EnsureLocal(instanceName);
        if (RuntimeSnapshots.TryGetValue(instanceName, out var snapshot))
        {
            snapshot.State = StartState;
            snapshot.StateMessage = null;
        }
        else
        {
            RuntimeSnapshots[instanceName] = new RuntimeSnapshot
            {
                InstanceName = instanceName,
                State = StartState,
            };
        }

        return Task.FromResult(new InstanceStateResult { State = StartState });
    }

    public Task<InstanceStateResult> NetworkStopAsync(string instanceName, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        NetworkStopCalls++;
        StoppedNames.Add(instanceName);
        ThrowIfBefore(Operations.NetworkStop);
        if (IsRemote(instanceName))
        {
            throw new DomainException(ErrorCodes.ReadonlyInstance, $"Config Server instance is read-only: {instanceName}");
        }

        EnsureLocal(instanceName);
        if (RuntimeSnapshots.TryGetValue(instanceName, out var snapshot))
        {
            snapshot.State = StopState;
            snapshot.StateMessage = null;
        }

        return Task.FromResult(new InstanceStateResult { State = StopState });
    }

    public Task<RuntimeSnapshot> RuntimeSnapshotAsync(string instanceName, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        RuntimeSnapshotCalls++;
        RuntimeSnapshotRequests.Add(instanceName);
        ThrowIfBefore(Operations.RuntimeSnapshot);

        if (RuntimeSnapshots.TryGetValue(instanceName, out var snapshot))
        {
            return Task.FromResult(Clone(snapshot));
        }

        var remote = RemoteConfigs.FirstOrDefault(r => r.InstanceName == instanceName);
        if (remote is not null)
        {
            return Task.FromResult(new RuntimeSnapshot
            {
                InstanceName = instanceName,
                State = remote.State,
                StateMessage = remote.StateMessage,
            });
        }

        if (LocalConfigs.Any(c => c.InstanceName == instanceName))
        {
            return Task.FromResult(new RuntimeSnapshot
            {
                InstanceName = instanceName,
                State = RunState.Stopped,
            });
        }

        throw new DomainException(ErrorCodes.NotFound, $"Config not found: {instanceName}");
    }

    public Task<PathResult> RuntimeExportLogsAsync(string instanceName, string path, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        RuntimeExportLogsCalls++;
        RuntimeExportRequests.Add((instanceName, path));
        ThrowIfBefore(Operations.RuntimeExportLogs);
        return Task.FromResult(new PathResult { Path = path });
    }

    public Task<ConfigServerStatus> ConfigServerGetStateAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        ConfigServerStateCalls++;
        CallOrder.Add(Operations.ConfigServerGetState);
        ThrowIfBefore(Operations.ConfigServerGetState);
        return Task.FromResult(Clone(ConfigServerStatus));
    }

    public async Task<ConfigServerStatus> ConfigServerUpdateSettingsAsync(ConfigServerSettings settings, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        ConfigServerUpdateCalls++;
        CallOrder.Add(Operations.ConfigServerUpdateSettings);
        ConfigServerUpdateRequests.Add(Clone(settings));
        ThrowIfBefore(Operations.ConfigServerUpdateSettings);
        if (ConfigServerUpdateHandler is not null)
        {
            return Clone(await ConfigServerUpdateHandler(Clone(settings)));
        }

        if (ConfigServerStatus.State != ConfigServerState.Disconnected)
        {
            throw new DomainException(
                ErrorCodes.ConfigServerActive,
                $"Config Server settings cannot be changed while {ConfigServerStatus.State}.");
        }

        var machineId = string.IsNullOrWhiteSpace(settings.MachineId)
            ? Guid.NewGuid().ToString()
            : settings.MachineId;
        ConfigServerStatus.Url = settings.Url ?? "";
        ConfigServerStatus.Hostname = settings.Hostname ?? "";
        ConfigServerStatus.MachineId = machineId;
        ConfigServerStatus.SecureMode = settings.SecureMode;
        ConfigServerStatus.AutoConnect = settings.AutoConnect;
        ConfigServerStatus.LastError = null;
        Settings.ConfigServer = Clone(new ConfigServerSettings
        {
            Url = ConfigServerStatus.Url,
            Hostname = ConfigServerStatus.Hostname,
            MachineId = ConfigServerStatus.MachineId,
            SecureMode = ConfigServerStatus.SecureMode,
            AutoConnect = ConfigServerStatus.AutoConnect,
        });
        return Clone(ConfigServerStatus);
    }

    public Task<ConfigServerStatus> ConfigServerConnectAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        ConfigServerConnectCalls++;
        CallOrder.Add(Operations.ConfigServerConnect);
        ThrowIfBefore(Operations.ConfigServerConnect);
        if (ConfigServerStatus.State != ConfigServerState.Disconnected)
        {
            throw new DomainException(
                ErrorCodes.ConfigServerActive,
                $"Config Server is already active ({ConfigServerStatus.State}).");
        }

        if (string.IsNullOrWhiteSpace(ConfigServerStatus.Url))
        {
            throw new DomainException(ErrorCodes.ValidationFailed, "Config Server URL is required.");
        }

        ConfigServerStatus.State = ConfigServerState.Connected;
        ConfigServerStatus.Connected = true;
        ConfigServerStatus.LastError = null;
        return Task.FromResult(Clone(ConfigServerStatus));
    }

    public Task<ConfigServerStatus> ConfigServerDisconnectAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        ConfigServerDisconnectCalls++;
        CallOrder.Add(Operations.ConfigServerDisconnect);
        ThrowIfBefore(Operations.ConfigServerDisconnect);
        if (ConfigServerStatus.State == ConfigServerState.Disconnected)
        {
            return Task.FromResult(Clone(ConfigServerStatus));
        }

        ConfigServerStatus.State = ConfigServerState.Disconnected;
        ConfigServerStatus.Connected = false;
        ConfigServerStatus.Remote.Clear();
        ConfigServerStatus.LastError = null;
        return Task.FromResult(Clone(ConfigServerStatus));
    }

    public Task<List<AppLogEntry>> LogListAsync(string level = "all", int? limit = null, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        LogListCalls++;
        LogListLevels.Add(level);
        ThrowIfBefore(Operations.LogList);

        IEnumerable<AppLogEntry> rows = Logs;
        if (!string.IsNullOrWhiteSpace(level) && !string.Equals(level, "all", StringComparison.OrdinalIgnoreCase))
        {
            if (Enum.TryParse<LogLevel>(level, ignoreCase: true, out var parsed))
            {
                rows = rows.Where(e => e.Level == parsed);
            }
        }

        var result = rows.ToList();
        if (limit is int max)
        {
            result = max <= 0 ? new List<AppLogEntry>() : result.Skip(Math.Max(0, result.Count - max)).ToList();
        }

        return Task.FromResult(result.Select(Clone).ToList());
    }

    public Task LogClearAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        LogClearCalls++;
        ThrowIfBefore(Operations.LogClear);
        Logs.Clear();
        return Task.CompletedTask;
    }

    public Task<AppSettings> SettingsGetAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        SettingsGetCalls++;
        ThrowIfBefore(Operations.SettingsGet);
        return Task.FromResult(Clone(Settings));
    }

    public Task<AppSettings> SettingsUpdateAsync(AppSettings settings, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        SettingsUpdateCalls++;
        CallOrder.Add(Operations.SettingsUpdate);
        SettingsUpdateRequests.Add(Clone(settings));
        ThrowIfBefore(Operations.SettingsUpdate);
        Settings = Clone(settings);
        return Task.FromResult(Clone(Settings));
    }

    public Task<JsonElement> SendAsync(string op, object? payload = null, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        SendCalls++;
        var element = payload switch
        {
            null => ProtocolJson.EmptyObject.Clone(),
            JsonElement json => json.Clone(),
            _ => ProtocolJson.ToElement(payload),
        };
        SentRequests.Add((op, element));
        ThrowIfBefore(op);
        if (SendHandler is not null)
        {
            return Task.FromResult(SendHandler(op, element));
        }

        return Task.FromResult(ProtocolJson.EmptyObject.Clone());
    }

    public ValueTask DisposeAsync()
    {
        IsConnected = false;
        ConnectionLost = null;
        return ValueTask.CompletedTask;
    }

    private void ThrowIfBefore(string op)
    {
        var error = BeforeRequest?.Invoke(op);
        if (error is not null)
        {
            throw error;
        }
    }

    private void EnsureLocal(string instanceName)
    {
        if (IsRemote(instanceName))
        {
            throw new DomainException(ErrorCodes.ReadonlyInstance, $"Config Server instance is read-only: {instanceName}");
        }

        if (!LocalConfigs.Any(c => c.InstanceName == instanceName))
        {
            throw new DomainException(ErrorCodes.NotFound, $"Config not found: {instanceName}");
        }
    }

    private bool IsRemote(string instanceName) =>
        !LocalConfigs.Any(c => string.Equals(c.InstanceName, instanceName, StringComparison.Ordinal)) &&
        RemoteConfigs.Any(r => string.Equals(r.InstanceName, instanceName, StringComparison.Ordinal));

    private static T Clone<T>(T value) =>
        ProtocolJson.FromElement<T>(ProtocolJson.ToElement(value))!;
}
