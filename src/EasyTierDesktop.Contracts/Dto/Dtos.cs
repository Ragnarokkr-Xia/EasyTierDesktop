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
    public string PeerId { get; set; } = "";
    public string Version { get; set; } = "";
    public string Ipv6 { get; set; } = "";
    public string PublicIpv6 { get; set; } = "";
    public string PublicIpv6Prefix { get; set; } = "";
    public string NextHopPeerId { get; set; } = "";
    public string NextHopName { get; set; } = "";
    public int? Cost { get; set; }
    public int? PathLatencyMs { get; set; }
    public NodeFeatureFlags FeatureFlags { get; set; } = new();
    public List<NodeConnectionInfo> Conns { get; set; } = new();
    public NodeStunInfo? StunInfo { get; set; }
}

public sealed class NodeFeatureFlags
{
    public bool IsPublicServer { get; set; }
    public bool AvoidRelayData { get; set; }
    public bool KcpInput { get; set; }
    public bool NoRelayKcp { get; set; }
    public bool SupportConnListSync { get; set; }
    public bool QuicInput { get; set; }
    public bool NoRelayQuic { get; set; }
    public bool IsCredentialPeer { get; set; }
    public bool NeedP2p { get; set; }
    public bool DisableP2p { get; set; }
    public bool Ipv6PublicAddrProvider { get; set; }
    public string? OverlayOwnerPeerId { get; set; }
    public bool DisableRelayData { get; set; }
}

public sealed class NodeConnectionInfo
{
    public string TunnelType { get; set; } = "";
    public string LocalAddr { get; set; } = "";
    public string RemoteAddr { get; set; } = "";
    public string ResolvedRemoteAddr { get; set; } = "";
    public long? LatencyUs { get; set; }
    public double? LossRate { get; set; }
    public ulong? RxBytes { get; set; }
    public ulong? TxBytes { get; set; }
    public ulong? RxPackets { get; set; }
    public ulong? TxPackets { get; set; }
    public bool IsClosed { get; set; }
    public bool IsClient { get; set; }
    public NodeFecStats? Fec { get; set; }
}

public sealed class NodeFecStats
{
    public bool Active { get; set; }
    public ulong TxSources { get; set; }
    public ulong TxRepairs { get; set; }
    public ulong TxSourceBytes { get; set; }
    public ulong TxRepairBytes { get; set; }
    public ulong RxSources { get; set; }
    public ulong RxRepairs { get; set; }
    public ulong Recovered { get; set; }
    public ulong Duplicates { get; set; }
    public ulong InvalidPackets { get; set; }
}

public sealed class NodeStunInfo
{
    public string UdpNatType { get; set; } = "";
    public string TcpNatType { get; set; } = "";
    public List<string> PublicIps { get; set; } = new();
    public int? MinPort { get; set; }
    public int? MaxPort { get; set; }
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

public sealed class InstanceEvent
{
    public string InstanceName { get; set; } = "";
}
