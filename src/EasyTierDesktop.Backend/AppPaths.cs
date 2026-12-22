using EasyTierDesktop.Contracts.Platform;

namespace EasyTierDesktop.Backend;

public sealed record AppPaths(
    string DataDirectory,
    string DatabasePath,
    string SettingsPath,
    string SocketPath,
    string LogsDirectory)
{
    public static AppPaths Resolve(string? dataDirOverride = null)
    {
        var dataDirectory = ResolveDataDirectory(dataDirOverride);
        var databasePath = Path.Combine(dataDirectory, "easytier-desktop.db");
        var settingsPath = Path.Combine(dataDirectory, "settings.json");
        var logsDirectory = Path.Combine(dataDirectory, "logs");
        var socketPath = ResolveSocketPath(dataDirectory);

        return new AppPaths(dataDirectory, databasePath, settingsPath, socketPath, logsDirectory);
    }

    private static string ResolveDataDirectory(string? dataDirOverride)
    {
        if (!string.IsNullOrWhiteSpace(dataDirOverride))
        {
            return dataDirOverride;
        }

        var envDataDir = Environment.GetEnvironmentVariable("EASYTIER_DESKTOP_DATA_DIR");
        if (!string.IsNullOrWhiteSpace(envDataDir))
        {
            return envDataDir;
        }

        if (OperatingSystem.IsWindows())
        {
            var appData = Environment.GetEnvironmentVariable("APPDATA");
            if (string.IsNullOrWhiteSpace(appData))
            {
                appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            }

            return Path.Combine(appData, "EasyTierDesktop");
        }

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (OperatingSystem.IsMacOS())
        {
            return Path.Combine(home, "Library", "Application Support", "EasyTierDesktop");
        }

        var xdgConfig = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        if (!string.IsNullOrWhiteSpace(xdgConfig))
        {
            return Path.Combine(xdgConfig, "EasyTierDesktop");
        }

        return Path.Combine(home, ".config", "EasyTierDesktop");
    }

    private static string ResolveSocketPath(string dataDirectory)
    {
        if (OperatingSystem.IsWindows())
        {
            return DefaultWindowsPipePath();
        }

        var envSocket = Environment.GetEnvironmentVariable("EASYTIER_DESKTOP_SOCKET");
        if (!string.IsNullOrWhiteSpace(envSocket))
        {
            return envSocket;
        }

        var xdgRuntime = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
        if (!string.IsNullOrWhiteSpace(xdgRuntime))
        {
            return Path.Combine(xdgRuntime, "easytier-desktop", "backend.sock");
        }

        return Path.Combine(dataDirectory, "backend.sock");
    }

    public static string DefaultWindowsPipePath() =>
        WindowsPipeIdentity.ResolvePipePath(
            Environment.GetEnvironmentVariable("EASYTIER_DESKTOP_SOCKET"),
            Environment.GetEnvironmentVariable(WindowsPipeIdentity.PipeNameEnvironmentVariable));
}
