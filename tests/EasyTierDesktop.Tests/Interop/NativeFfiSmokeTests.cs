using System;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading.Tasks;
using EasyTierDesktop.Backend.Domain;
using EasyTierDesktop.Backend.Interop;
using EasyTierDesktop.Contracts.Dto;
using Xunit;

namespace EasyTierDesktop.Tests.Interop;

// xUnit 2.9.3 has no runtime Assert.Skip (SkipException.ForSkip is xUnit v3 only),
// so native availability is checked at discovery time to report real skips.
internal sealed class NativeFfiFactAttribute : FactAttribute
{
    public NativeFfiFactAttribute()
    {
        using var native = new NativeEasyTierFfi();
        if (!native.IsAvailable)
        {
            Skip = $"EasyTier FFI library is unavailable: {native.UnavailableReason}";
        }
    }
}

public class NativeFfiSmokeTests
{
    private static int ReserveHighPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    [NativeFfiFact]
    public async Task ListInstances_OnFreshManager_Is_Empty()
    {
        await using var runtime = new FfiRuntime();

        var instances = await runtime.ListInstancesAsync();

        Assert.Empty(instances);
    }

    [NativeFfiFact]
    public async Task ParseConfig_Invalid_Toml_Throws_FfiError()
    {
        await using var runtime = new FfiRuntime();

        var ex = await Assert.ThrowsAsync<DomainException>(
            () => runtime.ParseConfigAsync("this is not valid toml = ["));

        Assert.Equal(ErrorCodes.FfiError, ex.Code);
        Assert.False(string.IsNullOrWhiteSpace(ex.Message));
    }

    [NativeFfiFact]
    public async Task ParseConfig_Accepts_NewRuntimeOptions()
    {
        await using var runtime = new FfiRuntime();
        var config = new NetworkConfig
        {
            InstanceName = "ET-options-" + Guid.NewGuid().ToString("N")[..8],
            Hostname = "options-host",
            NetworkName = "options-net",
            NetworkSecret = "options-secret",
            Dhcp = true,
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
                    BindAddr = "127.0.0.1:18080",
                    DstAddr = "10.0.0.2:80",
                    Proto = "tcp",
                    Comment = "web",
                },
            },
            AcceptDns = true,
            DnsDomain = "et.net.",
            DnsZones =
            {
                new DnsZone
                {
                    Origin = "et.net.",
                    Ttl = 60,
                    Records =
                    {
                        new DnsRecord { Name = "nas", Type = "A", Value = "10.0.0.8" },
                        new DnsRecord { Name = "nas", Type = "AAAA", Value = "fd00::8" },
                        new DnsRecord { Name = "files", Type = "CNAME", Value = "nas" },
                        new DnsRecord { Name = "info", Type = "TXT", Value = "\"local\"" },
                        new DnsRecord { Name = "@", Type = "MX", Value = "10 mail" },
                    },
                },
            },
        };

        var toml = NetworkConfigToml.Write(config, includeInstanceName: true);

        await runtime.ParseConfigAsync(toml);
    }

    [NativeFfiFact]
    public async Task Run_NoTun_Instance_Then_Collect_Then_Delete()
    {
        await using var runtime = new FfiRuntime();

        var id = Guid.NewGuid().ToString("N");
        var instanceName = "ET-Smoke-" + id[..12];
        var networkName = "et-smoke-net-" + id[..12];
        var port = ReserveHighPort();
        var config = new NetworkConfig
        {
            InstanceName = instanceName,
            DisplayName = "Smoke Test",
            Hostname = "smoke-" + id[..12],
            NetworkName = networkName,
            NetworkSecret = "secret-" + id[..12],
            NoTun = true,
            Dhcp = true,
            ListenAddresses = { $"tcp://127.0.0.1:{port}" },
        };
        var toml = NetworkConfigToml.Write(config, includeInstanceName: true);

        try
        {
            await runtime.RunNetworkInstanceAsync(toml);

            FfiInstanceInfo? found = null;
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
            while (DateTime.UtcNow < deadline)
            {
                var infos = await runtime.CollectNetworkInfosAsync();
                found = infos.FirstOrDefault(i => i.Name == instanceName);
                if (found is not null)
                {
                    break;
                }

                await Task.Delay(100);
            }

            Assert.NotNull(found);
            Assert.False(string.IsNullOrWhiteSpace(found!.Json));
            using (var doc = JsonDocument.Parse(found.Json))
            {
                Assert.Equal(JsonValueKind.Object, doc.RootElement.ValueKind);
            }

            var listed = await runtime.ListInstancesAsync();
            Assert.Contains(listed, item => item.Name == instanceName && !string.IsNullOrWhiteSpace(item.Id));
        }
        finally
        {
            await runtime.DeleteNetworkInstancesAsync(new[] { instanceName });
        }

        var afterDelete = await runtime.CollectNetworkInfosAsync();
        Assert.DoesNotContain(afterDelete, i => i.Name == instanceName);
        var listedAfterDelete = await runtime.ListInstancesAsync();
        Assert.DoesNotContain(listedAfterDelete, i => i.Name == instanceName);
    }

    [NativeFfiFact]
    public async Task ConfigServer_Start_UnreachableUrl_IsNotConnected_Then_Stop()
    {
        await using var runtime = new FfiRuntime();

        var machineId = Guid.NewGuid().ToString();
        var hostname = "smoke-host-" + Guid.NewGuid().ToString("N")[..8];

        await runtime.StartConfigServerClientAsync(
            "udp://127.0.0.1:59999/test",
            hostname,
            machineId,
            secureMode: false);
        try
        {
            Assert.False(await runtime.IsConfigServerClientConnectedAsync());
        }
        finally
        {
            await runtime.StopConfigServerClientAsync();
        }
    }
}
