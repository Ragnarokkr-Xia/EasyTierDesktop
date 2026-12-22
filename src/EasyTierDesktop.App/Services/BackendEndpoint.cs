using EasyTierDesktop.Contracts.Platform;

namespace EasyTierDesktop.App.Services;

public sealed record BackendEndpoint(string SocketPath, bool IsWindowsPipe = false, string? DataDirectory = null)
{
    public static BackendEndpoint Default()
    {
        var dataDirectory = ResolveDataDirectory();
        var socketPath = ResolveSocketPath(dataDirectory);
        var isPipe = IsPipePath(socketPath) ||
            (OperatingSystem.IsWindows() &&
             string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("EASYTIER_DESKTOP_SOCKET")));
        return new BackendEndpoint(socketPath, isPipe, dataDirectory);
    }

    public static bool IsPipePath(string path) =>
        !string.IsNullOrEmpty(path) &&
        path.StartsWith(@"\\.\pipe\", StringComparison.OrdinalIgnoreCase);

    public static string DefaultWindowsPipePath() =>
        WindowsPipeIdentity.ResolvePipePath(
            Environment.GetEnvironmentVariable("EASYTIER_DESKTOP_SOCKET"),
            Environment.GetEnvironmentVariable(WindowsPipeIdentity.PipeNameEnvironmentVariable));

    private static string ResolveDataDirectory()
    {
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
        if (string.IsNullOrWhiteSpace(home))
        {
            home = Environment.GetEnvironmentVariable("HOME") ?? "";
        }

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
}
