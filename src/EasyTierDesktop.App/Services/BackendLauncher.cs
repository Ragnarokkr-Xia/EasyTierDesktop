using System.Diagnostics;

namespace EasyTierDesktop.App.Services;

public static class BackendLauncher
{
    private const string BackendName = "EasyTierDesktop.Backend";

    public static string? FindExecutable()
    {
        var envPath = Environment.GetEnvironmentVariable("EASYTIER_DESKTOP_BACKEND");
        if (!string.IsNullOrWhiteSpace(envPath))
        {
            return envPath;
        }

        var sibling = FindSiblingExecutable(AppContext.BaseDirectory);
        if (sibling is not null)
        {
            return sibling;
        }

        var roots = new[]
        {
            AppContext.BaseDirectory,
            Environment.CurrentDirectory,
        };

        foreach (var root in roots)
        {
            if (string.IsNullOrWhiteSpace(root))
            {
                continue;
            }

            var directory = new DirectoryInfo(root);
            while (directory is not null)
            {
                foreach (var configuration in new[] { "Debug", "Release" })
                {
                    var candidate = Path.Combine(
                        directory.FullName,
                        "src",
                        BackendName,
                        "bin",
                        configuration,
                        "net11.0",
                        ExecutableFileName());
                    if (File.Exists(candidate))
                    {
                        return candidate;
                    }
                }

                directory = directory.Parent;
            }
        }

        return null;
    }

    public static Process? StartDetached(BackendEndpoint endpoint)
    {
        return StartDetached(endpoint, out _);
    }

    public static Process? StartDetached(BackendEndpoint endpoint, out string? error)
    {
        error = null;
        if (endpoint is null)
        {
            error = "Backend endpoint is required.";
            return null;
        }

        var executable = FindExecutable();
        if (string.IsNullOrWhiteSpace(executable))
        {
            error = "Backend executable not found. Set EASYTIER_DESKTOP_BACKEND or build EasyTierDesktop.Backend.";
            return null;
        }

        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = executable,
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
                RedirectStandardInput = false,
                RedirectStandardOutput = false,
                RedirectStandardError = false,
            };
            startInfo.ArgumentList.Add("--socket");
            startInfo.ArgumentList.Add(endpoint.SocketPath);
            if (!string.IsNullOrWhiteSpace(endpoint.DataDirectory))
            {
                startInfo.ArgumentList.Add("--data-dir");
                startInfo.ArgumentList.Add(endpoint.DataDirectory);
            }

            return Process.Start(startInfo);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            error = $"Failed to start backend '{executable}': {ex.Message}";
            return null;
        }
    }

    private static string? FindSiblingExecutable(string directory)
    {
        foreach (var fileName in new[] { ExecutableFileName(), BackendName + ".exe", BackendName })
        {
            var candidate = Path.Combine(directory, fileName);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    private static string ExecutableFileName() =>
        OperatingSystem.IsWindows() ? BackendName + ".exe" : BackendName;
}
