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

    private const string RichRunningInfo = """
        {
          "running": true,
          "my_node_info": {
            "peer_id": 1001,
            "hostname": "local-host",
            "version": "2.7.2",
            "virtual_ipv4": { "address": { "addr": 3232235777 } },
            "virtual_ipv6": { "address": { "part1": 4244635648, "part4": 1 }, "network_length": 64 },
            "public_ipv6_addr": { "address": { "part1": 536939960, "part4": 2 } },
            "ipv6_public_addr_prefix": { "address": { "part1": 536939960 }, "network_length": 64 },
            "stun_info": {
              "udp_nat_type": "FullCone",
              "public_ip": [ "203.0.113.5" ],
              "min_port": 11010,
              "max_port": 12000
            },
            "listeners": [ { "url": "tcp://0.0.0.0:11010" } ]
          },
          "routes": [
            {
              "peer_id": 1001,
              "hostname": "local-host",
              "ipv4_addr": { "address": { "addr": 3232235777 } },
              "proxy_cidrs": [ "192.168.10.0/24" ],
              "feature_flag": { "is_public_server": false }
            },
            {
              "peer_id": 1002,
              "hostname": "p2p-host",
              "version": "2.7.1",
              "ipv4_addr": { "address": { "addr": 3232235778 } },
              "ipv6_addr": { "address": { "part1": 4244635648, "part4": 2 }, "network_length": 64 },
              "public_ipv6_addr": { "address": { "part1": 536939960, "part4": 3 } },
              "ipv6_public_addr_prefix": { "address": { "part1": 536939960 }, "network_length": 64 },
              "next_hop_peer_id": 1001,
              "cost": 2,
              "path_latency": 35,
              "proxy_cidrs": [ "10.30.0.0/16" ],
              "feature_flag": {
                "is_public_server": false,
                "is_credential_peer": true,
                "need_p2p": true,
                "avoid_relay_data": true,
                "quic_input": true,
                "kcp_input": true,
                "overlay_owner_peer_id": 1001
              },
              "stun_info": {
                "udp_nat_type": 6,
                "tcp_nat_type": "PortRestricted",
                "public_ip": [ "198.51.100.9" ],
                "min_port": 40000,
                "max_port": 40010
              }
            },
            {
              "peer_id": 1003,
              "hostname": "relay-host",
              "ipv4_addr": { "address": { "addr": 3232235779 } },
              "next_hop_peer_id": 9999,
              "path_latency": 230,
              "feature_flag": { "is_public_server": false }
            },
            {
              "peer_id": 1004,
              "hostname": "server-host",
              "ipv4_addr": { "address": { "addr": 3232235780 } },
              "next_hop_peer_id_latency_first": 1002,
              "path_latency_latency_first": 12,
              "feature_flag": { "is_public_server": true, "disable_p2p": true }
            }
          ],
          "peers": [
            {
              "peer_id": 1002,
              "conns": [
                {
                  "tunnel": {
                    "tunnel_type": "tcp",
                    "local_addr": { "url": "tcp://10.0.0.1:11010" },
                    "remote_addr": { "url": "tcp://10.0.0.2:11010" },
                    "resolved_remote_addr": { "url": "tcp://203.0.113.2:11010" }
                  },
                  "stats": {
                    "rx_bytes": 2048,
                    "tx_bytes": 1048576,
                    "rx_packets": 12,
                    "tx_packets": 34,
                    "latency_us": 45500
                  },
                  "loss_rate": 0.0125,
                  "is_client": true,
                  "is_closed": true,
                  "fec": {
                    "active": true,
                    "tx_sources": 10,
                    "tx_repairs": 2,
                    "tx_source_bytes": 1000,
                    "tx_repair_bytes": 100,
                    "rx_sources": 20,
                    "rx_repairs": 3,
                    "recovered": 4,
                    "duplicates": 1,
                    "invalid_packets": 0
                  }
                },
                {
                  "tunnel": { "tunnel_type": "udp", "remote_addr": { "url": "udp://10.0.0.2:11010" } },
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
          ]
        }
        """;

    [Fact]
    public void ParseNodes_ParsesExtendedNodeFields_Connections_Stun_Fec_And_NextHop()
    {
        var nodes = RuntimeParsing.ParseNodes(RichRunningInfo, hideServerNodes: false);

        Assert.Equal(4, nodes.Count);

        var local = nodes.Single(n => n.IsLocal);
        Assert.Equal("1001", local.PeerId);
        Assert.Equal("2.7.2", local.Version);
        Assert.Equal("192.168.1.1", local.Ip);
        Assert.Equal("fd00::1", local.Ipv6);
        Assert.Equal("2001:db8::2", local.PublicIpv6);
        Assert.Equal("2001:db8::/64", local.PublicIpv6Prefix);
        Assert.Equal(new[] { "192.168.10.0/24" }, local.ProxyCidrs.ToArray());
        Assert.NotNull(local.StunInfo);
        Assert.Equal("FullCone", local.StunInfo!.UdpNatType);
        Assert.Equal("", local.StunInfo.TcpNatType);
        Assert.Equal(new[] { "203.0.113.5" }, local.StunInfo.PublicIps.ToArray());
        Assert.Equal(11010, local.StunInfo.MinPort);
        Assert.Equal(12000, local.StunInfo.MaxPort);

        var p2p = nodes.Single(n => n.PeerId == "1002");
        Assert.Equal("p2p-host", p2p.Hostname);
        Assert.Equal(NodeConnectionType.P2P, p2p.ConnectionType);
        Assert.Equal(45, p2p.LatencyMs);
        Assert.Equal("2.7.1", p2p.Version);
        Assert.Equal("fd00::2", p2p.Ipv6);
        Assert.Equal("2001:db8::3", p2p.PublicIpv6);
        Assert.Equal("2001:db8::/64", p2p.PublicIpv6Prefix);
        Assert.Equal("1001", p2p.NextHopPeerId);
        Assert.Equal("local-host", p2p.NextHopName);
        Assert.Equal(2, p2p.Cost);
        Assert.Equal(35, p2p.PathLatencyMs);
        Assert.Equal("10.30.0.0/16", Assert.Single(p2p.ProxyCidrs));
        Assert.True(p2p.FeatureFlags.IsCredentialPeer);
        Assert.True(p2p.FeatureFlags.NeedP2p);
        Assert.True(p2p.FeatureFlags.AvoidRelayData);
        Assert.True(p2p.FeatureFlags.QuicInput);
        Assert.True(p2p.FeatureFlags.KcpInput);
        Assert.Equal("1001", p2p.FeatureFlags.OverlayOwnerPeerId);
        Assert.False(p2p.FeatureFlags.IsPublicServer);
        Assert.Equal("TCP,UDP", p2p.Protocol);
        Assert.Equal(2, p2p.Conns.Count);

        var tcp = p2p.Conns[0];
        Assert.Equal("TCP", tcp.TunnelType);
        Assert.Equal("tcp://10.0.0.1:11010", tcp.LocalAddr);
        Assert.Equal("tcp://10.0.0.2:11010", tcp.RemoteAddr);
        Assert.Equal("tcp://203.0.113.2:11010", tcp.ResolvedRemoteAddr);
        Assert.Equal(45500, tcp.LatencyUs);
        Assert.Equal(0.0125, tcp.LossRate!.Value, 6);
        Assert.Equal(2048ul, tcp.RxBytes);
        Assert.Equal(1048576ul, tcp.TxBytes);
        Assert.Equal(12ul, tcp.RxPackets);
        Assert.Equal(34ul, tcp.TxPackets);
        Assert.True(tcp.IsClosed);
        Assert.True(tcp.IsClient);
        Assert.NotNull(tcp.Fec);
        Assert.True(tcp.Fec!.Active);
        Assert.Equal(10ul, tcp.Fec.TxSources);
        Assert.Equal(2ul, tcp.Fec.TxRepairs);
        Assert.Equal(20ul, tcp.Fec.RxSources);
        Assert.Equal(3ul, tcp.Fec.RxRepairs);
        Assert.Equal(4ul, tcp.Fec.Recovered);
        Assert.Equal(1ul, tcp.Fec.Duplicates);
        Assert.Equal(1000ul, tcp.Fec.TxSourceBytes);
        Assert.Equal(100ul, tcp.Fec.TxRepairBytes);

        var udp = p2p.Conns[1];
        Assert.Equal("UDP", udp.TunnelType);
        Assert.Equal("udp://10.0.0.2:11010", udp.RemoteAddr);
        Assert.Equal(70000, udp.LatencyUs);
        Assert.Null(udp.RxBytes);
        Assert.Null(udp.LossRate);
        Assert.Null(udp.Fec);
        Assert.False(udp.IsClosed);
        Assert.NotNull(p2p.StunInfo);
        Assert.Equal("Symmetric", p2p.StunInfo!.UdpNatType);
        Assert.Equal("PortRestricted", p2p.StunInfo.TcpNatType);
        Assert.Equal(new[] { "198.51.100.9" }, p2p.StunInfo.PublicIps.ToArray());
        Assert.Equal(40000, p2p.StunInfo.MinPort);
        Assert.Equal(40010, p2p.StunInfo.MaxPort);

        var relay = nodes.Single(n => n.PeerId == "1003");
        Assert.Equal(NodeConnectionType.Relay, relay.ConnectionType);
        Assert.Equal("9999", relay.NextHopPeerId);
        Assert.Equal("", relay.NextHopName);
        Assert.Equal(230, relay.PathLatencyMs);
        Assert.Empty(relay.Conns);
        Assert.Null(relay.StunInfo);

        var server = nodes.Single(n => n.PeerId == "1004");
        Assert.Equal(NodeConnectionType.Server, server.ConnectionType);
        Assert.True(server.IsPublicServer);
        Assert.True(server.FeatureFlags.DisableP2p);
        Assert.Equal("1002", server.NextHopPeerId);
        Assert.Equal("p2p-host", server.NextHopName);
        Assert.Equal(12, server.PathLatencyMs);
        Assert.Equal(10, server.LatencyMs);
        Assert.Equal("UDP", server.Protocol);
    }

    [Fact]
    public void ParseNodes_ToleratesMissingMalformedFields_AndCamelCaseShape()
    {
        const string malformed = """
            {
              "my_node_info": { "peer_id": 1001, "virtual_ipv4": null },
              "routes": [
                null,
                42,
                {
                  "peer_id": 1002,
                  "ipv4_addr": { "address": { "addr": "not-a-number" } },
                  "next_hop_peer_id": "bad",
                  "cost": "bad",
                  "path_latency": "bad",
                  "feature_flag": { "need_p2p": "yes", "overlay_owner_peer_id": "0" },
                  "stun_info": { "udp_nat_type": "Unknown", "public_ip": "not-array", "min_port": -5 }
                },
                { "peer_id": 1003 }
              ],
              "peers": [
                null,
                {
                  "peer_id": 1002,
                  "conns": [
                    null,
                    "bad",
                    {
                      "tunnel": { "tunnel_type": 123, "remote_addr": 42 },
                      "stats": { "rx_bytes": "bad", "latency_us": "0" },
                      "loss_rate": "NaN",
                      "fec": { "active": "false", "tx_repairs": -1 }
                    }
                  ]
                },
                { "peer_id": 1003, "conns": "not-array" }
              ]
            }
            """;

        var nodes = RuntimeParsing.ParseNodes(malformed, hideServerNodes: false);
        Assert.Equal(3, nodes.Count);
        var local = nodes.Single(n => n.IsLocal);
        Assert.Equal("", local.Ip);
        Assert.Equal("1001", local.PeerId);
        Assert.Null(local.StunInfo);

        var peer = nodes.Single(n => n.PeerId == "1002");
        Assert.Equal("", peer.Ip);
        Assert.Equal("", peer.NextHopPeerId);
        Assert.Equal("", peer.NextHopName);
        Assert.Null(peer.Cost);
        Assert.Null(peer.PathLatencyMs);
        Assert.Null(peer.StunInfo);
        Assert.False(peer.FeatureFlags.NeedP2p);
        Assert.Null(peer.FeatureFlags.OverlayOwnerPeerId);
        var conn = Assert.Single(peer.Conns);
        Assert.Equal("123", conn.TunnelType);
        Assert.Equal("", conn.RemoteAddr);
        Assert.Null(conn.RxBytes);
        Assert.Null(conn.LatencyUs);
        Assert.Null(conn.LossRate);
        Assert.NotNull(conn.Fec);
        Assert.False(conn.Fec!.Active);
        Assert.Equal(0ul, conn.Fec.TxRepairs);

        var noConns = nodes.Single(n => n.PeerId == "1003");
        Assert.Empty(noConns.Conns);

        const string camel = """
            {
              "myNodeInfo": {
                "peerId": 2001,
                "hostname": "camel-local",
                "version": "2.7.2",
                "virtualIpv4": "192.168.20.1/24",
                "virtualIpv6": "fd00::20/64",
                "udpNatType": 1,
                "listeners": [ { "url": "tcp://0.0.0.0:11010" } ]
              },
              "routes": [
                {
                  "peerId": 2002,
                  "hostname": "camel-peer",
                  "ipv4": "192.168.20.2",
                  "nextHopPeerId": 2001,
                  "pathLatency": 22,
                  "cost": 1,
                  "udpNatType": 3,
                  "tcpNatType": 0,
                  "isPublicServer": false
                }
              ],
              "peers": [
                {
                  "peerId": 2002,
                  "conns": [
                    {
                      "tunnelType": "quic",
                      "localAddr": "quic://10.0.0.1:11010",
                      "remoteAddr": "quic://10.0.0.2:11010",
                      "resolvedRemoteAddr": "quic://203.0.113.20:11010",
                      "stats": { "rxBytes": 128, "txBytes": 256, "rxPackets": 1, "txPackets": 2, "latencyUs": 22000 }
                    }
                  ]
                }
              ]
            }
            """;

        var camelNodes = RuntimeParsing.ParseNodes(camel, hideServerNodes: false);
        var camelLocal = camelNodes.Single(n => n.IsLocal);
        Assert.Equal("192.168.20.1", camelLocal.Ip);
        Assert.Equal("fd00::20", camelLocal.Ipv6);
        Assert.Equal("OpenInternet", camelLocal.StunInfo!.UdpNatType);
        var camelPeer = camelNodes.Single(n => n.PeerId == "2002");
        Assert.Equal("192.168.20.2", camelPeer.Ip);
        Assert.Equal("camel-local", camelPeer.NextHopName);
        Assert.Equal(22, camelPeer.PathLatencyMs);
        Assert.Equal(1, camelPeer.Cost);
        Assert.Equal("FullCone", camelPeer.StunInfo!.UdpNatType);
        Assert.Equal("", camelPeer.StunInfo.TcpNatType);
        var camelConn = Assert.Single(camelPeer.Conns);
        Assert.Equal("QUIC", camelConn.TunnelType);
        Assert.Equal("quic://10.0.0.1:11010", camelConn.LocalAddr);
        Assert.Equal("quic://203.0.113.20:11010", camelConn.ResolvedRemoteAddr);
        Assert.Equal(128ul, camelConn.RxBytes);
        Assert.Equal(22000, camelConn.LatencyUs);
        Assert.Null(camelConn.LossRate);
        Assert.Null(camelConn.Fec);

        Assert.Empty(RuntimeParsing.ParseNodes("not json", hideServerNodes: false));
        Assert.Empty(RuntimeParsing.ParseNodes("[]", hideServerNodes: false));
        Assert.Empty(RuntimeParsing.ParseNodes("", hideServerNodes: false));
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
