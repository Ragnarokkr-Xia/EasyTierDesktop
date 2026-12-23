namespace EasyTierDesktop.App.Services;

public enum FormFieldType
{
    Text,
    Password,
    Number,
    Switch,
    Select,
    StringList,
    ServerList,
    ProxyList,
    DnsZoneList,
    PortForwardList,
    TextArea,
}

public sealed record FormField(
    string Key,
    string TitleKey,
    FormFieldType Type,
    IReadOnlyList<string>? Options = null,
    double? From = null,
    double? To = null);

public sealed record FormCard(string Tab, string TitleKey, IReadOnlyList<FormField> Fields);

public static class FormSchema
{
    private static FormField Text(string key) => new(key, $"field.{key}", FormFieldType.Text);

    private static FormField Password(string key) => new(key, $"field.{key}", FormFieldType.Password);

    private static FormField Switch(string key) => new(key, $"field.{key}", FormFieldType.Switch);

    private static FormField Number(string key, double from, double to) =>
        new(key, $"field.{key}", FormFieldType.Number, From: from, To: to);

    private static FormField Select(string key, params string[] options) =>
        new(key, $"field.{key}", FormFieldType.Select, Options: options);

    private static FormField StringList(string key) =>
        new(key, $"field.{key}", FormFieldType.StringList);

    private static FormField ServerList(string key) =>
        new(key, $"field.{key}", FormFieldType.ServerList);

    private static FormField ProxyList(string key) =>
        new(key, $"field.{key}", FormFieldType.ProxyList);

    private static FormField DnsZoneList(string key) =>
        new(key, $"field.{key}", FormFieldType.DnsZoneList);

    private static FormField PortForwardList(string key) =>
        new(key, $"field.{key}", FormFieldType.PortForwardList);

    public static IReadOnlyList<FormCard> Basic { get; } =
    [
        new FormCard(
            "basic",
            "card.basicInfo",
            [
                Text("displayName"),
                Text("hostname"),
                Text("networkName"),
                Password("networkSecret"),
                Switch("dhcp"),
                Text("ipv4"),
                Switch("dhcpV6"),
                Text("dhcpV6Cidr"),
                Switch("latencyFirst"),
                Switch("privateMode"),
                ServerList("servers"),
            ]),
        new FormCard(
            "basic",
            "card.encryptionInterface",
            [
                Switch("enableEncryption"),
                Select("encryptionAlgorithm", "aes-gcm", "aes-256-gcm"),
                Switch("noTun"),
                Number("mtu", 576, 1500),
                StringList("listenAddresses"),
                ProxyList("proxyNetworks"),
                StringList("customRoutes"),
            ]),
    ];

    public static IReadOnlyList<FormCard> Advanced { get; } =
    [
        new FormCard(
            "advanced",
            "card.transport",
            [
                Select("dataCompressAlgo", "None", "Zstd", "Lzo"),
                Switch("enableUdpFec"),
                Switch("enableUdpFecKcp"),
                Switch("enableUdpFecQuic"),
                Switch("enableKcpProxy"),
                Switch("disableKcpInput"),
                Switch("enableQuicProxy"),
                Switch("disableQuicInput"),
                Switch("disableRelayKcp"),
                Switch("disableRelayQuic"),
                Switch("enableRelayForeignNetworkKcp"),
                Switch("enableRelayForeignNetworkQuic"),
            ]),
        new FormCard(
            "advanced",
            "card.p2p",
            [
                Switch("disableUdpHolePunching"),
                Switch("disableTcpHolePunching"),
                Switch("disableUpnp"),
                Switch("needP2p"),
                Switch("lazyP2p"),
                Switch("p2pOnly"),
                Switch("disableP2p"),
                Switch("disableSymHolePunching"),
                Switch("relayAllPeerRpc"),
                Switch("bindDevice"),
            ]),
        new FormCard(
            "advanced",
            "card.performanceSystem",
            [
                Switch("multiThread"),
                Switch("useSmoltcp"),
                Switch("enableIpv6"),
                Text("devName"),
            ]),
        new FormCard(
            "advanced",
            "card.services",
            [
                Switch("enableExitNode"),
                Switch("systemForwarding"),
                Select("defaultProtocol", "tcp", "udp", "ws", "wss"),
                StringList("exitNodes"),
                Switch("enableForeignNetworkWhitelist"),
                StringList("foreignNetworkWhitelist"),
            ]),
        new FormCard(
            "advanced",
            "card.stun",
            [
                StringList("stunServers"),
                StringList("tcpStunServers"),
                StringList("stunServersV6"),
            ]),
        new FormCard(
            "advanced",
            "card.dns",
            [
                Switch("acceptDns"),
                Text("dnsDomain"),
                DnsZoneList("dnsZones"),
            ]),
        new FormCard(
            "advanced",
            "card.portForward",
            [
                PortForwardList("portForwards"),
            ]),
        new FormCard(
            "advanced",
            "card.secureMode",
            [
                Switch("secureModeEnabled"),
                Password("localPrivateKey"),
                Text("credentialFile"),
            ]),
    ];
}
