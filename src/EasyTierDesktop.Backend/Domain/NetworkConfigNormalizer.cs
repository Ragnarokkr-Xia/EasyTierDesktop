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
            EnableKcpProxy = config.EnableKcpProxy,
            DisableKcpInput = config.DisableKcpInput,
            EnableQuicProxy = config.EnableQuicProxy,
            DisableQuicInput = config.DisableQuicInput,
            DisableRelayKcp = config.DisableRelayKcp,
            DisableRelayQuic = config.DisableRelayQuic,
            EnableRelayForeignNetworkKcp = config.EnableRelayForeignNetworkKcp,
            EnableRelayForeignNetworkQuic = config.EnableRelayForeignNetworkQuic,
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
}
