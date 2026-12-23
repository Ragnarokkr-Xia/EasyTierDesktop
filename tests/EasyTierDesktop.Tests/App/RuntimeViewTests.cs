using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AwA.Arc;
using AwAUI;
using AwAUI.Graphics;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Text.Testing;
using AwAUI.UI;
using EasyTierDesktop.App.Pages;
using EasyTierDesktop.App.Services;
using EasyTierDesktop.Contracts.Dto;
using EasyTierDesktop.Tests.Fakes;
using Xunit;

namespace EasyTierDesktop.Tests.App;

public class RuntimeViewTests
{
    private sealed partial class HostRoot : Component
    {
        public Func<Node>? Render { get; set; }

        protected override Node Build() => Render?.Invoke() ?? new Fragment();
    }

    private sealed class HeadlessHost : IDisposable
    {
        private TimeSpan _inputTime;

        public UIRoot Root { get; }

        public ManualUIClock Clock { get; }

        public HeadlessHost(float width = 1200f, float height = 900f)
        {
            ArcControls.Register();
            ArcTheme.Register();
            ArcThemeManager.Apply(ArcThemeState.Default);

            var pipeline = new RenderPipeline(new TestTextEngine())
            {
                IncludeAppStyleSheets = true,
            };
            pipeline.SetViewport(new Size(width, height), 1f);

            Clock = new ManualUIClock();
            Root = new UIRoot
            {
                Pipeline = pipeline,
                Clock = Clock,
            };
            ArcTheme.Attach(Root);
        }

        public void Mount(Func<Node> render)
        {
            Root.Mount(new HostRoot { Render = render });
            Frame();
        }

        public void Frame()
        {
            for (var i = 0; i < 20; i++)
            {
                Root.RunFrame();
                if (!Root.NeedsFrame)
                {
                    return;
                }
            }
        }

        public List<Element> FindAll(Func<Element, bool> predicate)
        {
            var result = new List<Element>();
            var stack = new Stack<Element>();
            stack.Push(Root.RootElement);
            while (stack.Count > 0)
            {
                var element = stack.Pop();
                if (predicate(element))
                {
                    result.Add(element);
                }

                for (var i = element.Children.Count - 1; i >= 0; i--)
                {
                    stack.Push(element.Children[i]);
                }
            }

            return result;
        }

        public void Click(Element element)
        {
            var center = element.GetBoundingClientRect().Center;
            DispatchPointer(RawPointerEventType.Move, center, PointerButtons.None, PointerButtons.None);
            DispatchPointer(RawPointerEventType.Down, center, PointerButtons.Left, PointerButtons.Left);
            DispatchPointer(RawPointerEventType.Up, center, PointerButtons.Left, PointerButtons.None);
            Frame();
        }

        public void Dispose()
        {
            Root.Unmount();
        }

        private void DispatchPointer(
            RawPointerEventType type,
            Point point,
            PointerButtons changed,
            PointerButtons buttons)
        {
            _inputTime += TimeSpan.FromMilliseconds(16);
            Root.Input.DispatchPointer(new RawPointerEvent(
                type,
                PointerType.Mouse,
                1,
                point,
                changed,
                buttons,
                KeyModifiers.None,
                _inputTime));
        }
    }

    private static RuntimeSnapshot BuildSnapshot()
    {
        return new RuntimeSnapshot
        {
            InstanceName = "ET-1",
            State = RunState.Running,
            Listeners = ["tcp://0.0.0.0:11010"],
            ProxyCidrs = ["192.168.10.0/24"],
            Nodes =
            [
                new NodeInfo
                {
                    PeerId = "1001",
                    Hostname = "local-host",
                    Ip = "192.168.1.1",
                    ConnectionType = NodeConnectionType.Local,
                    LatencyMs = 0,
                    Protocol = "TCP",
                    IsLocal = true,
                    Version = "2.7.2",
                    Ipv6 = "fd00::1",
                    PublicIpv6 = "2001:db8::2",
                    PublicIpv6Prefix = "2001:db8::/64",
                    ProxyCidrs = ["192.168.10.0/24"],
                    StunInfo = new NodeStunInfo
                    {
                        UdpNatType = "FullCone",
                        PublicIps = ["203.0.113.5"],
                        MinPort = 11010,
                        MaxPort = 12000,
                    },
                },
                new NodeInfo
                {
                    PeerId = "1002",
                    Hostname = "p2p-host",
                    Ip = "192.168.1.2",
                    ConnectionType = NodeConnectionType.P2P,
                    LatencyMs = 45,
                    Protocol = "TCP,UDP",
                    IsLocal = false,
                    Version = "2.7.1",
                    Ipv6 = "fd00::2",
                    PublicIpv6 = "2001:db8::3",
                    PublicIpv6Prefix = "2001:db8::/64",
                    NextHopPeerId = "1001",
                    NextHopName = "local-host",
                    Cost = 2,
                    PathLatencyMs = 35,
                    ProxyCidrs = ["10.30.0.0/16"],
                    FeatureFlags = new NodeFeatureFlags
                    {
                        IsCredentialPeer = true,
                        NeedP2p = true,
                        QuicInput = true,
                        OverlayOwnerPeerId = "1001",
                    },
                    StunInfo = new NodeStunInfo
                    {
                        UdpNatType = "Symmetric",
                        TcpNatType = "PortRestricted",
                        PublicIps = ["198.51.100.9"],
                        MinPort = 40000,
                        MaxPort = 40010,
                    },
                    Conns =
                    [
                        new NodeConnectionInfo
                        {
                            TunnelType = "TCP",
                            LocalAddr = "tcp://10.0.0.1:11010",
                            RemoteAddr = "tcp://10.0.0.2:11010",
                            ResolvedRemoteAddr = "tcp://203.0.113.2:11010",
                            LatencyUs = 45500,
                            LossRate = 0.0125,
                            RxBytes = 2048,
                            TxBytes = 1048576,
                            RxPackets = 12,
                            TxPackets = 34,
                            IsClosed = true,
                            Fec = new NodeFecStats
                            {
                                Active = true,
                                TxRepairs = 2,
                                RxRepairs = 3,
                                Recovered = 4,
                            },
                        },
                        new NodeConnectionInfo
                        {
                            TunnelType = "UDP",
                            RemoteAddr = "udp://10.0.0.2:11010",
                            LatencyUs = 70000,
                        },
                    ],
                },
                new NodeInfo
                {
                    PeerId = "1003",
                    Hostname = "relay-host",
                    Ip = "192.168.1.3",
                    ConnectionType = NodeConnectionType.Relay,
                    LatencyMs = 230,
                    Protocol = "",
                    IsLocal = false,
                    NextHopPeerId = "9999",
                    NextHopName = "",
                    PathLatencyMs = 230,
                    Cost = 5,
                },
            ],
        };
    }

    private static async Task<(FakeBackendClient Fake, AppStore Store)> CreateStoreAsync()
    {
        var fake = new FakeBackendClient();
        var store = new AppStore(fake);
        store.Settings.Value = new AppSettings { Language = "en" };
        store.SelectedInstance.Value = "ET-1";
        store.SelectedRunState.Value = RunState.Running;
        store.SelectedIsRemote.Value = false;
        store.Runtime.Value = BuildSnapshot();
        await Task.CompletedTask;
        return (fake, store);
    }

    [Fact]
    public async Task RuntimeView_SectionsAreCollapsible_AndOrderedNodesProxyListeners()
    {
        var (_, store) = await CreateStoreAsync();
        await using var _ = store;
        using var host = new HeadlessHost();
        host.Mount(() => new RuntimeView { Store = store });

        var toggles = host.FindAll(element =>
            (element.GetAttribute("class") ?? "").Contains("runtime-section-toggle", StringComparison.Ordinal));
        Assert.Equal(3, toggles.Count);
        Assert.Contains("Nodes (3)", toggles[0].TextContent);
        Assert.Contains("Proxy CIDRs (1)", toggles[1].TextContent);
        Assert.Contains("Listeners (1)", toggles[2].TextContent);

        static bool HasClass(Element element, string name) =>
            (element.GetAttribute("class") ?? "")
                .Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Contains(name, StringComparer.Ordinal);

        Assert.Single(host.FindAll(element => HasClass(element, "nodes-table")));
        host.Click(toggles[0]);
        Assert.Empty(host.FindAll(element => HasClass(element, "nodes-table")));
        host.Click(toggles[0]);
        Assert.Single(host.FindAll(element => HasClass(element, "nodes-table")));

        Assert.Equal(2, host.FindAll(element => HasClass(element, "listener-row")).Count);
        host.Click(toggles[2]);
        Assert.Single(host.FindAll(element => HasClass(element, "listener-row")));
        host.Click(toggles[2]);
        Assert.Equal(2, host.FindAll(element => HasClass(element, "listener-row")).Count);
    }

    [Fact]
    public async Task RuntimeView_HeaderAndRowSummary_AlignColumns()
    {
        var (_, store) = await CreateStoreAsync();
        await using var _ = store;
        using var host = new HeadlessHost();
        host.Mount(() => new RuntimeView { Store = store });

        var headerLabels = host.FindAll(element =>
            (element.GetAttribute("class") ?? "").Contains("nodes-col-label", StringComparison.Ordinal));
        var rowGrid = host.FindAll(element =>
            (element.GetAttribute("class") ?? "").Contains("node-summary-grid", StringComparison.Ordinal))[0];
        var cells = rowGrid.Children;

        Assert.Equal(6, headerLabels.Count);
        Assert.Equal(7, cells.Count);

        for (var i = 0; i < headerLabels.Count; i++)
        {
            var header = headerLabels[i].GetBoundingClientRect();
            var cell = cells[i + 1].GetBoundingClientRect();
            var centered = i is 1 or 2 or 3 or 5;
            if (centered)
            {
                Assert.True(
                    Math.Abs(header.Center.X - cell.Center.X) < 1.5f,
                    $"Column {i} misaligned: header={header.Center.X}, cell={cell.Center.X}");
            }
            else
            {
                Assert.True(
                    Math.Abs(header.X - cell.X) < 1.5f,
                    $"Column {i} misaligned: header={header.X}, cell={cell.X}");
            }
        }
    }

    [Fact]
    public async Task RuntimeView_ShowsCompactSummary_AndExpandsCollapsesNodeDetails()
    {
        var (_, store) = await CreateStoreAsync();
        await using var _ = store;
        using var host = new HeadlessHost();
        host.Mount(() => new RuntimeView { Store = store });

        var toggles = host.FindAll(element =>
            (element.GetAttribute("class") ?? "").Contains("node-row-toggle", StringComparison.Ordinal));
        Assert.Equal(3, toggles.Count);
        var allSummary = string.Join("\n", toggles.Select(element => element.TextContent));
        Assert.Contains("local-host", allSummary);
        Assert.Contains("192.168.1.1", allSummary);
        Assert.Contains("p2p-host", allSummary);
        Assert.Contains("192.168.1.2", allSummary);
        Assert.Contains("relay-host", allSummary);
        Assert.Contains("local-host", allSummary); // next hop resolution for 1002
        Assert.Contains("9999", allSummary); // fallback next hop peer id
        Assert.Contains("45 ms", allSummary);
        Assert.Contains("TCP,UDP", allSummary);
        Assert.Contains("2", allSummary); // connection count for p2p-host
        Assert.Empty(host.FindAll(element =>
            (element.GetAttribute("class") ?? "").Contains("node-row-detail", StringComparison.Ordinal)));

        var p2pToggle = Assert.Single(toggles, element => element.TextContent.Contains("p2p-host", StringComparison.Ordinal));
        host.Click(p2pToggle);

        var detail = Assert.Single(host.FindAll(element =>
            (element.GetAttribute("class") ?? "").Contains("node-row-detail", StringComparison.Ordinal)));
        var detailText = detail.TextContent;
        Assert.Contains("1002", detailText);
        Assert.Contains("2.7.1", detailText);
        Assert.Contains("192.168.1.2", detailText);
        Assert.Contains("fd00::2", detailText);
        Assert.Contains("2001:db8::3", detailText);
        Assert.Contains("2001:db8::/64", detailText);
        Assert.Contains("local-host", detailText);
        Assert.Contains("35 ms", detailText);
        Assert.Contains("Credential Peer", detailText);
        Assert.Contains("Need P2P", detailText);
        Assert.Contains("QUIC Input", detailText);
        Assert.Contains("Overlay Owner: 1001", detailText);
        Assert.Contains("10.30.0.0/16", detailText);
        Assert.Contains("TCP", detailText);
        Assert.Contains("tcp://10.0.0.1:11010", detailText);
        Assert.Contains("tcp://10.0.0.2:11010", detailText);
        Assert.Contains("tcp://203.0.113.2:11010", detailText);
        Assert.Contains("45.5 ms", detailText);
        Assert.Contains("1.25%", detailText);
        Assert.Contains("2 KB", detailText);
        Assert.Contains("1 MB", detailText);
        Assert.Contains("12", detailText);
        Assert.Contains("34", detailText);
        Assert.Contains("Closed", detailText);
        Assert.Contains("FEC", detailText);
        Assert.Contains("Active", detailText);
        Assert.Contains("Recovered", detailText);
        Assert.Contains("TX Repairs", detailText);
        Assert.Contains("RX Repairs", detailText);
        Assert.Contains("Symmetric", detailText);
        Assert.Contains("Port Restricted", detailText);
        Assert.Contains("198.51.100.9", detailText);
        Assert.Contains("40000-40010", detailText);

        var expandedToggles = host.FindAll(element =>
            (element.GetAttribute("class") ?? "").Contains("node-row-toggle", StringComparison.Ordinal));
        var p2pAgain = Assert.Single(expandedToggles, element => element.TextContent.Contains("p2p-host", StringComparison.Ordinal));
        host.Click(p2pAgain);
        Assert.Empty(host.FindAll(element =>
            (element.GetAttribute("class") ?? "").Contains("node-row-detail", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task RuntimeView_ExpandedRelayNode_ShowsNoDirectConnections()
    {
        var (_, store) = await CreateStoreAsync();
        await using var _ = store;
        using var host = new HeadlessHost();
        host.Mount(() => new RuntimeView { Store = store });

        var relayToggle = Assert.Single(host.FindAll(element =>
                (element.GetAttribute("class") ?? "").Contains("node-row-toggle", StringComparison.Ordinal)),
            element => element.TextContent.Contains("relay-host", StringComparison.Ordinal));
        host.Click(relayToggle);

        var detail = Assert.Single(host.FindAll(element =>
            (element.GetAttribute("class") ?? "").Contains("node-row-detail", StringComparison.Ordinal)));
        Assert.Contains("No direct connections", detail.TextContent);
        Assert.Contains("9999", detail.TextContent);
        Assert.Contains("230 ms", detail.TextContent);
    }
}
