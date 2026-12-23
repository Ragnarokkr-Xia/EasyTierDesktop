using System.Runtime.InteropServices;
using EasyTierDesktop.Backend.Hosting;
using EasyTierDesktop.Backend.Ipc;
using EasyTierDesktop.Backend.Services;
using EasyTierDesktop.Contracts.Dto;
using EasyTierDesktop.Contracts.Platform;

namespace EasyTierDesktop.Backend;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        string? socketPath = null;
        string? dataDirectory = null;
        string? ffiPath = null;
        string? socketDirectoryMode = null;
        string? socketFileMode = null;
        string? pipeName = null;
        string? pipeAcl = null;

        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            var name = arg;
            string? value = null;
            var equalsIndex = arg.IndexOf('=');
            if (arg.StartsWith("--", StringComparison.Ordinal) && equalsIndex > 0)
            {
                name = arg[..equalsIndex];
                value = arg[(equalsIndex + 1)..];
            }

            switch (name)
            {
                case "--socket":
                case "--data-dir":
                case "--ffi":
                case "--socket-dir-mode":
                case "--socket-mode":
                case "--pipe-name":
                case "--pipe-acl":
                    if (value is null)
                    {
                        if (i + 1 >= args.Length)
                        {
                            WriteUsage();
                            return 2;
                        }

                        value = args[++i];
                    }

                    if (string.IsNullOrWhiteSpace(value))
                    {
                        WriteUsage();
                        return 2;
                    }

                    if (name == "--socket")
                    {
                        socketPath = value;
                    }
                    else if (name == "--data-dir")
                    {
                        dataDirectory = value;
                    }
                    else if (name == "--socket-dir-mode")
                    {
                        socketDirectoryMode = value;
                    }
                    else if (name == "--socket-mode")
                    {
                        socketFileMode = value;
                    }
                    else if (name == "--pipe-name")
                    {
                        pipeName = value;
                    }
                    else if (name == "--pipe-acl")
                    {
                        pipeAcl = value;
                    }
                    else
                    {
                        ffiPath = value;
                    }

                    break;

                default:
                    WriteUsage();
                    return 2;
            }
        }

        if (ffiPath is not null)
        {
            Environment.SetEnvironmentVariable("EASYTIER_FFI_PATH", ffiPath);
        }

        SocketPermissions socketPermissions;
        try
        {
            socketPermissions = SocketPermissions.Resolve(socketDirectoryMode, socketFileMode);
        }
        catch (ArgumentException ex)
        {
            Console.Error.WriteLine($"Error: {ex.Message}");
            WriteUsage();
            return 2;
        }

        WindowsPipeAclOptions? pipeAclOptions;
        try
        {
            pipeAclOptions = WindowsPipeAclOptions.Resolve(pipeAcl);
        }
        catch (ArgumentException ex)
        {
            Console.Error.WriteLine($"Error: {ex.Message}");
            WriteUsage();
            return 2;
        }

        if (OperatingSystem.IsWindows() && pipeName is not null && socketPath is not null)
        {
            Console.Error.WriteLine("Error: --socket and --pipe-name cannot both be specified on Windows.");
            WriteUsage();
            return 2;
        }

        var paths = AppPaths.Resolve(dataDirectory);
        if (socketPath is not null)
        {
            paths = paths with
            {
                SocketPath = OperatingSystem.IsWindows()
                    ? WindowsPipeIdentity.NormalizePipePath(socketPath)
                    : socketPath,
            };
        }
        else if (pipeName is not null)
        {
            if (!OperatingSystem.IsWindows())
            {
                Console.Error.WriteLine("Error: --pipe-name is only supported on Windows.");
                WriteUsage();
                return 2;
            }

            paths = paths with { SocketPath = WindowsPipeIdentity.NormalizePipePath(pipeName) };
        }

        using var cts = new CancellationTokenSource();
        ConsoleCancelEventHandler cancelHandler = (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            cts.Cancel();
        };
        Console.CancelKeyPress += cancelHandler;

        var registrations = new List<PosixSignalRegistration>();
        if (!OperatingSystem.IsWindows())
        {
            try
            {
                registrations.Add(PosixSignalRegistration.Create(PosixSignal.SIGTERM, context =>
                {
                    context.Cancel = true;
                    cts.Cancel();
                }));
                registrations.Add(PosixSignalRegistration.Create(PosixSignal.SIGINT, context =>
                {
                    context.Cancel = true;
                    cts.Cancel();
                }));
            }
            catch (PlatformNotSupportedException)
            {
                // Console.CancelKeyPress remains the fallback where POSIX signals are unavailable.
            }
        }

        await using var host = new BackendHost(
            paths,
            socketPermissions: socketPermissions,
            pipeAcl: pipeAclOptions);
        try
        {
            bool started;
            try
            {
                started = await host.StartAsync(cts.Token);
            }
            catch (OperationCanceledException)
            {
                return 0;
            }
            catch (Exception ex)
            {
                ReportStartupFailure(paths, ex);
                return 1;
            }

            if (!started)
            {
                return 0;
            }

            try
            {
                await host.WaitForShutdownAsync().WaitAsync(cts.Token);
            }
            catch (OperationCanceledException)
            {
            }

            return 0;
        }
        finally
        {
            Console.CancelKeyPress -= cancelHandler;
            foreach (var registration in registrations)
            {
                registration.Dispose();
            }
        }
    }

    private static void ReportStartupFailure(AppPaths paths, Exception ex)
    {
        var message = $"Backend startup failed: {ex.Message}";
        try
        {
            Console.Error.WriteLine(message);
        }
        catch
        {
            // Console may be unavailable for windowed hosts.
        }

        try
        {
            new RollingFileLogWriter(paths.LogsDirectory)
                .Write(DateTimeOffset.UtcNow, LogLevel.Error, "backend", message);
        }
        catch
        {
            // File diagnostics are best effort.
        }
    }

    private static void WriteUsage()
    {
        Console.Error.WriteLine(
            "Usage: EasyTierDesktop.Backend [--socket <path>] [--data-dir <path>] [--ffi <path>] " +
            "[--socket-dir-mode <octal>] [--socket-mode <octal>] " +
            "[--pipe-name <name>] [--pipe-acl <list>]");
    }
}
