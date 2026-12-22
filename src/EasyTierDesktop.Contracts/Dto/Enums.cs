namespace EasyTierDesktop.Contracts.Dto;

public enum ConfigSource
{
    Local,
    ConfigServer,
}

public enum RunState
{
    Stopped,
    Starting,
    Running,
    Stopping,
    Error,
}

public enum ConfigServerState
{
    Disconnected,
    Starting,
    Connecting,
    Connected,
    Stopping,
}

public enum LogLevel
{
    Info,
    Warning,
    Error,
}

public enum NodeConnectionType
{
    Local,
    Server,
    P2P,
    Relay,
}
