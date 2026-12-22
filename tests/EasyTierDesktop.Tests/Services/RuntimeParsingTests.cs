using System;
using System.Linq;
using EasyTierDesktop.Backend.Domain;
using EasyTierDesktop.Contracts.Dto;
using Xunit;

namespace EasyTierDesktop.Tests.Services;

public class RuntimeParsingTests
{
    // Synthetic running info shaped like FFI collect_network_infos output.
    // 192.168.1.1 = 0xC0A80101 = 3232235777, .2 = 3232235778, etc.
    private const string SampleRunningInfo = """
        {
          "running": true,
          "error_msg": "",
          "my_node_info": {
            "peer_id": 1001,
            "hostname": "local-host",
            "virtual_ipv4": { "address": { "addr": 3232235777 } },
            "listeners": [
              { "url": "tcp://0.0.0.0:11010" },
              { "url": "udp://0.0.0.0:11010" }
            ]
          },
          "routes": [
            {
              "peer_id": 1001,
              "hostname": "local-host",
              "ipv4_addr": { "address": { "addr": 3232235777 } },
              "path_latency": 0,
              "proxy_cidrs": [ "192.168.10.0/24", "10.20.0.0/16" ],
              "feature_flag": { "is_public_server": false }
            },
            {
              "peer_id": 1002,
              "hostname": "p2p-host",
              "ipv4_addr": { "address": { "addr": 3232235778 } },
              "path_latency": 150,
              "proxy_cidrs": [ "10.30.0.0/16" ],
              "feature_flag": { "is_public_server": false }
            },
            {
              "peer_id": 1003,
              "hostname": "relay-host",
              "ipv4_addr": { "address": { "addr": 3232235779 } },
              "path_latency": 230,
              "feature_flag": { "is_public_server": false }
            },
            {
              "peer_id": 1004,
              "hostname": "server-host",
              "ipv4_addr": { "address": { "addr": 3232235780 } },
              "path_latency": 10,
              "feature_flag": { "is_public_server": true }
            }
          ],
          "peers": [
            {
              "peer_id": 1002,
              "conns": [
                {
                  "tunnel": { "tunnel_type": "tcp", "remote_addr": { "url": "tcp://10.0.0.2:11010" } },
                  "stats": { "latency_us": 45000 }
                },
                {
                  "tunnel": { "tunnel_type": "udp" },
                  "stats": { "latency_us": 70000 }
                }
              ]
            },
            {
              "peer_id": 1004,
              "conns": [
                {
                  "tunnel": { "tunnel_type": "udp" },
                  "stats": { "latency_us": 10000 }
                }
              ]
            }
          ],
          "events": [
            "{\"time\":\"2026-04-05T08:53:05\",\"event\":{\"ConnectError\":[\"udp://1.2.3.4:11010\",\"connection refused\"]}}",
            "{\"time\":\"2026-04-05T08:53:04\",\"event\":{\"Connecting\":\"udp://1.2.3.4:11010\"}}",
            "{\"time\":\"2026-04-05T08:53:03\",\"event\":{\"PeerConnAdded\":{\"peer_id\":1002,\"tunnel\":{\"tunnel_type\":\"tcp\",\"remote_addr\":{\"url\":\"tcp://10.0.0.2:11010\"}}}}}",
            "{\"time\":\"2026-04-05T08:53:02\",\"event\":{\"PeerAdded\":1002}}",
            "{\"time\":\"2026-04-05T08:53:01\",\"event\":{\"TunDeviceReady\":\"tun0\"}}",
            "{\"time\":\"2026-04-05T08:53:00\",\"event\":{\"SomeUnknownEvent\":{\"x\":1}}}"
          ]
        }
        """;

    [Fact]
    public void ParseNodes_Local_P2P_Relay_And_PublicServer()
    {
        var nodes = RuntimeParsing.ParseNodes(SampleRunningInfo, hideServerNodes: false);

        Assert.Equal(4, nodes.Count);

        var local = nodes[0];
        Assert.True(local.IsLocal);
        Assert.Equal("192.168.1.1", local.Ip);
        Assert.Equal("local-host", local.Hostname);
        Assert.Equal("TCP,UDP", local.Protocol);
        Assert.Equal(NodeConnectionType.Local, local.ConnectionType);
        Assert.Equal(0, local.LatencyMs);
        Assert.Equal(new[] { "192.168.10.0/24", "10.20.0.0/16" }, local.ProxyCidrs.ToArray());
        Assert.False(local.IsPublicServer);

        var p2p = nodes.Single(n => n.Hostname == "p2p-host");
        Assert.Equal("192.168.1.2", p2p.Ip);
        Assert.Equal(NodeConnectionType.P2P, p2p.ConnectionType);
        Assert.Equal(45, p2p.LatencyMs);
        Assert.Equal("TCP,UDP", p2p.Protocol);
        Assert.Equal(new[] { "10.30.0.0/16" }, p2p.ProxyCidrs.ToArray());
        Assert.False(p2p.IsLocal);
        Assert.False(p2p.IsPublicServer);

        var relay = nodes.Single(n => n.Hostname == "relay-host");
        Assert.Equal("192.168.1.3", relay.Ip);
        Assert.Equal(NodeConnectionType.Relay, relay.ConnectionType);
        Assert.Equal(230, relay.LatencyMs);
        Assert.Equal("", relay.Protocol);
        Assert.False(relay.IsLocal);

        var server = nodes.Single(n => n.Hostname == "server-host");
        Assert.Equal("192.168.1.4", server.Ip);
        Assert.Equal(NodeConnectionType.Server, server.ConnectionType);
        Assert.True(server.IsPublicServer);
        Assert.Equal(10, server.LatencyMs);
        Assert.Equal("UDP", server.Protocol);

        // Self route is skipped.
        Assert.DoesNotContain(nodes, n => n.IsLocal && n.Ip == "192.168.1.1" && n.ConnectionType != NodeConnectionType.Local);
        Assert.Single(nodes, n => n.IsLocal);
    }

    [Theory]
    [InlineData("""{"my_node_info":{"peer_id":1001,"hostname":"solo-host","virtual_ipv4":{"address":{"addr":3232235777}},"listeners":[{"url":"tcp://0.0.0.0:11010"}]},"routes":[]}""")]
    [InlineData("""{"my_node_info":{"peer_id":1001,"hostname":"solo-host","virtual_ipv4":{"address":{"addr":3232235777}},"listeners":[{"url":"tcp://0.0.0.0:11010"}]}}""")]
    public void ParseNodes_Local_Node_Present_When_Routes_Empty_Or_Missing(string json)
    {
        var nodes = RuntimeParsing.ParseNodes(json, hideServerNodes: false);

        var local = Assert.Single(nodes);
        Assert.True(local.IsLocal);
        Assert.Equal("solo-host", local.Hostname);
        Assert.Equal("192.168.1.1", local.Ip);
        Assert.Equal(NodeConnectionType.Local, local.ConnectionType);
        Assert.Equal("TCP", local.Protocol);
    }

    [Fact]
    public void ParseNodes_Self_Route_With_HighBit_PeerId_Is_Skipped()
    {
        // 0x8000000000000001 as an unsigned 64-bit peer ID (> long.MaxValue).
        const string json = """
            {
              "my_node_info": {
                "peer_id": 9223372036854775809,
                "hostname": "local-high",
                "virtual_ipv4": { "address": { "addr": 3232235777 } },
                "listeners": []
              },
              "routes": [
                { "peer_id": 9223372036854775809, "hostname": "local-high", "ipv4_addr": { "address": { "addr": 3232235777 } }, "path_latency": 0, "feature_flag": { "is_public_server": false } },
                { "peer_id": 1002, "hostname": "peer-host", "ipv4_addr": { "address": { "addr": 3232235778 } }, "path_latency": 20, "feature_flag": { "is_public_server": false } }
              ],
              "peers": []
            }
            """;

        var nodes = RuntimeParsing.ParseNodes(json, hideServerNodes: false);

        Assert.Equal(2, nodes.Count);
        Assert.Single(nodes, n => n.IsLocal);
        Assert.DoesNotContain(nodes, n => !n.IsLocal && n.Hostname == "local-high");
        var peer = Assert.Single(nodes, n => !n.IsLocal);
        Assert.Equal("peer-host", peer.Hostname);
        Assert.Equal(NodeConnectionType.Relay, peer.ConnectionType);
    }

    [Fact]
    public void ParseNodes_HideServerNodes_Removes_Public_Servers()
    {
        var nodes = RuntimeParsing.ParseNodes(SampleRunningInfo, hideServerNodes: true);

        Assert.Equal(3, nodes.Count);
        Assert.DoesNotContain(nodes, n => n.IsPublicServer);
        Assert.DoesNotContain(nodes, n => n.Hostname == "server-host");
        Assert.Contains(nodes, n => n.ConnectionType == NodeConnectionType.P2P);
        Assert.Contains(nodes, n => n.ConnectionType == NodeConnectionType.Relay);
    }

    [Fact]
    public void ParseLogs_Reverses_NewestFirst_And_Skips_Unknown_Events()
    {
        var logs = RuntimeParsing.ParseLogs(SampleRunningInfo);

        Assert.Equal(5, logs.Count);
        Assert.Equal(
            new[]
            {
                "2026-04-05T08:53:01",
                "2026-04-05T08:53:02",
                "2026-04-05T08:53:03",
                "2026-04-05T08:53:04",
                "2026-04-05T08:53:05",
            },
            logs.Select(l => l.Timestamp).ToArray());
        Assert.All(logs, l => Assert.False(string.IsNullOrWhiteSpace(l.Message)));
        Assert.Contains("tun0", logs[0].Message);
        Assert.Contains("1002", logs[1].Message);
        Assert.Contains("TCP", logs[2].Message);
        Assert.Contains("1.2.3.4", logs[3].Message);
        Assert.Equal(LogLevel.Error, logs[4].Level);
        Assert.Contains("connection refused", logs[4].Message);
        Assert.DoesNotContain(logs, l => l.Message.Contains("SomeUnknownEvent", StringComparison.Ordinal));
    }

    [Fact]
    public void ParseLogs_Malformed_Entries_And_InvalidJson_Are_Skipped()
    {
        var json = """
            {
              "events": [
                "not-json",
                "{\"time\":\"t2\",\"event\":{\"Bogus\":1}}",
                "{\"time\":\"t1\",\"event\":{\"TunDeviceReady\":\"tun1\"}}",
                123
              ]
            }
            """;

        var logs = RuntimeParsing.ParseLogs(json);
        var line = Assert.Single(logs);
        Assert.Equal("t1", line.Timestamp);
        Assert.Contains("tun1", line.Message);

        Assert.Empty(RuntimeParsing.ParseLogs("not json"));
        Assert.Empty(RuntimeParsing.ParseLogs("{}"));
    }

    [Fact]
    public void ParseListeners_ExtractsUrlsFromMyNodeInfo()
    {
        var listeners = RuntimeParsing.ParseListeners(SampleRunningInfo);
        Assert.Equal(new[] { "tcp://0.0.0.0:11010", "udp://0.0.0.0:11010" }, listeners.ToArray());
    }

    [Fact]
    public void ParseProxyCidrs_ExtractsFromSelfRoute()
    {
        var cidrs = RuntimeParsing.ParseProxyCidrs(SampleRunningInfo);
        Assert.Equal(new[] { "192.168.10.0/24", "10.20.0.0/16" }, cidrs.ToArray());
    }

    [Fact]
    public void ParseProxyCidrs_SupportsMyNodeInfoFallback_Objects_AndToleratesInvalidData()
    {
        const string json = """
            {
              "my_node_info": {
                "peer_id": 1001,
                "proxy_cidrs": [ "192.168.10.0/24", { "cidr": "10.20.0.0/16" }, "192.168.10.0/24", "" ]
              },
              "routes": [
                { "peer_id": 1002, "proxy_cidrs": [ "172.16.0.0/16" ] },
                { "peer_id": 1001, "proxy_cidrs": [ "192.168.10.0/24", "192.168.30.0/24" ] }
              ]
            }
            """;

        var cidrs = RuntimeParsing.ParseProxyCidrs(json);
        Assert.Equal(new[] { "192.168.10.0/24", "10.20.0.0/16", "192.168.30.0/24" }, cidrs.ToArray());
        Assert.Empty(RuntimeParsing.ParseProxyCidrs("""{"my_node_info":{"peer_id":1001},"routes":[{"peer_id":1002,"proxy_cidrs":["10.0.0.0/8"]}]}"""));
        Assert.Empty(RuntimeParsing.ParseProxyCidrs("{not-json"));
        Assert.Empty(RuntimeParsing.ParseProxyCidrs(""));
    }

    [Fact]
    public void ParseListeners_HandlesStringEntries_Deduplicates_AndToleratesMissingOrMalformed()
    {
        const string json = """
            {
              "my_node_info": {
                "listeners": [
                  { "url": " tcp://0.0.0.0:11010 " },
                  "udp://0.0.0.0:11010",
                  { "url": "TCP://0.0.0.0:11010" },
                  { "url": "" },
                  null
                ]
              }
            }
            """;

        var listeners = RuntimeParsing.ParseListeners(json);
        Assert.Equal(new[] { "tcp://0.0.0.0:11010", "udp://0.0.0.0:11010" }, listeners.ToArray());
        Assert.Empty(RuntimeParsing.ParseListeners("""{"my_node_info":{"hostname":"x"}}"""));
        Assert.Empty(RuntimeParsing.ParseListeners("{not-json"));
        Assert.Empty(RuntimeParsing.ParseListeners(""));
    }

    [Fact]
    public void ParseState_Running_True_And_Error_Message_Precedence()
    {
        var running = RuntimeParsing.ParseState("""{"running":true,"error_msg":""}""");
        Assert.True(running.Running);
        Assert.Null(running.Error);

        var error = RuntimeParsing.ParseState("""{"running":true,"error_msg":"TUN permission denied"}""");
        Assert.False(error.Running);
        Assert.Equal("TUN permission denied", error.Error);

        var notRunning = RuntimeParsing.ParseState("""{"running":false,"error_msg":""}""");
        Assert.False(notRunning.Running);
        Assert.Null(notRunning.Error);

        var malformed = RuntimeParsing.ParseState("not-json");
        Assert.False(malformed.Running);
        Assert.Null(malformed.Error);
    }
}
