using System.Globalization;
using System.Net;
using System.Text.Json;
using EasyTierDesktop.Contracts.Dto;

namespace EasyTierDesktop.Backend.Domain;

/// <summary>
/// Parses the FFI running-info JSON (collect_network_infos payload) into contract DTOs.
/// Parsing is tolerant: malformed input yields empty results instead of throwing.
/// </summary>
public static class RuntimeParsing
{
    private static readonly JsonDocumentOptions DocumentOptions = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
    };

    public static IReadOnlyList<NodeInfo> ParseNodes(string runningInfoJson, bool hideServerNodes)
    {
        if (string.IsNullOrWhiteSpace(runningInfoJson))
        {
            return Array.Empty<NodeInfo>();
        }

        try
        {
            using var document = JsonDocument.Parse(runningInfoJson, DocumentOptions);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return Array.Empty<NodeInfo>();
            }

            var hasRoutes = root.TryGetProperty("routes", out var routesElement) &&
                            routesElement.ValueKind == JsonValueKind.Array;

            var directPeers = new HashSet<long>();
            var peerProtocols = new Dictionary<long, List<string>>();
            var peerLatencyMs = new Dictionary<long, int>();
            var peerConnections = new Dictionary<long, List<NodeConnectionInfo>>();

            if (root.TryGetProperty("peers", out var peersElement) &&
                peersElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var peer in peersElement.EnumerateArray())
                {
                    if (peer.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    var peerId = ReadLong(GetProperty(peer, "peer_id"));
                    directPeers.Add(peerId);

                    ParsePeerConnections(peer, out var connections, out var protocols, out var minLatencyUs);
                    peerConnections[peerId] = connections;
                    peerProtocols[peerId] = protocols;
                    peerLatencyMs[peerId] = minLatencyUs is > 0
                        ? (int)Math.Clamp(minLatencyUs.Value / 1000, 0, int.MaxValue)
                        : -1;
                }
            }

            var result = new List<NodeInfo>();
            NodeInfo? localNode = null;
            var myNodeInfo = GetProperty(root, "my_node_info");
            var hasMyPeerId = false;
            var myPeerId = 0L;
            var peerHostnames = new Dictionary<long, string>();

            if (myNodeInfo is { ValueKind: JsonValueKind.Object } myInfo)
            {
                var myPeerIdElement = GetProperty(myInfo, "peer_id");
                if (myPeerIdElement is not null)
                {
                    hasMyPeerId = true;
                    myPeerId = ReadLong(myPeerIdElement);
                }

                localNode = ParseLocalNode(myInfo);
                if (hasMyPeerId &&
                    !string.IsNullOrWhiteSpace(localNode.Hostname) &&
                    !peerHostnames.ContainsKey(myPeerId))
                {
                    peerHostnames[myPeerId] = localNode.Hostname;
                }

                foreach (var cidr in ReadProxyCidrList(GetProperty(myInfo, "proxy_cidrs")))
                {
                    if (!localNode.ProxyCidrs.Contains(cidr, StringComparer.OrdinalIgnoreCase))
                    {
                        localNode.ProxyCidrs.Add(cidr);
                    }
                }

                result.Add(localNode);
            }

            if (hasRoutes)
            {
                foreach (var route in routesElement.EnumerateArray())
                {
                    if (route.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    var routePeerId = ReadLong(GetProperty(route, "peer_id"));
                    var routeHostname = ReadString(GetProperty(route, "hostname")).Trim();
                    if (routeHostname.Length > 0)
                    {
                        peerHostnames[routePeerId] = routeHostname;
                    }
                }

                foreach (var route in routesElement.EnumerateArray())
                {
                    if (route.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    var peerId = ReadLong(GetProperty(route, "peer_id"));
                    if (hasMyPeerId && peerId == myPeerId)
                    {
                        if (localNode is not null)
                        {
                            MergeSelfRoute(localNode, route);
                        }

                        continue;
                    }

                    var ipv4 = ReadIpv4(route, "ipv4_addr");
                    if (string.IsNullOrWhiteSpace(ipv4))
                    {
                        ipv4 = ReadAddressText(GetProperty(route, "ipv4"));
                    }

                    var hostname = ReadString(GetProperty(route, "hostname"));
                    var featureFlags = ParseFeatureFlags(
                        GetProperty(route, "feature_flag"),
                        ReadBool(GetProperty(route, "is_public_server")));
                    var isPublicServer = featureFlags.IsPublicServer;

                    var isDirect = directPeers.Contains(peerId);
                    var pathLatencyMs = ReadEffectivePathLatency(route);
                    int? latencyMs;
                    if (isDirect && peerLatencyMs.TryGetValue(peerId, out var directLatency) && directLatency > 0)
                    {
                        latencyMs = directLatency;
                    }
                    else
                    {
                        latencyMs = pathLatencyMs;
                    }

                    NodeConnectionType connectionType;
                    var protocol = "";
                    if (isPublicServer)
                    {
                        connectionType = NodeConnectionType.Server;
                        if (isDirect && peerProtocols.TryGetValue(peerId, out var serverProtocols))
                        {
                            protocol = string.Join(",", serverProtocols);
                        }
                    }
                    else if (isDirect)
                    {
                        connectionType = NodeConnectionType.P2P;
                        if (peerProtocols.TryGetValue(peerId, out var p2pProtocols))
                        {
                            protocol = string.Join(",", p2pProtocols);
                        }
                    }
                    else
                    {
                        connectionType = NodeConnectionType.Relay;
                    }

                    if (isPublicServer && hideServerNodes)
                    {
                        continue;
                    }

                    var nextHopId = ReadEffectiveNextHop(route);
                    var nextHopPeerId = nextHopId is > 0
                        ? nextHopId.Value.ToString(CultureInfo.InvariantCulture)
                        : "";
                    var nextHopName = nextHopId is > 0 &&
                                      peerHostnames.TryGetValue(nextHopId.Value, out var resolvedNextHop)
                        ? resolvedNextHop
                        : "";

                    result.Add(new NodeInfo
                    {
                        Ip = ipv4,
                        Hostname = hostname,
                        ConnectionType = connectionType,
                        LatencyMs = latencyMs,
                        Protocol = protocol,
                        ProxyCidrs = ReadProxyCidrList(GetProperty(route, "proxy_cidrs")),
                        IsPublicServer = isPublicServer,
                        IsLocal = false,
                        PeerId = ReadPeerIdString(route),
                        Version = ReadString(GetProperty(route, "version")).Trim(),
                        Ipv6 = ReadIpv6(route, "ipv6_addr", includePrefix: false),
                        PublicIpv6 = ReadIpv6(route, "public_ipv6_addr", includePrefix: false),
                        PublicIpv6Prefix = ReadIpv6(route, "ipv6_public_addr_prefix", includePrefix: true),
                        NextHopPeerId = nextHopPeerId,
                        NextHopName = nextHopName,
                        Cost = ReadNullableInt(GetProperty(route, "cost")),
                        PathLatencyMs = pathLatencyMs,
                        FeatureFlags = featureFlags,
                        Conns = peerConnections.TryGetValue(peerId, out var conns)
                            ? new List<NodeConnectionInfo>(conns)
                            : new List<NodeConnectionInfo>(),
                        StunInfo = ParseStunInfo(route, GetProperty(route, "stun_info")),
                    });
                }
            }

            return result;
        }
        catch (JsonException)
        {
            return Array.Empty<NodeInfo>();
        }
    }

    public static IReadOnlyList<string> ParseListeners(string runningInfoJson)
    {
        if (string.IsNullOrWhiteSpace(runningInfoJson))
        {
            return Array.Empty<string>();
        }

        try
        {
            using var document = JsonDocument.Parse(runningInfoJson, DocumentOptions);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return Array.Empty<string>();
            }

            var myNodeInfo = GetProperty(root, "my_node_info");
            if (myNodeInfo is not { ValueKind: JsonValueKind.Object } myInfo ||
                !myInfo.TryGetProperty("listeners", out var listeners) ||
                listeners.ValueKind != JsonValueKind.Array)
            {
                return Array.Empty<string>();
            }

            var result = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var listener in listeners.EnumerateArray())
            {
                string url;
                if (listener.ValueKind == JsonValueKind.Object)
                {
                    url = ReadString(GetProperty(listener, "url")).Trim();
                }
                else if (listener.ValueKind == JsonValueKind.String)
                {
                    url = (listener.GetString() ?? "").Trim();
                }
                else
                {
                    continue;
                }

                if (url.Length > 0 && seen.Add(url))
                {
                    result.Add(url);
                }
            }

            return result;
        }
        catch (JsonException)
        {
            return Array.Empty<string>();
        }
    }

    public static IReadOnlyList<string> ParseProxyCidrs(string runningInfoJson)
    {
        if (string.IsNullOrWhiteSpace(runningInfoJson))
        {
            return Array.Empty<string>();
        }

        try
        {
            using var document = JsonDocument.Parse(runningInfoJson, DocumentOptions);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return Array.Empty<string>();
            }

            var result = new List<string>();
            var myNodeInfo = GetProperty(root, "my_node_info");
            long? myPeerId = null;
            if (myNodeInfo is { ValueKind: JsonValueKind.Object } myInfo)
            {
                var myPeerIdElement = GetProperty(myInfo, "peer_id");
                if (myPeerIdElement is not null)
                {
                    myPeerId = ReadLong(myPeerIdElement);
                }

                AddRange(ReadProxyCidrList(GetProperty(myInfo, "proxy_cidrs")));
            }

            if (myPeerId is not null &&
                root.TryGetProperty("routes", out var routes) &&
                routes.ValueKind == JsonValueKind.Array)
            {
                foreach (var route in routes.EnumerateArray())
                {
                    if (route.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    var routePeerIdElement = GetProperty(route, "peer_id");
                    if (routePeerIdElement is null || ReadLong(routePeerIdElement) != myPeerId.Value)
                    {
                        continue;
                    }

                    AddRange(ReadProxyCidrList(GetProperty(route, "proxy_cidrs")));
                }
            }

            return result;

            void AddRange(IEnumerable<string> cidrs)
            {
                foreach (var cidr in cidrs)
                {
                    if (!result.Contains(cidr, StringComparer.OrdinalIgnoreCase))
                    {
                        result.Add(cidr);
                    }
                }
            }
        }
        catch (JsonException)
        {
            return Array.Empty<string>();
        }
    }

    private static List<string> ReadProxyCidrList(JsonElement? element)
    {
        var result = new List<string>();
        if (element is not { ValueKind: JsonValueKind.Array } array)
        {
            return result;
        }

        foreach (var item in array.EnumerateArray())
        {
            var cidr = item.ValueKind switch
            {
                JsonValueKind.String => (item.GetString() ?? "").Trim(),
                JsonValueKind.Object => ReadString(GetProperty(item, "cidr")).Trim(),
                _ => "",
            };
            if (cidr.Length > 0 && !result.Contains(cidr, StringComparer.OrdinalIgnoreCase))
            {
                result.Add(cidr);
            }
        }

        return result;
    }

    public static IReadOnlyList<RuntimeLogLine> ParseLogs(string runningInfoJson)
    {
        if (string.IsNullOrWhiteSpace(runningInfoJson))
        {
            return Array.Empty<RuntimeLogLine>();
        }

        try
        {
            using var document = JsonDocument.Parse(runningInfoJson, DocumentOptions);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("events", out var eventsElement) ||
                eventsElement.ValueKind != JsonValueKind.Array)
            {
                return Array.Empty<RuntimeLogLine>();
            }

            var result = new List<RuntimeLogLine>();
            // FFI returns events newest-first; reverse to oldest-first for display.
            for (var i = eventsElement.GetArrayLength() - 1; i >= 0; i--)
            {
                var entry = eventsElement[i];
                var line = ParseEventEntry(entry);
                if (line is not null)
                {
                    result.Add(line);
                }
            }

            return result;
        }
        catch (JsonException)
        {
            return Array.Empty<RuntimeLogLine>();
        }
    }

    public static (bool Running, string? Error) ParseState(string runningInfoJson)
    {
        if (string.IsNullOrWhiteSpace(runningInfoJson))
        {
            return (false, null);
        }

        try
        {
            using var document = JsonDocument.Parse(runningInfoJson, DocumentOptions);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return (false, null);
            }

            var error = ReadString(GetProperty(root, "error_msg"));
            if (!string.IsNullOrWhiteSpace(error))
            {
                return (false, error);
            }

            var running = ReadBool(GetProperty(root, "running"));
            return (running, null);
        }
        catch (JsonException)
        {
            return (false, null);
        }
    }

    private static NodeInfo ParseLocalNode(JsonElement myNodeInfo)
    {
        var protocols = new List<string>();
        var added = new HashSet<string>(StringComparer.Ordinal);
        if (myNodeInfo.TryGetProperty("listeners", out var listeners) &&
            listeners.ValueKind == JsonValueKind.Array)
        {
            foreach (var listener in listeners.EnumerateArray())
            {
                if (listener.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var url = ReadString(GetProperty(listener, "url"));
                if (url.StartsWith("tcp://", StringComparison.OrdinalIgnoreCase))
                {
                    AddProtocol(protocols, added, "TCP");
                }
                else if (url.StartsWith("udp://", StringComparison.OrdinalIgnoreCase))
                {
                    AddProtocol(protocols, added, "UDP");
                }
            }
        }

        return new NodeInfo
        {
            Ip = ReadIpv4(myNodeInfo, "virtual_ipv4"),
            Hostname = ReadString(GetProperty(myNodeInfo, "hostname")),
            ConnectionType = NodeConnectionType.Local,
            LatencyMs = 0,
            Protocol = string.Join(",", protocols),
            IsPublicServer = false,
            IsLocal = true,
            PeerId = ReadPeerIdString(myNodeInfo),
            Version = ReadString(GetProperty(myNodeInfo, "version")).Trim(),
            Ipv6 = ReadIpv6(myNodeInfo, "virtual_ipv6", includePrefix: false),
            PublicIpv6 = ReadIpv6(myNodeInfo, "public_ipv6_addr", includePrefix: false),
            PublicIpv6Prefix = ReadIpv6(myNodeInfo, "ipv6_public_addr_prefix", includePrefix: true),
            FeatureFlags = ParseFeatureFlags(GetProperty(myNodeInfo, "feature_flag"), false),
            StunInfo = ParseStunInfo(myNodeInfo, GetProperty(myNodeInfo, "stun_info")),
        };
    }

    private static void MergeSelfRoute(NodeInfo localNode, JsonElement route)
    {
        foreach (var cidr in ReadProxyCidrList(GetProperty(route, "proxy_cidrs")))
        {
            if (!localNode.ProxyCidrs.Contains(cidr, StringComparer.OrdinalIgnoreCase))
            {
                localNode.ProxyCidrs.Add(cidr);
            }
        }

        if (string.IsNullOrWhiteSpace(localNode.PeerId))
        {
            localNode.PeerId = ReadPeerIdString(route);
        }

        if (string.IsNullOrWhiteSpace(localNode.Version))
        {
            localNode.Version = ReadString(GetProperty(route, "version")).Trim();
        }

        if (string.IsNullOrWhiteSpace(localNode.Ipv6))
        {
            localNode.Ipv6 = ReadIpv6(route, "ipv6_addr", includePrefix: false);
        }

        if (string.IsNullOrWhiteSpace(localNode.PublicIpv6))
        {
            localNode.PublicIpv6 = ReadIpv6(route, "public_ipv6_addr", includePrefix: false);
        }

        if (string.IsNullOrWhiteSpace(localNode.PublicIpv6Prefix))
        {
            localNode.PublicIpv6Prefix = ReadIpv6(route, "ipv6_public_addr_prefix", includePrefix: true);
        }

        if (localNode.StunInfo is null)
        {
            localNode.StunInfo = ParseStunInfo(route, GetProperty(route, "stun_info"));
        }

        if (!HasAnyFeatureFlag(localNode.FeatureFlags))
        {
            var routeFlags = ParseFeatureFlags(
                GetProperty(route, "feature_flag"),
                ReadBool(GetProperty(route, "is_public_server")));
            if (HasAnyFeatureFlag(routeFlags))
            {
                localNode.FeatureFlags = routeFlags;
            }
        }
    }

    private static bool HasAnyFeatureFlag(NodeFeatureFlags flags)
    {
        return flags.IsPublicServer ||
               flags.AvoidRelayData ||
               flags.KcpInput ||
               flags.NoRelayKcp ||
               flags.SupportConnListSync ||
               flags.QuicInput ||
               flags.NoRelayQuic ||
               flags.IsCredentialPeer ||
               flags.NeedP2p ||
               flags.DisableP2p ||
               flags.Ipv6PublicAddrProvider ||
               flags.OverlayOwnerPeerId is not null ||
               flags.DisableRelayData;
    }

    private static NodeFeatureFlags ParseFeatureFlags(JsonElement? element, bool isPublicServerFallback)
    {
        var flags = new NodeFeatureFlags();
        if (element is { ValueKind: JsonValueKind.Object } flag)
        {
            flags.IsPublicServer = ReadBool(GetProperty(flag, "is_public_server"));
            flags.AvoidRelayData = ReadBool(GetProperty(flag, "avoid_relay_data"));
            flags.KcpInput = ReadBool(GetProperty(flag, "kcp_input"));
            flags.NoRelayKcp = ReadBool(GetProperty(flag, "no_relay_kcp"));
            flags.SupportConnListSync = ReadBool(GetProperty(flag, "support_conn_list_sync"));
            flags.QuicInput = ReadBool(GetProperty(flag, "quic_input"));
            flags.NoRelayQuic = ReadBool(GetProperty(flag, "no_relay_quic"));
            flags.IsCredentialPeer = ReadBool(GetProperty(flag, "is_credential_peer"));
            flags.NeedP2p = ReadBool(GetProperty(flag, "need_p2p"));
            flags.DisableP2p = ReadBool(GetProperty(flag, "disable_p2p"));
            flags.Ipv6PublicAddrProvider = ReadBool(GetProperty(flag, "ipv6_public_addr_provider"));
            flags.DisableRelayData = ReadBool(GetProperty(flag, "disable_relay_data"));

            var overlayElement = GetProperty(flag, "overlay_owner_peer_id");
            if (overlayElement is not null)
            {
                var overlayText = ScalarToString(overlayElement.Value).Trim();
                if (overlayText.Length > 0 && overlayText != "0")
                {
                    flags.OverlayOwnerPeerId = overlayText;
                }
            }
        }

        if (!flags.IsPublicServer && isPublicServerFallback)
        {
            flags.IsPublicServer = true;
        }

        return flags;
    }

    private static NodeStunInfo? ParseStunInfo(JsonElement parent, JsonElement? stunElement)
    {
        var stunObject = stunElement is { ValueKind: JsonValueKind.Object } stun ? stun : (JsonElement?)null;

        var udpElement = GetPropertyFrom(stunObject, "udp_nat_type");
        if (udpElement is null)
        {
            udpElement = GetProperty(parent, "udp_nat_type");
        }

        var tcpElement = GetPropertyFrom(stunObject, "tcp_nat_type");
        if (tcpElement is null)
        {
            tcpElement = GetProperty(parent, "tcp_nat_type");
        }

        var udpNatType = ParseNatType(udpElement);
        var tcpNatType = ParseNatType(tcpElement);
        var publicIps = ReadStringArray(GetPropertyFrom(stunObject, "public_ip"));
        var minPort = ReadNullableInt(GetPropertyFrom(stunObject, "min_port"));
        var maxPort = ReadNullableInt(GetPropertyFrom(stunObject, "max_port"));
        if (minPort is <= 0)
        {
            minPort = null;
        }

        if (maxPort is <= 0)
        {
            maxPort = null;
        }

        if (string.IsNullOrEmpty(udpNatType) &&
            string.IsNullOrEmpty(tcpNatType) &&
            publicIps.Count == 0 &&
            minPort is null &&
            maxPort is null)
        {
            return null;
        }

        return new NodeStunInfo
        {
            UdpNatType = udpNatType,
            TcpNatType = tcpNatType,
            PublicIps = publicIps,
            MinPort = minPort,
            MaxPort = maxPort,
        };
    }

    private static string ParseNatType(JsonElement? element)
    {
        if (element is not { } value)
        {
            return "";
        }

        if (value.ValueKind == JsonValueKind.String)
        {
            var raw = (value.GetString() ?? "").Trim();
            if (raw.Length == 0 || raw.Equals("Unknown", StringComparison.OrdinalIgnoreCase))
            {
                return "";
            }

            if (int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var numeric))
            {
                return NatTypeFromNumber(numeric);
            }

            return raw;
        }

        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number))
        {
            return NatTypeFromNumber(number);
        }

        return "";
    }

    private static string NatTypeFromNumber(int value) => value switch
    {
        1 => "OpenInternet",
        2 => "NoPAT",
        3 => "FullCone",
        4 => "Restricted",
        5 => "PortRestricted",
        6 => "Symmetric",
        7 => "SymUdpFirewall",
        8 => "SymmetricEasyInc",
        9 => "SymmetricEasyDec",
        _ => "",
    };

    private static void ParsePeerConnections(
        JsonElement peer,
        out List<NodeConnectionInfo> connections,
        out List<string> protocols,
        out long? minLatencyUs)
    {
        connections = new List<NodeConnectionInfo>();
        protocols = new List<string>();
        minLatencyUs = null;

        var addedProtocols = new HashSet<string>(StringComparer.Ordinal);
        if (GetProperty(peer, "conns") is not { ValueKind: JsonValueKind.Array } connsElement)
        {
            return;
        }

        foreach (var conn in connsElement.EnumerateArray())
        {
            if (conn.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var tunnel = GetProperty(conn, "tunnel");
            var tunnelObject = tunnel is { ValueKind: JsonValueKind.Object } tunnelElement
                ? tunnelElement
                : (JsonElement?)null;

            var tunnelType = ReadString(GetPropertyFrom(tunnelObject, "tunnel_type"));
            if (string.IsNullOrWhiteSpace(tunnelType))
            {
                tunnelType = ReadString(GetProperty(conn, "tunnel_type"));
            }

            tunnelType = tunnelType.Trim().ToUpperInvariant();
            if (tunnelType.Length > 0 && addedProtocols.Add(tunnelType))
            {
                protocols.Add(tunnelType);
            }

            var localAddr = ReadUrl(GetPropertyFrom(tunnelObject, "local_addr"));
            if (localAddr.Length == 0)
            {
                localAddr = ReadUrl(GetProperty(conn, "local_addr"));
            }

            var remoteAddr = ReadUrl(GetPropertyFrom(tunnelObject, "remote_addr"));
            if (remoteAddr.Length == 0)
            {
                remoteAddr = ReadUrl(GetProperty(conn, "remote_addr"));
            }

            var resolvedRemoteAddr = ReadUrl(GetPropertyFrom(tunnelObject, "resolved_remote_addr"));
            if (resolvedRemoteAddr.Length == 0)
            {
                resolvedRemoteAddr = ReadUrl(GetProperty(conn, "resolved_remote_addr"));
            }

            ulong? rxBytes = null;
            ulong? txBytes = null;
            ulong? rxPackets = null;
            ulong? txPackets = null;
            long? latencyUs = null;
            var stats = GetProperty(conn, "stats");
            if (stats is { ValueKind: JsonValueKind.Object } statsObject)
            {
                rxBytes = ReadNullableULong(GetProperty(statsObject, "rx_bytes"));
                txBytes = ReadNullableULong(GetProperty(statsObject, "tx_bytes"));
                rxPackets = ReadNullableULong(GetProperty(statsObject, "rx_packets"));
                txPackets = ReadNullableULong(GetProperty(statsObject, "tx_packets"));
                var statsLatencyUs = ReadNullableLong(GetProperty(statsObject, "latency_us"));
                if (statsLatencyUs is > 0)
                {
                    latencyUs = statsLatencyUs;
                    if (minLatencyUs is null || statsLatencyUs < minLatencyUs)
                    {
                        minLatencyUs = statsLatencyUs;
                    }
                }
            }

            var lossRate = ReadNullableDouble(GetProperty(conn, "loss_rate"));
            if (lossRate is double rate && !double.IsFinite(rate))
            {
                lossRate = null;
            }

            NodeFecStats? fec = null;
            if (GetProperty(conn, "fec") is { ValueKind: JsonValueKind.Object } fecObject)
            {
                fec = new NodeFecStats
                {
                    Active = ReadBool(GetProperty(fecObject, "active")),
                    TxSources = ReadULong(GetProperty(fecObject, "tx_sources")),
                    TxRepairs = ReadULong(GetProperty(fecObject, "tx_repairs")),
                    TxSourceBytes = ReadULong(GetProperty(fecObject, "tx_source_bytes")),
                    TxRepairBytes = ReadULong(GetProperty(fecObject, "tx_repair_bytes")),
                    RxSources = ReadULong(GetProperty(fecObject, "rx_sources")),
                    RxRepairs = ReadULong(GetProperty(fecObject, "rx_repairs")),
                    Recovered = ReadULong(GetProperty(fecObject, "recovered")),
                    Duplicates = ReadULong(GetProperty(fecObject, "duplicates")),
                    InvalidPackets = ReadULong(GetProperty(fecObject, "invalid_packets")),
                };
            }

            connections.Add(new NodeConnectionInfo
            {
                TunnelType = tunnelType,
                LocalAddr = localAddr,
                RemoteAddr = remoteAddr,
                ResolvedRemoteAddr = resolvedRemoteAddr,
                LatencyUs = latencyUs,
                LossRate = lossRate,
                RxBytes = rxBytes,
                TxBytes = txBytes,
                RxPackets = rxPackets,
                TxPackets = txPackets,
                IsClosed = ReadBool(GetProperty(conn, "is_closed")),
                IsClient = ReadBool(GetProperty(conn, "is_client")),
                Fec = fec,
            });
        }
    }

    private static int? ReadEffectivePathLatency(JsonElement route)
    {
        var latencyFirst = ReadNullableInt(GetProperty(route, "path_latency_latency_first"));
        return latencyFirst ?? ReadNullableInt(GetProperty(route, "path_latency"));
    }

    private static long? ReadEffectiveNextHop(JsonElement route)
    {
        var latencyFirst = ReadNullableLong(GetProperty(route, "next_hop_peer_id_latency_first"));
        return latencyFirst ?? ReadNullableLong(GetProperty(route, "next_hop_peer_id"));
    }

    private static string ReadPeerIdString(JsonElement parent)
    {
        var element = GetProperty(parent, "peer_id");
        if (element is not { } value ||
            value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return "";
        }

        return ScalarToString(value).Trim();
    }

    private static void AddProtocol(List<string> protocols, HashSet<string> added, string protocol)
    {
        if (added.Add(protocol))
        {
            protocols.Add(protocol);
        }
    }

    private static RuntimeLogLine? ParseEventEntry(JsonElement entry)
    {
        JsonDocument? ownedDocument = null;
        try
        {
            JsonElement eventObject;
            if (entry.ValueKind == JsonValueKind.String)
            {
                var raw = entry.GetString();
                if (string.IsNullOrWhiteSpace(raw))
                {
                    return null;
                }

                ownedDocument = JsonDocument.Parse(raw, DocumentOptions);
                eventObject = ownedDocument.RootElement;
            }
            else if (entry.ValueKind == JsonValueKind.Object)
            {
                eventObject = entry;
            }
            else
            {
                return null;
            }

            if (eventObject.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            var timestamp = ReadString(GetProperty(eventObject, "time"));
            var eventElement = GetProperty(eventObject, "event");
            if (eventElement is not { ValueKind: JsonValueKind.Object } eventObj)
            {
                return null;
            }

            string? eventType = null;
            var eventData = default(JsonElement);
            foreach (var property in eventObj.EnumerateObject())
            {
                eventType = property.Name;
                eventData = property.Value;
                break;
            }

            if (string.IsNullOrEmpty(eventType))
            {
                return null;
            }

            var formatted = FormatEvent(eventType, eventData, out var level);
            if (string.IsNullOrWhiteSpace(formatted))
            {
                return null;
            }

            return new RuntimeLogLine
            {
                Timestamp = timestamp,
                Level = level,
                Message = formatted,
            };
        }
        catch (JsonException)
        {
            return null;
        }
        finally
        {
            ownedDocument?.Dispose();
        }
    }

    private static string? FormatEvent(string eventType, JsonElement data, out LogLevel level)
    {
        level = LogLevel.Info;
        switch (eventType)
        {
            case "TunDeviceReady":
                return $"TUN device ready: {ScalarToString(data)}";

            case "DhcpIpv4Changed":
                if (data.ValueKind == JsonValueKind.Array)
                {
                    var oldIp = ReadArrayString(data, 0) ?? "none";
                    var newIp = ReadArrayString(data, 1) ?? "";
                    return $"DHCP IPv4 changed: {oldIp} -> {newIp}";
                }

                return null;

            case "PeerAdded":
                return $"Peer added: ID={ReadLong(data)}";

            case "PeerRemoved":
                return $"Peer removed: ID={ReadLong(data)}";

            case "PeerConnAdded":
                if (data.ValueKind == JsonValueKind.Object)
                {
                    var tunnel = GetProperty(data, "tunnel");
                    var tunnelType = tunnel is { ValueKind: JsonValueKind.Object } tunnelObj
                        ? ReadString(GetProperty(tunnelObj, "tunnel_type")).ToUpperInvariant()
                        : "";
                    var peerId = ReadLong(GetProperty(data, "peer_id"));
                    var remoteAddr = "";
                    if (tunnel is { ValueKind: JsonValueKind.Object } tunnelForAddr)
                    {
                        var remote = GetProperty(tunnelForAddr, "remote_addr");
                        if (remote is { ValueKind: JsonValueKind.Object } remoteObj)
                        {
                            remoteAddr = ReadString(GetProperty(remoteObj, "url"));
                        }
                    }

                    return $"Connection established: [{tunnelType}] ID={peerId} {remoteAddr}".TrimEnd();
                }

                return null;

            case "PeerConnRemoved":
                if (data.ValueKind == JsonValueKind.Object)
                {
                    var tunnel = GetProperty(data, "tunnel");
                    var tunnelType = tunnel is { ValueKind: JsonValueKind.Object } tunnelObj
                        ? ReadString(GetProperty(tunnelObj, "tunnel_type")).ToUpperInvariant()
                        : "";
                    var peerId = ReadLong(GetProperty(data, "peer_id"));
                    return $"Connection closed: [{tunnelType}] ID={peerId}";
                }

                return null;

            case "Connecting":
                return $"Connecting: {ScalarToString(data)}";

            case "ConnectError":
                level = LogLevel.Error;
                if (data.ValueKind == JsonValueKind.Array)
                {
                    var address = ReadArrayString(data, 0) ?? "";
                    var message = ReadArrayString(data, 1) ?? "";
                    return $"Connection error: {address} - {message}".TrimEnd();
                }

                return $"Connection error: {ScalarToString(data)}";

            case "ConnectionAccepted":
                if (data.ValueKind == JsonValueKind.Array)
                {
                    var localAddr = ReadArrayString(data, 0) ?? "";
                    var remoteAddr = ReadArrayString(data, 1) ?? "";
                    return $"Connection accepted: {localAddr} <- {remoteAddr}";
                }

                return null;

            case "ListenerAdded":
                return $"Listener added: {ScalarToString(data)}";

            case "ListenerRemoved":
                return $"Listener removed: {ScalarToString(data)}";

            case "ProxyCidrsUpdated":
                if (data.ValueKind == JsonValueKind.Array)
                {
                    var added = ReadStringArray(GetArrayElement(data, 0));
                    var removed = ReadStringArray(GetArrayElement(data, 1));
                    if (added.Count > 0)
                    {
                        return $"Proxy CIDRs added: {string.Join(", ", added)}";
                    }

                    if (removed.Count > 0)
                    {
                        return $"Proxy CIDRs removed: {string.Join(", ", removed)}";
                    }
                }

                return "Proxy CIDRs updated";

            default:
                return null;
        }
    }

    private static JsonElement? GetProperty(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        if (element.TryGetProperty(name, out var value))
        {
            return value;
        }

        if (name.IndexOf('_') >= 0)
        {
            var camel = ToCamelCase(name);
            if (element.TryGetProperty(camel, out value))
            {
                return value;
            }
        }

        return null;
    }

    private static JsonElement? GetPropertyFrom(JsonElement? element, string name)
    {
        return element is { ValueKind: JsonValueKind.Object } value
            ? GetProperty(value, name)
            : null;
    }

    private static string ToCamelCase(string name)
    {
        var builder = new System.Text.StringBuilder(name.Length);
        var uppercaseNext = false;
        for (var i = 0; i < name.Length; i++)
        {
            var c = name[i];
            if (c == '_')
            {
                uppercaseNext = true;
                continue;
            }

            if (uppercaseNext)
            {
                builder.Append(char.ToUpperInvariant(c));
                uppercaseNext = false;
            }
            else
            {
                builder.Append(c);
            }
        }

        return builder.ToString();
    }

    private static string ReadIpv4(JsonElement parent, string propertyName)
    {
        return ReadAddressText(GetProperty(parent, propertyName));
    }

    private static string ReadAddressText(JsonElement? element)
    {
        if (element is not { } value)
        {
            return "";
        }

        if (value.ValueKind == JsonValueKind.String)
        {
            return ReadIpv4String(value.GetString());
        }

        if (value.ValueKind == JsonValueKind.Number)
        {
            return FormatIpv4(ReadLong(value));
        }

        if (value.ValueKind != JsonValueKind.Object)
        {
            return "";
        }

        var address = GetProperty(value, "address");
        if (address is { } addressValue)
        {
            if (addressValue.ValueKind == JsonValueKind.String)
            {
                return ReadIpv4String(addressValue.GetString());
            }

            if (addressValue.ValueKind == JsonValueKind.Number)
            {
                return FormatIpv4(ReadLong(addressValue));
            }

            if (addressValue.ValueKind == JsonValueKind.Object)
            {
                var nested = GetProperty(addressValue, "addr");
                if (nested is { } nestedValue)
                {
                    if (nestedValue.ValueKind == JsonValueKind.String)
                    {
                        return ReadIpv4String(nestedValue.GetString());
                    }

                    return FormatIpv4(ReadLong(nestedValue));
                }
            }
        }

        var directAddr = GetProperty(value, "addr");
        if (directAddr is { } directValue)
        {
            if (directValue.ValueKind == JsonValueKind.String)
            {
                return ReadIpv4String(directValue.GetString());
            }

            return FormatIpv4(ReadLong(directValue));
        }

        return "";
    }

    private static string ReadIpv4String(string? raw)
    {
        var text = (raw ?? "").Trim();
        if (text.Length == 0)
        {
            return "";
        }

        var stripped = StripCidrSuffix(text);
        if (long.TryParse(stripped, NumberStyles.Integer, CultureInfo.InvariantCulture, out var numeric))
        {
            return FormatIpv4(numeric);
        }

        return IPAddress.TryParse(stripped, out var parsed) &&
               parsed.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork
            ? stripped
            : "";
    }

    private static string FormatIpv4(long raw)
    {
        if (raw < 0)
        {
            return "";
        }

        var addr = unchecked((uint)raw);
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{(addr >> 24) & 0xFF}.{(addr >> 16) & 0xFF}.{(addr >> 8) & 0xFF}.{addr & 0xFF}");
    }

    private static string StripCidrSuffix(string text)
    {
        var slash = text.IndexOf('/');
        return slash > 0 ? text[..slash].Trim() : text.Trim();
    }

    private static string ReadIpv6(JsonElement parent, string propertyName, bool includePrefix)
    {
        var container = GetProperty(parent, propertyName);
        if (container is not { } value)
        {
            return "";
        }

        if (value.ValueKind == JsonValueKind.String)
        {
            var text = (value.GetString() ?? "").Trim();
            return includePrefix ? text : StripCidrSuffix(text);
        }

        if (value.ValueKind != JsonValueKind.Object)
        {
            return "";
        }

        var address = "";
        var addressElement = GetProperty(value, "address");
        if (addressElement is { ValueKind: JsonValueKind.String } addressString)
        {
            address = StripCidrSuffix((addressString.GetString() ?? "").Trim());
        }
        else
        {
            var addressObject = addressElement is { ValueKind: JsonValueKind.Object } nested
                ? nested
                : value;
            if (TryFormatIpv6(addressObject, out var formatted))
            {
                address = formatted;
            }
        }

        if (address.Length == 0)
        {
            return "";
        }

        if (includePrefix)
        {
            var networkLength = ReadNullableInt(GetProperty(value, "network_length"));
            if (networkLength is > 0)
            {
                return address + "/" + networkLength.Value.ToString(CultureInfo.InvariantCulture);
            }
        }

        return address;
    }

    private static bool TryFormatIpv6(JsonElement element, out string formatted)
    {
        formatted = "";
        if (element.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        var part1 = GetProperty(element, "part1");
        var part2 = GetProperty(element, "part2");
        var part3 = GetProperty(element, "part3");
        var part4 = GetProperty(element, "part4");
        if (part1 is null && part2 is null && part3 is null && part4 is null)
        {
            return false;
        }

        uint[] parts =
        [
            ReadUInt32(part1),
            ReadUInt32(part2),
            ReadUInt32(part3),
            ReadUInt32(part4),
        ];

        var bytes = new byte[16];
        for (var i = 0; i < 4; i++)
        {
            bytes[i * 4] = (byte)(parts[i] >> 24);
            bytes[i * 4 + 1] = (byte)(parts[i] >> 16);
            bytes[i * 4 + 2] = (byte)(parts[i] >> 8);
            bytes[i * 4 + 3] = (byte)parts[i];
        }

        formatted = new IPAddress(bytes).ToString();
        return true;
    }

    private static uint ReadUInt32(JsonElement? element)
    {
        if (element is not { } value)
        {
            return 0;
        }

        if (value.ValueKind == JsonValueKind.Number)
        {
            if (value.TryGetUInt32(out var u))
            {
                return u;
            }

            if (value.TryGetInt64(out var l))
            {
                return unchecked((uint)l);
            }
        }
        else if (value.ValueKind == JsonValueKind.String)
        {
            var text = (value.GetString() ?? "").Trim();
            if (uint.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
            {
                return parsed;
            }
        }

        return 0;
    }

    private static string ReadUrl(JsonElement? element)
    {
        if (element is not { } value)
        {
            return "";
        }

        if (value.ValueKind == JsonValueKind.String)
        {
            return (value.GetString() ?? "").Trim();
        }

        if (value.ValueKind == JsonValueKind.Object)
        {
            return ReadString(GetProperty(value, "url")).Trim();
        }

        return "";
    }

    private static string ReadString(JsonElement? element)
    {
        if (element is not { } value)
        {
            return "";
        }

        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString() ?? "",
            JsonValueKind.Null or JsonValueKind.Undefined => "",
            _ => ScalarToString(value),
        };
    }

    private static string ScalarToString(JsonElement value)
    {
        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString() ?? "",
            JsonValueKind.Number => value.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            JsonValueKind.Null or JsonValueKind.Undefined => "",
            JsonValueKind.Array => string.Join(",", ReadStringArray(value)),
            JsonValueKind.Object => value.GetRawText(),
            _ => "",
        };
    }

    private static bool ReadBool(JsonElement? element)
    {
        if (element is not { } value)
        {
            return false;
        }

        return value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.String => bool.TryParse(value.GetString(), out var parsed) && parsed,
            _ => false,
        };
    }

    private static int ReadInt(JsonElement? element)
    {
        if (element is not { } value)
        {
            return 0;
        }

        if (value.ValueKind == JsonValueKind.Number)
        {
            if (value.TryGetInt32(out var i))
            {
                return i;
            }

            if (value.TryGetInt64(out var l))
            {
                return (int)Math.Clamp(l, int.MinValue, int.MaxValue);
            }

            if (value.TryGetDouble(out var d))
            {
                return (int)Math.Clamp(d, int.MinValue, int.MaxValue);
            }
        }
        else if (value.ValueKind == JsonValueKind.String &&
                 int.TryParse(value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
        {
            return parsed;
        }

        return 0;
    }

    private static long ReadLong(JsonElement? element)
    {
        if (element is not { } value)
        {
            return 0;
        }

        if (value.ValueKind == JsonValueKind.Number)
        {
            if (value.TryGetInt64(out var l))
            {
                return l;
            }

            if (value.TryGetUInt64(out var ul))
            {
                return unchecked((long)ul);
            }

            if (value.TryGetDouble(out var d))
            {
                return (long)d;
            }
        }
        else if (value.ValueKind == JsonValueKind.String &&
                 long.TryParse(value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
        {
            return parsed;
        }

        return 0;
    }

    private static int? ReadNullableInt(JsonElement? element)
    {
        if (element is not { } value)
        {
            return null;
        }

        if (value.ValueKind == JsonValueKind.Number)
        {
            if (value.TryGetInt32(out var i))
            {
                return i;
            }

            if (value.TryGetInt64(out var l))
            {
                return (int)Math.Clamp(l, int.MinValue, int.MaxValue);
            }

            if (value.TryGetDouble(out var d) && double.IsFinite(d))
            {
                return (int)Math.Clamp(d, int.MinValue, int.MaxValue);
            }
        }
        else if (value.ValueKind == JsonValueKind.String &&
                 int.TryParse(value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
        {
            return parsed;
        }

        return null;
    }

    private static long? ReadNullableLong(JsonElement? element)
    {
        if (element is not { } value)
        {
            return null;
        }

        if (value.ValueKind == JsonValueKind.Number)
        {
            if (value.TryGetInt64(out var l))
            {
                return l;
            }

            if (value.TryGetUInt64(out var ul))
            {
                return unchecked((long)ul);
            }

            if (value.TryGetDouble(out var d) && double.IsFinite(d))
            {
                return (long)d;
            }
        }
        else if (value.ValueKind == JsonValueKind.String &&
                 long.TryParse(value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
        {
            return parsed;
        }

        return null;
    }

    private static ulong? ReadNullableULong(JsonElement? element)
    {
        if (element is not { } value)
        {
            return null;
        }

        if (value.ValueKind == JsonValueKind.Number)
        {
            if (value.TryGetUInt64(out var ul))
            {
                return ul;
            }

            if (value.TryGetInt64(out var l))
            {
                return l >= 0 ? (ulong)l : null;
            }

            if (value.TryGetDouble(out var d) && double.IsFinite(d) && d >= 0)
            {
                return (ulong)Math.Min(d, ulong.MaxValue);
            }
        }
        else if (value.ValueKind == JsonValueKind.String &&
                 ulong.TryParse(value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
        {
            return parsed;
        }

        return null;
    }

    private static ulong ReadULong(JsonElement? element)
    {
        return ReadNullableULong(element) ?? 0;
    }

    private static double? ReadNullableDouble(JsonElement? element)
    {
        if (element is not { } value)
        {
            return null;
        }

        if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var d) && double.IsFinite(d))
        {
            return d;
        }

        if (value.ValueKind == JsonValueKind.String &&
            double.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) &&
            double.IsFinite(parsed))
        {
            return parsed;
        }

        return null;
    }

    private static string? ReadArrayString(JsonElement array, int index)
    {
        if (array.ValueKind != JsonValueKind.Array || index < 0 || index >= array.GetArrayLength())
        {
            return null;
        }

        return ScalarToString(array[index]);
    }

    private static JsonElement? GetArrayElement(JsonElement array, int index)
    {
        if (array.ValueKind != JsonValueKind.Array || index < 0 || index >= array.GetArrayLength())
        {
            return null;
        }

        return array[index];
    }

    private static List<string> ReadStringArray(JsonElement? element)
    {
        var result = new List<string>();
        if (element is not { ValueKind: JsonValueKind.Array } array)
        {
            return result;
        }

        foreach (var item in array.EnumerateArray())
        {
            var text = ScalarToString(item);
            if (!string.IsNullOrEmpty(text))
            {
                result.Add(text);
            }
        }

        return result;
    }
}
