using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using EasyTierDesktop.Backend.Interop;
using EasyTierDesktop.Backend.Ipc;
using EasyTierDesktop.Backend.Services;
using EasyTierDesktop.Backend.Storage;
using EasyTierDesktop.Contracts.Dto;
using EasyTierDesktop.Contracts.Protocol;

namespace EasyTierDesktop.Backend.Hosting;

public sealed class BackendHost : IAsyncDisposable
{
    private static readonly object ProcessLockSync = new();
    private static readonly HashSet<string> ProcessLocks = new(StringComparer.Ordinal);

    private readonly AppPaths _paths;
    private readonly SocketPermissions _socketPermissions;
    private readonly WindowsPipeAclOptions? _pipeAcl;
    private readonly IFfiRuntime? _injectedFfi;
    private readonly string _backendVersion;
    private readonly Func<DateTimeOffset>? _now;
    private readonly object _lifecycleSync = new();
    private readonly TaskCompletionSource<bool> _shutdownTcs =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private FileStream? _lockStream;
    private string? _lockKey;
    private bool _hasLock;
    private Task? _stopTask;
    private bool _disposed;
    private CancellationTokenRegistration _shutdownRegistration;
    private bool _shutdownRegistrationSet;

    private AppDatabase? _db;
    private ReconnectCacheRepository? _reconnect;
    private SettingsService? _settingsService;
    private LogService? _logService;
    private IFfiRuntime? _ffi;
    private RuntimeService? _runtimeService;
    private ConfigServerService? _configServerService;
    private IpcServer? _server;
    private RelayPublisher? _relay;

    private Action<RuntimeStateChange>? _runtimeStateHandler;
    private Action<string>? _runtimeLogsHandler;
    private Action<string>? _runtimeSnapshotHandler;
    private Action<ConfigServerStatus>? _configServerStateHandler;
    private Action<IReadOnlyList<RemoteSummary>>? _configServerInstancesHandler;
    private Action<string>? _configServerErrorHandler;

    public BackendHost(
        AppPaths paths,
        IFfiRuntime? ffi = null,
        string? backendVersion = null,
        Func<DateTimeOffset>? now = null,
        SocketPermissions? socketPermissions = null,
        WindowsPipeAclOptions? pipeAcl = null)
    {
        _paths = paths ?? throw new ArgumentNullException(nameof(paths));
        _socketPermissions = socketPermissions ?? SocketPermissions.Default;
        _pipeAcl = pipeAcl;
        _injectedFfi = ffi;
        _backendVersion = string.IsNullOrWhiteSpace(backendVersion)
            ? ResolveBackendVersion()
            : backendVersion!;
        _now = now;
    }

    public AppPaths Paths => _paths;

    public RuntimeService? Runtime => _runtimeService;

    public ConfigServerService? ConfigServer => _configServerService;

    public SettingsService? Settings => _settingsService;

    public LogService? Log => _logService;

    public IpcServer? Server => _server;

    public bool IsStarted { get; private set; }

    public async Task<bool> StartAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        lock (_lifecycleSync)
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(BackendHost));
            }

            if (IsStarted)
            {
                return true;
            }

            if (_stopTask is not null)
            {
                throw new InvalidOperationException("Backend host has already been stopped.");
            }
        }

        if (!TryAcquireLock())
        {
            return false;
        }

        try
        {
            var settingsService = new SettingsService(_paths.SettingsPath);
            var db = OpenDatabaseWithRecovery(out var databaseWarning);
            var configs = new ConfigRepository(db);
            var reconnect = new ReconnectCacheRepository(db);
            var logRepo = new LogRepository(db);
            var logService = new LogService(
                logRepo,
                () => settingsService.Load(),
                _paths.LogsDirectory,
                consoleOutput: Console.Out);
            if (databaseWarning is not null)
            {
                try
                {
                    logService.Warning("backend", databaseWarning);
                }
                catch
                {
                    // Database recovery warning logging is best effort.
                }
            }

            var ffi = _injectedFfi ?? new FfiRuntime();
            var runtime = new RuntimeService(
                ffi,
                configs,
                reconnect,
                logService,
                () => settingsService.Load(),
                _now);
            var configServer = new ConfigServerService(ffi, settingsService, runtime, logService);
            var configService = new ConfigService(
                configs,
                reconnect,
                message =>
                {
                    try
                    {
                        logService.Warning("config", message);
                    }
                    catch
                    {
                        // Config warning logging must not break config operations.
                    }
                });

            _settingsService = settingsService;
            _db = db;
            _reconnect = reconnect;
            _logService = logService;
            _ffi = ffi;
            _runtimeService = runtime;
            _configServerService = configServer;

            var privileged = IsPrivileged();
            var relay = new RelayPublisher();
            var endpoint = IpcEndpoint.FromPath(_paths.SocketPath);
            var router = new CommandRouter(
                configs,
                configService,
                runtime,
                configServer,
                logService,
                settingsService,
                ffi,
                relay,
                _paths.SocketPath,
                _backendVersion,
                privileged,
                requestShutdown: () => _ = StopFromCommandAsync());
            var server = new IpcServer(endpoint, router, _socketPermissions, _pipeAcl);
            relay.Target = server;
            _relay = relay;
            _server = server;

            _runtimeStateHandler = change => relay.Publish(EventTopics.RuntimeStateChanged, change);
            _runtimeLogsHandler = name => relay.Publish(
                EventTopics.RuntimeLogsChanged,
                new InstanceEvent { InstanceName = name });
            _runtimeSnapshotHandler = name => relay.Publish(
                EventTopics.RuntimeSnapshotChanged,
                new InstanceEvent { InstanceName = name });
            _configServerStateHandler = status => relay.Publish(
                EventTopics.ConfigServerStateChanged,
                status);
            _configServerInstancesHandler = list => relay.Publish(
                EventTopics.ConfigServerInstancesChanged,
                new ConfigServerInstancesChangedEvent
                {
                    Remote = list?.ToList() ?? new List<RemoteSummary>(),
                });
            _configServerErrorHandler = message => relay.Publish(
                EventTopics.ConfigServerError,
                new ConfigServerErrorEvent { Message = message ?? "" });

            runtime.StateChanged += _runtimeStateHandler;
            runtime.LogsChanged += _runtimeLogsHandler;
            runtime.SnapshotChanged += _runtimeSnapshotHandler;
            configServer.StateChanged += _configServerStateHandler;
            configServer.InstancesChanged += _configServerInstancesHandler;
            configServer.ErrorOccurred += _configServerErrorHandler;

            await server.StartAsync(ct).ConfigureAwait(false);

            relay.Publish(
                EventTopics.BackendStatusChanged,
                new BackendStatus
                {
                    FfiLoaded = ffi.IsAvailable,
                    Privileged = privileged,
                    Message = ffi.UnavailableReason,
                });

            runtime.StartMonitor();

            var settings = settingsService.Load();
            if (settings.AutoReconnect && ffi.IsAvailable)
            {
                if (reconnect.LoadAll().Count > 0)
                {
                    try
                    {
                        await runtime.ReconnectCachedAsync().ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        logService.Warning("backend", $"Startup reconnect failed: {ex.Message}");
                    }
                }
            }

            try
            {
                await configServer.InitializeAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                logService.Warning("backend", $"Config Server initialization failed: {ex.Message}");
            }

            try
            {
                logService.Info("backend", $"Backend started (PID {Environment.ProcessId}).");
            }
            catch
            {
                // Logging startup must not fail the backend.
            }

            lock (_lifecycleSync)
            {
                IsStarted = true;
                if (ct.CanBeCanceled)
                {
                    _shutdownRegistration = ct.Register(
                        static state =>
                        {
                            var host = (BackendHost)state!;
                            _ = host.StopAsync();
                        },
                        this);
                    _shutdownRegistrationSet = true;
                }
            }

            return true;
        }
        catch
        {
            await StopCoreAsync().ConfigureAwait(false);
            lock (_lifecycleSync)
            {
                _stopTask = null;
            }

            throw;
        }
    }

    public Task WaitForShutdownAsync() => _shutdownTcs.Task;

    private async Task StopFromCommandAsync()
    {
        // Give the IPC response frame time to flush before the server is torn down.
        try
        {
            await Task.Delay(100).ConfigureAwait(false);
        }
        catch
        {
        }

        try
        {
            await StopAsync().ConfigureAwait(false);
        }
        catch
        {
            // Shutdown cleanup is best effort.
        }
    }

    public Task StopAsync()
    {
        lock (_lifecycleSync)
        {
            _stopTask ??= StopCoreAsync();
            return _stopTask;
        }
    }

    public async ValueTask DisposeAsync()
    {
        lock (_lifecycleSync)
        {
            _disposed = true;
        }

        try
        {
            await StopAsync().ConfigureAwait(false);
        }
        catch
        {
            // Disposal must not throw.
        }
    }

    private async Task StopCoreAsync()
    {
        var runtime = _runtimeService;
        var configServer = _configServerService;
        var reconnect = _reconnect;
        var server = _server;
        var ffi = _ffi;

        try
        {
            if (runtime is not null)
            {
                await runtime.StopMonitorAsync().ConfigureAwait(false);
            }
        }
        catch
        {
            // Shutdown cleanup is best effort.
        }

        try
        {
            if (configServer is not null)
            {
                await configServer.DisposeAsync().ConfigureAwait(false);
            }
        }
        catch
        {
            // Shutdown cleanup is best effort.
        }

        if (reconnect is not null)
        {
            IReadOnlyDictionary<string, string>? cached = null;
            try
            {
                cached = reconnect.LoadAll();
            }
            catch
            {
                cached = null;
            }

            try
            {
                if (runtime is not null)
                {
                    await runtime.StopAllAsync().ConfigureAwait(false);
                }
            }
            catch
            {
                // Shutdown cleanup is best effort.
            }

            if (cached is not null)
            {
                foreach (var (name, json) in cached)
                {
                    try
                    {
                        reconnect.Put(name, json);
                    }
                    catch
                    {
                        // Reconnect cache preservation is best effort.
                    }
                }
            }
        }

        if (runtime is not null)
        {
            if (_runtimeStateHandler is not null)
            {
                try
                {
                    runtime.StateChanged -= _runtimeStateHandler;
                }
                catch
                {
                    // Unsubscribe is best effort.
                }
            }

            if (_runtimeLogsHandler is not null)
            {
                try
                {
                    runtime.LogsChanged -= _runtimeLogsHandler;
                }
                catch
                {
                    // Unsubscribe is best effort.
                }
            }

            if (_runtimeSnapshotHandler is not null)
            {
                try
                {
                    runtime.SnapshotChanged -= _runtimeSnapshotHandler;
                }
                catch
                {
                    // Unsubscribe is best effort.
                }
            }
        }

        if (configServer is not null)
        {
            if (_configServerStateHandler is not null)
            {
                try
                {
                    configServer.StateChanged -= _configServerStateHandler;
                }
                catch
                {
                    // Unsubscribe is best effort.
                }
            }

            if (_configServerInstancesHandler is not null)
            {
                try
                {
                    configServer.InstancesChanged -= _configServerInstancesHandler;
                }
                catch
                {
                    // Unsubscribe is best effort.
                }
            }

            if (_configServerErrorHandler is not null)
            {
                try
                {
                    configServer.ErrorOccurred -= _configServerErrorHandler;
                }
                catch
                {
                    // Unsubscribe is best effort.
                }
            }
        }

        _runtimeStateHandler = null;
        _runtimeLogsHandler = null;
        _runtimeSnapshotHandler = null;
        _configServerStateHandler = null;
        _configServerInstancesHandler = null;
        _configServerErrorHandler = null;

        try
        {
            if (server is not null)
            {
                await server.DisposeAsync().ConfigureAwait(false);
            }
        }
        catch
        {
            // Shutdown cleanup is best effort.
        }

        try
        {
            if (ffi is not null)
            {
                await ffi.DisposeAsync().ConfigureAwait(false);
            }
        }
        catch
        {
            // Shutdown cleanup is best effort.
        }

        CancellationTokenRegistration registration = default;
        var hasRegistration = false;
        lock (_lifecycleSync)
        {
            registration = _shutdownRegistration;
            hasRegistration = _shutdownRegistrationSet;
            _shutdownRegistration = default;
            _shutdownRegistrationSet = false;
            IsStarted = false;
        }

        if (hasRegistration)
        {
            try
            {
                registration.Unregister();
            }
            catch
            {
                // Registration cleanup is best effort.
            }
        }

        ReleaseLock();
        _shutdownTcs.TrySetResult(true);
    }

    private AppDatabase OpenDatabaseWithRecovery(out string? warning)
    {
        warning = null;
        try
        {
            return new AppDatabase(_paths.DatabasePath);
        }
        catch (Exception ex)
        {
            var timestamp = DateTimeOffset.UtcNow.ToString(
                "yyyyMMdd'T'HHmmssfff'Z'",
                System.Globalization.CultureInfo.InvariantCulture);
            var backupPath = $"{_paths.DatabasePath}.corrupt-{timestamp}";
            try
            {
                if (File.Exists(_paths.DatabasePath))
                {
                    File.Move(_paths.DatabasePath, backupPath, overwrite: true);
                }

                foreach (var suffix in new[] { "-wal", "-shm" })
                {
                    var sidecar = _paths.DatabasePath + suffix;
                    if (!File.Exists(sidecar))
                    {
                        continue;
                    }

                    try
                    {
                        File.Move(sidecar, backupPath + suffix, overwrite: true);
                    }
                    catch
                    {
                        try
                        {
                            File.Delete(sidecar);
                        }
                        catch
                        {
                            // Leftover sidecar cleanup is best effort.
                        }
                    }
                }

                var fresh = new AppDatabase(_paths.DatabasePath);
                warning =
                    $"Database at '{_paths.DatabasePath}' was corrupt or unreadable ({ex.Message}); " +
                    $"moved it to '{backupPath}' and created a fresh database.";
                return fresh;
            }
            catch (Exception recoveryEx)
            {
                throw new InvalidOperationException(
                    $"Database at '{_paths.DatabasePath}' is corrupt and could not be recovered: " +
                    $"{ex.Message} (recovery error: {recoveryEx.Message})",
                    recoveryEx);
            }
        }
    }

    private bool TryAcquireLock()
    {
        var lockPath = ResolveLockPath();
        var dataDirectoryExisted = Directory.Exists(_paths.DataDirectory);
        Directory.CreateDirectory(_paths.DataDirectory);
        if (!dataDirectoryExisted && !OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(
                _paths.DataDirectory,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        var lockDirectory = Path.GetDirectoryName(lockPath);
        if (!string.IsNullOrEmpty(lockDirectory))
        {
            var lockDirectoryExisted = Directory.Exists(lockDirectory);
            Directory.CreateDirectory(lockDirectory);
            if (!lockDirectoryExisted && !OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(
                    lockDirectory,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
        }

        var fullPath = Path.GetFullPath(lockPath);
        lock (ProcessLockSync)
        {
            if (!ProcessLocks.Add(fullPath))
            {
                return false;
            }
        }

        FileStream? stream = null;
        try
        {
            stream = new FileStream(
                fullPath,
                FileMode.OpenOrCreate,
                FileAccess.ReadWrite,
                FileShare.None);
            if (stream.Length == 0)
            {
                stream.WriteByte(0);
                stream.Flush();
            }

            if (OperatingSystem.IsLinux())
            {
                try
                {
                    stream.Lock(0, 1);
                }
                catch (PlatformNotSupportedException)
                {
                }
            }

            _lockStream = stream;
            _lockKey = fullPath;
            _hasLock = true;
            return true;
        }
        catch (IOException)
        {
            try
            {
                stream?.Dispose();
            }
            catch
            {
                // Cleanup is best effort.
            }

            lock (ProcessLockSync)
            {
                ProcessLocks.Remove(fullPath);
            }

            return false;
        }
        catch
        {
            try
            {
                stream?.Dispose();
            }
            catch
            {
                // Cleanup is best effort.
            }

            lock (ProcessLockSync)
            {
                ProcessLocks.Remove(fullPath);
            }

            throw;
        }
    }

    private void ReleaseLock()
    {
        var stream = _lockStream;
        _lockStream = null;
        if (stream is not null)
        {
            if (OperatingSystem.IsLinux())
            {
                try
                {
                    stream.Unlock(0, 1);
                }
                catch
                {
                    // Unlock is best effort.
                }
            }

            try
            {
                stream.Dispose();
            }
            catch
            {
                // Lock stream disposal is best effort.
            }
        }

        if (_hasLock && _lockKey is not null)
        {
            lock (ProcessLockSync)
            {
                ProcessLocks.Remove(_lockKey);
            }
        }

        _hasLock = false;
        _lockKey = null;
    }

    private string ResolveLockPath()
    {
        var socketPath = _paths.SocketPath;
        if (socketPath.StartsWith(@"\\.\pipe\", StringComparison.OrdinalIgnoreCase))
        {
            return Path.Combine(_paths.DataDirectory, "backend.lock");
        }

        return socketPath + ".lock";
    }

    private static string ResolveBackendVersion()
    {
        var assembly = typeof(BackendHost).Assembly;
        var informational = assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
            .InformationalVersion;
        if (!string.IsNullOrWhiteSpace(informational))
        {
            var plus = informational.IndexOf('+');
            return plus > 0 ? informational[..plus] : informational;
        }

        return assembly.GetName().Version?.ToString() ?? "1.3.0";
    }

    private static bool IsPrivileged()
    {
        if (OperatingSystem.IsWindows())
        {
            try
            {
                using var identity = WindowsIdentity.GetCurrent();
                var principal = new WindowsPrincipal(identity);
                return principal.IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch
            {
                return false;
            }
        }

        try
        {
            return geteuid() == 0;
        }
        catch
        {
            return false;
        }
    }

    [DllImport("libc")]
    private static extern uint geteuid();

    private sealed class RelayPublisher : IEventPublisher
    {
        public IEventPublisher? Target { get; set; }

        public void Publish(string topic, object payload) => Target?.Publish(topic, payload);
    }
}
