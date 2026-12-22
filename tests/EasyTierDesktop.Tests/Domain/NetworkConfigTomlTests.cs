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

        Assert.False(config.EnableKcpProxy);
        Assert.False(config.DisableKcpInput);
        Assert.False(config.EnableQuicProxy);
        Assert.False(config.DisableQuicInput);
        Assert.False(config.DisableRelayKcp);
        Assert.False(config.DisableRelayQuic);
        Assert.False(config.EnableRelayForeignNetworkKcp);
        Assert.False(config.EnableRelayForeignNetworkQuic);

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
