using System.Globalization;
using System.Text;
using EasyTierDesktop.Contracts.Dto;
using Tomlyn;
using Tomlyn.Model;

namespace EasyTierDesktop.Backend.Domain;

public static class NetworkConfigToml
{
    private static readonly string[] DefaultProxyAllow = { "tcp", "udp", "icmp" };

    public static string Write(NetworkConfig config, bool includeInstanceName)
    {
        var lines = new List<string>();

        if (includeInstanceName)
        {
            lines.Add($"instance_name = {Quote(config.InstanceName)}");
        }

        if (!string.IsNullOrEmpty(config.Hostname))
        {
            lines.Add($"hostname = {Quote(config.Hostname)}");
        }

        lines.Add($"dhcp = {Bool(config.Dhcp)}");

        if (!config.Dhcp && !string.IsNullOrEmpty(config.Ipv4))
        {
            lines.Add($"ipv4 = {Quote(config.Ipv4)}");
        }

        if (config.ListenAddresses is { Count: > 0 } listenAddresses)
        {
            lines.Add($"listeners = {StringArray(listenAddresses)}");
        }

        if (config.ExitNodes is { Count: > 0 } exitNodes)
        {
            lines.Add($"exit_nodes = {StringArray(exitNodes)}");
        }

        if (config.CustomRoutes is { Count: > 0 } customRoutes)
        {
            lines.Add($"routes = {StringArray(customRoutes)}");
        }

        if (!string.IsNullOrEmpty(config.CredentialFile))
        {
            lines.Add($"credential_file = {Quote(config.CredentialFile)}");
        }

        if (config.SecureModeEnabled)
        {
            var privateKey = string.IsNullOrEmpty(config.LocalPrivateKey)
                ? X25519.GeneratePrivateKeyBase64()
                : config.LocalPrivateKey;
            var publicKey = X25519.DerivePublicKeyBase64(privateKey);

            AddBlankIfNeeded(lines);
            lines.Add("[secure_mode]");
            lines.Add("enabled = true");
            lines.Add($"local_private_key = {Quote(privateKey)}");
            lines.Add($"local_public_key = {Quote(publicKey)}");
        }

        AddBlankIfNeeded(lines);
        lines.Add("[network_identity]");
        lines.Add($"network_name = {Quote(string.IsNullOrWhiteSpace(config.NetworkName) ? "default" : config.NetworkName)}");
        if (!string.IsNullOrEmpty(config.NetworkSecret))
        {
            lines.Add($"network_secret = {Quote(config.NetworkSecret)}");
        }

        if (config.Servers is not null)
        {
            foreach (var server in config.Servers)
            {
                if (server is null)
                {
                    continue;
                }

                AddBlankIfNeeded(lines);
                lines.Add("[[peer]]");
                lines.Add($"uri = {Quote(server.Uri ?? "")}");
                if (!string.IsNullOrEmpty(server.PublicKey))
                {
                    lines.Add($"peer_public_key = {Quote(server.PublicKey)}");
                }
            }
        }

        if (config.ProxyNetworks is not null)
        {
            foreach (var proxy in config.ProxyNetworks)
            {
                if (proxy is null)
                {
                    continue;
                }

                AddBlankIfNeeded(lines);
                lines.Add("[[proxy_network]]");
                lines.Add($"cidr = {Quote(proxy.Cidr ?? "")}");
                if (!string.IsNullOrEmpty(proxy.MappedCidr))
                {
                    lines.Add($"mapped_cidr = {Quote(proxy.MappedCidr)}");
                }

                if (proxy.Allow is { Count: > 0 } && !IsDefaultProxyAllow(proxy.Allow))
                {
                    lines.Add($"allow = {StringArray(proxy.Allow)}");
                }
            }
        }

        AddBlankIfNeeded(lines);
        lines.Add("[flags]");

        AddFlag(lines, "latency_first", config.LatencyFirst, false);
        AddFlag(lines, "private_mode", config.PrivateMode, true);
        AddFlag(lines, "enable_encryption", config.EnableEncryption, true);
        AddFlag(lines, "no_tun", config.NoTun, false);
        AddFlag(lines, "enable_kcp_proxy", config.EnableKcpProxy, false);
        AddFlag(lines, "disable_kcp_input", config.DisableKcpInput, false);
        AddFlag(lines, "enable_quic_proxy", config.EnableQuicProxy, false);
        AddFlag(lines, "disable_quic_input", config.DisableQuicInput, false);
        AddFlag(lines, "disable_relay_kcp", config.DisableRelayKcp, false);
        AddFlag(lines, "disable_relay_quic", config.DisableRelayQuic, false);
        AddFlag(lines, "enable_relay_foreign_network_kcp", config.EnableRelayForeignNetworkKcp, false);
        AddFlag(lines, "enable_relay_foreign_network_quic", config.EnableRelayForeignNetworkQuic, false);
        AddFlag(lines, "disable_udp_hole_punching", config.DisableUdpHolePunching, false);
        AddFlag(lines, "disable_tcp_hole_punching", config.DisableTcpHolePunching, false);
        AddFlag(lines, "disable_upnp", config.DisableUpnp, false);
        AddFlag(lines, "need_p2p", config.NeedP2p, false);
        AddFlag(lines, "lazy_p2p", config.LazyP2p, false);
        AddFlag(lines, "p2p_only", config.P2pOnly, false);
        AddFlag(lines, "disable_p2p", config.DisableP2p, false);
        AddFlag(lines, "disable_sym_hole_punching", config.DisableSymHolePunching, false);
        AddFlag(lines, "relay_all_peer_rpc", config.RelayAllPeerRpc, false);
        AddFlag(lines, "bind_device", config.BindDevice, true);
        AddFlag(lines, "multi_thread", config.MultiThread, true);
        AddFlag(lines, "use_smoltcp", config.UseSmoltcp, false);
        AddFlag(lines, "enable_ipv6", config.EnableIpv6, true);
        AddFlag(lines, "enable_exit_node", config.EnableExitNode, false);
        AddFlag(lines, "system_forwarding", config.SystemForwarding, false);
        AddFlag(lines, "accept_dns", config.AcceptDns, false);
        AddFlag(lines, "enable_foreign_network_whitelist", config.EnableForeignNetworkWhitelist, false);

        lines.Add($"mtu = {config.Mtu.ToString(CultureInfo.InvariantCulture)}");

        if (!string.IsNullOrEmpty(config.EncryptionAlgorithm))
        {
            lines.Add($"encryption_algorithm = {Quote(config.EncryptionAlgorithm)}");
        }

        if (!string.IsNullOrEmpty(config.DevName))
        {
            lines.Add($"dev_name = {Quote(config.DevName)}");
        }

        if (!string.IsNullOrEmpty(config.DefaultProtocol))
        {
            lines.Add($"default_protocol = {Quote(config.DefaultProtocol)}");
        }

        if (config.EnableForeignNetworkWhitelist &&
            config.ForeignNetworkWhitelist is { Count: > 0 } whitelist)
        {
            lines.Add($"foreign_network_whitelist = {StringArray(whitelist)}");
        }

        var builder = new StringBuilder();
        foreach (var line in lines)
        {
            builder.Append(line).Append('\n');
        }

        return builder.ToString();
    }

    public static NetworkConfig Read(string toml, string instanceName, string displayName)
    {
        TomlTable root;
        try
        {
            var parsed = TomlSerializer.Deserialize<TomlTable>(toml);
            if (parsed is null)
            {
                throw Invalid("TOML document is empty.");
            }

            root = parsed;
        }
        catch (TomlException ex)
        {
            throw Invalid($"Invalid TOML: {ex.Message}");
        }

        var config = new NetworkConfig
        {
            InstanceName = instanceName,
            DisplayName = displayName,
            Hostname = ReadString(root, "hostname", ""),
            Dhcp = ReadBool(root, "dhcp", true),
            Ipv4 = ReadString(root, "ipv4", ""),
            ListenAddresses = ReadStringList(root, "listeners"),
            ExitNodes = ReadStringList(root, "exit_nodes"),
            CustomRoutes = ReadStringList(root, "routes"),
            CredentialFile = ReadString(root, "credential_file", ""),
        };

        var secureMode = ReadTable(root, "secure_mode");
        if (secureMode is not null)
        {
            config.SecureModeEnabled = ReadBool(secureMode, "enabled", false);
            config.LocalPrivateKey = ReadString(secureMode, "local_private_key", "");
        }

        var networkIdentity = ReadTable(root, "network_identity");
        if (networkIdentity is not null)
        {
            config.NetworkName = ReadString(networkIdentity, "network_name", "");
            config.NetworkSecret = ReadString(networkIdentity, "network_secret", "");
        }

        foreach (var peer in ReadTableArray(root, "peer"))
        {
            config.Servers.Add(new ServerPeer
            {
                Uri = ReadString(peer, "uri", ""),
                PublicKey = ReadOptionalString(peer, "peer_public_key"),
            });
        }

        foreach (var proxyTable in ReadTableArray(root, "proxy_network"))
        {
            var proxy = new ProxyNetwork
            {
                Cidr = ReadString(proxyTable, "cidr", ""),
                MappedCidr = ReadOptionalString(proxyTable, "mapped_cidr"),
            };
            if (proxyTable.ContainsKey("allow"))
            {
                proxy.Allow = ReadStringList(proxyTable, "allow");
            }

            config.ProxyNetworks.Add(proxy);
        }

        var flags = ReadTable(root, "flags");
        if (flags is not null)
        {
            config.LatencyFirst = ReadBool(flags, "latency_first", false);
            config.PrivateMode = ReadBool(flags, "private_mode", true);
            config.EnableEncryption = ReadBool(flags, "enable_encryption", true);
            config.NoTun = ReadBool(flags, "no_tun", false);
            config.EnableKcpProxy = ReadBool(flags, "enable_kcp_proxy", false);
            config.DisableKcpInput = ReadBool(flags, "disable_kcp_input", false);
            config.EnableQuicProxy = ReadBool(flags, "enable_quic_proxy", false);
            config.DisableQuicInput = ReadBool(flags, "disable_quic_input", false);
            config.DisableRelayKcp = ReadBool(flags, "disable_relay_kcp", false);
            config.DisableRelayQuic = ReadBool(flags, "disable_relay_quic", false);
            config.EnableRelayForeignNetworkKcp = ReadBool(flags, "enable_relay_foreign_network_kcp", false);
            config.EnableRelayForeignNetworkQuic = ReadBool(flags, "enable_relay_foreign_network_quic", false);
            config.DisableUdpHolePunching = ReadBool(flags, "disable_udp_hole_punching", false);
            config.DisableTcpHolePunching = ReadBool(flags, "disable_tcp_hole_punching", false);
            config.DisableUpnp = ReadBool(flags, "disable_upnp", false);
            config.NeedP2p = ReadBool(flags, "need_p2p", false);
            config.LazyP2p = ReadBool(flags, "lazy_p2p", false);
            config.P2pOnly = ReadBool(flags, "p2p_only", false);
            config.DisableP2p = ReadBool(flags, "disable_p2p", false);
            config.DisableSymHolePunching = ReadBool(flags, "disable_sym_hole_punching", false);
            config.RelayAllPeerRpc = ReadBool(flags, "relay_all_peer_rpc", false);
            config.BindDevice = ReadBool(flags, "bind_device", true);
            config.MultiThread = ReadBool(flags, "multi_thread", true);
            config.UseSmoltcp = ReadBool(flags, "use_smoltcp", false);
            config.EnableIpv6 = ReadBool(flags, "enable_ipv6", true);
            config.DevName = ReadString(flags, "dev_name", "");
            config.EnableExitNode = ReadBool(flags, "enable_exit_node", false);
            config.SystemForwarding = ReadBool(flags, "system_forwarding", false);
            config.AcceptDns = ReadBool(flags, "accept_dns", false);
            config.DefaultProtocol = ReadString(flags, "default_protocol", "tcp");
            config.Mtu = ReadInt(flags, "mtu", 1380);
            config.EncryptionAlgorithm = ReadString(flags, "encryption_algorithm", "aes-gcm");
            config.EnableForeignNetworkWhitelist = ReadBool(flags, "enable_foreign_network_whitelist", false);
            config.ForeignNetworkWhitelist = ReadStringList(flags, "foreign_network_whitelist");
        }

        return config;
    }

    private static void AddFlag(List<string> lines, string name, bool value, bool defaultValue)
    {
        if (value != defaultValue)
        {
            lines.Add($"{name} = {Bool(value)}");
        }
    }

    private static void AddBlankIfNeeded(List<string> lines)
    {
        if (lines.Count > 0)
        {
            lines.Add("");
        }
    }

    private static bool IsDefaultProxyAllow(List<string> allow)
    {
        if (allow.Count != DefaultProxyAllow.Length)
        {
            return false;
        }

        var set = new HashSet<string>(allow, StringComparer.Ordinal);
        return DefaultProxyAllow.All(set.Contains);
    }

    private static string Bool(bool value) => value ? "true" : "false";

    private static string Quote(string? value)
    {
        value ??= "";
        var builder = new StringBuilder(value.Length + 2);
        builder.Append('"');
        foreach (var ch in value)
        {
            switch (ch)
            {
                case '\\':
                    builder.Append("\\\\");
                    break;
                case '"':
                    builder.Append("\\\"");
                    break;
                case '\n':
                    builder.Append("\\n");
                    break;
                case '\r':
                    builder.Append("\\r");
                    break;
                case '\t':
                    builder.Append("\\t");
                    break;
                default:
                    builder.Append(ch);
                    break;
            }
        }

        builder.Append('"');
        return builder.ToString();
    }

    private static string StringArray(IEnumerable<string> values)
    {
        return "[" + string.Join(", ", values.Select(value => Quote(value))) + "]";
    }

    private static DomainException Invalid(string message)
    {
        return new DomainException(ErrorCodes.ValidationFailed, message);
    }

    private static string ReadString(TomlTable table, string key, string defaultValue)
    {
        if (!table.TryGetValue(key, out var value))
        {
            return defaultValue;
        }

        if (value is string text)
        {
            return text;
        }

        throw Invalid($"Field '{key}' must be a string.");
    }

    private static string? ReadOptionalString(TomlTable table, string key)
    {
        if (!table.TryGetValue(key, out var value))
        {
            return null;
        }

        if (value is string text)
        {
            return string.IsNullOrEmpty(text) ? null : text;
        }

        throw Invalid($"Field '{key}' must be a string.");
    }

    private static bool ReadBool(TomlTable table, string key, bool defaultValue)
    {
        if (!table.TryGetValue(key, out var value))
        {
            return defaultValue;
        }

        if (value is bool flag)
        {
            return flag;
        }

        throw Invalid($"Field '{key}' must be a boolean.");
    }

    private static int ReadInt(TomlTable table, string key, int defaultValue)
    {
        if (!table.TryGetValue(key, out var value))
        {
            return defaultValue;
        }

        var longValue = value switch
        {
            long l => l,
            int i => i,
            ulong ul when ul <= long.MaxValue => (long)ul,
            _ => throw Invalid($"Field '{key}' must be an integer."),
        };

        if (longValue < int.MinValue || longValue > int.MaxValue)
        {
            throw Invalid($"Field '{key}' is out of range.");
        }

        return (int)longValue;
    }

    private static TomlTable? ReadTable(TomlTable table, string key)
    {
        if (!table.TryGetValue(key, out var value))
        {
            return null;
        }

        if (value is TomlTable child)
        {
            return child;
        }

        throw Invalid($"Field '{key}' must be a table.");
    }

    private static IEnumerable<TomlTable> ReadTableArray(TomlTable table, string key)
    {
        if (!table.TryGetValue(key, out var value))
        {
            yield break;
        }

        if (value is TomlTableArray tables)
        {
            foreach (var item in tables)
            {
                yield return item;
            }

            yield break;
        }

        if (value is TomlArray array)
        {
            foreach (var item in array)
            {
                if (item is not TomlTable child)
                {
                    throw Invalid($"Field '{key}' must be an array of tables.");
                }

                yield return child;
            }

            yield break;
        }

        throw Invalid($"Field '{key}' must be an array of tables.");
    }

    private static List<string> ReadStringList(TomlTable table, string key)
    {
        var result = new List<string>();
        if (!table.TryGetValue(key, out var value))
        {
            return result;
        }

        if (value is not TomlArray array)
        {
            throw Invalid($"Field '{key}' must be an array of strings.");
        }

        foreach (var item in array)
        {
            if (item is not string text)
            {
                throw Invalid($"Field '{key}' must be an array of strings.");
            }

            result.Add(text);
        }

        return result;
    }
}
