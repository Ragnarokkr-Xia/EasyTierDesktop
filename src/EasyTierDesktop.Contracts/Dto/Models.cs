namespace EasyTierDesktop.Contracts.Dto;

public sealed class ServerPeer
{
    public string Uri { get; set; } = "";
    public string? PublicKey { get; set; }
}

public sealed class ProxyNetwork
{
    public string Cidr { get; set; } = "";
    public string? MappedCidr { get; set; }
    public List<string> Allow { get; set; } = new() { "tcp", "udp", "icmp" };
}

public sealed class DnsRecord
{
    public string Name { get; set; } = "";
    public string Type { get; set; } = "A";
    public int? Ttl { get; set; }
    public string Value { get; set; } = "";
}

public sealed class DnsZone
{
    public string Origin { get; set; } = "";
    public int? Ttl { get; set; }
    public List<DnsRecord> Records { get; set; } = new();
}

public sealed class PortForwardRule
{
    public string BindAddr { get; set; } = "";
    public string DstAddr { get; set; } = "";
    public string Proto { get; set; } = "tcp";
    public string? Comment { get; set; }
}

public sealed class NetworkConfig
{
    // Metadata
    public string InstanceName { get; set; } = "";
    public string DisplayName { get; set; } = "";

    // Basic
    public string Hostname { get; set; } = "";
    public string NetworkName { get; set; } = "";
    public string NetworkSecret { get; set; } = "";
    public bool Dhcp { get; set; } = true;
    public string Ipv4 { get; set; } = "";
    public bool DhcpV6 { get; set; }
    public string DhcpV6Cidr { get; set; } = "";
    public bool LatencyFirst { get; set; }
    public bool PrivateMode { get; set; } = true;
    public List<ServerPeer> Servers { get; set; } = new();

    // Encryption / basic
    public bool EnableEncryption { get; set; } = true;
    public string EncryptionAlgorithm { get; set; } = "aes-gcm";
    public bool NoTun { get; set; }
    public int Mtu { get; set; } = 1380;
    public List<string> ListenAddresses { get; set; } = new();
    public List<ProxyNetwork> ProxyNetworks { get; set; } = new();
    public List<string> CustomRoutes { get; set; } = new();
    public string DataCompressAlgo { get; set; } = "None";
    public List<PortForwardRule> PortForwards { get; set; } = new();
    public List<string> StunServers { get; set; } = new();
    public List<string> TcpStunServers { get; set; } = new();
    public List<string> StunServersV6 { get; set; } = new();

    // Transport flags
    public bool EnableKcpProxy { get; set; }
    public bool DisableKcpInput { get; set; }
    public bool EnableQuicProxy { get; set; }
    public bool DisableQuicInput { get; set; }
    public bool DisableRelayKcp { get; set; }
    public bool DisableRelayQuic { get; set; }
    public bool EnableRelayForeignNetworkKcp { get; set; }
    public bool EnableRelayForeignNetworkQuic { get; set; }
    public bool EnableUdpFec { get; set; }
    public bool EnableUdpFecKcp { get; set; }
    public bool EnableUdpFecQuic { get; set; }

    // P2P
    public bool DisableUdpHolePunching { get; set; }
    public bool DisableTcpHolePunching { get; set; }
    public bool DisableUpnp { get; set; }
    public bool NeedP2p { get; set; }
    public bool LazyP2p { get; set; }
    public bool P2pOnly { get; set; }
    public bool DisableP2p { get; set; }
    public bool DisableSymHolePunching { get; set; }
    public bool RelayAllPeerRpc { get; set; }
    public bool BindDevice { get; set; } = true;

    // Performance / system
    public bool MultiThread { get; set; } = true;
    public bool UseSmoltcp { get; set; }
    public bool EnableIpv6 { get; set; } = true;
    public string DevName { get; set; } = "";

    // Services
    public bool EnableExitNode { get; set; }
    public bool SystemForwarding { get; set; }
    public bool AcceptDns { get; set; }
    public string DefaultProtocol { get; set; } = "tcp";
    public List<string> ExitNodes { get; set; } = new();
    public bool EnableForeignNetworkWhitelist { get; set; }
    public List<string> ForeignNetworkWhitelist { get; set; } = new();

    // Magic DNS
    public string DnsDomain { get; set; } = "";
    public List<DnsZone> DnsZones { get; set; } = new();

    // Secure mode
    public bool SecureModeEnabled { get; set; }
    public string LocalPrivateKey { get; set; } = "";
    public string CredentialFile { get; set; } = "";
}

public sealed class ConfigServerSettings
{
    public string Url { get; set; } = "";
    public string Hostname { get; set; } = "";
    public string MachineId { get; set; } = "";
    public bool SecureMode { get; set; }
    public bool AutoConnect { get; set; }
}

public sealed class AppSettings
{
    public string ThemeMode { get; set; } = "auto";
    public string Language { get; set; } = "system";
    public bool AutoReconnect { get; set; }
    public bool HideServerNodes { get; set; }
    public int LogLevel { get; set; }
    public int MaxLogEntries { get; set; } = 200;
    public ConfigServerSettings ConfigServer { get; set; } = new();
}
