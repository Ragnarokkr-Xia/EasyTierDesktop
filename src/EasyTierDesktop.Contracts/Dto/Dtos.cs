using EasyTierDesktop.Contracts.Protocol;

namespace EasyTierDesktop.Contracts.Dto;

public sealed class ConfigSummary
{
    public string InstanceName { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public ConfigSource Source { get; set; } = ConfigSource.Local;
    public RunState State { get; set; } = RunState.Stopped;
    public string? StateMessage { get; set; }
    public bool ReadOnly { get; set; }
    public string? InstanceId { get; set; }
    public string? NetworkName { get; set; }
}

public sealed class RemoteSummary
{
    public string InstanceId { get; set; } = "";
    public string InstanceName { get; set; } = "";
    public string NetworkName { get; set; } = "";
    public RunState State { get; set; } = RunState.Stopped;
    public string? StateMessage { get; set; }
    public DateTimeOffset AddedAt { get; set; }
}

public sealed class ConfigListResult
{
    public List<ConfigSummary> Local { get; set; } = new();
    public List<RemoteSummary> Remote { get; set; } = new();
}

public sealed class NodeInfo
{
    public string Ip { get; set; } = "";
    public string Hostname { get; set; } = "";
    public NodeConnectionType ConnectionType { get; set; } = NodeConnectionType.Local;
    public int? LatencyMs { get; set; }
    public string Protocol { get; set; } = "";
    public List<string> ProxyCidrs { get; set; } = new();
    public bool IsPublicServer { get; set; }
    public bool IsLocal { get; set; }
}

public sealed class RuntimeLogLine
{
    public string Timestamp { get; set; } = "";
    public LogLevel Level { get; set; } = LogLevel.Info;
    public string Message { get; set; } = "";
}

public sealed class RuntimeSnapshot
{
    public string InstanceName { get; set; } = "";
    public RunState State { get; set; } = RunState.Stopped;
    public string? StateMessage { get; set; }
    public List<string> Listeners { get; set; } = new();
    public List<string> ProxyCidrs { get; set; } = new();
    public List<NodeInfo> Nodes { get; set; } = new();
    public List<RuntimeLogLine> Logs { get; set; } = new();
}

public sealed class ConfigServerStatus
{
    public ConfigServerState State { get; set; } = ConfigServerState.Disconnected;
    public bool Connected { get; set; }
    public string Url { get; set; } = "";
    public string Hostname { get; set; } = "";
    public string MachineId { get; set; } = "";
    public bool SecureMode { get; set; }
    public bool AutoConnect { get; set; }
    public List<RemoteSummary> Remote { get; set; } = new();
    public string? LastError { get; set; }
}

public sealed class AppLogEntry
{
    public long Id { get; set; }
    public DateTimeOffset Timestamp { get; set; }
    public LogLevel Level { get; set; }
    public string Source { get; set; } = "";
    public string Message { get; set; } = "";
}

public sealed class SystemInfo
{
    public string BackendVersion { get; set; } = "";
    public int Protocol { get; set; } = global::EasyTierDesktop.Contracts.Protocol.Protocol.ProtocolVersion;
    public string FfiVersion { get; set; } = "";
    public bool FfiLoaded { get; set; }
    public bool Privileged { get; set; }
    public string SocketPath { get; set; } = "";
}

public sealed class RuntimeStateChange
{
    public string InstanceName { get; set; } = "";
    public RunState State { get; set; } = RunState.Stopped;
    public string? StateMessage { get; set; }
}

public sealed class HelloRequest
{
    public int Protocol { get; set; } = global::EasyTierDesktop.Contracts.Protocol.Protocol.ProtocolVersion;
    public string Client { get; set; } = "app";
    public string Version { get; set; } = "";
}

public sealed class BackendStatus
{
    public bool FfiLoaded { get; set; }
    public bool Privileged { get; set; }
    public string? Message { get; set; }
}

public sealed class InstanceNameResult
{
    public string InstanceName { get; set; } = "";
}

public sealed class InstanceStateResult
{
    public RunState State { get; set; } = RunState.Stopped;
}

public sealed class ConfigSaveRequest
{
    public NetworkConfig Config { get; set; } = new();
}

public sealed class ConfigRenameRequest
{
    public string InstanceName { get; set; } = "";
    public string DisplayName { get; set; } = "";
}

public sealed class ConfigCreateRequest
{
    public string? Locale { get; set; }
}

public sealed class ConfigFileRequest
{
    public string InstanceName { get; set; } = "";
    public string Path { get; set; } = "";
}

public sealed class ConfigImportFileRequest
{
    public string Path { get; set; } = "";
}

public sealed class PathResult
{
    public string Path { get; set; } = "";
}

public sealed class OkResult
{
    public bool Ok { get; set; } = true;
}

public sealed class LogListRequest
{
    public string Level { get; set; } = "all";
    public int? Limit { get; set; }
}

public sealed class ConfigServerErrorEvent
{
    public string Message { get; set; } = "";
}

public sealed class ConfigServerInstancesChangedEvent
{
    public List<RemoteSummary> Remote { get; set; } = new();
}

public sealed class SettingsUpdateRequest
{
    public AppSettings Settings { get; set; } = new();
}
