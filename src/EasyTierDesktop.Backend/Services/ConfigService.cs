using System.Text;
using EasyTierDesktop.Backend.Domain;
using EasyTierDesktop.Backend.Storage;
using EasyTierDesktop.Contracts.Dto;
using EasyTierDesktop.Contracts.Protocol;

namespace EasyTierDesktop.Backend.Services;

public sealed class ConfigService
{
    private readonly ConfigRepository _repo;
    private readonly ReconnectCacheRepository? _reconnect;
    private readonly Action<string>? _logWarning;

    public ConfigService(
        ConfigRepository repo,
        ReconnectCacheRepository? reconnect = null,
        Action<string>? logWarning = null)
    {
        _repo = repo ?? throw new ArgumentNullException(nameof(repo));
        _reconnect = reconnect;
        _logWarning = logWarning;
    }

    public NetworkConfig Create(string locale)
    {
        var chinese = (locale ?? "").TrimStart().StartsWith("zh", StringComparison.OrdinalIgnoreCase);
        var instanceName = _repo.GenerateUniqueInstanceName();
        var config = new NetworkConfig
        {
            InstanceName = instanceName,
            DisplayName = GenerateDisplayName(chinese),
        };
        _repo.Upsert(config);
        return config;
    }

    public NetworkConfig Get(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new DomainException(ErrorCodes.NotFound, $"Config not found: {name}");
        }

        return _repo.Get(name)
            ?? throw new DomainException(ErrorCodes.NotFound, $"Config not found: {name}");
    }

    public NetworkConfig Save(NetworkConfig config)
    {
        if (config is null)
        {
            throw new DomainException(ErrorCodes.ValidationFailed, "Config is required.");
        }

        if (string.IsNullOrWhiteSpace(config.InstanceName))
        {
            throw new DomainException(ErrorCodes.ValidationFailed, "Instance name is required.");
        }

        if (_repo.Get(config.InstanceName) is null)
        {
            throw new DomainException(ErrorCodes.NotFound, $"Config not found: {config.InstanceName}");
        }

        var normalized = NetworkConfigNormalizer.Normalize(config);
        var errors = ConfigValidator.Validate(normalized);
        if (errors.Count > 0)
        {
            throw new DomainException(ErrorCodes.ValidationFailed, string.Join("; ", errors));
        }

        _repo.Upsert(normalized);
        return normalized;
    }

    public void Rename(string name, string displayName)
    {
        if (string.IsNullOrWhiteSpace(displayName))
        {
            throw new DomainException(ErrorCodes.ValidationFailed, "Display name is required.");
        }

        if (string.IsNullOrWhiteSpace(name) || !_repo.Rename(name, displayName))
        {
            throw new DomainException(ErrorCodes.NotFound, $"Config not found: {name}");
        }
    }

    public void Delete(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || !_repo.Delete(name))
        {
            throw new DomainException(ErrorCodes.NotFound, $"Config not found: {name}");
        }

        _reconnect?.Remove(name);
    }

    public NetworkConfig Reset(string name)
    {
        var existing = Get(name);
        var reset = new NetworkConfig
        {
            InstanceName = existing.InstanceName,
            DisplayName = existing.DisplayName,
        };
        _repo.Upsert(reset);
        return reset;
    }

    public NetworkConfig ImportFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new DomainException(ErrorCodes.ValidationFailed, "Import path is required.");
        }

        string toml;
        try
        {
            toml = File.ReadAllText(path, Encoding.UTF8);
        }
        catch (ArgumentException ex)
        {
            throw new DomainException(ErrorCodes.ValidationFailed, $"Invalid import path: {ex.Message}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            throw new DomainException(ErrorCodes.IoError, $"Failed to read file: {ex.Message}");
        }

        var instanceName = _repo.GenerateUniqueInstanceName();
        var config = NetworkConfigToml.Read(toml, instanceName, GenerateDisplayName(chinese: false));
        config = NetworkConfigNormalizer.Normalize(config);
        var errors = ConfigValidator.Validate(config);
        if (errors.Count > 0)
        {
            throw new DomainException(ErrorCodes.ValidationFailed, string.Join("; ", errors));
        }

        _repo.Upsert(config);
        return config;
    }

    public string ExportFile(string name, string path)
    {
        var config = Get(name);
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new DomainException(ErrorCodes.ValidationFailed, "Export path is required.");
        }

        var finalPath = path.EndsWith(".toml", StringComparison.OrdinalIgnoreCase)
            ? path
            : path + ".toml";

        try
        {
            var directory = Path.GetDirectoryName(finalPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var toml = NetworkConfigToml.Write(config, includeInstanceName: false);
            File.WriteAllText(finalPath, toml, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }
        catch (ArgumentException ex)
        {
            throw new DomainException(ErrorCodes.ValidationFailed, $"Invalid export path: {ex.Message}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            throw new DomainException(ErrorCodes.IoError, $"Failed to export config: {ex.Message}");
        }

        return finalPath;
    }

    private string GenerateDisplayName(bool chinese)
    {
        var prefix = chinese ? "新配置" : "New Configuration";
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var config in _repo.List(_logWarning))
        {
            if (config.DisplayName is not null)
            {
                existing.Add(config.DisplayName);
            }
        }

        var index = 1;
        while (existing.Contains($"{prefix} {index}"))
        {
            index++;
        }

        return $"{prefix} {index}";
    }

}
