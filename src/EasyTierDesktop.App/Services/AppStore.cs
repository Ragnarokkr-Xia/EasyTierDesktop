using System.Text.Json;
using AwAUI.UI;
using EasyTierDesktop.Contracts.Dto;
using EasyTierDesktop.Contracts.Protocol;

namespace EasyTierDesktop.App.Services;

public enum ConnectionState
{
    Disconnected,
    Connecting,
    Connected,
    Error,
}

public enum AppPage
{
    Network,
    Logs,
    ConfigServer,
    Settings,
}

public sealed class AppStore : IAsyncDisposable
{
    private readonly IBackendClient _client;
    private readonly Func<Task<SystemInfo>>? _hello;
    private readonly Action<Action> _dispatch;
    private readonly TimeSpan _saveDebounce;
    private readonly TimeSpan _configServerDebounce;
    private readonly TimeSpan _reconnectInterval;
    private readonly SemaphoreSlim _eventGate = new(1, 1);
    private readonly SemaphoreSlim _saveGate = new(1, 1);
    private readonly SemaphoreSlim _configServerGate = new(1, 1);
    private readonly object _saveSync = new();
    private readonly object _configServerSync = new();
    private readonly object _reconnectSync = new();
    private CancellationTokenSource? _reconnectCts;
    private Task? _reconnectTask;
    private string? _connectionError;
    private bool _disposed;
    private bool _backendStopped;
    private NetworkConfig? _pendingSave;
    private CancellationTokenSource? _saveTimerCts;
    private Task? _saveTimerTask;
    private ConfigServerSettings? _pendingConfigServer;
    private long _pendingConfigServerVersion;
    private long _configServerGeneration;
    private long _lastFailedConfigServerVersion;
    private Exception? _lastConfigServerFailure;
    private CancellationTokenSource? _configServerTimerCts;
    private Task? _configServerTimerTask;
    private int _busyDepth;

    public AppStore(
        IBackendClient client,
        Func<Task<SystemInfo>>? hello = null,
        Action<Action>? dispatch = null,
        TimeSpan? saveDebounce = null,
        TimeSpan? configServerDebounce = null,
        TimeSpan? reconnectInterval = null)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _hello = hello;
        var syncContext = SynchronizationContext.Current;
        _dispatch = dispatch ?? (syncContext is not null
            ? action => syncContext.Post(_ => action(), null)
            : action => action());
        _saveDebounce = saveDebounce ?? TimeSpan.FromMilliseconds(300);
        _configServerDebounce = configServerDebounce ?? TimeSpan.FromMilliseconds(300);
        _reconnectInterval = reconnectInterval is { } interval && interval > TimeSpan.Zero
            ? interval
            : TimeSpan.FromSeconds(2);
        _client.EventReceived += OnEventReceived;
        _client.ConnectionLost += OnConnectionLost;
    }

    public State<ConnectionState> Connection { get; } = new(ConnectionState.Disconnected);

    public State<AppPage> Page { get; } = new(AppPage.Network);

    public State<List<ConfigSummary>> Configs { get; } = new(new List<ConfigSummary>());

    public State<string?> SelectedInstance { get; } = new(default(string?));

    public State<NetworkConfig?> EditingConfig { get; } = new(default(NetworkConfig?));

    public State<RuntimeSnapshot?> Runtime { get; } = new(default(RuntimeSnapshot?));

    public State<ConfigServerStatus?> ConfigServer { get; } = new(default(ConfigServerStatus?));

    public State<bool> ConfigServerEditable { get; } = new(true);

    public State<ConfigServerSettings?> PendingConfigServerSettings { get; } = new((ConfigServerSettings?)null);

    public State<List<AppLogEntry>> Logs { get; } = new(new List<AppLogEntry>());

    public State<string> LogFilter { get; } = new("all");

    public State<int> LogTotalCount { get; } = new(0);

    public State<int> LogInfoCount { get; } = new(0);

    public State<int> LogWarningCount { get; } = new(0);

    public State<int> LogErrorCount { get; } = new(0);

    public State<AppSettings?> Settings { get; } = new(default(AppSettings?));

    public State<SystemInfo?> SystemInfo { get; } = new(default(SystemInfo?));

    public State<string?> ErrorMessage { get; } = new(default(string?));

    public State<bool> Busy { get; } = new(false);

    public State<bool> ShowEditor { get; } = new(false);

    public State<bool> ShowRuntime { get; } = new(false);

    public State<bool> SelectedIsRemote { get; } = new(false);

    public State<RunState> SelectedRunState { get; } = new(RunState.Stopped);

    public State<RemoteSummary?> RemoteForSelected { get; } = new((RemoteSummary?)null);

    public State<bool> ShowStartBackendPrompt { get; } = new(false);

    public Task InitializeAsync() => ConnectBackendAsync();

    public void DismissStartBackendPrompt()
    {
        ShowStartBackendPrompt.Value = false;
    }

    public async Task StartBackendAsync()
    {
        if (_disposed)
        {
            return;
        }

        ShowStartBackendPrompt.Value = false;
        EnterBusy();
        try
        {
            _backendStopped = false;
            await StopReconnectLoopAsync();
            Connection.Value = ConnectionState.Connecting;
            ErrorMessage.Value = null;
            _connectionError = null;
            try
            {
                await _client.StartBackendAndConnectAsync();
                await ResyncCoreAsync();
                Connection.Value = ConnectionState.Connected;
                ClearConnectionError();
            }
            catch (Exception ex)
            {
                Connection.Value = ConnectionState.Error;
                SetConnectionError(ex);
                EnsureReconnectLoop();
            }
        }
        finally
        {
            ExitBusy();
        }
    }

    public async Task ConnectBackendAsync()
    {
        if (_disposed ||
            Connection.Value is ConnectionState.Connected or ConnectionState.Connecting)
        {
            return;
        }

        EnterBusy();
        try
        {
            _backendStopped = false;
            ShowStartBackendPrompt.Value = false;
            await StopReconnectLoopAsync();
            Connection.Value = ConnectionState.Connecting;
            ErrorMessage.Value = null;
            _connectionError = null;
            try
            {
                await _client.EnsureConnectedAsync();
                await ResyncCoreAsync();
                Connection.Value = ConnectionState.Connected;
                ClearConnectionError();
            }
            catch (Exception ex)
            {
                Connection.Value = ConnectionState.Error;
                SetConnectionError(ex);
                ShowStartBackendPrompt.Value = true;
                EnsureReconnectLoop();
            }
        }
        finally
        {
            ExitBusy();
        }
    }

    public async Task StopBackendAsync()
    {
        if (_disposed)
        {
            return;
        }

        EnterBusy();
        try
        {
            try
            {
                await FlushSaveAsync();
            }
            catch
            {
                // Best-effort flush before stopping the backend.
            }

            try
            {
                await FlushConfigServerSettingsAsync();
            }
            catch
            {
                // Best-effort flush before stopping the backend.
            }

            _backendStopped = true;
            await StopReconnectLoopAsync();
            try
            {
                await _client.StopBackendAsync();
            }
            catch (DomainException ex) when (ex.Code == ErrorCodes.IoError && !_client.IsConnected)
            {
                // The backend may close the connection while shutting down.
            }
            catch (Exception ex)
            {
                _backendStopped = false;
                if (!_client.IsConnected)
                {
                    EnsureReconnectLoop();
                }

                SetError(ex);
                return;
            }

            CancelPendingOperations();
            Connection.Value = ConnectionState.Disconnected;
            SystemInfo.Value = null;
            ClearConnectionError();
            ErrorMessage.Value = null;
        }
        finally
        {
            ExitBusy();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _client.EventReceived -= OnEventReceived;
        _client.ConnectionLost -= OnConnectionLost;

        CancellationTokenSource? cts;
        Task? task;
        lock (_reconnectSync)
        {
            cts = _reconnectCts;
            task = _reconnectTask;
            _reconnectCts = null;
            _reconnectTask = null;
        }

        if (cts is not null)
        {
            try
            {
                cts.Cancel();
            }
            catch
            {
                // Cancellation during dispose is best effort.
            }
        }

        if (task is not null)
        {
            try
            {
                await task.ConfigureAwait(false);
            }
            catch
            {
                // The retry loop never surfaces failures.
            }
        }

        cts?.Dispose();

        try
        {
            await FlushSaveAsync().ConfigureAwait(false);
        }
        catch
        {
            // Shutdown flushes are best effort.
        }

        try
        {
            await FlushConfigServerSettingsAsync().ConfigureAwait(false);
        }
        catch
        {
            // Shutdown flushes are best effort.
        }
    }

    private async Task ResyncCoreAsync()
    {
        var info = _hello is not null ? await _hello() : await _client.HelloAsync();
        SystemInfo.Value = info;
        Settings.Value = await _client.SettingsGetAsync();
        var configServer = await _client.ConfigServerGetStateAsync();
        if (configServer is not null)
        {
            ApplyConfigServerStatus(configServer, applyRemote: false);
        }
        else
        {
            UpdateConfigServerDerived();
        }

        await RefreshConfigsCoreAsync();
        await RefreshLogsCoreAsync();
        await RefreshSelectedAfterResyncAsync();
    }

    private async Task RefreshSelectedAfterResyncAsync()
    {
        var name = SelectedInstance.Value;
        if (string.IsNullOrEmpty(name))
        {
            return;
        }

        var summary = Configs.Value.FirstOrDefault(c => c.InstanceName == name);
        if (summary is null)
        {
            return;
        }

        if (summary.Source == ConfigSource.ConfigServer)
        {
            try
            {
                var snapshot = await _client.RuntimeSnapshotAsync(name);
                Runtime.Value = snapshot;
                UpdateConfigState(name, snapshot.State, snapshot.StateMessage);
            }
            catch (DomainException ex) when (ex.Code == ErrorCodes.NotFound)
            {
                Runtime.Value = null;
            }
            catch (Exception ex)
            {
                SetError(ex);
            }

            ApplyDerived();
            return;
        }

        if (summary.State is RunState.Stopped or RunState.Error)
        {
            try
            {
                EditingConfig.Value = await _client.ConfigGetAsync(name);
            }
            catch (Exception ex)
            {
                SetError(ex);
            }

            if (summary.State == RunState.Error)
            {
                await TryRefreshErrorSnapshotAsync(name, summary.State, summary.StateMessage);
            }
            else
            {
                Runtime.Value = null;
            }

            ApplyDerived();
            return;
        }

        try
        {
            var snapshot = await _client.RuntimeSnapshotAsync(name);
            Runtime.Value = snapshot;
            UpdateConfigState(name, snapshot.State, snapshot.StateMessage);
        }
        catch (Exception ex)
        {
            SetError(ex);
        }

        ApplyDerived();
    }

    private async Task TryRefreshErrorSnapshotAsync(
        string instanceName,
        RunState fallbackState,
        string? fallbackMessage)
    {
        try
        {
            var snapshot = await _client.RuntimeSnapshotAsync(instanceName);
            Runtime.Value = snapshot;
            UpdateConfigState(instanceName, snapshot.State, snapshot.StateMessage);
        }
        catch
        {
            if (Runtime.Value is null)
            {
                Runtime.Value = new RuntimeSnapshot
                {
                    InstanceName = instanceName,
                    State = fallbackState,
                    StateMessage = fallbackMessage,
                };
            }
        }
    }

    private void OnConnectionLost()
    {
        if (_disposed)
        {
            return;
        }

        _dispatch(HandleConnectionLost);
    }

    private void HandleConnectionLost()
    {
        if (_disposed)
        {
            return;
        }

        if (_backendStopped)
        {
            Connection.Value = ConnectionState.Disconnected;
            SystemInfo.Value = null;
            CancelPendingOperations();
            return;
        }

        var message = string.IsNullOrWhiteSpace(_client.LastError)
            ? T("error.connection")
            : _client.LastError!;
        Connection.Value = ConnectionState.Error;
        _connectionError = message;
        ErrorMessage.Value = message;
        CancelPendingOperations();
        EnsureReconnectLoop();
    }

    private async Task StopReconnectLoopAsync()
    {
        CancellationTokenSource? cts;
        Task? task;
        lock (_reconnectSync)
        {
            cts = _reconnectCts;
            task = _reconnectTask;
            _reconnectCts = null;
            _reconnectTask = null;
        }

        if (cts is not null)
        {
            try
            {
                cts.Cancel();
            }
            catch
            {
                // Cancellation is best effort.
            }
        }

        if (task is not null)
        {
            try
            {
                await task;
            }
            catch
            {
                // The retry loop never surfaces failures.
            }
        }

        cts?.Dispose();
    }

    private void EnsureReconnectLoop()
    {
        lock (_reconnectSync)
        {
            if (_disposed || _backendStopped || _reconnectTask is { IsCompleted: false })
            {
                return;
            }

            _reconnectCts?.Dispose();
            var cts = new CancellationTokenSource();
            _reconnectCts = cts;
            _reconnectTask = Task.Run(() => ReconnectLoopAsync(cts.Token));
        }
    }

    private async Task ReconnectLoopAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await Task.Delay(_reconnectInterval, ct).ConfigureAwait(false);
                if (ct.IsCancellationRequested || _backendStopped)
                {
                    break;
                }

                try
                {
                    var connected = await DispatchAsync(async () =>
                    {
                        if (_disposed || ct.IsCancellationRequested || _backendStopped)
                        {
                            return false;
                        }

                        Connection.Value = ConnectionState.Connecting;
                        try
                        {
                            await _client.EnsureConnectedAsync(ct).ConfigureAwait(false);
                            await ResyncCoreAsync().ConfigureAwait(false);
                            Connection.Value = ConnectionState.Connected;
                            ShowStartBackendPrompt.Value = false;
                            ClearConnectionError();
                            return true;
                        }
                        catch (OperationCanceledException) when (ct.IsCancellationRequested)
                        {
                            return false;
                        }
                        catch (Exception ex)
                        {
                            Connection.Value = ConnectionState.Error;
                            SetConnectionError(ex);
                            return false;
                        }
                    }).ConfigureAwait(false);

                    if (connected)
                    {
                        return;
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    break;
                }
                catch
                {
                    // Transient dispatch failures are retried on the next interval.
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private Task<T> DispatchAsync<T>(Func<Task<T>> action)
    {
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        _dispatch(() =>
        {
            _ = RunAsync();
            async Task RunAsync()
            {
                try
                {
                    var result = await action().ConfigureAwait(false);
                    tcs.TrySetResult(result);
                }
                catch (OperationCanceledException ex)
                {
                    tcs.TrySetCanceled(ex.CancellationToken);
                }
                catch (Exception ex)
                {
                    tcs.TrySetException(ex);
                }
            }
        });
        return tcs.Task;
    }

    private void CancelPendingOperations()
    {
        CancellationTokenSource? saveCts;
        lock (_saveSync)
        {
            saveCts = _saveTimerCts;
            _saveTimerCts = null;
            _saveTimerTask = null;
            _pendingSave = null;
        }

        if (saveCts is not null)
        {
            try
            {
                saveCts.Cancel();
            }
            catch
            {
                // Cancellation during connection loss is best effort.
            }
        }

        CancellationTokenSource? serverCts;
        lock (_configServerSync)
        {
            serverCts = _configServerTimerCts;
            _configServerTimerCts = null;
            _configServerTimerTask = null;
            _pendingConfigServer = null;
            _pendingConfigServerVersion = 0;
            _configServerGeneration++;
            PendingConfigServerSettings.Value = null;
        }

        if (serverCts is not null)
        {
            try
            {
                serverCts.Cancel();
            }
            catch
            {
                // Cancellation during connection loss is best effort.
            }
        }
    }

    public async Task SelectPageAsync(AppPage page)
    {
        Page.Value = page;
        if (page == AppPage.Logs)
        {
            await RefreshLogsAsync();
        }
        else if (page == AppPage.ConfigServer)
        {
            await RefreshConfigServerAsync();
        }
    }

    public Task RefreshConfigServerAsync() => ExecuteAsync(RefreshConfigServerCoreAsync);

    public Task RefreshConfigsAsync() => ExecuteAsync(RefreshConfigsCoreAsync);

    public async Task SelectConfigAsync(string instanceName)
    {
        try
        {
            var summary = Configs.Value.FirstOrDefault(c => c.InstanceName == instanceName);
            if (summary is null)
            {
                ErrorMessage.Value = T("error.notFound");
                return;
            }

            SelectedInstance.Value = instanceName;
            // Clear any previous selection's editor/runtime immediately; the new
            // data is only attached after its async load completes, so the UI
            // can never mount an editor with another instance's config.
            EditingConfig.Value = null;
            Runtime.Value = null;
            ShowEditor.Value = false;
            ShowRuntime.Value = false;
            SelectedRunState.Value = summary.State;
            if (summary.Source == ConfigSource.ConfigServer)
            {
                SelectedIsRemote.Value = true;
                try
                {
                    var snapshot = await _client.RuntimeSnapshotAsync(instanceName);
                    Runtime.Value = snapshot;
                    UpdateConfigState(instanceName, snapshot.State, snapshot.StateMessage);
                }
                catch (Exception ex)
                {
                    SetError(ex);
                    Runtime.Value = new RuntimeSnapshot
                    {
                        InstanceName = instanceName,
                        State = summary.State,
                        StateMessage = summary.StateMessage,
                    };
                }

                ApplyDerived();
                return;
            }

            SelectedIsRemote.Value = false;
            if (summary.State is RunState.Stopped or RunState.Error)
            {
                try
                {
                    if (summary.State == RunState.Error)
                    {
                        await TryRefreshErrorSnapshotAsync(instanceName, summary.State, summary.StateMessage);
                    }
                    else
                    {
                        Runtime.Value = null;
                    }

                    EditingConfig.Value = await _client.ConfigGetAsync(instanceName);
                }
                catch (Exception ex)
                {
                    SetError(ex);
                    EditingConfig.Value = null;
                    ShowEditor.Value = false;
                    ShowRuntime.Value = false;
                    SelectedRunState.Value = summary.State;
                    return;
                }

                ApplyDerived();
                return;
            }

            try
            {
                var snapshot = await _client.RuntimeSnapshotAsync(instanceName);
                Runtime.Value = snapshot;
                UpdateConfigState(instanceName, snapshot.State, snapshot.StateMessage);
            }
            catch (Exception ex)
            {
                SetError(ex);
                Runtime.Value = new RuntimeSnapshot
                {
                    InstanceName = instanceName,
                    State = summary.State,
                    StateMessage = summary.StateMessage,
                };
            }

            ApplyDerived();
        }
        catch (Exception ex)
        {
            SetError(ex);
            ApplyDerived();
        }
    }

    public Task CreateConfigAsync() => ExecuteAsync(async () =>
    {
        var language = Settings.Value?.Language ?? "system";
        var resolved = Localization.ResolveLanguage(language);
        var locale = resolved.StartsWith("zh", StringComparison.OrdinalIgnoreCase) ? resolved : "en";
        var result = await _client.ConfigCreateAsync(locale);
        await RefreshConfigsCoreAsync();
        await SelectConfigAsync(result.InstanceName);
    });

    public async Task SaveConfigAsync(NetworkConfig config, bool debounced = true)
    {
        if (config is null)
        {
            return;
        }

        if (IsRemoteName(config.InstanceName))
        {
            ErrorMessage.Value = T("error.readonly");
            return;
        }

        EditingConfig.Value = config;
        UpdateConfigDisplayName(config.InstanceName, config.DisplayName);

        if (!debounced)
        {
            NetworkConfig? pending;
            CancellationTokenSource? cts;
            lock (_saveSync)
            {
                pending = _pendingSave;
                cts = _saveTimerCts;
                _pendingSave = null;
                _saveTimerCts = null;
            }

            if (cts is not null)
            {
                try
                {
                    cts.Cancel();
                }
                catch
                {
                }
            }

            await SaveNowAsync(config);
            return;
        }

        lock (_saveSync)
        {
            if (_saveTimerCts is not null)
            {
                try
                {
                    _saveTimerCts.Cancel();
                }
                catch
                {
                }
            }

            var cts = new CancellationTokenSource();
            _saveTimerCts = cts;
            _pendingSave = config;
            _saveTimerTask = DebounceSaveAsync(cts);
        }
    }

    public async Task FlushSaveAsync()
    {
        NetworkConfig? pending;
        CancellationTokenSource? cts;
        Task? timerTask;
        lock (_saveSync)
        {
            pending = _pendingSave;
            cts = _saveTimerCts;
            timerTask = _saveTimerTask;
            _pendingSave = null;
            _saveTimerCts = null;
            _saveTimerTask = null;
        }

        if (cts is not null)
        {
            try
            {
                cts.Cancel();
            }
            catch
            {
            }
        }

        if (pending is not null)
        {
            await SaveNowAsync(pending);
        }

        await _saveGate.WaitAsync();
        _saveGate.Release();

        if (timerTask is not null)
        {
            try
            {
                await timerTask;
            }
            catch
            {
            }
        }
    }

    public Task RenameConfigAsync(string instanceName, string displayName) => ExecuteAsync(async () =>
    {
        if (IsRemoteName(instanceName))
        {
            ErrorMessage.Value = T("error.readonly");
            return;
        }

        await _client.ConfigRenameAsync(instanceName, displayName);
        if (SelectedInstance.Value == instanceName && EditingConfig.Value is { } editing)
        {
            var updated = CopyConfig(editing);
            updated.DisplayName = displayName;
            EditingConfig.Value = updated;
        }

        await RefreshConfigsCoreAsync();
    });

    public Task DeleteConfigAsync(string instanceName) => ExecuteAsync(async () =>
    {
        if (IsRemoteName(instanceName))
        {
            ErrorMessage.Value = T("error.readonly");
            return;
        }

        await _client.ConfigDeleteAsync(instanceName);
        if (SelectedInstance.Value == instanceName)
        {
            ClearSelection();
        }

        await RefreshConfigsCoreAsync();
    });

    public Task ResetConfigAsync(string instanceName) => ExecuteAsync(async () =>
    {
        if (IsRemoteName(instanceName))
        {
            ErrorMessage.Value = T("error.readonly");
            return;
        }

        var reset = await _client.ConfigResetAsync(instanceName);
        await RefreshConfigsCoreAsync();
        if (SelectedInstance.Value == instanceName)
        {
            Runtime.Value = null;
            EditingConfig.Value = reset;
            SelectedIsRemote.Value = false;
            ApplyDerived();
        }
    });

    public Task ImportConfigFileAsync(string path) => ExecuteAsync(async () =>
    {
        var result = await _client.ConfigImportFileAsync(path);
        await RefreshConfigsCoreAsync();
        await SelectConfigAsync(result.InstanceName);
    });

    public async Task<string?> ExportConfigFileAsync(string instanceName, string path)
    {
        EnterBusy();
        try
        {
            if (IsRemoteName(instanceName))
            {
                ErrorMessage.Value = T("error.readonly");
                return null;
            }

            var result = await _client.ConfigExportFileAsync(instanceName, path);
            return result.Path;
        }
        catch (Exception ex)
        {
            SetError(ex);
            return null;
        }
        finally
        {
            ExitBusy();
        }
    }

    public Task StartAsync(string instanceName) => ExecuteAsync(async () =>
    {
        if (IsRemoteName(instanceName))
        {
            ErrorMessage.Value = T("error.readonly");
            return;
        }

        await _client.NetworkStartAsync(instanceName);
        await RefreshConfigsCoreAsync();
        if (SelectedInstance.Value == instanceName)
        {
            await SelectConfigAsync(instanceName);
        }
    });

    public Task StopAsync(string instanceName) => ExecuteAsync(async () =>
    {
        if (IsRemoteName(instanceName))
        {
            ErrorMessage.Value = T("error.readonly");
            return;
        }

        await _client.NetworkStopAsync(instanceName);
        await RefreshConfigsCoreAsync();
        if (SelectedInstance.Value == instanceName)
        {
            await SelectConfigAsync(instanceName);
        }
    });

    public Task RefreshRuntimeAsync() => ExecuteAsync(RefreshRuntimeCoreAsync);

    public async Task<string?> ExportRuntimeLogsAsync(string instanceName, string path)
    {
        EnterBusy();
        try
        {
            var result = await _client.RuntimeExportLogsAsync(instanceName, path);
            return result.Path;
        }
        catch (Exception ex)
        {
            SetError(ex);
            return null;
        }
        finally
        {
            ExitBusy();
        }
    }

    public static bool IsValidConfigServerUrl(string? rawUrl)
    {
        if (string.IsNullOrWhiteSpace(rawUrl))
        {
            return false;
        }

        var trimmed = rawUrl.Trim();
        foreach (var ch in trimmed)
        {
            if (char.IsWhiteSpace(ch))
            {
                return false;
            }
        }

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
        {
            return false;
        }

        if (uri.Scheme is not ("udp" or "tcp" or "ws" or "wss"))
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(uri.Host) || uri.Port <= 0)
        {
            return false;
        }

        var schemeSeparator = trimmed.IndexOf("://", StringComparison.Ordinal);
        var afterScheme = schemeSeparator >= 0 ? trimmed[(schemeSeparator + 3)..] : trimmed;
        var authorityEnd = afterScheme.IndexOfAny(new[] { '/', '?', '#' });
        var rawAuthority = authorityEnd >= 0 ? afterScheme[..authorityEnd] : afterScheme;
        var userInfoEnd = rawAuthority.LastIndexOf('@');
        var hostPort = userInfoEnd >= 0 ? rawAuthority[(userInfoEnd + 1)..] : rawAuthority;
        if (hostPort.Length == 0)
        {
            return false;
        }

        if (hostPort[0] == '[')
        {
            var closeBracket = hostPort.IndexOf(']');
            if (closeBracket < 0 || closeBracket + 1 >= hostPort.Length || hostPort[closeBracket + 1] != ':')
            {
                return false;
            }
        }
        else if (hostPort.LastIndexOf(':') <= 0)
        {
            return false;
        }

        return true;
    }

    public Task UpdateConfigServerSettingsAsync(ConfigServerSettings settings) => ExecuteAsync(async () =>
    {
        var copy = CopyConfigServerSettings(settings);
        long version;
        CancellationTokenSource? cts;
        lock (_configServerSync)
        {
            version = ++_configServerGeneration;
            _lastFailedConfigServerVersion = 0;
            _lastConfigServerFailure = null;
            cts = _configServerTimerCts;
            _configServerTimerCts = null;
            _configServerTimerTask = null;
            _pendingConfigServer = null;
            _pendingConfigServerVersion = 0;
            PendingConfigServerSettings.Value = null;
        }

        CancelConfigServerTimerCts(cts);
        try
        {
            await SaveConfigServerSettingsVersionAsync(version, copy, trackPending: false);
        }
        catch (Exception) when (!IsConfigServerVersionCurrent(version))
        {
            // A newer edit superseded this immediate save; its failure must not
            // overwrite newer pending state or surface a stale error.
        }
    });

    public Task UpdateConfigServerSettingsDebouncedAsync(ConfigServerSettings settings)
    {
        if (settings is null)
        {
            return Task.CompletedTask;
        }

        if (!ConfigServerEditable.Value)
        {
            ErrorMessage.Value = T("error.configServerActive");
            return Task.CompletedTask;
        }

        var copy = CopyConfigServerSettings(settings);
        lock (_configServerSync)
        {
            CancelConfigServerTimerLocked();
            var version = ++_configServerGeneration;
            _lastFailedConfigServerVersion = 0;
            _lastConfigServerFailure = null;
            var cts = new CancellationTokenSource();
            _configServerTimerCts = cts;
            _pendingConfigServer = copy;
            _pendingConfigServerVersion = version;
            PendingConfigServerSettings.Value = CopyConfigServerSettings(copy);
            _configServerTimerTask = DebounceConfigServerSettingsAsync(cts, version);
        }

        return Task.CompletedTask;
    }

    public async Task FlushConfigServerSettingsAsync()
    {
        EnterBusy();
        try
        {
            await FlushConfigServerSettingsCoreAsync();
        }
        catch (Exception ex)
        {
            SetError(ex);
        }
        finally
        {
            ExitBusy();
        }
    }

    public async Task<string> RegenerateConfigServerMachineIdAsync()
    {
        if (!ConfigServerEditable.Value)
        {
            ErrorMessage.Value = T("error.configServerActive");
            return ConfigServer.Value?.MachineId ?? "";
        }

        var current = PendingConfigServerSettings.Value
            ?? SettingsFromStatus(ConfigServer.Value)
            ?? Settings.Value?.ConfigServer
            ?? new ConfigServerSettings();
        var next = CopyConfigServerSettings(current);
        next.MachineId = Guid.NewGuid().ToString();
        await UpdateConfigServerSettingsDebouncedAsync(next);
        return next.MachineId;
    }

    public Task ConnectConfigServerAsync() => ExecuteAsync(async () =>
    {
        await FlushConfigServerSettingsCoreAsync();
        var status = await _client.ConfigServerConnectAsync();
        ApplyConfigServerStatus(status, applyRemote: true);
    });

    public Task DisconnectConfigServerAsync() => ExecuteAsync(async () =>
    {
        var status = await _client.ConfigServerDisconnectAsync();
        ApplyConfigServerStatus(status, applyRemote: true);
    });

    public Task OpenRemoteInNetworkAsync(string instanceName) => ExecuteAsync(async () =>
    {
        if (string.IsNullOrWhiteSpace(instanceName))
        {
            ErrorMessage.Value = T("error.notFound");
            return;
        }

        if (!IsRemoteAvailable(instanceName))
        {
            await RefreshConfigServerCoreAsync();
        }

        if (!IsRemoteAvailable(instanceName))
        {
            await RefreshConfigsCoreAsync();
        }

        if (!IsRemoteAvailable(instanceName))
        {
            ErrorMessage.Value = T("error.notFound");
            return;
        }

        Page.Value = AppPage.Network;
        await SelectConfigAsync(instanceName);
    });

    public Task RefreshLogsAsync() => ExecuteAsync(RefreshLogsCoreAsync);

    public Task ClearLogsAsync() => ExecuteAsync(async () =>
    {
        await _client.LogClearAsync();
        await RefreshLogsCoreAsync();
    });

    public async Task UpdateSettingsAsync(AppSettings settings)
    {
        EnterBusy();
        try
        {
            var previous = Settings.Value;
            var normalized = NormalizeSettings(settings);
            var saved = await _client.SettingsUpdateAsync(normalized);
            Settings.Value = saved is null ? normalized : CopySettings(saved);
            var hideServerNodesChanged = previous is not null &&
                previous.HideServerNodes != Settings.Value.HideServerNodes;
            if (hideServerNodesChanged)
            {
                await RefreshConfigsCoreAsync();
                if (!string.IsNullOrEmpty(SelectedInstance.Value) && ShowRuntime.Value)
                {
                    await RefreshRuntimeCoreAsync();
                }
            }
        }
        catch (Exception ex)
        {
            SetError(ex);
        }
        finally
        {
            ExitBusy();
        }
    }

    public void DismissError()
    {
        ErrorMessage.Value = null;
    }

    public string T(string key)
    {
        var language = Settings.Value?.Language ?? "system";
        return Localization.T(key, language);
    }

    private async Task ExecuteAsync(Func<Task> action)
    {
        EnterBusy();
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            SetError(ex);
        }
        finally
        {
            ExitBusy();
        }
    }

    private async Task SaveNowAsync(NetworkConfig config)
    {
        if (IsRemoteName(config.InstanceName))
        {
            ErrorMessage.Value = T("error.readonly");
            return;
        }

        await _saveGate.WaitAsync();
        try
        {
            await _client.ConfigSaveAsync(config);
        }
        catch (Exception ex)
        {
            SetError(ex);
        }
        finally
        {
            _saveGate.Release();
        }
    }

    private async Task DebounceSaveAsync(CancellationTokenSource cts)
    {
        try
        {
            await Task.Delay(_saveDebounce, cts.Token);
            NetworkConfig? config;
            lock (_saveSync)
            {
                if (cts.IsCancellationRequested || !ReferenceEquals(_saveTimerCts, cts))
                {
                    return;
                }

                config = _pendingSave;
                _pendingSave = null;
                _saveTimerCts = null;
            }

            if (config is not null)
            {
                await SaveNowAsync(config);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            SetError(ex);
        }
        finally
        {
            lock (_saveSync)
            {
                if (ReferenceEquals(_saveTimerCts, cts))
                {
                    _saveTimerCts = null;
                }
            }

            try
            {
                cts.Dispose();
            }
            catch
            {
            }
        }
    }

    private async Task SaveConfigServerSettingsVersionAsync(
        long version,
        ConfigServerSettings settings,
        bool trackPending)
    {
        await _configServerGate.WaitAsync();
        try
        {
            Exception? priorFailure = null;
            lock (_configServerSync)
            {
                if (version != _configServerGeneration)
                {
                    return;
                }

                if (trackPending &&
                    (_pendingConfigServer is null || _pendingConfigServerVersion != version))
                {
                    if (_lastFailedConfigServerVersion == version && _lastConfigServerFailure is not null)
                    {
                        priorFailure = _lastConfigServerFailure;
                    }
                    else
                    {
                        return;
                    }
                }
            }

            if (priorFailure is not null)
            {
                throw priorFailure;
            }

            ConfigServerStatus? status;
            try
            {
                status = await _client.ConfigServerUpdateSettingsAsync(settings);
            }
            catch (Exception ex)
            {
                bool current;
                lock (_configServerSync)
                {
                    current = version == _configServerGeneration;
                    if (current)
                    {
                        _pendingConfigServer = null;
                        _pendingConfigServerVersion = 0;
                        PendingConfigServerSettings.Value = null;
                        _lastFailedConfigServerVersion = version;
                        _lastConfigServerFailure = ex;
                    }
                }

                if (current)
                {
                    SetError(ex);
                    throw;
                }

                return;
            }

            if (!IsConfigServerVersionCurrent(version))
            {
                return;
            }

            if (status is not null)
            {
                ApplyConfigServerStatus(status, applyRemote: true);
            }

            if (!trackPending)
            {
                return;
            }

            lock (_configServerSync)
            {
                if (_pendingConfigServerVersion == version)
                {
                    _pendingConfigServer = null;
                    _pendingConfigServerVersion = 0;
                    PendingConfigServerSettings.Value = null;
                }
            }
        }
        finally
        {
            _configServerGate.Release();
        }
    }

    private bool IsConfigServerVersionCurrent(long version)
    {
        lock (_configServerSync)
        {
            return version == _configServerGeneration;
        }
    }

    private bool HandleConfigServerSaveFailure(long version, Exception ex)
    {
        bool current;
        lock (_configServerSync)
        {
            current = version == _configServerGeneration;
            if (current)
            {
                _pendingConfigServer = null;
                _pendingConfigServerVersion = 0;
                PendingConfigServerSettings.Value = null;
            }
        }

        if (current)
        {
            SetError(ex);
        }

        return current;
    }

    private static void CancelConfigServerTimerCts(CancellationTokenSource? cts)
    {
        if (cts is null)
        {
            return;
        }

        try
        {
            cts.Cancel();
        }
        catch
        {
        }
    }

    private void CancelConfigServerTimerLocked()
    {
        if (_configServerTimerCts is null)
        {
            return;
        }

        CancelConfigServerTimerCts(_configServerTimerCts);
        _configServerTimerCts = null;
        _configServerTimerTask = null;
    }

    private async Task DebounceConfigServerSettingsAsync(CancellationTokenSource cts, long version)
    {
        try
        {
            await Task.Delay(_configServerDebounce, cts.Token);
            ConfigServerSettings? settings;
            lock (_configServerSync)
            {
                if (cts.IsCancellationRequested ||
                    !ReferenceEquals(_configServerTimerCts, cts) ||
                    _pendingConfigServerVersion != version)
                {
                    return;
                }

                settings = _pendingConfigServer;
            }

            if (settings is not null)
            {
                try
                {
                    await SaveConfigServerSettingsVersionAsync(version, settings, trackPending: true);
                }
                catch (Exception ex)
                {
                    HandleConfigServerSaveFailure(version, ex);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            lock (_configServerSync)
            {
                if (ReferenceEquals(_configServerTimerCts, cts))
                {
                    _configServerTimerCts = null;
                    _configServerTimerTask = null;
                }
            }

            try
            {
                cts.Dispose();
            }
            catch
            {
            }
        }
    }

    private async Task FlushConfigServerSettingsCoreAsync()
    {
        while (true)
        {
            long version = 0;
            ConfigServerSettings? pending = null;
            CancellationTokenSource? cts = null;
            lock (_configServerSync)
            {
                if (_pendingConfigServer is not null && _pendingConfigServerVersion != 0)
                {
                    version = _pendingConfigServerVersion;
                    pending = _pendingConfigServer;
                    cts = _configServerTimerCts;
                    _configServerTimerCts = null;
                    _configServerTimerTask = null;
                }
            }

            CancelConfigServerTimerCts(cts);

            if (pending is null)
            {
                await _configServerGate.WaitAsync();
                _configServerGate.Release();
                return;
            }

            try
            {
                await SaveConfigServerSettingsVersionAsync(version, pending, trackPending: true);
            }
            catch (Exception ex)
            {
                if (HandleConfigServerSaveFailure(version, ex))
                {
                    throw;
                }
            }
        }
    }

    private void UpdateConfigServerDerived()
    {
        ConfigServerEditable.Value = ConfigServer.Value is null ||
            ConfigServer.Value.State == ConfigServerState.Disconnected;
    }

    private bool IsRemoteAvailable(string instanceName) =>
        Configs.Value.Any(c =>
            c.InstanceName == instanceName && c.Source == ConfigSource.ConfigServer) ||
        (ConfigServer.Value?.Remote?.Any(r => r.InstanceName == instanceName) ?? false);

    private void UpdateRemoteForSelected()
    {
        var name = SelectedInstance.Value;
        if (string.IsNullOrEmpty(name) || !SelectedIsRemote.Value)
        {
            RemoteForSelected.Value = null;
            return;
        }

        var remote = ConfigServer.Value?.Remote?
            .FirstOrDefault(r => string.Equals(r.InstanceName, name, StringComparison.Ordinal));
        if (remote is null)
        {
            var summary = Configs.Value.FirstOrDefault(c =>
                c.InstanceName == name && c.Source == ConfigSource.ConfigServer);
            if (summary is not null)
            {
                remote = new RemoteSummary
                {
                    InstanceId = summary.InstanceId ?? "",
                    InstanceName = summary.InstanceName,
                    NetworkName = summary.NetworkName ?? "",
                    State = summary.State,
                    StateMessage = summary.StateMessage,
                };
            }
        }

        RemoteForSelected.Value = remote is null ? null : CopyRemote(remote);
    }

    private async Task RefreshConfigServerCoreAsync()
    {
        var status = await _client.ConfigServerGetStateAsync();
        if (status is null)
        {
            UpdateConfigServerDerived();
            UpdateRemoteForSelected();
            return;
        }

        ApplyConfigServerStatus(status, applyRemote: true);
    }

    private async Task RefreshConfigsCoreAsync()
    {
        var result = await _client.ConfigListAsync();
        var remote = result?.Remote ?? new List<RemoteSummary>();
        var merged = MergeConfigLists(
            result?.Local ?? new List<ConfigSummary>(),
            remote);
        Configs.Value = merged;

        if (ConfigServer.Value is { } status)
        {
            ConfigServer.Value = CopyStatus(status, remote.Select(CopyRemote).ToList());
            UpdateConfigServerDerived();
        }

        var selected = SelectedInstance.Value;
        if (string.IsNullOrEmpty(selected))
        {
            RemoteForSelected.Value = null;
            return;
        }

        var summary = merged.FirstOrDefault(c => c.InstanceName == selected);
        if (summary is null)
        {
            ClearSelection();
            return;
        }

        if (summary.Source == ConfigSource.ConfigServer)
        {
            SelectedIsRemote.Value = true;
            EditingConfig.Value = null;
        }
        else
        {
            SelectedIsRemote.Value = false;
        }

        ApplyDerived();
    }

    private async Task RefreshRuntimeCoreAsync()
    {
        var name = SelectedInstance.Value;
        if (string.IsNullOrEmpty(name))
        {
            return;
        }

        var snapshot = await _client.RuntimeSnapshotAsync(name);
        Runtime.Value = snapshot;
        UpdateConfigState(name, snapshot.State, snapshot.StateMessage);
        ApplyDerived();
    }

    private async Task RefreshLogsCoreAsync()
    {
        var filter = string.IsNullOrWhiteSpace(LogFilter.Value) ? "all" : LogFilter.Value;
        var all = await _client.LogListAsync("all") ?? new List<AppLogEntry>();
        UpdateLogCounts(all);
        if (string.Equals(filter, "all", StringComparison.OrdinalIgnoreCase))
        {
            Logs.Value = all;
            return;
        }

        var filtered = await _client.LogListAsync(filter) ?? new List<AppLogEntry>();
        Logs.Value = filtered;
    }

    private void UpdateLogCounts(IEnumerable<AppLogEntry> all)
    {
        var total = 0;
        var info = 0;
        var warning = 0;
        var error = 0;
        foreach (var entry in all)
        {
            if (entry is null)
            {
                continue;
            }

            total++;
            switch (entry.Level)
            {
                case LogLevel.Warning:
                    warning++;
                    break;
                case LogLevel.Error:
                    error++;
                    break;
                default:
                    info++;
                    break;
            }
        }

        LogTotalCount.Value = total;
        LogInfoCount.Value = info;
        LogWarningCount.Value = warning;
        LogErrorCount.Value = error;
    }

    private void ApplyDerived()
    {
        var name = SelectedInstance.Value;
        if (string.IsNullOrEmpty(name))
        {
            SelectedIsRemote.Value = false;
            ShowEditor.Value = false;
            ShowRuntime.Value = false;
            SelectedRunState.Value = RunState.Stopped;
            RemoteForSelected.Value = null;
            return;
        }

        var summary = Configs.Value.FirstOrDefault(c => c.InstanceName == name);
        var isRemote = summary?.Source == ConfigSource.ConfigServer ||
            (summary is null && SelectedIsRemote.Value);
        SelectedIsRemote.Value = isRemote;

        if (isRemote)
        {
            ShowRuntime.Value = true;
            ShowEditor.Value = false;
            var runtime = Runtime.Value;
            SelectedRunState.Value = runtime is not null && runtime.InstanceName == name
                ? runtime.State
                : summary?.State ?? RunState.Stopped;
            UpdateRemoteForSelected();
            return;
        }

        var state = Runtime.Value is { } snapshot && snapshot.InstanceName == name
            ? snapshot.State
            : summary?.State ?? RunState.Stopped;
        SelectedRunState.Value = state;
        if (state is RunState.Stopped or RunState.Error)
        {
            ShowEditor.Value = true;
            ShowRuntime.Value = false;
        }
        else
        {
            ShowEditor.Value = false;
            ShowRuntime.Value = true;
        }

        UpdateRemoteForSelected();
    }

    private void ClearSelection()
    {
        SelectedInstance.Value = null;
        EditingConfig.Value = null;
        Runtime.Value = null;
        SelectedIsRemote.Value = false;
        ShowEditor.Value = false;
        ShowRuntime.Value = false;
        SelectedRunState.Value = RunState.Stopped;
        RemoteForSelected.Value = null;
    }

    private bool IsRemoteName(string instanceName)
    {
        if (string.IsNullOrEmpty(instanceName))
        {
            return false;
        }

        // Local configs win name collisions with Config Server entries.
        if (Configs.Value.Any(c =>
            c.InstanceName == instanceName && c.Source == ConfigSource.Local))
        {
            return false;
        }

        if (Configs.Value.Any(c =>
            c.InstanceName == instanceName && c.Source == ConfigSource.ConfigServer))
        {
            return true;
        }

        if ((ConfigServer.Value?.Remote?.Any(r => r.InstanceName == instanceName) ?? false))
        {
            return true;
        }

        return SelectedInstance.Value == instanceName && SelectedIsRemote.Value;
    }

    private void UpdateConfigState(string instanceName, RunState state, string? stateMessage)
    {
        var list = Configs.Value;
        var index = list.FindIndex(c => c.InstanceName == instanceName);
        if (index >= 0)
        {
            var current = list[index];
            if (current.State != state || !string.Equals(current.StateMessage, stateMessage, StringComparison.Ordinal))
            {
                var next = new List<ConfigSummary>(list);
                var copy = CopySummary(current);
                copy.State = state;
                copy.StateMessage = stateMessage;
                next[index] = copy;
                Configs.Value = next;
            }
        }

        var status = ConfigServer.Value;
        if (status?.Remote is { } remote &&
            remote.Any(r => r.InstanceName == instanceName))
        {
            var updatedRemote = new List<RemoteSummary>(remote.Count);
            foreach (var item in remote)
            {
                if (item.InstanceName == instanceName)
                {
                    var copy = CopyRemote(item);
                    copy.State = state;
                    copy.StateMessage = stateMessage;
                    updatedRemote.Add(copy);
                }
                else
                {
                    updatedRemote.Add(CopyRemote(item));
                }
            }

            ConfigServer.Value = CopyStatus(status, updatedRemote);
            UpdateConfigServerDerived();
        }

        UpdateRemoteForSelected();
    }

    private void UpdateConfigDisplayName(string instanceName, string displayName)
    {
        var list = Configs.Value;
        var index = list.FindIndex(c => c.InstanceName == instanceName);
        if (index < 0)
        {
            return;
        }

        var current = list[index];
        if (current.Source != ConfigSource.Local ||
            string.Equals(current.DisplayName, displayName, StringComparison.Ordinal))
        {
            return;
        }

        var next = new List<ConfigSummary>(list);
        var copy = CopySummary(current);
        copy.DisplayName = displayName;
        next[index] = copy;
        Configs.Value = next;
    }

    private void ApplyConfigServerStatus(ConfigServerStatus status, bool applyRemote)
    {
        if (status is null)
        {
            return;
        }

        var remote = status.Remote?.Select(CopyRemote).ToList() ?? new List<RemoteSummary>();
        ConfigServer.Value = CopyStatus(status, remote);
        UpdateConfigServerDerived();

        if (Settings.Value is { } settings)
        {
            var next = CopySettings(settings);
            next.ConfigServer = new ConfigServerSettings
            {
                Url = status.Url ?? "",
                Hostname = status.Hostname ?? "",
                MachineId = status.MachineId ?? "",
                SecureMode = status.SecureMode,
                AutoConnect = status.AutoConnect,
            };
            Settings.Value = next;
        }

        if (applyRemote)
        {
            ApplyRemoteInstances(remote, updateConfigServerStatus: false);
        }
        else
        {
            UpdateRemoteForSelected();
        }
    }

    private bool ApplyRemoteInstances(
        IEnumerable<RemoteSummary>? remote,
        bool updateConfigServerStatus)
    {
        var remoteList = remote?
            .Where(r => r is not null)
            .Select(CopyRemote)
            .ToList() ?? new List<RemoteSummary>();

        if (updateConfigServerStatus && ConfigServer.Value is { } status)
        {
            ConfigServer.Value = CopyStatus(status, remoteList);
            UpdateConfigServerDerived();
        }

        var local = Configs.Value
            .Where(c => c.Source != ConfigSource.ConfigServer)
            .Select(CopySummary)
            .ToList();
        var merged = MergeConfigLists(local, remoteList);
        Configs.Value = merged;

        var selected = SelectedInstance.Value;
        if (string.IsNullOrEmpty(selected))
        {
            RemoteForSelected.Value = null;
            return false;
        }

        var summary = merged.FirstOrDefault(c => c.InstanceName == selected);
        if (summary is null)
        {
            ClearSelection();
            return false;
        }

        if (summary.Source == ConfigSource.ConfigServer)
        {
            SelectedIsRemote.Value = true;
            EditingConfig.Value = null;
            if (Runtime.Value is { } snapshot && snapshot.InstanceName == selected)
            {
                if (snapshot.State != summary.State ||
                    !string.Equals(snapshot.StateMessage, summary.StateMessage, StringComparison.Ordinal))
                {
                    var copy = CopySnapshot(snapshot);
                    copy.State = summary.State;
                    copy.StateMessage = summary.StateMessage;
                    Runtime.Value = copy;
                }
            }

            ApplyDerived();
            return true;
        }

        SelectedIsRemote.Value = false;
        ApplyDerived();
        return false;
    }

    private void OnEventReceived(string topic, JsonElement payload)
    {
        if (_disposed)
        {
            return;
        }

        var clone = payload.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null
            ? ProtocolJson.EmptyObject.Clone()
            : payload.Clone();
        _dispatch(() => _ = HandleEventAsync(topic, clone));
    }

    private async Task HandleEventAsync(string topic, JsonElement payload)
    {
        try
        {
            await _eventGate.WaitAsync();
            try
            {
                await ProcessEventAsync(topic, payload);
            }
            finally
            {
                _eventGate.Release();
            }
        }
        catch (Exception ex)
        {
            SetError(ex);
        }
    }

    private async Task ProcessEventAsync(string topic, JsonElement payload)
    {
        switch (topic)
        {
            case EventTopics.ConfigListChanged:
                await RefreshConfigsCoreAsync();
                break;

            case EventTopics.RuntimeStateChanged:
            {
                var change = ProtocolJson.FromElement<RuntimeStateChange>(payload);
                if (change is null || string.IsNullOrEmpty(change.InstanceName))
                {
                    return;
                }

                await HandleRuntimeStateChangedAsync(change);
                break;
            }

            case EventTopics.RuntimeLogsChanged:
            case EventTopics.RuntimeSnapshotChanged:
            {
                var name = GetStringProperty(payload, "instanceName");
                if (!string.IsNullOrEmpty(name) && SelectedInstance.Value == name)
                {
                    await RefreshRuntimeCoreAsync();
                }

                break;
            }

            case EventTopics.ConfigServerStateChanged:
            {
                var status = ProtocolJson.FromElement<ConfigServerStatus>(payload);
                if (status is null)
                {
                    return;
                }

                var hasRemote = HasProperty(payload, "remote");
                ApplyConfigServerStatus(status, applyRemote: hasRemote);
                break;
            }

            case EventTopics.ConfigServerInstancesChanged:
            {
                var changed = ProtocolJson.FromElement<ConfigServerInstancesChangedEvent>(payload);
                if (changed is null)
                {
                    return;
                }

                var selectedRemoteStillPresent = ApplyRemoteInstances(
                    changed.Remote ?? new List<RemoteSummary>(),
                    updateConfigServerStatus: true);
                if (selectedRemoteStillPresent && ShowRuntime.Value)
                {
                    await RefreshRuntimeCoreAsync();
                }

                break;
            }

            case EventTopics.ConfigServerError:
            {
                var error = ProtocolJson.FromElement<ConfigServerErrorEvent>(payload);
                var message = string.IsNullOrWhiteSpace(error?.Message)
                    ? T("error.generic")
                    : error!.Message;
                ErrorMessage.Value = message;
                if (ConfigServer.Value is { } status)
                {
                    var copy = CopyStatus(status);
                    copy.LastError = message;
                    ConfigServer.Value = copy;
                }

                break;
            }

            case EventTopics.BackendStatusChanged:
            {
                var status = ProtocolJson.FromElement<BackendStatus>(payload);
                if (status is not null && SystemInfo.Value is { } info)
                {
                    var copy = CopySystemInfo(info);
                    copy.FfiLoaded = status.FfiLoaded;
                    copy.Privileged = status.Privileged;
                    SystemInfo.Value = copy;
                }

                break;
            }
        }
    }

    private async Task HandleRuntimeStateChangedAsync(RuntimeStateChange change)
    {
        UpdateConfigState(change.InstanceName, change.State, change.StateMessage);

        if (SelectedInstance.Value != change.InstanceName)
        {
            return;
        }

        var summary = Configs.Value.FirstOrDefault(c => c.InstanceName == change.InstanceName);
        var isRemote = summary?.Source == ConfigSource.ConfigServer || SelectedIsRemote.Value;
        if (isRemote)
        {
            if (change.State == RunState.Stopped)
            {
                // Remote entries emit Stopped when removed/disconnected; querying the
                // snapshot now would race the subsequent instancesChanged removal and
                // surface a spurious not_found error.
                ClearSelection();
                return;
            }

            try
            {
                var snapshot = await _client.RuntimeSnapshotAsync(change.InstanceName);
                Runtime.Value = snapshot;
                UpdateConfigState(change.InstanceName, snapshot.State, snapshot.StateMessage);
            }
            catch (Exception ex)
            {
                SetError(ex);
                if (Runtime.Value is null)
                {
                    Runtime.Value = new RuntimeSnapshot
                    {
                        InstanceName = change.InstanceName,
                        State = change.State,
                        StateMessage = change.StateMessage,
                    };
                }
            }

            ApplyDerived();
            return;
        }

        if (change.State is RunState.Stopped or RunState.Error)
        {
            try
            {
                if (change.State == RunState.Error)
                {
                    await TryRefreshErrorSnapshotAsync(
                        change.InstanceName,
                        change.State,
                        change.StateMessage);
                }
                else
                {
                    Runtime.Value = null;
                }

                EditingConfig.Value = await _client.ConfigGetAsync(change.InstanceName);
            }
            catch (Exception ex)
            {
                SetError(ex);
                if (change.State == RunState.Error && Runtime.Value is null)
                {
                    Runtime.Value = new RuntimeSnapshot
                    {
                        InstanceName = change.InstanceName,
                        State = change.State,
                        StateMessage = change.StateMessage,
                    };
                }
            }

            ApplyDerived();
            return;
        }

        try
        {
            var snapshot = await _client.RuntimeSnapshotAsync(change.InstanceName);
            Runtime.Value = snapshot;
            UpdateConfigState(change.InstanceName, snapshot.State, snapshot.StateMessage);
        }
        catch (Exception ex)
        {
            SetError(ex);
            if (Runtime.Value is null)
            {
                Runtime.Value = new RuntimeSnapshot
                {
                    InstanceName = change.InstanceName,
                    State = change.State,
                    StateMessage = change.StateMessage,
                };
            }
        }

        ApplyDerived();
    }

    private static List<ConfigSummary> MergeConfigLists(
        IEnumerable<ConfigSummary> local,
        IEnumerable<RemoteSummary> remote)
    {
        var result = new List<ConfigSummary>();
        var names = new HashSet<string>(StringComparer.Ordinal);

        foreach (var item in local)
        {
            if (item is null || string.IsNullOrEmpty(item.InstanceName))
            {
                continue;
            }

            var copy = CopySummary(item);
            copy.Source = ConfigSource.Local;
            copy.ReadOnly = false;
            copy.InstanceId = null;
            copy.NetworkName = null;
            result.Add(copy);
            names.Add(copy.InstanceName);
        }

        foreach (var item in remote)
        {
            if (item is null || string.IsNullOrEmpty(item.InstanceName) || names.Contains(item.InstanceName))
            {
                continue;
            }

            names.Add(item.InstanceName);
            result.Add(new ConfigSummary
            {
                InstanceName = item.InstanceName,
                DisplayName = string.IsNullOrWhiteSpace(item.InstanceName)
                    ? item.NetworkName
                    : item.InstanceName,
                Source = ConfigSource.ConfigServer,
                State = item.State,
                StateMessage = item.StateMessage,
                ReadOnly = true,
                InstanceId = item.InstanceId,
                NetworkName = item.NetworkName,
            });
        }

        return result;
    }

    private static ConfigSummary CopySummary(ConfigSummary source) => new()
    {
        InstanceName = source.InstanceName,
        DisplayName = source.DisplayName,
        Source = source.Source,
        State = source.State,
        StateMessage = source.StateMessage,
        ReadOnly = source.ReadOnly,
        InstanceId = source.InstanceId,
        NetworkName = source.NetworkName,
    };

    private static RemoteSummary CopyRemote(RemoteSummary source) => new()
    {
        InstanceId = source.InstanceId,
        InstanceName = source.InstanceName,
        NetworkName = source.NetworkName,
        State = source.State,
        StateMessage = source.StateMessage,
        AddedAt = source.AddedAt,
    };

    private static ConfigServerStatus CopyStatus(
        ConfigServerStatus source,
        List<RemoteSummary>? remote = null) => new()
    {
        State = source.State,
        Connected = source.Connected,
        Url = source.Url,
        Hostname = source.Hostname,
        MachineId = source.MachineId,
        SecureMode = source.SecureMode,
        AutoConnect = source.AutoConnect,
        Remote = remote ?? source.Remote?.Select(CopyRemote).ToList() ?? new List<RemoteSummary>(),
        LastError = source.LastError,
    };

    private static RuntimeSnapshot CopySnapshot(RuntimeSnapshot source) => new()
    {
        InstanceName = source.InstanceName,
        State = source.State,
        StateMessage = source.StateMessage,
        Nodes = source.Nodes?.Select(node => new NodeInfo
        {
            Ip = node.Ip,
            Hostname = node.Hostname,
            ConnectionType = node.ConnectionType,
            LatencyMs = node.LatencyMs,
            Protocol = node.Protocol,
            IsPublicServer = node.IsPublicServer,
            IsLocal = node.IsLocal,
        }).ToList() ?? new List<NodeInfo>(),
        Logs = source.Logs?.Select(line => new RuntimeLogLine
        {
            Timestamp = line.Timestamp,
            Level = line.Level,
            Message = line.Message,
        }).ToList() ?? new List<RuntimeLogLine>(),
    };

    private static ConfigServerSettings CopyConfigServerSettings(ConfigServerSettings? source) => new()
    {
        Url = source?.Url ?? "",
        Hostname = source?.Hostname ?? "",
        MachineId = source?.MachineId ?? "",
        SecureMode = source?.SecureMode ?? false,
        AutoConnect = source?.AutoConnect ?? false,
    };

    private static ConfigServerSettings? SettingsFromStatus(ConfigServerStatus? status) =>
        status is null
            ? null
            : new ConfigServerSettings
            {
                Url = status.Url ?? "",
                Hostname = status.Hostname ?? "",
                MachineId = status.MachineId ?? "",
                SecureMode = status.SecureMode,
                AutoConnect = status.AutoConnect,
            };

    private static AppSettings NormalizeSettings(AppSettings? settings)
    {
        var copy = CopySettings(settings ?? new AppSettings());
        copy.LogLevel = Math.Clamp(copy.LogLevel, 0, 3);
        copy.MaxLogEntries = Math.Clamp(copy.MaxLogEntries, 1, 1000);
        return copy;
    }

    private static NetworkConfig CopyConfig(NetworkConfig source) =>
        ProtocolJson.FromElement<NetworkConfig>(ProtocolJson.ToElement(source))!;

    private static AppSettings CopySettings(AppSettings source) => new()
    {
        ThemeMode = source.ThemeMode,
        Language = source.Language,
        AutoReconnect = source.AutoReconnect,
        HideServerNodes = source.HideServerNodes,
        LogLevel = source.LogLevel,
        MaxLogEntries = source.MaxLogEntries,
        ConfigServer = source.ConfigServer is null
            ? new ConfigServerSettings()
            : new ConfigServerSettings
            {
                Url = source.ConfigServer.Url,
                Hostname = source.ConfigServer.Hostname,
                MachineId = source.ConfigServer.MachineId,
                SecureMode = source.ConfigServer.SecureMode,
                AutoConnect = source.ConfigServer.AutoConnect,
            },
    };

    private static SystemInfo CopySystemInfo(SystemInfo source) => new()
    {
        BackendVersion = source.BackendVersion,
        Protocol = source.Protocol,
        FfiVersion = source.FfiVersion,
        FfiLoaded = source.FfiLoaded,
        Privileged = source.Privileged,
        SocketPath = source.SocketPath,
    };

    private static bool HasProperty(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        foreach (var property in element.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static string? GetStringProperty(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        foreach (var property in element.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase) &&
                property.Value.ValueKind == JsonValueKind.String)
            {
                return property.Value.GetString();
            }
        }

        return null;
    }

    private void EnterBusy()
    {
        if (Interlocked.Increment(ref _busyDepth) == 1)
        {
            Busy.Value = true;
        }
    }

    private void ExitBusy()
    {
        if (Interlocked.Decrement(ref _busyDepth) == 0)
        {
            Busy.Value = false;
        }
    }

    private void SetError(Exception ex)
    {
        var message = ex.Message;
        ErrorMessage.Value = string.IsNullOrWhiteSpace(message) ? T("error.generic") : message;
    }

    private void SetConnectionError(Exception ex)
    {
        var message = ex.Message;
        var text = string.IsNullOrWhiteSpace(message) ? T("error.generic") : message;
        _connectionError = text;
        ErrorMessage.Value = text;
    }

    private void ClearConnectionError()
    {
        if (_connectionError is not null &&
            string.Equals(ErrorMessage.Value, _connectionError, StringComparison.Ordinal))
        {
            ErrorMessage.Value = null;
        }

        _connectionError = null;
    }
}
