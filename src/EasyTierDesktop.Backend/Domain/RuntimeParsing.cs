using System.Globalization;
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

                    var protocols = new List<string>();
                    var added = new HashSet<string>(StringComparer.Ordinal);
                    var minLatencyUs = int.MaxValue;

                    if (peer.TryGetProperty("conns", out var connsElement) &&
                        connsElement.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var conn in connsElement.EnumerateArray())
                        {
                            if (conn.ValueKind != JsonValueKind.Object)
                            {
                                continue;
                            }

                            var tunnel = GetProperty(conn, "tunnel");
                            if (tunnel is { ValueKind: JsonValueKind.Object })
                            {
                                var tunnelType = ReadString(GetProperty(tunnel.Value, "tunnel_type"));
                                if (!string.IsNullOrEmpty(tunnelType))
                                {
                                    var protocol = tunnelType.ToUpperInvariant();
                                    if (added.Add(protocol))
                                    {
                                        protocols.Add(protocol);
                                    }
                                }
                            }

                            var stats = GetProperty(conn, "stats");
                            if (stats is { ValueKind: JsonValueKind.Object })
                            {
                                var latencyUs = ReadInt(GetProperty(stats.Value, "latency_us"));
                                if (latencyUs > 0 && latencyUs < minLatencyUs)
                                {
                                    minLatencyUs = latencyUs;
                                }
                            }
                        }
                    }

                    peerProtocols[peerId] = protocols;
                    peerLatencyMs[peerId] = minLatencyUs != int.MaxValue && minLatencyUs > 0
                        ? minLatencyUs / 1000
                        : -1;
                }
            }

            var result = new List<NodeInfo>();
            NodeInfo? localNode = null;
            var myNodeInfo = GetProperty(root, "my_node_info");
            var hasMyPeerId = false;
            var myPeerId = 0L;
            if (myNodeInfo is { ValueKind: JsonValueKind.Object } myInfo)
            {
                var myPeerIdElement = GetProperty(myInfo, "peer_id");
                if (myPeerIdElement is not null)
                {
                    hasMyPeerId = true;
                    myPeerId = ReadLong(myPeerIdElement);
                }

                localNode = ParseLocalNode(myInfo);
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

                    var peerId = ReadLong(GetProperty(route, "peer_id"));
                    if (hasMyPeerId && peerId == myPeerId)
                    {
                        if (localNode is not null)
                        {
                            foreach (var cidr in ReadProxyCidrList(GetProperty(route, "proxy_cidrs")))
                            {
                                if (!localNode.ProxyCidrs.Contains(cidr, StringComparer.OrdinalIgnoreCase))
                                {
                                    localNode.ProxyCidrs.Add(cidr);
                                }
                            }
                        }

                        continue;
                    }

                    var ipv4 = ReadIpv4(route, "ipv4_addr");
                    var hostname = ReadString(GetProperty(route, "hostname"));
                    var featureFlag = GetProperty(route, "feature_flag");
                    var isPublicServer = featureFlag is { ValueKind: JsonValueKind.Object } flag &&
                                         ReadBool(GetProperty(flag, "is_public_server"));

                    var isDirect = directPeers.Contains(peerId);
                    int? latencyMs;
                    if (isDirect && peerLatencyMs.TryGetValue(peerId, out var directLatency) && directLatency > 0)
                    {
                        latencyMs = directLatency;
                    }
                    else
                    {
                        latencyMs = ReadInt(GetProperty(route, "path_latency"));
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
        };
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
        if (element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value))
        {
            return value;
        }

        return null;
    }

    private static string ReadIpv4(JsonElement parent, string propertyName)
    {
        // Shape: "<property>.address.addr" as a network-order 32-bit unsigned integer.
        var container = GetProperty(parent, propertyName);
        if (container is not { ValueKind: JsonValueKind.Object } containerObj)
        {
            return "";
        }

        var address = GetProperty(containerObj, "address");
        if (address is not { ValueKind: JsonValueKind.Object } addressObj)
        {
            return "";
        }

        var addrElement = GetProperty(addressObj, "addr");
        if (addrElement is null)
        {
            return "";
        }

        long raw = ReadLong(addrElement.Value);
        if (raw < 0)
        {
            return "";
        }

        var addr = unchecked((uint)raw);
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{(addr >> 24) & 0xFF}.{(addr >> 16) & 0xFF}.{(addr >> 8) & 0xFF}.{addr & 0xFF}");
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
