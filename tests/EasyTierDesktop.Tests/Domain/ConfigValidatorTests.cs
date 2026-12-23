using EasyTierDesktop.Backend.Domain;
using EasyTierDesktop.Contracts.Dto;
using Xunit;

namespace EasyTierDesktop.Tests.Domain;

public class ConfigValidatorTests
{
    private static NetworkConfig ValidConfig() => new()
    {
        InstanceName = "ET-12345678",
        DisplayName = "My Config",
        Servers = { new ServerPeer { Uri = "tcp://1.2.3.4:11010" } },
        ProxyNetworks =
        {
            new ProxyNetwork
            {
                Cidr = "192.168.1.0/24",
                Allow = new List<string> { "tcp", "udp", "icmp" },
            },
        },
    };

    [Fact]
    public void Validate_Returns_Empty_For_Valid_Config()
    {
        var errors = ConfigValidator.Validate(ValidConfig());
        Assert.Empty(errors);
    }

    [Fact]
    public void Validate_Rejects_Duplicate_Server_Uri()
    {
        var config = ValidConfig();
        config.Servers.Add(new ServerPeer { Uri = "tcp://1.2.3.4:11010" });

        var errors = ConfigValidator.Validate(config);

        Assert.Contains(errors, e => e.Contains("Duplicate server URI", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Validate_Rejects_Duplicate_Proxy_Cidr()
    {
        var config = ValidConfig();
        config.ProxyNetworks.Add(new ProxyNetwork { Cidr = "192.168.1.0/24" });

        var errors = ConfigValidator.Validate(config);

        Assert.Contains(errors, e => e.Contains("Duplicate proxy network CIDR", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Validate_Rejects_Empty_Proxy_Cidr()
    {
        var config = ValidConfig();
        config.ProxyNetworks.Add(new ProxyNetwork { Cidr = "   " });

        var errors = ConfigValidator.Validate(config);

        Assert.Contains(errors, e => e.Contains("Proxy network CIDR is required", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Validate_Rejects_Empty_Allow_List()
    {
        var config = ValidConfig();
        config.ProxyNetworks[0].Allow.Clear();

        var errors = ConfigValidator.Validate(config);

        Assert.Contains(errors, e => e.Contains("allow list", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Validate_Rejects_Invalid_Protocol()
    {
        var config = ValidConfig();
        config.ProxyNetworks[0].Allow.Add("http");

        var errors = ConfigValidator.Validate(config);

        Assert.Contains(errors, e => e.Contains("Unsupported proxy protocol", StringComparison.OrdinalIgnoreCase)
            && e.Contains("http", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_Rejects_Empty_Display_Name()
    {
        var config = ValidConfig();
        config.DisplayName = "  ";

        var errors = ConfigValidator.Validate(config);

        Assert.Contains(errors, e => e.Contains("Display name is required", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Validate_Rejects_Empty_Instance_Name()
    {
        var config = ValidConfig();
        config.InstanceName = "";

        var errors = ConfigValidator.Validate(config);

        Assert.Contains(errors, e => e.Contains("Instance name is required", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Validate_Allows_All_Supported_Protocols()
    {
        var config = ValidConfig();
        config.ProxyNetworks[0].Allow = new List<string> { "tcp", "udp", "icmp" };

        Assert.Empty(ConfigValidator.Validate(config));
    }

    [Fact]
    public void Validate_Rejects_Unsupported_Compression_And_Invalid_PortForward()
    {
        var config = ValidConfig();
        config.DataCompressAlgo = "gzip";
        config.PortForwards = new List<PortForwardRule>
        {
            new() { BindAddr = "0.0.0.0:8080", DstAddr = "10.0.0.2:80", Proto = "http" },
            new() { BindAddr = "", DstAddr = "", Proto = "" },
        };

        var errors = ConfigValidator.Validate(config);

        Assert.Contains(errors, e => e.Contains("Unsupported compression algorithm", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(errors, e => e.Contains("Unsupported port forward protocol", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(errors, e => e.Contains("bind address is required", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(errors, e => e.Contains("destination address is required", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Validate_Rejects_Empty_Dns_Zone_Origin()
    {
        var config = ValidConfig();
        config.DnsZones.Add(new DnsZone { Origin = " " });

        var errors = ConfigValidator.Validate(config);

        Assert.Contains(errors, e => e.Contains("DNS zone origin is required", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Normalize_Preserves_New_EasyTier_Options()
    {
        var config = ValidConfig();
        config.DhcpV6 = true;
        config.DhcpV6Cidr = "fd12::/64";
        config.DataCompressAlgo = "lzo";
        config.EnableUdpFec = true;
        config.EnableUdpFecKcp = true;
        config.EnableUdpFecQuic = true;
        config.StunServers = new List<string> { "udp.example.com:3478" };
        config.TcpStunServers = new List<string> { "tcp.example.com:3478" };
        config.StunServersV6 = new List<string> { "v6.example.com:3478" };
        config.PortForwards = new List<PortForwardRule>
        {
            new() { BindAddr = " 0.0.0.0:8080 ", DstAddr = " 10.0.0.2:80 ", Proto = " UDP ", Comment = " web " },
        };
        config.DnsDomain = "mesh.test.";
        config.DnsZones = new List<DnsZone>
        {
            new()
            {
                Origin = " mesh.test. ",
                Ttl = 60,
                Records = new List<DnsRecord>
                {
                    new() { Name = " nas ", Type = "a", Ttl = 30, Value = "10.0.0.8" },
                },
            },
        };

        var normalized = NetworkConfigNormalizer.Normalize(config);

        Assert.True(normalized.DhcpV6);
        Assert.Equal("fd12::/64", normalized.DhcpV6Cidr);
        Assert.Equal("Lzo", normalized.DataCompressAlgo);
        Assert.True(normalized.EnableUdpFec);
        Assert.True(normalized.EnableUdpFecKcp);
        Assert.True(normalized.EnableUdpFecQuic);
        Assert.Equal(config.StunServers, normalized.StunServers);
        Assert.Equal(config.TcpStunServers, normalized.TcpStunServers);
        Assert.Equal(config.StunServersV6, normalized.StunServersV6);
        var forward = Assert.Single(normalized.PortForwards);
        Assert.Equal("0.0.0.0:8080", forward.BindAddr);
        Assert.Equal("10.0.0.2:80", forward.DstAddr);
        Assert.Equal("udp", forward.Proto);
        Assert.Equal("web", forward.Comment);
        Assert.Equal("mesh.test.", normalized.DnsDomain);
        var zone = Assert.Single(normalized.DnsZones);
        Assert.Equal("mesh.test.", zone.Origin);
        Assert.Equal(60, zone.Ttl);
        var record = Assert.Single(zone.Records);
        Assert.Equal("nas", record.Name);
        Assert.Equal("A", record.Type);
        Assert.Equal(30, record.Ttl);
        Assert.Equal("10.0.0.8", record.Value);
    }

    [Fact]
    public void Validate_HandlesNullCollectionsAndNullEntries()
    {
        var config = new NetworkConfig
        {
            InstanceName = "ET-12345678",
            DisplayName = "Name",
            Servers = null!,
            ProxyNetworks = null!,
        };
        Assert.Empty(ConfigValidator.Validate(config));

        config.Servers = new List<ServerPeer> { null!, new ServerPeer { Uri = null! } };
        config.ProxyNetworks = new List<ProxyNetwork>
        {
            null!,
            new ProxyNetwork { Cidr = "10.0.0.0/24", Allow = null! },
        };
        var errors = ConfigValidator.Validate(config);

        Assert.Contains(errors, e => e.Contains("allow list", StringComparison.OrdinalIgnoreCase));
        Assert.Single(ConfigValidator.Validate(null!));
    }
}
