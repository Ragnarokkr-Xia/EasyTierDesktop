using EasyTierDesktop.Backend.Domain;
using EasyTierDesktop.Contracts.Dto;
using Xunit;

namespace EasyTierDesktop.Tests.Domain;

public class NetworkConfigTomlTests
{
    [Fact]
    public void Defaults_Match_Spec()
    {
        var config = new NetworkConfig();

        Assert.Equal("", config.InstanceName);
        Assert.Equal("", config.DisplayName);
        Assert.Equal("", config.Hostname);
        Assert.Equal("", config.NetworkName);
        Assert.Equal("", config.NetworkSecret);
        Assert.True(config.Dhcp);
        Assert.Equal("", config.Ipv4);
        Assert.False(config.DhcpV6);
        Assert.Equal("", config.DhcpV6Cidr);
        Assert.False(config.LatencyFirst);
        Assert.True(config.PrivateMode);
        Assert.Empty(config.Servers);

        Assert.True(config.EnableEncryption);
        Assert.Equal("aes-gcm", config.EncryptionAlgorithm);
        Assert.False(config.NoTun);
        Assert.Equal(1380, config.Mtu);
        Assert.Empty(config.ListenAddresses);
        Assert.Empty(config.ProxyNetworks);
        Assert.Empty(config.CustomRoutes);
        Assert.Equal("None", config.DataCompressAlgo);
        Assert.Empty(config.PortForwards);
        Assert.Empty(config.StunServers);
        Assert.Empty(config.TcpStunServers);
        Assert.Empty(config.StunServersV6);

        Assert.False(config.EnableKcpProxy);
        Assert.False(config.DisableKcpInput);
        Assert.False(config.EnableQuicProxy);
        Assert.False(config.DisableQuicInput);
        Assert.False(config.DisableRelayKcp);
        Assert.False(config.DisableRelayQuic);
        Assert.False(config.EnableRelayForeignNetworkKcp);
        Assert.False(config.EnableRelayForeignNetworkQuic);
        Assert.False(config.EnableUdpFec);
        Assert.False(config.EnableUdpFecKcp);
        Assert.False(config.EnableUdpFecQuic);

        Assert.False(config.DisableUdpHolePunching);
        Assert.False(config.DisableTcpHolePunching);
        Assert.False(config.DisableUpnp);
        Assert.False(config.NeedP2p);
        Assert.False(config.LazyP2p);
        Assert.False(config.P2pOnly);
        Assert.False(config.DisableP2p);
        Assert.False(config.DisableSymHolePunching);
        Assert.False(config.RelayAllPeerRpc);
        Assert.True(config.BindDevice);

        Assert.True(config.MultiThread);
        Assert.False(config.UseSmoltcp);
        Assert.True(config.EnableIpv6);
        Assert.Equal("", config.DevName);

        Assert.False(config.EnableExitNode);
        Assert.False(config.SystemForwarding);
        Assert.False(config.AcceptDns);
        Assert.Equal("tcp", config.DefaultProtocol);
        Assert.Empty(config.ExitNodes);
        Assert.False(config.EnableForeignNetworkWhitelist);
        Assert.Empty(config.ForeignNetworkWhitelist);
        Assert.Equal("", config.DnsDomain);
        Assert.Empty(config.DnsZones);

        Assert.False(config.SecureModeEnabled);
        Assert.Equal("", config.LocalPrivateKey);
        Assert.Equal("", config.CredentialFile);

        var proxy = new ProxyNetwork();
        Assert.Equal("", proxy.Cidr);
        Assert.Null(proxy.MappedCidr);
        Assert.Equal(new[] { "tcp", "udp", "icmp" }, proxy.Allow);
    }

    [Fact]
    public void Write_Omits_Ipv4_When_Dhcp_And_Omits_InstanceName_For_Export()
    {
        var config = new NetworkConfig
        {
            InstanceName = "ET-12345678",
            DisplayName = "Test",
            Hostname = "my-host",
            NetworkName = "my-net",
            NetworkSecret = "s3cr3t",
            Dhcp = true,
            Ipv4 = "10.0.0.2/24",
            Servers = { new ServerPeer { Uri = "tcp://1.2.3.4:11010", PublicKey = "pubkey" } },
            ProxyNetworks =
            {
                new ProxyNetwork
                {
                    Cidr = "192.168.1.0/24",
                    MappedCidr = "10.1.0.0/24",
                    Allow = new List<string> { "tcp" },
                },
            },
            ListenAddresses = { "tcp://0.0.0.0:11010" },
            CustomRoutes = { "172.16.0.0/16" },
            ExitNodes = { "node-a" },
            CredentialFile = "/tmp/cred",
        };

        var runtime = NetworkConfigToml.Write(config, includeInstanceName: true);
        var export = NetworkConfigToml.Write(config, includeInstanceName: false);

        Assert.Contains("instance_name = \"ET-12345678\"", runtime);
        Assert.DoesNotContain("instance_name", export);

        Assert.Contains("hostname = \"my-host\"", runtime);
        Assert.Contains("dhcp = true", runtime);
        Assert.DoesNotContain("ipv4", runtime);
        Assert.Contains("[network_identity]", runtime);
        Assert.Contains("network_name = \"my-net\"", runtime);
        Assert.Contains("network_secret = \"s3cr3t\"", runtime);
        Assert.Contains("[[peer]]", runtime);
        Assert.Contains("uri = \"tcp://1.2.3.4:11010\"", runtime);
        Assert.Contains("peer_public_key = \"pubkey\"", runtime);
        Assert.Contains("[[proxy_network]]", runtime);
        Assert.Contains("cidr = \"192.168.1.0/24\"", runtime);
        Assert.Contains("mapped_cidr = \"10.1.0.0/24\"", runtime);
        Assert.Contains("allow = [\"tcp\"]", runtime);
        Assert.Contains("[flags]", runtime);
        Assert.Contains("mtu = 1380", runtime);
        Assert.Contains("encryption_algorithm = \"aes-gcm\"", runtime);
        Assert.Contains("default_protocol = \"tcp\"", runtime);
        Assert.Contains("listeners = [\"tcp://0.0.0.0:11010\"]", runtime);
        Assert.Contains("routes = [\"172.16.0.0/16\"]", runtime);
        Assert.Contains("exit_nodes = [\"node-a\"]", runtime);
        Assert.Contains("credential_file = \"/tmp/cred\"", runtime);
        Assert.DoesNotContain("[secure_mode]", runtime);

        config.Dhcp = false;
        var staticIp = NetworkConfigToml.Write(config, includeInstanceName: false);
        Assert.Contains("dhcp = false", staticIp);
        Assert.Contains("ipv4 = \"10.0.0.2/24\"", staticIp);
    }

    [Fact]
    public void Write_HandlesNullCollectionsAndNullEntries()
    {
        var config = new NetworkConfig
        {
            InstanceName = "ET-12345678",
            DisplayName = "Nulls",
            Hostname = null!,
            NetworkName = null!,
            NetworkSecret = null!,
            Servers = new List<ServerPeer> { null!, new ServerPeer { Uri = null! } },
            ProxyNetworks = new List<ProxyNetwork>
            {
                null!,
                new ProxyNetwork { Cidr = null!, Allow = null! },
            },
            ListenAddresses = null!,
            CustomRoutes = null!,
            ExitNodes = null!,
            ForeignNetworkWhitelist = null!,
            EnableForeignNetworkWhitelist = true,
            DevName = null!,
            CredentialFile = null!,
            EncryptionAlgorithm = null!,
            DefaultProtocol = null!,
        };

        var toml = NetworkConfigToml.Write(config, includeInstanceName: true);

        Assert.Contains("[[peer]]", toml);
        Assert.Contains("uri = \"\"", toml);
        Assert.Contains("[[proxy_network]]", toml);
        Assert.Contains("cidr = \"\"", toml);
        Assert.Contains("network_name = \"default\"", toml);
        Assert.DoesNotContain("listeners", toml);
        Assert.DoesNotContain("foreign_network_whitelist = [", toml);
        Assert.DoesNotContain("encryption_algorithm", toml);
        Assert.DoesNotContain("default_protocol", toml);
    }

    [Fact]
    public void Write_Omits_Empty_Collections_And_Default_Allow_List()
    {
        var config = new NetworkConfig
        {
            Hostname = "h",
            ProxyNetworks = { new ProxyNetwork { Cidr = "192.168.1.0/24" } },
        };

        var toml = NetworkConfigToml.Write(config, includeInstanceName: false);

        Assert.DoesNotContain("listeners", toml);
        Assert.DoesNotContain("exit_nodes", toml);
        Assert.DoesNotContain("routes", toml);
        Assert.DoesNotContain("credential_file", toml);
        Assert.DoesNotContain("allow", toml);
        Assert.Contains("network_name = \"default\"", toml);
        Assert.DoesNotContain("network_secret", toml);
    }

    [Fact]
    public void Read_RoundTrips_Written_Config()
    {
        var original = new NetworkConfig
        {
            InstanceName = "ignored",
            DisplayName = "ignored",
            Hostname = "host-1",
            NetworkName = "net-1",
            NetworkSecret = "secret-1",
            Dhcp = false,
            Ipv4 = "10.0.0.2/24",
            LatencyFirst = true,
            PrivateMode = false,
            Servers =
            {
                new ServerPeer { Uri = "tcp://1.2.3.4:11010", PublicKey = "peer-key" },
                new ServerPeer { Uri = "udp://5.6.7.8:11010" },
            },
            EnableEncryption = false,
            EncryptionAlgorithm = "chacha20-poly1305",
            NoTun = true,
            Mtu = 1300,
            ListenAddresses = { "tcp://0.0.0.0:11010", "udp://0.0.0.0:11010" },
            ProxyNetworks =
            {
                new ProxyNetwork
                {
                    Cidr = "192.168.1.0/24",
                    MappedCidr = "10.1.0.0/24",
                    Allow = new List<string> { "tcp", "udp" },
                },
            },
            CustomRoutes = { "172.16.0.0/16", "172.17.0.0/16" },
            EnableKcpProxy = true,
            DisableKcpInput = true,
            EnableQuicProxy = true,
            DisableQuicInput = true,
            DisableRelayKcp = true,
            DisableRelayQuic = true,
            EnableRelayForeignNetworkKcp = true,
            EnableRelayForeignNetworkQuic = true,
            DisableUdpHolePunching = true,
            DisableTcpHolePunching = true,
            DisableUpnp = true,
            NeedP2p = true,
            LazyP2p = true,
            P2pOnly = true,
            DisableP2p = true,
            DisableSymHolePunching = true,
            RelayAllPeerRpc = true,
            BindDevice = false,
            MultiThread = false,
            UseSmoltcp = true,
            EnableIpv6 = false,
            DevName = "utun9",
            EnableExitNode = true,
            SystemForwarding = true,
            AcceptDns = true,
            DefaultProtocol = "udp",
            ExitNodes = { "exit-node" },
            EnableForeignNetworkWhitelist = true,
            ForeignNetworkWhitelist = { "10.0.0.0/8" },
            SecureModeEnabled = true,
            LocalPrivateKey = Convert.ToBase64String(new byte[32]),
            CredentialFile = "/etc/easytier/cred.toml",
        };

        var toml = NetworkConfigToml.Write(original, includeInstanceName: false);
        var read = NetworkConfigToml.Read(toml, "ET-abcdef01", "My Config");

        Assert.Equal("ET-abcdef01", read.InstanceName);
        Assert.Equal("My Config", read.DisplayName);
        Assert.Equal(original.Hostname, read.Hostname);
        Assert.Equal(original.NetworkName, read.NetworkName);
        Assert.Equal(original.NetworkSecret, read.NetworkSecret);
        Assert.Equal(original.Dhcp, read.Dhcp);
        Assert.Equal(original.Ipv4, read.Ipv4);
        Assert.Equal(original.LatencyFirst, read.LatencyFirst);
        Assert.Equal(original.PrivateMode, read.PrivateMode);
        Assert.Equal(2, read.Servers.Count);
        Assert.Equal("tcp://1.2.3.4:11010", read.Servers[0].Uri);
        Assert.Equal("peer-key", read.Servers[0].PublicKey);
        Assert.Equal("udp://5.6.7.8:11010", read.Servers[1].Uri);
        Assert.Null(read.Servers[1].PublicKey);
        Assert.Equal(original.EnableEncryption, read.EnableEncryption);
        Assert.Equal(original.EncryptionAlgorithm, read.EncryptionAlgorithm);
        Assert.Equal(original.NoTun, read.NoTun);
        Assert.Equal(original.Mtu, read.Mtu);
        Assert.Equal(original.ListenAddresses, read.ListenAddresses);
        Assert.Single(read.ProxyNetworks);
        Assert.Equal("192.168.1.0/24", read.ProxyNetworks[0].Cidr);
        Assert.Equal("10.1.0.0/24", read.ProxyNetworks[0].MappedCidr);
        Assert.Equal(new[] { "tcp", "udp" }, read.ProxyNetworks[0].Allow);
        Assert.Equal(original.CustomRoutes, read.CustomRoutes);
        Assert.Equal(original.EnableKcpProxy, read.EnableKcpProxy);
        Assert.Equal(original.DisableKcpInput, read.DisableKcpInput);
        Assert.Equal(original.EnableQuicProxy, read.EnableQuicProxy);
        Assert.Equal(original.DisableQuicInput, read.DisableQuicInput);
        Assert.Equal(original.DisableRelayKcp, read.DisableRelayKcp);
        Assert.Equal(original.DisableRelayQuic, read.DisableRelayQuic);
        Assert.Equal(original.EnableRelayForeignNetworkKcp, read.EnableRelayForeignNetworkKcp);
        Assert.Equal(original.EnableRelayForeignNetworkQuic, read.EnableRelayForeignNetworkQuic);
        Assert.Equal(original.DisableUdpHolePunching, read.DisableUdpHolePunching);
        Assert.Equal(original.DisableTcpHolePunching, read.DisableTcpHolePunching);
        Assert.Equal(original.DisableUpnp, read.DisableUpnp);
        Assert.Equal(original.NeedP2p, read.NeedP2p);
        Assert.Equal(original.LazyP2p, read.LazyP2p);
        Assert.Equal(original.P2pOnly, read.P2pOnly);
        Assert.Equal(original.DisableP2p, read.DisableP2p);
        Assert.Equal(original.DisableSymHolePunching, read.DisableSymHolePunching);
        Assert.Equal(original.RelayAllPeerRpc, read.RelayAllPeerRpc);
        Assert.Equal(original.BindDevice, read.BindDevice);
        Assert.Equal(original.MultiThread, read.MultiThread);
        Assert.Equal(original.UseSmoltcp, read.UseSmoltcp);
        Assert.Equal(original.EnableIpv6, read.EnableIpv6);
        Assert.Equal(original.DevName, read.DevName);
        Assert.Equal(original.EnableExitNode, read.EnableExitNode);
        Assert.Equal(original.SystemForwarding, read.SystemForwarding);
        Assert.Equal(original.AcceptDns, read.AcceptDns);
        Assert.Equal(original.DefaultProtocol, read.DefaultProtocol);
        Assert.Equal(original.ExitNodes, read.ExitNodes);
        Assert.Equal(original.EnableForeignNetworkWhitelist, read.EnableForeignNetworkWhitelist);
        Assert.Equal(original.ForeignNetworkWhitelist, read.ForeignNetworkWhitelist);
        Assert.Equal(original.SecureModeEnabled, read.SecureModeEnabled);
        Assert.Equal(original.LocalPrivateKey, read.LocalPrivateKey);
        Assert.Equal(original.CredentialFile, read.CredentialFile);
    }

    [Fact]
    public void Read_Applies_Defaults_For_Missing_Fields()
    {
        var read = NetworkConfigToml.Read("hostname = \"only-host\"\n", "ET-1", "Display");

        var defaults = new NetworkConfig();
        Assert.Equal("ET-1", read.InstanceName);
        Assert.Equal("Display", read.DisplayName);
        Assert.Equal("only-host", read.Hostname);
        Assert.Equal(defaults.Dhcp, read.Dhcp);
        Assert.Equal(defaults.EnableEncryption, read.EnableEncryption);
        Assert.Equal(defaults.EncryptionAlgorithm, read.EncryptionAlgorithm);
        Assert.Equal(defaults.Mtu, read.Mtu);
        Assert.Equal(defaults.PrivateMode, read.PrivateMode);
        Assert.Equal(defaults.BindDevice, read.BindDevice);
        Assert.Equal(defaults.MultiThread, read.MultiThread);
        Assert.Equal(defaults.EnableIpv6, read.EnableIpv6);
        Assert.Equal(defaults.DefaultProtocol, read.DefaultProtocol);
        Assert.Equal(defaults.NetworkName, read.NetworkName);
        Assert.Empty(read.Servers);
        Assert.Empty(read.ProxyNetworks);
    }

    [Fact]
    public void Read_Invalid_Toml_Throws_ValidationFailed()
    {
        var ex = Assert.Throws<DomainException>(() => NetworkConfigToml.Read("dhcp = [broken", "ET-1", "Display"));
        Assert.Equal("validation_failed", ex.Code);
    }

    [Fact]
    public void Read_Invalid_Field_Shape_Throws_ValidationFailed()
    {
        var ex = Assert.Throws<DomainException>(() => NetworkConfigToml.Read("dhcp = \"yes\"", "ET-1", "Display"));
        Assert.Equal("validation_failed", ex.Code);
    }

    [Fact]
    public void Write_SecureMode_Adds_Derived_PublicKey_When_PrivateKey_Provided()
    {
        var privateBytes = Convert.FromHexString("77076d0a7318a57d3c16c17251b26645df4c2f87ebc0992ab177fba51db92c2a");
        var privateBase64 = Convert.ToBase64String(privateBytes);
        var expectedPublicBase64 = Convert.ToBase64String(
            Convert.FromHexString("8520f0098930a754748b7ddcb43ef75a0dbf3a0d26381af4eba4a98eaa9b4e6a"));

        var config = new NetworkConfig
        {
            Hostname = "h",
            SecureModeEnabled = true,
            LocalPrivateKey = privateBase64,
        };

        var toml = NetworkConfigToml.Write(config, includeInstanceName: false);

        Assert.Contains("[secure_mode]", toml);
        Assert.Contains("enabled = true", toml);
        Assert.Contains($"local_private_key = \"{privateBase64}\"", toml);
        Assert.Contains($"local_public_key = \"{expectedPublicBase64}\"", toml);
    }

    [Fact]
    public void Write_SecureMode_Generates_KeyPair_When_PrivateKey_Empty()
    {
        var config = new NetworkConfig
        {
            Hostname = "h",
            SecureModeEnabled = true,
            LocalPrivateKey = "",
        };

        var toml = NetworkConfigToml.Write(config, includeInstanceName: false);
        var read = NetworkConfigToml.Read(toml, "ET-1", "Display");

        Assert.Contains("[secure_mode]", toml);
        Assert.False(string.IsNullOrEmpty(read.LocalPrivateKey));
        Assert.Equal(32, Convert.FromBase64String(read.LocalPrivateKey).Length);
        Assert.Contains($"local_public_key = \"{X25519.DerivePublicKeyBase64(read.LocalPrivateKey)}\"", toml);
        Assert.Equal("", config.LocalPrivateKey);
    }

    [Fact]
    public void Write_Read_RoundTrips_Newer_EasyTier_Options()
    {
        var original = new NetworkConfig
        {
            Hostname = "host",
            NetworkName = "my-net",
            NetworkSecret = "secret",
            DhcpV6 = true,
            DhcpV6Cidr = "fd12::/64",
            DataCompressAlgo = "Lzo",
            EnableUdpFec = true,
            EnableUdpFecKcp = true,
            EnableUdpFecQuic = true,
            StunServers = { "udp.example.com:3478" },
            TcpStunServers = { "tcp.example.com:3478" },
            StunServersV6 = { "v6.example.com:3478" },
            PortForwards =
            {
                new PortForwardRule
                {
                    BindAddr = "0.0.0.0:11011",
                    DstAddr = "192.168.94.33:11011",
                    Proto = "tcp",
                    Comment = "管理页面",
                },
                new PortForwardRule
                {
                    BindAddr = "0.0.0.0:5353",
                    DstAddr = "10.0.0.2:53",
                    Proto = "udp",
                },
            },
            AcceptDns = true,
            DnsDomain = "mesh.test.",
            DnsZones =
            {
                new DnsZone
                {
                    Origin = "mesh.test.",
                    Ttl = 60,
                    Records =
                    {
                        new DnsRecord { Name = "nas", Type = "A", Value = "10.0.0.8" },
                        new DnsRecord { Name = "info", Type = "TXT", Value = "\"local records\"" },
                        new DnsRecord { Name = "ttl-row", Type = "A", Ttl = 120, Value = "10.0.0.9" },
                    },
                },
                new DnsZone
                {
                    Origin = "example.test.",
                    Records = { new DnsRecord { Name = "@", Type = "MX", Value = "10 mail" } },
                },
            },
        };

        var toml = NetworkConfigToml.Write(original, includeInstanceName: false);

        Assert.Contains("dhcpv6 = \"fd12::/64\"", toml);
        Assert.Contains("stun_servers = [\"udp.example.com:3478\"]", toml);
        Assert.Contains("tcp_stun_servers = [\"tcp.example.com:3478\"]", toml);
        Assert.Contains("stun_servers_v6 = [\"v6.example.com:3478\"]", toml);
        Assert.Contains("[[port_forward]]", toml);
        Assert.Contains("bind_addr = \"0.0.0.0:11011\"", toml);
        Assert.Contains("dst_addr = \"192.168.94.33:11011\"", toml);
        Assert.Contains("proto = \"tcp\"", toml);
        Assert.Contains("comment = \"管理页面\"", toml);
        Assert.Contains("[dns]", toml);
        Assert.Contains("domain = \"mesh.test.\"", toml);
        Assert.Contains("[[dns.zone]]", toml);
        Assert.Contains("origin = \"mesh.test.\"", toml);
        Assert.Contains("ttl = 60", toml);
        Assert.Contains("records = [{ name = \"nas\", type = \"A\", value = \"10.0.0.8\" }", toml);
        Assert.Contains("type = \"TXT\", value = \"\\\"local records\\\"\"", toml);
        Assert.Contains("ttl = 120", toml);
        Assert.Contains("data_compress_algo = \"Lzo\"", toml);
        Assert.Contains("enable_udp_fec = true", toml);
        Assert.Contains("enable_udp_fec_kcp = true", toml);
        Assert.Contains("enable_udp_fec_quic = true", toml);

        var read = NetworkConfigToml.Read(toml, "ET-1", "Display");

        Assert.True(read.DhcpV6);
        Assert.Equal("fd12::/64", read.DhcpV6Cidr);
        Assert.Equal("Lzo", read.DataCompressAlgo);
        Assert.True(read.EnableUdpFec);
        Assert.True(read.EnableUdpFecKcp);
        Assert.True(read.EnableUdpFecQuic);
        Assert.Equal(original.StunServers, read.StunServers);
        Assert.Equal(original.TcpStunServers, read.TcpStunServers);
        Assert.Equal(original.StunServersV6, read.StunServersV6);
        Assert.Equal(2, read.PortForwards.Count);
        Assert.Equal("0.0.0.0:11011", read.PortForwards[0].BindAddr);
        Assert.Equal("192.168.94.33:11011", read.PortForwards[0].DstAddr);
        Assert.Equal("tcp", read.PortForwards[0].Proto);
        Assert.Equal("管理页面", read.PortForwards[0].Comment);
        Assert.Equal("udp", read.PortForwards[1].Proto);
        Assert.Null(read.PortForwards[1].Comment);
        Assert.True(read.AcceptDns);
        Assert.Equal("mesh.test.", read.DnsDomain);
        Assert.Equal(2, read.DnsZones.Count);
        Assert.Equal("mesh.test.", read.DnsZones[0].Origin);
        Assert.Equal(60, read.DnsZones[0].Ttl);
        Assert.Equal(3, read.DnsZones[0].Records.Count);
        Assert.Equal("nas", read.DnsZones[0].Records[0].Name);
        Assert.Equal("A", read.DnsZones[0].Records[0].Type);
        Assert.Equal("10.0.0.8", read.DnsZones[0].Records[0].Value);
        Assert.Null(read.DnsZones[0].Records[0].Ttl);
        Assert.Equal("\"local records\"", read.DnsZones[0].Records[1].Value);
        Assert.Equal(120, read.DnsZones[0].Records[2].Ttl);
        Assert.Null(read.DnsZones[1].Ttl);
        Assert.Equal("@", read.DnsZones[1].Records[0].Name);
        Assert.Equal("10 mail", read.DnsZones[1].Records[0].Value);
    }

    [Fact]
    public void Write_Read_DhcpV6_Boolean_And_Default_Omission()
    {
        var enabled = new NetworkConfig { Hostname = "h", DhcpV6 = true };
        var enabledToml = NetworkConfigToml.Write(enabled, includeInstanceName: false);
        Assert.Contains("dhcpv6 = true", enabledToml);
        var readEnabled = NetworkConfigToml.Read(enabledToml, "ET-1", "Display");
        Assert.True(readEnabled.DhcpV6);
        Assert.Equal("", readEnabled.DhcpV6Cidr);

        var disabled = new NetworkConfig { Hostname = "h", DhcpV6 = false };
        var disabledToml = NetworkConfigToml.Write(disabled, includeInstanceName: false);
        Assert.DoesNotContain("dhcpv6", disabledToml);
        var readDisabled = NetworkConfigToml.Read("dhcpv6 = false\n", "ET-1", "Display");
        Assert.False(readDisabled.DhcpV6);
        Assert.Equal("", readDisabled.DhcpV6Cidr);
    }

    [Fact]
    public void Write_Escapes_Strings_And_RoundTrips_Them()
    {
        var config = new NetworkConfig
        {
            Hostname = "host\"with\\slash\nnewline",
            NetworkName = "net\"x",
        };

        var toml = NetworkConfigToml.Write(config, includeInstanceName: false);
        var read = NetworkConfigToml.Read(toml, "ET-1", "Display");

        Assert.Contains("host\\\"with\\\\slash\\nnewline", toml);
        Assert.Equal(config.Hostname, read.Hostname);
        Assert.Equal(config.NetworkName, read.NetworkName);
    }
}
