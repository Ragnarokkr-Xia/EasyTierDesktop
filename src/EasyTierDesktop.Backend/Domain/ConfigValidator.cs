using EasyTierDesktop.Contracts.Dto;

namespace EasyTierDesktop.Backend.Domain;

public static class ConfigValidator
{
    private static readonly HashSet<string> AllowedProxyProtocols = new(StringComparer.Ordinal)
    {
        "tcp",
        "udp",
        "icmp",
    };

    public static IReadOnlyList<string> Validate(NetworkConfig config)
    {
        var errors = new List<string>();
        if (config is null)
        {
            errors.Add("Config is required.");
            return errors;
        }

        if (string.IsNullOrWhiteSpace(config.InstanceName))
        {
            errors.Add("Instance name is required.");
        }

        if (string.IsNullOrWhiteSpace(config.DisplayName))
        {
            errors.Add("Display name is required.");
        }

        var seenUris = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (config.Servers is not null)
        {
            foreach (var server in config.Servers)
            {
                if (server is null)
                {
                    continue;
                }

                if (!string.IsNullOrWhiteSpace(server.Uri) && !seenUris.Add(server.Uri))
                {
                    errors.Add($"Duplicate server URI: {server.Uri}");
                }
            }
        }

        var seenCidrs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (config.ProxyNetworks is not null)
        {
            foreach (var proxy in config.ProxyNetworks)
            {
                if (proxy is null)
                {
                    continue;
                }

                if (string.IsNullOrWhiteSpace(proxy.Cidr))
                {
                    errors.Add("Proxy network CIDR is required.");
                }
                else if (!seenCidrs.Add(proxy.Cidr))
                {
                    errors.Add($"Duplicate proxy network CIDR: {proxy.Cidr}");
                }

                if (proxy.Allow is null || proxy.Allow.Count == 0)
                {
                    errors.Add("Proxy network allow list must not be empty.");
                    continue;
                }

                foreach (var protocol in proxy.Allow)
                {
                    if (!AllowedProxyProtocols.Contains(protocol))
                    {
                        errors.Add($"Unsupported proxy protocol: {protocol}. Allowed values are tcp, udp, icmp.");
                    }
                }
            }
        }

        return errors;
    }
}
