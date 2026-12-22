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
