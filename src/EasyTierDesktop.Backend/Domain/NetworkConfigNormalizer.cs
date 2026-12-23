using EasyTierDesktop.Contracts.Dto;

namespace EasyTierDesktop.Backend.Domain;

public static class NetworkConfigNormalizer
{
    public static NetworkConfig Normalize(NetworkConfig? config)
    {
        config ??= new NetworkConfig();
        return new NetworkConfig
        {
            InstanceName = config.InstanceName ?? "",
            DisplayName = config.DisplayName ?? "",
            Hostname = config.Hostname ?? "",
            NetworkName = config.NetworkName ?? "",
            NetworkSecret = config.NetworkSecret ?? "",
            Dhcp = config.Dhcp,
            Ipv4 = config.Ipv4 ?? "",
            DhcpV6 = config.DhcpV6,
            DhcpV6Cidr = config.DhcpV6Cidr ?? "",
            LatencyFirst = config.LatencyFirst,
            PrivateMode = config.PrivateMode,
            Servers = NormalizeServers(config.Servers),
            EnableEncryption = config.EnableEncryption,
            EncryptionAlgorithm = config.EncryptionAlgorithm ?? "aes-gcm",
            NoTun = config.NoTun,
            Mtu = config.Mtu,
            ListenAddresses = NormalizeStrings(config.ListenAddresses),
            ProxyNetworks = NormalizeProxyNetworks(config.ProxyNetworks),
            CustomRoutes = NormalizeStrings(config.CustomRoutes),
            DataCompressAlgo = NormalizeCompressionAlgo(config.DataCompressAlgo),
            PortForwards = NormalizePortForwards(config.PortForwards),
            StunServers = NormalizeStrings(config.StunServers),
            TcpStunServers = NormalizeStrings(config.TcpStunServers),
            StunServersV6 = NormalizeStrings(config.StunServersV6),
            EnableKcpProxy = config.EnableKcpProxy,
            DisableKcpInput = config.DisableKcpInput,
            EnableQuicProxy = config.EnableQuicProxy,
            DisableQuicInput = config.DisableQuicInput,
            DisableRelayKcp = config.DisableRelayKcp,
            DisableRelayQuic = config.DisableRelayQuic,
            EnableRelayForeignNetworkKcp = config.EnableRelayForeignNetworkKcp,
            EnableRelayForeignNetworkQuic = config.EnableRelayForeignNetworkQuic,
            EnableUdpFec = config.EnableUdpFec,
            EnableUdpFecKcp = config.EnableUdpFecKcp,
            EnableUdpFecQuic = config.EnableUdpFecQuic,
            DisableUdpHolePunching = config.DisableUdpHolePunching,
            DisableTcpHolePunching = config.DisableTcpHolePunching,
            DisableUpnp = config.DisableUpnp,
            NeedP2p = config.NeedP2p,
            LazyP2p = config.LazyP2p,
            P2pOnly = config.P2pOnly,
            DisableP2p = config.DisableP2p,
            DisableSymHolePunching = config.DisableSymHolePunching,
            RelayAllPeerRpc = config.RelayAllPeerRpc,
            BindDevice = config.BindDevice,
            MultiThread = config.MultiThread,
            UseSmoltcp = config.UseSmoltcp,
            EnableIpv6 = config.EnableIpv6,
            DevName = config.DevName ?? "",
            EnableExitNode = config.EnableExitNode,
            SystemForwarding = config.SystemForwarding,
            AcceptDns = config.AcceptDns,
            DefaultProtocol = config.DefaultProtocol ?? "tcp",
            ExitNodes = NormalizeStrings(config.ExitNodes),
            EnableForeignNetworkWhitelist = config.EnableForeignNetworkWhitelist,
            ForeignNetworkWhitelist = NormalizeStrings(config.ForeignNetworkWhitelist),
            DnsDomain = config.DnsDomain ?? "",
            DnsZones = NormalizeDnsZones(config.DnsZones),
            SecureModeEnabled = config.SecureModeEnabled,
            LocalPrivateKey = config.LocalPrivateKey ?? "",
            CredentialFile = config.CredentialFile ?? "",
        };
    }

    private static List<string> NormalizeStrings(List<string>? values)
    {
        var result = new List<string>();
        if (values is null)
        {
            return result;
        }

        foreach (var value in values)
        {
            result.Add(value ?? "");
        }

        return result;
    }

    private static List<ServerPeer> NormalizeServers(List<ServerPeer>? servers)
    {
        var result = new List<ServerPeer>();
        if (servers is null)
        {
            return result;
        }

        foreach (var server in servers)
        {
            if (server is null)
            {
                continue;
            }

            result.Add(new ServerPeer
            {
                Uri = server.Uri ?? "",
                PublicKey = string.IsNullOrEmpty(server.PublicKey) ? null : server.PublicKey,
            });
        }

        return result;
    }

    private static List<ProxyNetwork> NormalizeProxyNetworks(List<ProxyNetwork>? proxies)
    {
        var result = new List<ProxyNetwork>();
        if (proxies is null)
        {
            return result;
        }

        foreach (var proxy in proxies)
        {
            if (proxy is null)
            {
                continue;
            }

            result.Add(new ProxyNetwork
            {
                Cidr = proxy.Cidr ?? "",
                MappedCidr = string.IsNullOrEmpty(proxy.MappedCidr) ? null : proxy.MappedCidr,
                Allow = proxy.Allow is null
                    ? new List<string> { "tcp", "udp", "icmp" }
                    : NormalizeStrings(proxy.Allow),
            });
        }

        return result;
    }

    private static string NormalizeCompressionAlgo(string? value)
    {
        var trimmed = value?.Trim() ?? "";
        if (trimmed.Length == 0 || string.Equals(trimmed, "None", StringComparison.OrdinalIgnoreCase))
        {
            return "None";
        }

        if (string.Equals(trimmed, "Zstd", StringComparison.OrdinalIgnoreCase))
        {
            return "Zstd";
        }

        if (string.Equals(trimmed, "Lzo", StringComparison.OrdinalIgnoreCase))
        {
            return "Lzo";
        }

        return trimmed;
    }

    private static List<PortForwardRule> NormalizePortForwards(List<PortForwardRule>? forwards)
    {
        var result = new List<PortForwardRule>();
        if (forwards is null)
        {
            return result;
        }

        foreach (var forward in forwards)
        {
            if (forward is null)
            {
                continue;
            }

            result.Add(new PortForwardRule
            {
                BindAddr = (forward.BindAddr ?? "").Trim(),
                DstAddr = (forward.DstAddr ?? "").Trim(),
                Proto = string.IsNullOrWhiteSpace(forward.Proto)
                    ? "tcp"
                    : forward.Proto.Trim().ToLowerInvariant(),
                Comment = string.IsNullOrWhiteSpace(forward.Comment) ? null : forward.Comment.Trim(),
            });
        }

        return result;
    }

    private static List<DnsZone> NormalizeDnsZones(List<DnsZone>? zones)
    {
        var result = new List<DnsZone>();
        if (zones is null)
        {
            return result;
        }

        foreach (var zone in zones)
        {
            if (zone is null)
            {
                continue;
            }

            var records = new List<DnsRecord>();
            if (zone.Records is not null)
            {
                foreach (var record in zone.Records)
                {
                    if (record is null)
                    {
                        continue;
                    }

                    records.Add(new DnsRecord
                    {
                        Name = (record.Name ?? "").Trim(),
                        Type = string.IsNullOrWhiteSpace(record.Type) ? "A" : record.Type.Trim().ToUpperInvariant(),
                        Ttl = record.Ttl,
                        Value = record.Value ?? "",
                    });
                }
            }

            result.Add(new DnsZone
            {
                Origin = (zone.Origin ?? "").Trim(),
                Ttl = zone.Ttl,
                Records = records,
            });
        }

        return result;
    }
}
