using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using EasyTierDesktop.App.Pages;
using EasyTierDesktop.App.Services;
using EasyTierDesktop.Contracts.Dto;
using EasyTierDesktop.Contracts.Protocol;
using EasyTierDesktop.Tests.Fakes;
using Xunit;
using Xunit.Sdk;

namespace EasyTierDesktop.Tests.App;

public class AppStoreTests
{
    private static NetworkConfig Config(string name = "ET-1", string displayName = "One")
    {
        return new NetworkConfig
        {
            InstanceName = name,
            DisplayName = displayName,
            Hostname = "host",
            NetworkName = "net",
            NetworkSecret = "secret",
        };
    }

    private static NetworkConfig Clone(NetworkConfig config) =>
        ProtocolJson.FromElement<NetworkConfig>(ProtocolJson.ToElement(config))!;

    private static RemoteSummary Remote(string name, RunState state = RunState.Running, string? stateMessage = null, string? networkName = null, string? instanceId = null) =>
        new()
        {
            InstanceId = instanceId ?? "id-" + name,
            InstanceName = name,
            NetworkName = networkName ?? "net-" + name,
            State = state,
            StateMessage = stateMessage,
        };

    private static async Task WaitUntilAsync(Func<bool> condition, string description, int timeoutMs = 2000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (!condition())
        {
            if (Environment.TickCount64 >= deadline)
            {
                throw new XunitException($"Timed out waiting for {description}");
            }

            await Task.Delay(10);
        }
    }

    private static ConfigServerStatus ServerStatus(ConfigServerSettings settings) => new()
    {
        State = ConfigServerState.Disconnected,
        Connected = false,
        Url = settings.Url ?? "",
        Hostname = settings.Hostname ?? "",
        MachineId = string.IsNullOrWhiteSpace(settings.MachineId)
            ? "machine-generated"
            : settings.MachineId,
        SecureMode = settings.SecureMode,
        AutoConnect = settings.AutoConnect,
        Remote = new List<RemoteSummary>(),
    };

    private static ConfigServerSettings DraftOf(ConfigServerPage page)
    {
        var field = typeof(ConfigServerPage).GetField(
            "_draft",
            BindingFlags.NonPublic | BindingFlags.Instance)!;
        var state = field.GetValue(page)!;
        var value = state.GetType().GetProperty("Value")!.GetValue(state)!;
        return (ConfigServerSettings)value;
    }

    private static void SyncPage(ConfigServerPage page, bool force) =>
        typeof(ConfigServerPage).GetMethod(
            "SyncDraftFromStore",
            BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(page, new object[] { force });

    private static void PageUrlChanged(ConfigServerPage page, string url) =>
        typeof(ConfigServerPage).GetMethod(
            "OnUrlChanged",
            BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(page, new object?[] { url });

    [Fact]
    public async Task InitializeAsync_LoadsSystemInfoSettingsConfigServerConfigsAndLogs()
    {
        var fake = new FakeBackendClient
        {
            Settings = new AppSettings { Language = "zh-CN", ThemeMode = "dark" },
            ConfigServerStatus = new ConfigServerStatus
            {
                State = ConfigServerState.Disconnected,
                Url = "udp://127.0.0.1:22020/token",
                AutoConnect = true,
            },
        };
        fake.AddLocal(Config());
        fake.Logs.Add(new AppLogEntry { Id = 1, Level = LogLevel.Info, Source = "test", Message = "hello" });

        var helloCalls = 0;
        var store = new AppStore(
            fake,
            hello: () =>
            {
                helloCalls++;
                return Task.FromResult(fake.SystemInfo);
            });

        Assert.Equal(ConnectionState.Disconnected, store.Connection.Value);
        await store.InitializeAsync();

        Assert.Equal(ConnectionState.Connected, store.Connection.Value);
        Assert.Equal(1, helloCalls);
        Assert.Equal(0, fake.HelloCalls);
        Assert.Equal(1, fake.EnsureConnectedCalls);
        Assert.Null(store.ErrorMessage.Value);
        Assert.False(store.Busy.Value);
        Assert.NotNull(store.SystemInfo.Value);
        Assert.Equal("1.3.0", store.SystemInfo.Value!.BackendVersion);
        Assert.Equal("zh-CN", store.Settings.Value!.Language);
        Assert.Equal(ConfigServerState.Disconnected, store.ConfigServer.Value!.State);
        Assert.Single(store.Configs.Value);
        Assert.Equal("ET-1", store.Configs.Value[0].InstanceName);
        Assert.Single(store.Logs.Value);
        Assert.Equal("hello", store.Logs.Value[0].Message);
    }

    [Fact]
    public async Task InitializeAsync_ConnectionFailure_SetsErrorState()
    {
        var fake = new FakeBackendClient
        {
            EnsureConnectedException = new DomainException(ErrorCodes.IoError, "backend unavailable"),
        };
        await using var store = new AppStore(fake);

        await store.InitializeAsync();

        Assert.Equal(ConnectionState.Error, store.Connection.Value);
        Assert.Equal("backend unavailable", store.ErrorMessage.Value);
        Assert.False(store.Busy.Value);
        Assert.True(store.ShowStartBackendPrompt.Value);
    }

    [Fact]
    public async Task StartBackendAsync_AfterFailedConnection_StartsBackendAndConnects()
    {
        var fake = new FakeBackendClient
        {
            EnsureConnectedException = new DomainException(ErrorCodes.IoError, "backend unavailable"),
        };
        await using var store = new AppStore(fake, reconnectInterval: TimeSpan.FromMinutes(1));
        await store.InitializeAsync();
        Assert.True(store.ShowStartBackendPrompt.Value);
        Assert.Equal(0, fake.StartBackendAndConnectCalls);

        await store.StartBackendAsync();

        Assert.Equal(1, fake.StartBackendAndConnectCalls);
        Assert.Equal(ConnectionState.Connected, store.Connection.Value);
        Assert.False(store.ShowStartBackendPrompt.Value);
        Assert.NotNull(store.SystemInfo.Value);
        Assert.Null(store.ErrorMessage.Value);
    }

    [Fact]
    public async Task StartBackendAsync_Failure_ShowsErrorWithoutReopeningPrompt()
    {
        var fake = new FakeBackendClient
        {
            EnsureConnectedException = new DomainException(ErrorCodes.IoError, "backend unavailable"),
            StartBackendAndConnectException = new DomainException(ErrorCodes.IoError, "backend executable missing"),
        };
        await using var store = new AppStore(fake, reconnectInterval: TimeSpan.FromMinutes(1));
        await store.InitializeAsync();
        Assert.True(store.ShowStartBackendPrompt.Value);

        await store.StartBackendAsync();

        Assert.Equal(1, fake.StartBackendAndConnectCalls);
        Assert.Equal(ConnectionState.Error, store.Connection.Value);
        Assert.False(store.ShowStartBackendPrompt.Value);
        Assert.Equal("backend executable missing", store.ErrorMessage.Value);
    }

    [Fact]
    public async Task StopBackendAsync_StopsBackendAndSuppressesReconnect()
    {
        var fake = new FakeBackendClient();
        await using var store = new AppStore(fake, reconnectInterval: TimeSpan.FromMilliseconds(20));
        await store.InitializeAsync();
        Assert.Equal(ConnectionState.Connected, store.Connection.Value);

        await store.StopBackendAsync();

        Assert.Equal(1, fake.StopBackendCalls);
        Assert.Equal(ConnectionState.Disconnected, store.Connection.Value);
        Assert.Null(store.SystemInfo.Value);
        Assert.Null(store.ErrorMessage.Value);

        fake.SimulateConnectionLost();
        await Task.Delay(120);

        Assert.Equal(ConnectionState.Disconnected, store.Connection.Value);
        Assert.Null(store.ErrorMessage.Value);
        Assert.Equal(1, fake.EnsureConnectedCalls);
        Assert.Equal(1, fake.StopBackendCalls);
    }

    [Fact]
    public async Task ConnectBackendAsync_AfterStop_ReconnectsAndResyncs()
    {
        var fake = new FakeBackendClient();
        await using var store = new AppStore(fake);
        await store.InitializeAsync();
        await store.StopBackendAsync();
        Assert.Equal(ConnectionState.Disconnected, store.Connection.Value);
        Assert.Null(store.SystemInfo.Value);

        await store.ConnectBackendAsync();

        Assert.Equal(ConnectionState.Connected, store.Connection.Value);
        Assert.Equal(2, fake.EnsureConnectedCalls);
        Assert.NotNull(store.SystemInfo.Value);
        Assert.Null(store.ErrorMessage.Value);
    }

    [Fact]
    public async Task ConnectBackendAsync_Failure_SetsErrorState()
    {
        var fake = new FakeBackendClient();
        await using var store = new AppStore(fake, reconnectInterval: TimeSpan.FromMinutes(1));
        await store.InitializeAsync();
        await store.StopBackendAsync();
        fake.EnsureConnectedException = new DomainException(ErrorCodes.IoError, "backend unavailable");

        await store.ConnectBackendAsync();

        Assert.Equal(ConnectionState.Error, store.Connection.Value);
        Assert.Equal("backend unavailable", store.ErrorMessage.Value);
        Assert.False(store.Busy.Value);
        Assert.True(store.ShowStartBackendPrompt.Value);

        store.DismissStartBackendPrompt();
        Assert.False(store.ShowStartBackendPrompt.Value);
        Assert.Equal(0, fake.StartBackendAndConnectCalls);
    }

    [Fact]
    public async Task StopBackendAsync_Failure_KeepsConnectionAndShowsError()
    {
        var fake = new FakeBackendClient
        {
            StopBackendSimulatesConnectionLost = false,
            StopBackendException = new DomainException(ErrorCodes.InternalError, "stop failed"),
        };
        await using var store = new AppStore(fake);
        await store.InitializeAsync();

        await store.StopBackendAsync();

        Assert.Equal(1, fake.StopBackendCalls);
        Assert.Equal(ConnectionState.Connected, store.Connection.Value);
        Assert.Equal("stop failed", store.ErrorMessage.Value);
    }

    [Fact]
    public async Task SelectConfig_StoppedLocal_LoadsConfigAndShowsEditor()
    {
        var fake = new FakeBackendClient();
        fake.AddLocal(Config());
        var store = new AppStore(fake);
        await store.InitializeAsync();

        Assert.Null(store.SelectedInstance.Value);
        Assert.False(store.ShowEditor.Value);
        Assert.False(store.ShowRuntime.Value);

        await store.SelectConfigAsync("ET-1");

        Assert.Equal("ET-1", store.SelectedInstance.Value);
        Assert.False(store.SelectedIsRemote.Value);
        Assert.True(store.ShowEditor.Value);
        Assert.False(store.ShowRuntime.Value);
        Assert.Equal(RunState.Stopped, store.SelectedRunState.Value);
        Assert.NotNull(store.EditingConfig.Value);
        Assert.Equal("ET-1", store.EditingConfig.Value!.InstanceName);
        Assert.Null(store.Runtime.Value);
        Assert.Equal(1, fake.ConfigGetCalls);
        Assert.Equal(["ET-1"], fake.ConfigGetRequests);
    }

    [Fact]
    public async Task SelectConfig_DelayedConfigGet_DoesNotExposePreviousConfigDraft()
    {
        var fake = new FakeBackendClient();
        fake.AddLocal(Config("ET-A", "A"));
        fake.AddLocal(Config("ET-B", "B"));
        var store = new AppStore(fake);
        await store.InitializeAsync();
        await store.SelectConfigAsync("ET-A");
        Assert.Equal("ET-A", store.EditingConfig.Value?.InstanceName);
        Assert.True(store.ShowEditor.Value);

        var pending = new TaskCompletionSource<NetworkConfig>(TaskCreationOptions.RunContinuationsAsynchronously);
        fake.ConfigGetHandler = name =>
        {
            Assert.Equal("ET-B", name);
            return pending.Task;
        };

        var selectTask = store.SelectConfigAsync("ET-B");

        Assert.Equal("ET-B", store.SelectedInstance.Value);
        Assert.Equal(2, fake.ConfigGetCalls);
        Assert.NotEqual("ET-A", store.EditingConfig.Value?.InstanceName);
        Assert.Null(store.EditingConfig.Value);
        Assert.False(store.ShowEditor.Value);
        Assert.False(store.ShowRuntime.Value);
        Assert.False(store.SelectedIsRemote.Value);
        Assert.Equal(RunState.Stopped, store.SelectedRunState.Value);

        pending.SetResult(Clone(Config("ET-B", "B")));
        await selectTask;

        Assert.Equal("ET-B", store.SelectedInstance.Value);
        Assert.Equal("ET-B", store.EditingConfig.Value?.InstanceName);
        Assert.True(store.ShowEditor.Value);
        Assert.False(store.ShowRuntime.Value);
        Assert.Null(store.ErrorMessage.Value);
    }

    [Fact]
    public async Task SelectConfig_ConfigGetFailure_DoesNotLeavePreviousEditingConfigVisible()
    {
        var fake = new FakeBackendClient();
        fake.AddLocal(Config("ET-A", "A"));
        fake.AddLocal(Config("ET-B", "B"));
        var store = new AppStore(fake);
        await store.InitializeAsync();
        await store.SelectConfigAsync("ET-A");
        Assert.Equal("ET-A", store.EditingConfig.Value?.InstanceName);

        fake.BeforeRequest = op =>
            op == Operations.ConfigGet
                ? new DomainException(ErrorCodes.IoError, "load failed")
                : null;

        await store.SelectConfigAsync("ET-B");

        Assert.Equal("ET-B", store.SelectedInstance.Value);
        Assert.Equal("load failed", store.ErrorMessage.Value);
        Assert.Null(store.EditingConfig.Value);
        Assert.False(store.ShowEditor.Value);
        Assert.False(store.ShowRuntime.Value);
        Assert.False(store.SelectedIsRemote.Value);
        Assert.Equal(RunState.Stopped, store.SelectedRunState.Value);
    }

    [Fact]
    public async Task SelectConfig_RunningLocal_LoadsSnapshotAndShowsRuntime()
    {
        var fake = new FakeBackendClient();
        fake.AddLocal(Config());
        fake.SetLocalState("ET-1", RunState.Running);
        fake.RuntimeSnapshots["ET-1"].Nodes.Add(new NodeInfo
        {
            Ip = "10.0.0.2",
            Hostname = "peer",
            ConnectionType = NodeConnectionType.P2P,
        });
        var store = new AppStore(fake);
        await store.InitializeAsync();

        await store.SelectConfigAsync("ET-1");

        Assert.Equal("ET-1", store.SelectedInstance.Value);
        Assert.False(store.SelectedIsRemote.Value);
        Assert.True(store.ShowRuntime.Value);
        Assert.False(store.ShowEditor.Value);
        Assert.Equal(RunState.Running, store.SelectedRunState.Value);
        Assert.NotNull(store.Runtime.Value);
        Assert.Equal("ET-1", store.Runtime.Value!.InstanceName);
        Assert.Single(store.Runtime.Value.Nodes);
        Assert.Null(store.EditingConfig.Value);
        Assert.Equal(0, fake.ConfigGetCalls);
        Assert.True(fake.RuntimeSnapshotCalls >= 1);
    }

    [Fact]
    public async Task SelectConfig_Remote_IsReadOnly_AndRejectsLocalMutations()
    {
        var fake = new FakeBackendClient();
        fake.AddLocal(Config());
        fake.RemoteConfigs.Add(Remote("remote-1", RunState.Running));
        fake.RuntimeSnapshots["remote-1"] = new RuntimeSnapshot
        {
            InstanceName = "remote-1",
            State = RunState.Running,
        };
        var store = new AppStore(fake);
        await store.InitializeAsync();

        await store.SelectConfigAsync("remote-1");

        Assert.Equal("remote-1", store.SelectedInstance.Value);
        Assert.True(store.SelectedIsRemote.Value);
        Assert.True(store.ShowRuntime.Value);
        Assert.False(store.ShowEditor.Value);
        Assert.Equal(RunState.Running, store.SelectedRunState.Value);
        Assert.NotNull(store.Runtime.Value);
        Assert.Null(store.EditingConfig.Value);

        var remoteConfig = new NetworkConfig { InstanceName = "remote-1", DisplayName = "Changed" };
        await store.SaveConfigAsync(remoteConfig, debounced: false);
        Assert.NotNull(store.ErrorMessage.Value);
        Assert.Equal(0, fake.ConfigSaveCalls);
        Assert.Null(store.EditingConfig.Value);

        store.DismissError();
        await store.DeleteConfigAsync("remote-1");
        Assert.NotNull(store.ErrorMessage.Value);
        Assert.Equal(0, fake.ConfigDeleteCalls);

        store.DismissError();
        await store.StartAsync("remote-1");
        Assert.NotNull(store.ErrorMessage.Value);
        Assert.Equal(0, fake.NetworkStartCalls);

        store.DismissError();
        await store.StopAsync("remote-1");
        Assert.NotNull(store.ErrorMessage.Value);
        Assert.Equal(0, fake.NetworkStopCalls);

        store.DismissError();
        await store.RenameConfigAsync("remote-1", "Renamed");
        Assert.NotNull(store.ErrorMessage.Value);
        Assert.Equal(0, fake.ConfigRenameCalls);

        store.DismissError();
        await store.ResetConfigAsync("remote-1");
        Assert.NotNull(store.ErrorMessage.Value);
        Assert.Equal(0, fake.ConfigResetCalls);

        store.DismissError();
        var exported = await store.ExportConfigFileAsync("remote-1", "/tmp/remote.toml");
        Assert.Null(exported);
        Assert.NotNull(store.ErrorMessage.Value);
        Assert.Equal(0, fake.ConfigExportCalls);

        Assert.Equal("remote-1", store.SelectedInstance.Value);
        Assert.True(store.SelectedIsRemote.Value);
    }

    [Fact]
    public async Task LocalAndRemoteSameName_LocalWinsAndRemainsEditable()
    {
        var fake = new FakeBackendClient();
        fake.AddLocal(Config("shared"));
        fake.RemoteConfigs.Add(Remote("shared", RunState.Running));
        fake.ConfigServerStatus.Remote.Add(Remote("shared", RunState.Running));
        var store = new AppStore(fake);
        await store.InitializeAsync();

        var summary = Assert.Single(store.Configs.Value);
        Assert.Equal(ConfigSource.Local, summary.Source);
        Assert.False(summary.ReadOnly);

        await store.SelectConfigAsync("shared");
        Assert.False(store.SelectedIsRemote.Value);
        Assert.True(store.ShowEditor.Value);
        Assert.NotNull(store.EditingConfig.Value);

        var edited = Clone(store.EditingConfig.Value!);
        edited.DisplayName = "Local edited";
        await store.SaveConfigAsync(edited, debounced: false);
        Assert.Equal(1, fake.ConfigSaveCalls);
        Assert.Null(store.ErrorMessage.Value);

        await store.StartAsync("shared");
        Assert.Equal(1, fake.NetworkStartCalls);
        Assert.Null(store.ErrorMessage.Value);

        store.DismissError();
        await store.DeleteConfigAsync("shared");
        Assert.Equal(1, fake.ConfigDeleteCalls);
        Assert.Null(store.ErrorMessage.Value);
        Assert.Null(store.SelectedInstance.Value);
    }

    [Fact]
    public async Task ConfigServerInstancesChanged_RemovingSelectedRemote_ClearsSelection()
    {
        var fake = new FakeBackendClient();
        fake.AddLocal(Config());
        fake.RemoteConfigs.Add(Remote("remote-1", RunState.Running));
        fake.ConfigServerStatus.Remote.Add(Remote("remote-1", RunState.Running));
        var store = new AppStore(fake);
        await store.InitializeAsync();
        await store.SelectConfigAsync("remote-1");
        Assert.NotNull(store.Runtime.Value);
        Assert.True(store.ShowRuntime.Value);

        fake.RemoteConfigs.Clear();
        fake.RaiseEvent(
            EventTopics.ConfigServerInstancesChanged,
            new ConfigServerInstancesChangedEvent { Remote = new List<RemoteSummary>() });

        await WaitUntilAsync(
            () => store.SelectedInstance.Value is null &&
                  store.Runtime.Value is null &&
                  !store.ShowRuntime.Value &&
                  !store.ShowEditor.Value,
            "remote selection cleared after removal");

        Assert.False(store.SelectedIsRemote.Value);
        Assert.False(store.ShowEditor.Value);
        Assert.Equal(RunState.Stopped, store.SelectedRunState.Value);
        Assert.Single(store.Configs.Value);
        Assert.Equal(ConfigSource.Local, store.Configs.Value[0].Source);
        Assert.NotNull(store.ConfigServer.Value);
        Assert.Empty(store.ConfigServer.Value!.Remote);
    }

    [Fact]
    public async Task SaveConfigAsync_DebounceCoalesces_AndFlushSavesLatest()
    {
        var fake = new FakeBackendClient();
        fake.AddLocal(Config());
        var store = new AppStore(fake, saveDebounce: TimeSpan.FromMilliseconds(80));
        await store.InitializeAsync();
        await store.SelectConfigAsync("ET-1");

        var first = Clone(store.EditingConfig.Value!);
        first.DisplayName = "First";
        await store.SaveConfigAsync(first, debounced: true);

        var second = Clone(store.EditingConfig.Value!);
        second.DisplayName = "Second";
        await store.SaveConfigAsync(second, debounced: true);

        Assert.Equal("Second", store.EditingConfig.Value!.DisplayName);
        Assert.Equal(0, fake.ConfigSaveCalls);

        await store.FlushSaveAsync();

        Assert.Equal(1, fake.ConfigSaveCalls);
        var saved = Assert.Single(fake.SavedConfigs);
        Assert.Equal("Second", saved.DisplayName);
        Assert.Equal("Second", store.EditingConfig.Value!.DisplayName);
        Assert.Null(store.ErrorMessage.Value);
    }

    [Fact]
    public async Task SaveConfigAsync_DebounceTimer_SavesLatestOnce()
    {
        var fake = new FakeBackendClient();
        fake.AddLocal(Config());
        var store = new AppStore(fake, saveDebounce: TimeSpan.FromMilliseconds(60));
        await store.InitializeAsync();
        await store.SelectConfigAsync("ET-1");

        var first = Clone(store.EditingConfig.Value!);
        first.DisplayName = "First";
        await store.SaveConfigAsync(first, debounced: true);

        var second = Clone(store.EditingConfig.Value!);
        second.DisplayName = "Second";
        await store.SaveConfigAsync(second, debounced: true);

        await WaitUntilAsync(() => fake.ConfigSaveCalls == 1, "debounced save to fire");
        await Task.Delay(120);
        Assert.Equal(1, fake.ConfigSaveCalls);
        Assert.Equal("Second", Assert.Single(fake.SavedConfigs).DisplayName);
    }

    [Fact]
    public async Task SaveConfigAsync_Error_SetsErrorMessage()
    {
        var fake = new FakeBackendClient();
        fake.AddLocal(Config());
        var store = new AppStore(fake);
        await store.InitializeAsync();
        await store.SelectConfigAsync("ET-1");

        fake.BeforeRequest = op =>
            op == Operations.ConfigSave
                ? new DomainException(ErrorCodes.ValidationFailed, "Display name is required.")
                : null;

        var config = Clone(store.EditingConfig.Value!);
        config.DisplayName = "";
        await store.SaveConfigAsync(config, debounced: false);

        Assert.Equal(1, fake.ConfigSaveCalls);
        Assert.NotNull(store.ErrorMessage.Value);
        Assert.Contains("Display name", store.ErrorMessage.Value!);
    }

    [Fact]
    public async Task CreateConfigAsync_CreatesAndSelectsNewConfig()
    {
        var fake = new FakeBackendClient
        {
            NextCreatedInstanceName = "ET-new00001",
            Settings = new AppSettings { Language = "zh-CN" },
        };
        var store = new AppStore(fake);
        await store.InitializeAsync();

        await store.CreateConfigAsync();

        Assert.Equal(1, fake.ConfigCreateCalls);
        Assert.Equal(["zh-CN"], fake.CreatedLocaleHints);
        Assert.Equal("ET-new00001", store.SelectedInstance.Value);
        Assert.NotNull(store.EditingConfig.Value);
        Assert.Equal("ET-new00001", store.EditingConfig.Value!.InstanceName);
        Assert.Contains(store.Configs.Value, c => c.InstanceName == "ET-new00001");
        Assert.True(store.ShowEditor.Value);
        Assert.False(store.ShowRuntime.Value);
        Assert.False(store.SelectedIsRemote.Value);
        Assert.Equal(1, fake.ConfigGetCalls);
    }

    [Fact]
    public async Task DeleteConfigAsync_WhenSelected_ClearsSelection()
    {
        var fake = new FakeBackendClient();
        fake.AddLocal(Config());
        var store = new AppStore(fake);
        await store.InitializeAsync();
        await store.SelectConfigAsync("ET-1");

        await store.DeleteConfigAsync("ET-1");

        Assert.Equal(1, fake.ConfigDeleteCalls);
        Assert.Equal(["ET-1"], fake.DeletedNames);
        Assert.Null(store.SelectedInstance.Value);
        Assert.Null(store.EditingConfig.Value);
        Assert.Null(store.Runtime.Value);
        Assert.False(store.ShowEditor.Value);
        Assert.False(store.ShowRuntime.Value);
        Assert.False(store.SelectedIsRemote.Value);
        Assert.Equal(RunState.Stopped, store.SelectedRunState.Value);
        Assert.Empty(store.Configs.Value);
    }

    [Fact]
    public async Task StartAndStop_RefreshStateRuntimeAndEditor()
    {
        var fake = new FakeBackendClient();
        fake.AddLocal(Config());
        var store = new AppStore(fake);
        await store.InitializeAsync();
        await store.SelectConfigAsync("ET-1");

        await store.StartAsync("ET-1");

        Assert.Equal(1, fake.NetworkStartCalls);
        Assert.Equal(["ET-1"], fake.StartedNames);
        Assert.True(store.ShowRuntime.Value);
        Assert.False(store.ShowEditor.Value);
        Assert.Equal(RunState.Starting, store.SelectedRunState.Value);
        Assert.NotNull(store.Runtime.Value);
        Assert.Equal(RunState.Starting, store.Runtime.Value!.State);
        var runningSummary = Assert.Single(store.Configs.Value, c => c.InstanceName == "ET-1");
        Assert.Equal(RunState.Starting, runningSummary.State);

        await store.StopAsync("ET-1");

        Assert.Equal(1, fake.NetworkStopCalls);
        Assert.Equal(["ET-1"], fake.StoppedNames);
        var stoppedSummary = Assert.Single(store.Configs.Value, c => c.InstanceName == "ET-1");
        Assert.Equal(RunState.Stopped, stoppedSummary.State);
        Assert.Equal(RunState.Stopped, store.SelectedRunState.Value);
        Assert.True(store.ShowEditor.Value);
        Assert.False(store.ShowRuntime.Value);
        Assert.NotNull(store.EditingConfig.Value);
        Assert.Equal("ET-1", store.EditingConfig.Value!.InstanceName);
        Assert.Null(store.Runtime.Value);
    }

    [Fact]
    public async Task ConfigServer_UpdateSettingsConnectDisconnect_PreservesAutoConnect()
    {
        var fake = new FakeBackendClient
        {
            ConfigServerStatus = new ConfigServerStatus
            {
                State = ConfigServerState.Disconnected,
                AutoConnect = false,
            },
        };
        var store = new AppStore(fake);
        await store.InitializeAsync();

        await store.UpdateConfigServerSettingsAsync(new ConfigServerSettings
        {
            Url = "udp://127.0.0.1:22020/token",
            Hostname = "node-1",
            MachineId = "machine-1",
            SecureMode = true,
            AutoConnect = true,
        });

        Assert.Equal(1, fake.ConfigServerUpdateCalls);
        var updated = Assert.Single(fake.ConfigServerUpdateRequests);
        Assert.Equal("udp://127.0.0.1:22020/token", updated.Url);
        Assert.NotNull(store.ConfigServer.Value);
        Assert.Equal("udp://127.0.0.1:22020/token", store.ConfigServer.Value!.Url);
        Assert.Equal("node-1", store.ConfigServer.Value.Hostname);
        Assert.Equal("machine-1", store.ConfigServer.Value.MachineId);
        Assert.True(store.ConfigServer.Value.SecureMode);
        Assert.True(store.ConfigServer.Value.AutoConnect);

        await store.ConnectConfigServerAsync();
        Assert.Equal(1, fake.ConfigServerConnectCalls);
        Assert.Equal(ConfigServerState.Connected, store.ConfigServer.Value!.State);
        Assert.True(store.ConfigServer.Value.Connected);

        await store.DisconnectConfigServerAsync();
        Assert.Equal(1, fake.ConfigServerDisconnectCalls);
        Assert.Equal(ConfigServerState.Disconnected, store.ConfigServer.Value!.State);
        Assert.False(store.ConfigServer.Value.Connected);
        Assert.True(store.ConfigServer.Value.AutoConnect);
        Assert.Null(store.ErrorMessage.Value);
    }

    [Fact]
    public async Task InstancesChangedEvent_UpdatesConfigsAndSelectedRemote()
    {
        var fake = new FakeBackendClient();
        fake.AddLocal(Config());
        fake.RemoteConfigs.Add(Remote("remote-1", RunState.Running));
        fake.ConfigServerStatus.Remote.Add(Remote("remote-1", RunState.Running));
        fake.RuntimeSnapshots["remote-1"] = new RuntimeSnapshot
        {
            InstanceName = "remote-1",
            State = RunState.Running,
        };
        var store = new AppStore(fake);
        await store.InitializeAsync();
        await store.SelectConfigAsync("remote-1");

        fake.RuntimeSnapshots["remote-1"] = new RuntimeSnapshot
        {
            InstanceName = "remote-1",
            State = RunState.Running,
            StateMessage = "updated",
        };
        var remoteList = new List<RemoteSummary>
        {
            Remote("remote-1", RunState.Running, "updated"),
            Remote("remote-2", RunState.Stopped, instanceId: "id-2", networkName: "net-2"),
        };
        fake.RaiseEvent(
            EventTopics.ConfigServerInstancesChanged,
            new ConfigServerInstancesChangedEvent { Remote = remoteList });

        await WaitUntilAsync(
            () => store.Configs.Value.Count(c => c.Source == ConfigSource.ConfigServer) == 2,
            "config server instances merged into Configs");

        Assert.Equal(3, store.Configs.Value.Count);
        var second = Assert.Single(store.Configs.Value, c => c.InstanceName == "remote-2");
        Assert.Equal(ConfigSource.ConfigServer, second.Source);
        Assert.True(second.ReadOnly);
        Assert.Equal("remote-2", second.DisplayName);
        Assert.Equal("id-2", second.InstanceId);
        Assert.Equal("net-2", second.NetworkName);
        Assert.Equal(RunState.Stopped, second.State);

        Assert.Equal("remote-1", store.SelectedInstance.Value);
        Assert.True(store.SelectedIsRemote.Value);
        Assert.True(store.ShowRuntime.Value);
        Assert.Equal(2, store.ConfigServer.Value!.Remote.Count);

        await WaitUntilAsync(
            () => store.Runtime.Value?.StateMessage == "updated",
            "selected remote runtime refreshed");
    }

    [Fact]
    public async Task UpdateSettingsAsync_AppliesThemeAndLanguage_AndRefreshesConfigListOnlyWhenHideServerNodesChanges()
    {
        var fake = new FakeBackendClient
        {
            Settings = new AppSettings
            {
                ThemeMode = "auto",
                Language = "en",
                HideServerNodes = false,
            },
        };
        fake.AddLocal(Config());
        var store = new AppStore(fake);
        await store.InitializeAsync();
        Assert.Equal(1, fake.ConfigListCalls);
        Assert.Equal("en", Localization.ResolveLanguage(store.Settings.Value!.Language));

        await store.UpdateSettingsAsync(new AppSettings
        {
            ThemeMode = "dark",
            Language = "zh-CN",
            AutoReconnect = true,
            HideServerNodes = false,
            LogLevel = 2,
            MaxLogEntries = 500,
        });

        Assert.Equal(1, fake.SettingsUpdateCalls);
        Assert.Equal("dark", store.Settings.Value!.ThemeMode);
        Assert.Equal("zh-CN", store.Settings.Value.Language);
        Assert.True(store.Settings.Value.AutoReconnect);
        Assert.Equal("设置", store.T("nav.settings"));
        Assert.Equal(1, fake.ConfigListCalls);

        await store.UpdateSettingsAsync(new AppSettings
        {
            ThemeMode = "dark",
            Language = "zh-CN",
            AutoReconnect = true,
            HideServerNodes = true,
            LogLevel = 2,
            MaxLogEntries = 500,
        });

        Assert.Equal(2, fake.SettingsUpdateCalls);
        Assert.Equal(2, fake.ConfigListCalls);
        Assert.True(store.Settings.Value!.HideServerNodes);
    }

    [Fact]
    public async Task RuntimeStateChangedEvent_UpdatesConfigAndSelectedRuntime_ThenEditorWhenStopped()
    {
        var fake = new FakeBackendClient();
        fake.AddLocal(Config());
        fake.SetLocalState("ET-1", RunState.Running);
        var store = new AppStore(fake);
        await store.InitializeAsync();
        await store.SelectConfigAsync("ET-1");

        fake.SetLocalState("ET-1", RunState.Error, "TUN permission denied");
        fake.RaiseEvent(
            EventTopics.RuntimeStateChanged,
            new RuntimeStateChange
            {
                InstanceName = "ET-1",
                State = RunState.Error,
                StateMessage = "TUN permission denied",
            });

        await WaitUntilAsync(
            () => store.SelectedRunState.Value == RunState.Error &&
                  store.Configs.Value.Any(c => c.InstanceName == "ET-1" &&
                      c.State == RunState.Error &&
                      c.StateMessage == "TUN permission denied") &&
                  store.ShowEditor.Value &&
                  store.EditingConfig.Value?.InstanceName == "ET-1",
            "runtime error event applied");

        Assert.False(store.ShowRuntime.Value);
        Assert.True(store.ShowEditor.Value);
        Assert.Equal("TUN permission denied", store.Runtime.Value?.StateMessage);

        fake.SetLocalState("ET-1", RunState.Stopped);
        fake.RaiseEvent(
            EventTopics.RuntimeStateChanged,
            new RuntimeStateChange { InstanceName = "ET-1", State = RunState.Stopped });

        await WaitUntilAsync(
            () => store.ShowEditor.Value &&
                  store.SelectedRunState.Value == RunState.Stopped &&
                  store.EditingConfig.Value?.InstanceName == "ET-1",
            "runtime stopped transition to editor");

        Assert.False(store.ShowRuntime.Value);
        Assert.Null(store.Runtime.Value);
        Assert.Equal(RunState.Stopped, Assert.Single(store.Configs.Value).State);
    }

    [Fact]
    public async Task DerivedViewState_CoversRemoteStoppedAndLocalErrorTransitions()
    {
        var fake = new FakeBackendClient();
        fake.AddLocal(Config());
        fake.RemoteConfigs.Add(Remote("remote-stopped", RunState.Stopped));
        fake.RuntimeSnapshots["remote-stopped"] = new RuntimeSnapshot
        {
            InstanceName = "remote-stopped",
            State = RunState.Stopped,
        };
        var store = new AppStore(fake);
        await store.InitializeAsync();

        await store.SelectConfigAsync("remote-stopped");

        Assert.True(store.SelectedIsRemote.Value);
        Assert.True(store.ShowRuntime.Value);
        Assert.False(store.ShowEditor.Value);
        Assert.Equal(RunState.Stopped, store.SelectedRunState.Value);

        await store.SelectConfigAsync("ET-1");
        Assert.False(store.SelectedIsRemote.Value);
        Assert.True(store.ShowEditor.Value);
        Assert.False(store.ShowRuntime.Value);

        fake.SetLocalState("ET-1", RunState.Error, "TUN permission denied");
        fake.RaiseEvent(
            EventTopics.RuntimeStateChanged,
            new RuntimeStateChange
            {
                InstanceName = "ET-1",
                State = RunState.Error,
                StateMessage = "TUN permission denied",
            });
        await WaitUntilAsync(
            () => store.SelectedRunState.Value == RunState.Error &&
                  store.ShowEditor.Value &&
                  store.EditingConfig.Value?.InstanceName == "ET-1",
            "local error state applied");
        Assert.False(store.ShowRuntime.Value);
        Assert.True(store.ShowEditor.Value);
        Assert.Equal(
            "TUN permission denied",
            store.Configs.Value.Single(c => c.InstanceName == "ET-1").StateMessage);

        await store.StopAsync("ET-1");
        Assert.Equal(1, fake.NetworkStopCalls);
        Assert.True(store.ShowEditor.Value);
        Assert.False(store.ShowRuntime.Value);
        Assert.Equal(RunState.Stopped, store.SelectedRunState.Value);
        Assert.False(store.SelectedIsRemote.Value);
    }

    [Fact]
    public async Task SelectConfig_LocalError_LoadsConfigAndShowsEditorWithStateMessage()
    {
        var fake = new FakeBackendClient();
        fake.AddLocal(Config());
        fake.SetLocalState("ET-1", RunState.Error, "TUN permission denied");
        await using var store = new AppStore(fake);
        await store.InitializeAsync();

        await store.SelectConfigAsync("ET-1");

        Assert.Equal("ET-1", store.SelectedInstance.Value);
        Assert.False(store.SelectedIsRemote.Value);
        Assert.Equal(RunState.Error, store.SelectedRunState.Value);
        Assert.True(store.ShowEditor.Value);
        Assert.False(store.ShowRuntime.Value);
        Assert.NotNull(store.EditingConfig.Value);
        Assert.Equal("ET-1", store.EditingConfig.Value!.InstanceName);
        Assert.Equal(
            "TUN permission denied",
            store.Configs.Value.Single(c => c.InstanceName == "ET-1").StateMessage);
    }

    [Fact]
    public async Task RuntimeStateChanged_SelectedRemoteStopped_ClearsWithoutSnapshotOrError()
    {
        var fake = new FakeBackendClient();
        fake.AddLocal(Config());
        fake.RemoteConfigs.Add(Remote("remote-1", RunState.Running));
        fake.ConfigServerStatus.Remote.Add(Remote("remote-1", RunState.Running));
        fake.RuntimeSnapshots["remote-1"] = new RuntimeSnapshot
        {
            InstanceName = "remote-1",
            State = RunState.Running,
        };
        await using var store = new AppStore(fake);
        await store.InitializeAsync();
        await store.SelectConfigAsync("remote-1");
        var snapshotCallsAfterSelect = fake.RuntimeSnapshotCalls;

        fake.RaiseEvent(
            EventTopics.RuntimeStateChanged,
            new RuntimeStateChange { InstanceName = "remote-1", State = RunState.Stopped });

        await WaitUntilAsync(
            () => store.SelectedInstance.Value is null && store.Runtime.Value is null,
            "selected remote cleared on stopped event");

        Assert.Equal(snapshotCallsAfterSelect, fake.RuntimeSnapshotCalls);
        Assert.Null(store.ErrorMessage.Value);
        Assert.False(store.ShowRuntime.Value);
        Assert.False(store.ShowEditor.Value);

        fake.RemoteConfigs.Clear();
        fake.ConfigServerStatus.Remote.Clear();
        fake.RaiseEvent(
            EventTopics.ConfigServerInstancesChanged,
            new ConfigServerInstancesChangedEvent { Remote = new List<RemoteSummary>() });
        await Task.Delay(50);

        Assert.Null(store.SelectedInstance.Value);
        Assert.Null(store.ErrorMessage.Value);
        Assert.Equal(snapshotCallsAfterSelect, fake.RuntimeSnapshotCalls);
    }

    [Fact]
    public async Task InitializeAsync_FailureThenRetrySuccess_ReconnectsAndResyncs()
    {
        var fake = new FakeBackendClient();
        fake.AddLocal(Config());
        fake.EnsureConnectedFailures.Enqueue(new DomainException(ErrorCodes.IoError, "backend unavailable"));
        await using var store = new AppStore(fake, reconnectInterval: TimeSpan.FromMilliseconds(25));

        await store.InitializeAsync();

        Assert.Equal(ConnectionState.Error, store.Connection.Value);
        Assert.Equal("backend unavailable", store.ErrorMessage.Value);
        Assert.Equal(0, fake.ConfigListCalls);
        Assert.Equal(1, fake.EnsureConnectedCalls);

        await WaitUntilAsync(
            () => store.Connection.Value == ConnectionState.Connected &&
                  store.SystemInfo.Value is not null,
            "retry connects and resyncs");

        Assert.Equal(2, fake.EnsureConnectedCalls);
        Assert.Equal(1, fake.HelloCalls);
        Assert.Equal(1, fake.SettingsGetCalls);
        Assert.Equal(1, fake.ConfigServerStateCalls);
        Assert.Equal(1, fake.ConfigListCalls);
        Assert.Equal(1, fake.LogListCalls);
        Assert.Null(store.ErrorMessage.Value);
        Assert.Single(store.Configs.Value);

        await Task.Delay(80);
        Assert.Equal(2, fake.EnsureConnectedCalls);
    }

    [Fact]
    public async Task ConnectionLost_UpdatesStatusAndRetriesWithFullResync()
    {
        var fake = new FakeBackendClient();
        fake.AddLocal(Config());
        await using var store = new AppStore(fake, reconnectInterval: TimeSpan.FromMilliseconds(25));
        await store.InitializeAsync();
        await store.SelectConfigAsync("ET-1");
        Assert.Equal(ConnectionState.Connected, store.Connection.Value);
        Assert.Equal(1, fake.ConfigListCalls);
        Assert.Equal(1, fake.ConfigGetCalls);

        fake.SimulateConnectionLost("Backend connection closed.");

        await WaitUntilAsync(
            () => store.Connection.Value != ConnectionState.Connected &&
                  store.ErrorMessage.Value?.Contains("closed", StringComparison.OrdinalIgnoreCase) == true,
            "connection loss surfaced");

        await WaitUntilAsync(
            () => store.Connection.Value == ConnectionState.Connected &&
                  fake.ConfigListCalls >= 2 &&
                  fake.ConfigGetCalls >= 2,
            "reconnected and selected config refreshed");

        Assert.Equal(2, fake.HelloCalls);
        Assert.True(fake.SettingsGetCalls >= 2);
        Assert.True(fake.ConfigServerStateCalls >= 2);
        Assert.True(fake.LogListCalls >= 2);
        Assert.Equal("ET-1", store.EditingConfig.Value?.InstanceName);
        Assert.True(store.ShowEditor.Value);
        Assert.Null(store.ErrorMessage.Value);
    }

    [Fact]
    public async Task DisposeAsync_StopsRetryLoop()
    {
        var fake = new FakeBackendClient
        {
            EnsureConnectedException = new DomainException(ErrorCodes.IoError, "backend unavailable"),
        };
        var store = new AppStore(fake, reconnectInterval: TimeSpan.FromMilliseconds(15));
        await store.InitializeAsync();
        await WaitUntilAsync(() => fake.EnsureConnectedCalls >= 2, "retry attempted");

        await store.DisposeAsync();
        var callsAfterDispose = fake.EnsureConnectedCalls;
        await Task.Delay(100);

        Assert.Equal(callsAfterDispose, fake.EnsureConnectedCalls);
    }

    [Fact]
    public async Task RuntimeLogsChanged_ConfigListChanged_AndConfigServerError_EventsAreApplied()
    {
        var fake = new FakeBackendClient();
        fake.AddLocal(Config());
        fake.SetLocalState("ET-1", RunState.Running);
        var store = new AppStore(fake);
        await store.InitializeAsync();
        await store.SelectConfigAsync("ET-1");

        fake.RuntimeSnapshots["ET-1"].Logs.Add(new RuntimeLogLine
        {
            Timestamp = "12:00:00",
            Level = LogLevel.Info,
            Message = "line one",
        });
        fake.RaiseEvent(EventTopics.RuntimeLogsChanged, new InstanceEvent { InstanceName = "ET-1" });

        await WaitUntilAsync(
            () => store.Runtime.Value?.Logs.Count == 1,
            "runtime logs refresh");

        fake.RuntimeSnapshots["ET-1"].Nodes.Add(new NodeInfo
        {
            Ip = "10.0.0.9",
            Hostname = "auto-refresh-node",
            ConnectionType = NodeConnectionType.P2P,
        });
        fake.RaiseEvent(EventTopics.RuntimeSnapshotChanged, new InstanceEvent { InstanceName = "ET-1" });
        await WaitUntilAsync(
            () => store.Runtime.Value?.Nodes.Any(n => n.Hostname == "auto-refresh-node") == true,
            "runtime node status refresh");

        fake.AddLocal(Config("ET-2", "Two"));
        fake.RaiseEvent(EventTopics.ConfigListChanged, ProtocolJson.EmptyObject);
        await WaitUntilAsync(
            () => store.Configs.Value.Count == 2,
            "config list refresh");

        fake.RaiseEvent(
            EventTopics.ConfigServerError,
            new ConfigServerErrorEvent { Message = "config server failed" });
        await WaitUntilAsync(
            () => store.ErrorMessage.Value == "config server failed",
            "config server error message");
    }

    [Fact]
    public async Task LogsPage_FilterAndClear_UseLogFilter()
    {
        var fake = new FakeBackendClient();
        fake.Logs.Add(new AppLogEntry { Id = 1, Level = LogLevel.Info, Source = "a", Message = "info" });
        fake.Logs.Add(new AppLogEntry { Id = 2, Level = LogLevel.Error, Source = "b", Message = "error" });
        var store = new AppStore(fake);
        await store.InitializeAsync();
        var initialLogListCalls = fake.LogListCalls;

        await store.SelectPageAsync(AppPage.Logs);
        Assert.Equal(AppPage.Logs, store.Page.Value);
        Assert.True(fake.LogListCalls >= initialLogListCalls + 1);

        store.LogFilter.Value = "error";
        await store.RefreshLogsAsync();
        Assert.Equal("error", fake.LogListLevels[^1]);
        var entry = Assert.Single(store.Logs.Value);
        Assert.Equal("error", entry.Message);

        await store.ClearLogsAsync();
        Assert.Equal(1, fake.LogClearCalls);
        Assert.Empty(store.Logs.Value);
        Assert.Empty(fake.Logs);
    }

    [Fact]
    public async Task LocalOperations_RenameResetImportExportAndRuntimeExportLogs()
    {
        var fake = new FakeBackendClient
        {
            NextImportedInstanceName = "ET-import01",
        };
        fake.AddLocal(Config());
        var store = new AppStore(fake);
        await store.InitializeAsync();
        await store.SelectConfigAsync("ET-1");

        await store.RenameConfigAsync("ET-1", "Renamed");
        Assert.Equal(1, fake.ConfigRenameCalls);
        Assert.Equal(("ET-1", "Renamed"), fake.RenameRequests[0]);
        Assert.Equal("Renamed", Assert.Single(store.Configs.Value).DisplayName);

        var changed = Clone(store.EditingConfig.Value!);
        changed.DisplayName = "Renamed";
        changed.Hostname = "changed-host";
        await store.SaveConfigAsync(changed, debounced: false);
        Assert.Equal("changed-host", Assert.Single(fake.LocalConfigs).Hostname);

        await store.ResetConfigAsync("ET-1");
        Assert.Equal(1, fake.ConfigResetCalls);
        Assert.NotNull(store.EditingConfig.Value);
        Assert.Equal("", store.EditingConfig.Value!.Hostname);
        Assert.Equal("Renamed", store.EditingConfig.Value.DisplayName);
        Assert.True(store.ShowEditor.Value);

        await store.ImportConfigFileAsync("/tmp/import.toml");
        Assert.Equal(1, fake.ConfigImportCalls);
        Assert.Equal(["/tmp/import.toml"], fake.ImportPaths);
        Assert.Equal("ET-import01", store.SelectedInstance.Value);
        Assert.Equal("ET-import01", store.EditingConfig.Value!.InstanceName);
        Assert.Contains(store.Configs.Value, c => c.InstanceName == "ET-import01");

        var exported = await store.ExportConfigFileAsync("ET-1", "/tmp/export");
        Assert.Equal("/tmp/export.toml", exported);
        Assert.Equal(1, fake.ConfigExportCalls);

        var runtimeLogPath = await store.ExportRuntimeLogsAsync("remote-any", "/tmp/runtime.log");
        Assert.Equal("/tmp/runtime.log", runtimeLogPath);
        Assert.Equal(1, fake.RuntimeExportLogsCalls);
        Assert.Null(store.ErrorMessage.Value);
    }

    [Fact]
    public async Task LogsPage_FilterCounts_ReflectAllLevels_AndClearResetsCounts()
    {
        var fake = new FakeBackendClient();
        fake.Logs.Add(new AppLogEntry { Id = 1, Level = LogLevel.Info, Source = "a", Message = "info" });
        fake.Logs.Add(new AppLogEntry { Id = 2, Level = LogLevel.Warning, Source = "b", Message = "warning" });
        fake.Logs.Add(new AppLogEntry { Id = 3, Level = LogLevel.Error, Source = "c", Message = "error-1" });
        fake.Logs.Add(new AppLogEntry { Id = 4, Level = LogLevel.Error, Source = "d", Message = "error-2" });
        var store = new AppStore(fake);
        await store.InitializeAsync();

        Assert.Equal(4, store.LogTotalCount.Value);
        Assert.Equal(1, store.LogInfoCount.Value);
        Assert.Equal(1, store.LogWarningCount.Value);
        Assert.Equal(2, store.LogErrorCount.Value);
        Assert.Equal(4, store.Logs.Value.Count);

        await store.SelectPageAsync(AppPage.Logs);
        store.LogFilter.Value = "warning";
        await store.RefreshLogsAsync();

        Assert.Equal("warning", fake.LogListLevels[^1]);
        Assert.Contains("all", fake.LogListLevels);
        var entry = Assert.Single(store.Logs.Value);
        Assert.Equal("warning", entry.Message);
        Assert.Equal(4, store.LogTotalCount.Value);
        Assert.Equal(1, store.LogInfoCount.Value);
        Assert.Equal(1, store.LogWarningCount.Value);
        Assert.Equal(2, store.LogErrorCount.Value);

        await store.ClearLogsAsync();
        Assert.Equal(1, fake.LogClearCalls);
        Assert.Empty(store.Logs.Value);
        Assert.Equal(0, store.LogTotalCount.Value);
        Assert.Equal(0, store.LogInfoCount.Value);
        Assert.Equal(0, store.LogWarningCount.Value);
        Assert.Equal(0, store.LogErrorCount.Value);
    }

    [Fact]
    public async Task ConfigServer_DebouncedEdits_CoalesceAndFlushLatestBeforeConnect()
    {
        var fake = new FakeBackendClient
        {
            ConfigServerStatus = new ConfigServerStatus
            {
                State = ConfigServerState.Disconnected,
                AutoConnect = false,
            },
        };
        var store = new AppStore(fake, configServerDebounce: TimeSpan.FromMilliseconds(5000));
        await store.InitializeAsync();

        await store.UpdateConfigServerSettingsDebouncedAsync(new ConfigServerSettings
        {
            Url = "udp://127.0.0.1:1/first",
            Hostname = "node-first",
            MachineId = "machine-first",
            AutoConnect = true,
        });
        await store.UpdateConfigServerSettingsDebouncedAsync(new ConfigServerSettings
        {
            Url = "udp://127.0.0.1:22020/latest",
            Hostname = "node-latest",
            MachineId = "",
            SecureMode = true,
            AutoConnect = true,
        });

        Assert.Equal(0, fake.ConfigServerUpdateCalls);
        Assert.NotNull(store.PendingConfigServerSettings.Value);
        Assert.Equal("udp://127.0.0.1:22020/latest", store.PendingConfigServerSettings.Value!.Url);

        await store.ConnectConfigServerAsync();

        Assert.Equal(1, fake.ConfigServerUpdateCalls);
        var updated = Assert.Single(fake.ConfigServerUpdateRequests);
        Assert.Equal("udp://127.0.0.1:22020/latest", updated.Url);
        Assert.Equal("node-latest", updated.Hostname);
        Assert.True(updated.SecureMode);
        Assert.True(updated.AutoConnect);
        Assert.Equal(1, fake.ConfigServerConnectCalls);
        var updateIndex = fake.CallOrder.IndexOf(Operations.ConfigServerUpdateSettings);
        var connectIndex = fake.CallOrder.IndexOf(Operations.ConfigServerConnect);
        Assert.True(updateIndex >= 0, "settings update should be sent");
        Assert.True(connectIndex > updateIndex, "settings update must complete before connect");
        Assert.Equal(ConfigServerState.Connected, store.ConfigServer.Value!.State);
        Assert.Null(store.PendingConfigServerSettings.Value);
        Assert.Null(store.ErrorMessage.Value);
    }

    [Fact]
    public async Task ConfigServer_DebouncedEdits_TimerSavesLatestOnce()
    {
        var fake = new FakeBackendClient
        {
            ConfigServerStatus = new ConfigServerStatus
            {
                State = ConfigServerState.Disconnected,
            },
        };
        var store = new AppStore(fake, configServerDebounce: TimeSpan.FromMilliseconds(60));
        await store.InitializeAsync();

        await store.UpdateConfigServerSettingsDebouncedAsync(new ConfigServerSettings
        {
            Url = "udp://127.0.0.1:22020/first",
            AutoConnect = false,
        });
        await store.UpdateConfigServerSettingsDebouncedAsync(new ConfigServerSettings
        {
            Url = "udp://127.0.0.1:22020/latest",
            AutoConnect = true,
        });

        await WaitUntilAsync(() => fake.ConfigServerUpdateCalls == 1, "debounced config server save");
        await Task.Delay(120);

        Assert.Equal(1, fake.ConfigServerUpdateCalls);
        var updated = Assert.Single(fake.ConfigServerUpdateRequests);
        Assert.Equal("udp://127.0.0.1:22020/latest", updated.Url);
        Assert.True(updated.AutoConnect);
        Assert.Equal("udp://127.0.0.1:22020/latest", store.ConfigServer.Value!.Url);
        Assert.Null(store.PendingConfigServerSettings.Value);
    }

    [Fact]
    public async Task ConfigServer_DisconnectPreservesAutoConnect_AndEditableTracksState()
    {
        var fake = new FakeBackendClient
        {
            ConfigServerStatus = new ConfigServerStatus
            {
                State = ConfigServerState.Disconnected,
                Url = "udp://127.0.0.1:22020/token",
                AutoConnect = true,
            },
        };
        var store = new AppStore(fake);
        await store.InitializeAsync();

        Assert.True(store.ConfigServerEditable.Value);
        await store.UpdateConfigServerSettingsAsync(new ConfigServerSettings
        {
            Url = "udp://127.0.0.1:22020/token",
            MachineId = "machine-1",
            AutoConnect = true,
        });

        await store.ConnectConfigServerAsync();
        Assert.Equal(ConfigServerState.Connected, store.ConfigServer.Value!.State);
        Assert.False(store.ConfigServerEditable.Value);
        var updatesBeforeDisconnect = fake.ConfigServerUpdateCalls;

        await store.DisconnectConfigServerAsync();

        Assert.Equal(1, fake.ConfigServerDisconnectCalls);
        Assert.Equal(updatesBeforeDisconnect, fake.ConfigServerUpdateCalls);
        Assert.True(store.ConfigServerEditable.Value);
        Assert.Equal(ConfigServerState.Disconnected, store.ConfigServer.Value!.State);
        Assert.True(store.ConfigServer.Value.AutoConnect);
        Assert.True(store.Settings.Value!.ConfigServer.AutoConnect);
        Assert.True(fake.ConfigServerUpdateRequests[^1].AutoConnect);

        fake.ConfigServerStatus.State = ConfigServerState.Starting;
        fake.RaiseEvent(EventTopics.ConfigServerStateChanged, fake.ConfigServerStatus);
        await WaitUntilAsync(() => !store.ConfigServerEditable.Value, "config server editable false while active");
        Assert.False(store.ConfigServerEditable.Value);
    }

    [Fact]
    public async Task ConfigServer_RegenerateMachineId_SchedulesPersistedGuid()
    {
        var fake = new FakeBackendClient
        {
            ConfigServerStatus = new ConfigServerStatus
            {
                State = ConfigServerState.Disconnected,
                Url = "udp://127.0.0.1:22020/token",
                MachineId = "old-machine-id",
            },
        };
        var store = new AppStore(fake, configServerDebounce: TimeSpan.FromMilliseconds(5000));
        await store.InitializeAsync();
        Assert.Equal("old-machine-id", store.ConfigServer.Value!.MachineId);

        var newId = await store.RegenerateConfigServerMachineIdAsync();

        Assert.True(Guid.TryParse(newId, out _));
        Assert.NotEqual("old-machine-id", newId);
        Assert.Equal(newId, store.PendingConfigServerSettings.Value?.MachineId);
        Assert.Equal("udp://127.0.0.1:22020/token", store.PendingConfigServerSettings.Value?.Url);
        Assert.Equal(0, fake.ConfigServerUpdateCalls);

        await store.FlushConfigServerSettingsAsync();

        Assert.Equal(1, fake.ConfigServerUpdateCalls);
        var updated = Assert.Single(fake.ConfigServerUpdateRequests);
        Assert.Equal(newId, updated.MachineId);
        Assert.Equal(newId, store.ConfigServer.Value!.MachineId);
        Assert.Null(store.PendingConfigServerSettings.Value);
        Assert.Null(store.ErrorMessage.Value);
    }

    [Fact]
    public async Task RemoteForSelected_TracksSelectionAndRemoteInstanceChanges()
    {
        var fake = new FakeBackendClient();
        fake.AddLocal(Config());
        fake.RemoteConfigs.Add(Remote("remote-1", RunState.Running));
        fake.ConfigServerStatus.Remote.Add(Remote("remote-1", RunState.Running));
        fake.RuntimeSnapshots["remote-1"] = new RuntimeSnapshot
        {
            InstanceName = "remote-1",
            State = RunState.Running,
        };
        var store = new AppStore(fake);
        await store.InitializeAsync();
        Assert.Null(store.RemoteForSelected.Value);

        await store.SelectConfigAsync("remote-1");
        Assert.NotNull(store.RemoteForSelected.Value);
        Assert.Equal("remote-1", store.RemoteForSelected.Value!.InstanceName);
        Assert.Equal("id-remote-1", store.RemoteForSelected.Value.InstanceId);
        Assert.Equal("net-remote-1", store.RemoteForSelected.Value.NetworkName);
        Assert.Equal(RunState.Running, store.RemoteForSelected.Value.State);

        await store.SelectConfigAsync("ET-1");
        Assert.Null(store.RemoteForSelected.Value);

        await store.SelectConfigAsync("remote-1");
        fake.RuntimeSnapshots["remote-1"] = new RuntimeSnapshot
        {
            InstanceName = "remote-1",
            State = RunState.Error,
            StateMessage = "remote failed",
        };
        fake.RaiseEvent(
            EventTopics.ConfigServerInstancesChanged,
            new ConfigServerInstancesChangedEvent
            {
                Remote = new List<RemoteSummary> { Remote("remote-1", RunState.Error, "remote failed") },
            });
        await WaitUntilAsync(
            () => store.RemoteForSelected.Value?.State == RunState.Error &&
                  store.RemoteForSelected.Value?.StateMessage == "remote failed",
            "remote summary state updated");

        fake.RaiseEvent(
            EventTopics.ConfigServerInstancesChanged,
            new ConfigServerInstancesChangedEvent { Remote = new List<RemoteSummary>() });
        await WaitUntilAsync(
            () => store.SelectedInstance.Value is null && store.RemoteForSelected.Value is null,
            "remote selection and summary cleared");
    }

    [Fact]
    public async Task OpenRemoteInNetworkAsync_RefreshesStatusAndSelectsRemoteOnNetworkPage()
    {
        var fake = new FakeBackendClient();
        fake.AddLocal(Config());
        var store = new AppStore(fake);
        await store.InitializeAsync();
        await store.SelectPageAsync(AppPage.Settings);
        Assert.Equal(AppPage.Settings, store.Page.Value);

        fake.RemoteConfigs.Add(Remote("remote-9", RunState.Running));
        fake.ConfigServerStatus.State = ConfigServerState.Connected;
        fake.ConfigServerStatus.Connected = true;
        fake.ConfigServerStatus.Remote.Add(Remote("remote-9", RunState.Running));
        fake.RuntimeSnapshots["remote-9"] = new RuntimeSnapshot
        {
            InstanceName = "remote-9",
            State = RunState.Running,
        };

        await store.OpenRemoteInNetworkAsync("remote-9");

        Assert.Equal(AppPage.Network, store.Page.Value);
        Assert.Equal("remote-9", store.SelectedInstance.Value);
        Assert.True(store.SelectedIsRemote.Value);
        Assert.True(store.ShowRuntime.Value);
        Assert.False(store.ShowEditor.Value);
        Assert.Equal("remote-9", store.RemoteForSelected.Value?.InstanceName);
        Assert.Equal("id-remote-9", store.RemoteForSelected.Value?.InstanceId);
        Assert.Contains(store.Configs.Value, c =>
            c.InstanceName == "remote-9" && c.Source == ConfigSource.ConfigServer);
        Assert.Null(store.ErrorMessage.Value);
    }

    [Fact]
    public async Task UpdateSettingsAsync_ClampsLogSettings_PreservesConfigServer_AndAutoReconnect()
    {
        var fake = new FakeBackendClient
        {
            Settings = new AppSettings
            {
                ThemeMode = "auto",
                Language = "en",
                HideServerNodes = false,
                ConfigServer = new ConfigServerSettings
                {
                    Url = "udp://127.0.0.1:22020/token",
                    Hostname = "node-1",
                    MachineId = "machine-1",
                    AutoConnect = true,
                },
            },
        };
        fake.AddLocal(Config());
        var store = new AppStore(fake);
        await store.InitializeAsync();
        Assert.Equal(1, fake.ConfigListCalls);

        await store.UpdateSettingsAsync(new AppSettings
        {
            ThemeMode = "dark",
            Language = "zh-TW",
            AutoReconnect = true,
            HideServerNodes = true,
            LogLevel = 99,
            MaxLogEntries = 0,
            ConfigServer = new ConfigServerSettings
            {
                Url = "udp://127.0.0.1:22020/token",
                Hostname = "node-1",
                MachineId = "machine-1",
                SecureMode = true,
                AutoConnect = true,
            },
        });

        Assert.Equal(1, fake.SettingsUpdateCalls);
        var sent = Assert.Single(fake.SettingsUpdateRequests);
        Assert.Equal(3, sent.LogLevel);
        Assert.Equal(1, sent.MaxLogEntries);
        Assert.Equal("udp://127.0.0.1:22020/token", sent.ConfigServer.Url);
        Assert.True(sent.ConfigServer.AutoConnect);
        Assert.True(sent.ConfigServer.SecureMode);
        var saved = store.Settings.Value!;
        Assert.Equal("dark", saved.ThemeMode);
        Assert.Equal("zh-TW", saved.Language);
        Assert.True(saved.AutoReconnect);
        Assert.True(saved.HideServerNodes);
        Assert.Equal(3, saved.LogLevel);
        Assert.Equal(1, saved.MaxLogEntries);
        Assert.Equal("udp://127.0.0.1:22020/token", saved.ConfigServer.Url);
        Assert.Equal(2, fake.ConfigListCalls);
        Assert.Equal("設定", store.T("nav.settings"));

        await store.UpdateSettingsAsync(new AppSettings
        {
            ThemeMode = "dark",
            Language = "zh-TW",
            AutoReconnect = true,
            HideServerNodes = true,
            LogLevel = -5,
            MaxLogEntries = 5000,
            ConfigServer = new ConfigServerSettings
            {
                Url = "udp://127.0.0.1:22020/token",
                Hostname = "node-1",
                MachineId = "machine-1",
                SecureMode = true,
                AutoConnect = true,
            },
        });
        Assert.Equal(2, fake.SettingsUpdateCalls);
        Assert.Equal(0, fake.SettingsUpdateRequests[^1].LogLevel);
        Assert.Equal(1000, fake.SettingsUpdateRequests[^1].MaxLogEntries);
        Assert.Equal(0, store.Settings.Value!.LogLevel);
        Assert.Equal(1000, store.Settings.Value.MaxLogEntries);
        Assert.Equal(2, fake.ConfigListCalls);
    }

    [Fact]
    public async Task ConfigServer_SlowDebouncedSave_KeepsDraftPendingAndSavesNewerEdit()
    {
        var fake = new FakeBackendClient
        {
            ConfigServerStatus = new ConfigServerStatus
            {
                State = ConfigServerState.Disconnected,
                Url = "udp://127.0.0.1:22020/initial",
                MachineId = "machine-initial",
            },
        };
        var store = new AppStore(fake, configServerDebounce: TimeSpan.FromMilliseconds(40));
        await store.InitializeAsync();
        var page = new ConfigServerPage { Store = store };
        SyncPage(page, force: true);
        Assert.Equal("udp://127.0.0.1:22020/initial", DraftOf(page).Url);

        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        fake.ConfigServerUpdateHandler = async settings =>
        {
            var call = System.Threading.Interlocked.Increment(ref calls);
            if (call == 1)
            {
                firstStarted.TrySetResult();
                await releaseFirst.Task;
            }

            var status = ServerStatus(settings);
            fake.ConfigServerStatus = status;
            return status;
        };

        PageUrlChanged(page, "udp://127.0.0.1:22020/first");
        await WaitUntilAsync(() => firstStarted.Task.IsCompleted, "first config server save in flight");

        Assert.NotNull(store.PendingConfigServerSettings.Value);
        Assert.Equal("udp://127.0.0.1:22020/first", store.PendingConfigServerSettings.Value!.Url);
        Assert.Equal("udp://127.0.0.1:22020/initial", store.ConfigServer.Value!.Url);
        SyncPage(page, force: false);
        Assert.Equal("udp://127.0.0.1:22020/first", DraftOf(page).Url);

        PageUrlChanged(page, "udp://127.0.0.1:22020/latest-typing");
        Assert.Equal("udp://127.0.0.1:22020/latest-typing", DraftOf(page).Url);
        Assert.Equal("udp://127.0.0.1:22020/latest-typing", store.PendingConfigServerSettings.Value!.Url);

        releaseFirst.SetResult();
        await WaitUntilAsync(
            () => fake.ConfigServerUpdateCalls == 2 &&
                  store.PendingConfigServerSettings.Value is null &&
                  store.ConfigServer.Value?.Url == "udp://127.0.0.1:22020/latest-typing",
            "latest config server edit saved after stale response");

        SyncPage(page, force: false);
        Assert.Equal("udp://127.0.0.1:22020/latest-typing", DraftOf(page).Url);
        Assert.Equal("udp://127.0.0.1:22020/latest-typing", fake.ConfigServerUpdateRequests[^1].Url);
        Assert.Equal("machine-initial", store.ConfigServer.Value!.MachineId);
        Assert.Null(store.ErrorMessage.Value);
    }

    [Fact]
    public async Task ConfigServer_FailedDebouncedSave_ClearsPendingAndAllowsLaterSyncAndConnect()
    {
        var fake = new FakeBackendClient
        {
            ConfigServerStatus = new ConfigServerStatus
            {
                State = ConfigServerState.Disconnected,
                Url = "udp://127.0.0.1:22020/old",
                MachineId = "machine-old",
            },
        };
        var store = new AppStore(fake, configServerDebounce: TimeSpan.FromMilliseconds(40));
        await store.InitializeAsync();
        var page = new ConfigServerPage { Store = store };
        SyncPage(page, force: true);
        Assert.Equal("udp://127.0.0.1:22020/old", DraftOf(page).Url);

        fake.ConfigServerUpdateHandler = async _ =>
        {
            await Task.Yield();
            throw new DomainException(ErrorCodes.IoError, "save failed");
        };

        PageUrlChanged(page, "udp://127.0.0.1:22020/broken");
        await WaitUntilAsync(
            () => store.ErrorMessage.Value == "save failed" &&
                  store.PendingConfigServerSettings.Value is null,
            "failed debounced save clears pending");

        Assert.Equal("udp://127.0.0.1:22020/old", store.ConfigServer.Value!.Url);
        Assert.True(store.ConfigServerEditable.Value);
        SyncPage(page, force: false);
        Assert.Equal("udp://127.0.0.1:22020/old", DraftOf(page).Url);

        fake.ConfigServerStatus = new ConfigServerStatus
        {
            State = ConfigServerState.Disconnected,
            Url = "udp://127.0.0.1:22020/backend-changed",
            MachineId = "machine-old",
        };
        fake.RaiseEvent(EventTopics.ConfigServerStateChanged, fake.ConfigServerStatus);
        await WaitUntilAsync(
            () => store.ConfigServer.Value?.Url == "udp://127.0.0.1:22020/backend-changed",
            "backend status update applied after failure");
        Assert.Null(store.PendingConfigServerSettings.Value);
        SyncPage(page, force: false);
        Assert.Equal("udp://127.0.0.1:22020/backend-changed", DraftOf(page).Url);

        store.DismissError();
        fake.ConfigServerUpdateHandler = null;
        PageUrlChanged(page, "udp://127.0.0.1:22020/after-fix");
        await store.FlushConfigServerSettingsAsync();

        Assert.Null(store.ErrorMessage.Value);
        Assert.Equal("udp://127.0.0.1:22020/after-fix", store.ConfigServer.Value!.Url);
        Assert.Null(store.PendingConfigServerSettings.Value);
        SyncPage(page, force: false);
        Assert.Equal("udp://127.0.0.1:22020/after-fix", DraftOf(page).Url);

        await store.ConnectConfigServerAsync();
        Assert.Equal(1, fake.ConfigServerConnectCalls);
        Assert.Equal(ConfigServerState.Connected, store.ConfigServer.Value!.State);
        Assert.Null(store.ErrorMessage.Value);
    }

    [Fact]
    public async Task ConfigServer_ImmediateUpdateAfterPendingDebounce_IgnoresLateStaleFailure()
    {
        var fake = new FakeBackendClient
        {
            ConfigServerStatus = new ConfigServerStatus
            {
                State = ConfigServerState.Disconnected,
                Url = "udp://127.0.0.1:22020/old",
                MachineId = "machine-1",
            },
        };
        var store = new AppStore(fake, configServerDebounce: TimeSpan.FromMilliseconds(40));
        await store.InitializeAsync();

        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        fake.ConfigServerUpdateHandler = async settings =>
        {
            var call = System.Threading.Interlocked.Increment(ref calls);
            if (call == 1)
            {
                firstStarted.TrySetResult();
                await releaseFirst.Task;
                throw new DomainException(ErrorCodes.IoError, "stale failure");
            }

            var status = ServerStatus(settings);
            fake.ConfigServerStatus = status;
            return status;
        };

        await store.UpdateConfigServerSettingsDebouncedAsync(new ConfigServerSettings
        {
            Url = "udp://127.0.0.1:22020/stale",
            MachineId = "machine-1",
        });
        await WaitUntilAsync(() => firstStarted.Task.IsCompleted, "stale debounce save in flight");

        var immediate = store.UpdateConfigServerSettingsAsync(new ConfigServerSettings
        {
            Url = "udp://127.0.0.1:22020/immediate",
            Hostname = "node-new",
            MachineId = "machine-1",
            AutoConnect = true,
        });
        await WaitUntilAsync(
            () => store.PendingConfigServerSettings.Value is null,
            "pending cleared by immediate update");
        Assert.False(immediate.IsCompleted);

        releaseFirst.SetResult();
        await immediate;

        Assert.Null(store.ErrorMessage.Value);
        Assert.Equal("udp://127.0.0.1:22020/immediate", store.ConfigServer.Value!.Url);
        Assert.Equal("node-new", store.ConfigServer.Value.Hostname);
        Assert.True(store.ConfigServer.Value.AutoConnect);
        Assert.Null(store.PendingConfigServerSettings.Value);
        Assert.Equal(2, fake.ConfigServerUpdateCalls);
        Assert.Equal("udp://127.0.0.1:22020/immediate", fake.ConfigServerUpdateRequests[^1].Url);

        await store.FlushConfigServerSettingsAsync();
        Assert.Equal(2, fake.ConfigServerUpdateCalls);
        Assert.Null(store.ErrorMessage.Value);

        await store.ConnectConfigServerAsync();
        Assert.Equal(1, fake.ConfigServerConnectCalls);
        Assert.Equal(ConfigServerState.Connected, store.ConfigServer.Value!.State);
        Assert.Equal("udp://127.0.0.1:22020/immediate", store.ConfigServer.Value.Url);
        Assert.Null(store.ErrorMessage.Value);
    }

    [Fact]
    public async Task ConfigServer_Connect_WhenInFlightDebouncedSaveFails_AbortsWithoutConnecting()
    {
        var fake = new FakeBackendClient
        {
            ConfigServerStatus = new ConfigServerStatus
            {
                State = ConfigServerState.Disconnected,
                Url = "udp://127.0.0.1:22020/old",
                MachineId = "machine-old",
            },
        };
        var store = new AppStore(fake, configServerDebounce: TimeSpan.FromMilliseconds(40));
        await store.InitializeAsync();

        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fake.ConfigServerUpdateHandler = async _ =>
        {
            started.TrySetResult();
            await release.Task;
            throw new DomainException(ErrorCodes.IoError, "debounced save failed");
        };

        await store.UpdateConfigServerSettingsDebouncedAsync(new ConfigServerSettings
        {
            Url = "udp://127.0.0.1:22020/broken",
            MachineId = "machine-old",
        });
        await WaitUntilAsync(() => started.Task.IsCompleted, "debounced save in flight");

        var connectTask = store.ConnectConfigServerAsync();
        await Task.Delay(20);
        Assert.False(connectTask.IsCompleted);

        release.SetResult();
        await connectTask;

        Assert.Equal(0, fake.ConfigServerConnectCalls);
        Assert.Equal("debounced save failed", store.ErrorMessage.Value);
        Assert.Null(store.PendingConfigServerSettings.Value);
        Assert.Equal("udp://127.0.0.1:22020/old", store.ConfigServer.Value!.Url);
        Assert.Equal(ConfigServerState.Disconnected, store.ConfigServer.Value.State);
        Assert.Equal(1, fake.ConfigServerUpdateCalls);
        Assert.False(store.Busy.Value);
    }

    [Fact]
    public async Task ConfigServer_Flush_WhenInFlightDebouncedSaveFails_SurfacesErrorWithoutRetry()
    {
        var fake = new FakeBackendClient
        {
            ConfigServerStatus = new ConfigServerStatus
            {
                State = ConfigServerState.Disconnected,
                Url = "udp://127.0.0.1:22020/old",
                MachineId = "machine-old",
            },
        };
        var store = new AppStore(fake, configServerDebounce: TimeSpan.FromMilliseconds(40));
        await store.InitializeAsync();

        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fake.ConfigServerUpdateHandler = async _ =>
        {
            started.TrySetResult();
            await release.Task;
            throw new DomainException(ErrorCodes.IoError, "debounced save failed");
        };

        await store.UpdateConfigServerSettingsDebouncedAsync(new ConfigServerSettings
        {
            Url = "udp://127.0.0.1:22020/broken",
            MachineId = "machine-old",
        });
        await WaitUntilAsync(() => started.Task.IsCompleted, "debounced save in flight");

        var flushTask = store.FlushConfigServerSettingsAsync();
        await Task.Delay(20);
        Assert.False(flushTask.IsCompleted);

        release.SetResult();
        await flushTask;

        Assert.Equal("debounced save failed", store.ErrorMessage.Value);
        Assert.Null(store.PendingConfigServerSettings.Value);
        Assert.Equal("udp://127.0.0.1:22020/old", store.ConfigServer.Value!.Url);
        Assert.Equal(1, fake.ConfigServerUpdateCalls);
        Assert.False(store.Busy.Value);
    }

    [Fact]
    public async Task ConfigServer_FlushSuccess_IsNotOverwrittenByLateDebounceCompletion()
    {
        var fake = new FakeBackendClient
        {
            ConfigServerStatus = new ConfigServerStatus
            {
                State = ConfigServerState.Disconnected,
                Url = "udp://127.0.0.1:22020/old",
                MachineId = "machine-old",
            },
        };
        var store = new AppStore(fake, configServerDebounce: TimeSpan.FromMilliseconds(120));
        await store.InitializeAsync();

        var calls = 0;
        fake.ConfigServerUpdateHandler = settings =>
        {
            var call = System.Threading.Interlocked.Increment(ref calls);
            if (call > 1)
            {
                throw new DomainException(ErrorCodes.IoError, "stale failure");
            }

            var status = ServerStatus(settings);
            fake.ConfigServerStatus = status;
            return Task.FromResult(status);
        };

        await store.UpdateConfigServerSettingsDebouncedAsync(new ConfigServerSettings
        {
            Url = "udp://127.0.0.1:22020/flushed",
            MachineId = "machine-1",
        });
        await store.FlushConfigServerSettingsAsync();

        Assert.Equal(1, fake.ConfigServerUpdateCalls);
        Assert.Equal("udp://127.0.0.1:22020/flushed", store.ConfigServer.Value!.Url);
        Assert.Null(store.PendingConfigServerSettings.Value);
        Assert.Null(store.ErrorMessage.Value);

        await Task.Delay(180);

        Assert.Equal(1, fake.ConfigServerUpdateCalls);
        Assert.Equal("udp://127.0.0.1:22020/flushed", store.ConfigServer.Value.Url);
        Assert.Null(store.PendingConfigServerSettings.Value);
        Assert.Null(store.ErrorMessage.Value);
    }
}
