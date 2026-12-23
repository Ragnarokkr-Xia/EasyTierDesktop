using System.Text.Json.Serialization;

namespace EasyTierDesktop.Contracts.Dto;

public enum ConfigSource
{
    [JsonStringEnumMemberName("local")]
    Local,
    [JsonStringEnumMemberName("configServer")]
    ConfigServer,
}

public enum RunState
{
    [JsonStringEnumMemberName("stopped")]
    Stopped,
    [JsonStringEnumMemberName("starting")]
    Starting,
    [JsonStringEnumMemberName("running")]
    Running,
    [JsonStringEnumMemberName("stopping")]
    Stopping,
    [JsonStringEnumMemberName("error")]
    Error,
}

public enum ConfigServerState
{
    [JsonStringEnumMemberName("disconnected")]
    Disconnected,
    [JsonStringEnumMemberName("starting")]
    Starting,
    [JsonStringEnumMemberName("connecting")]
    Connecting,
    [JsonStringEnumMemberName("connected")]
    Connected,
    [JsonStringEnumMemberName("stopping")]
    Stopping,
}

public enum LogLevel
{
    [JsonStringEnumMemberName("info")]
    Info,
    [JsonStringEnumMemberName("warning")]
    Warning,
    [JsonStringEnumMemberName("error")]
    Error,
}

public enum NodeConnectionType
{
    [JsonStringEnumMemberName("local")]
    Local,
    [JsonStringEnumMemberName("server")]
    Server,
    [JsonStringEnumMemberName("p2p")]
    P2P,
    [JsonStringEnumMemberName("relay")]
    Relay,
}
