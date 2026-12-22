using System.Text.Json;
using EasyTierDesktop.Contracts.Dto;
using EasyTierDesktop.Contracts.Protocol;

namespace EasyTierDesktop.Backend.Services;

public sealed class SettingsService
{
    private readonly string _path;

    public SettingsService(string path)
    {
        _path = path;
    }

    public AppSettings Load()
    {
        try
        {
            if (!File.Exists(_path))
            {
                return Normalize(new AppSettings());
            }

            var json = File.ReadAllText(_path);
            var loaded = JsonSerializer.Deserialize<AppSettings>(json, ProtocolJson.Options);
            return Normalize(loaded ?? new AppSettings());
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            return Normalize(new AppSettings());
        }
    }

    public AppSettings Save(AppSettings settings)
    {
        var normalized = Normalize(settings);
        var directory = Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var json = JsonSerializer.Serialize(
            normalized,
            new JsonSerializerOptions(ProtocolJson.Options) { WriteIndented = true });
        var tempPath = _path + ".tmp-" + Guid.NewGuid().ToString("N");
        var mode = UnixFileMode.UserRead | UnixFileMode.UserWrite;

        try
        {
            if (!OperatingSystem.IsWindows())
            {
                var options = new FileStreamOptions
                {
                    Mode = FileMode.CreateNew,
                    Access = FileAccess.Write,
                    Share = FileShare.None,
                    UnixCreateMode = mode,
                };
                using (var stream = new FileStream(tempPath, options))
                using (var writer = new StreamWriter(stream))
                {
                    writer.Write(json);
                    writer.Flush();
                }

                File.SetUnixFileMode(tempPath, mode);
            }
            else
            {
                File.WriteAllText(tempPath, json);
            }

            File.Move(tempPath, _path, overwrite: true);
        }
        catch
        {
            try
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }
            catch
            {
                // Best-effort cleanup of temp file after a failed save.
            }

            throw;
        }

        return normalized;
    }

    public static AppSettings Normalize(AppSettings settings)
    {
        settings ??= new AppSettings();
        var configServer = settings.ConfigServer;

        return new AppSettings
        {
            ThemeMode = NormalizeTheme(settings.ThemeMode),
            Language = NormalizeLanguage(settings.Language),
            AutoReconnect = settings.AutoReconnect,
            HideServerNodes = settings.HideServerNodes,
            LogLevel = Math.Clamp(settings.LogLevel, 0, 3),
            MaxLogEntries = Math.Clamp(settings.MaxLogEntries, 1, 1000),
            ConfigServer = new ConfigServerSettings
            {
                Url = configServer?.Url ?? "",
                Hostname = configServer?.Hostname ?? "",
                MachineId = configServer?.MachineId ?? "",
                SecureMode = configServer?.SecureMode ?? false,
                AutoConnect = configServer?.AutoConnect ?? false,
            },
        };
    }

    private static string NormalizeTheme(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "auto";
        }

        var trimmed = value.Trim();
        if (trimmed.Equals("auto", StringComparison.OrdinalIgnoreCase))
        {
            return "auto";
        }

        if (trimmed.Equals("light", StringComparison.OrdinalIgnoreCase))
        {
            return "light";
        }

        if (trimmed.Equals("dark", StringComparison.OrdinalIgnoreCase))
        {
            return "dark";
        }

        return "auto";
    }

    private static string NormalizeLanguage(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "system";
        }

        var trimmed = value.Trim();
        if (trimmed.Equals("system", StringComparison.OrdinalIgnoreCase))
        {
            return "system";
        }

        if (trimmed.Equals("zh-CN", StringComparison.OrdinalIgnoreCase))
        {
            return "zh-CN";
        }

        if (trimmed.Equals("zh-TW", StringComparison.OrdinalIgnoreCase))
        {
            return "zh-TW";
        }

        if (trimmed.Equals("en", StringComparison.OrdinalIgnoreCase))
        {
            return "en";
        }

        return "system";
    }
}
