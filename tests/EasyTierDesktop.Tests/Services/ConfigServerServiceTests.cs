using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using EasyTierDesktop.Backend;
using EasyTierDesktop.Backend.Domain;
using EasyTierDesktop.Backend.Interop;
using EasyTierDesktop.Backend.Services;
using EasyTierDesktop.Backend.Storage;
using EasyTierDesktop.Contracts.Dto;
using EasyTierDesktop.Tests.Fakes;
using EasyTierDesktop.Tests.Storage;
using Xunit;

namespace EasyTierDesktop.Tests.Services;

public class ConfigServerServiceTests
{
    private const string SecretUrl = "udp://127.0.0.1:22020/secret-token";

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly TempDirectory _temp = new();
        private readonly TimeSpan _pollInterval;
        private readonly List<ConfigServerService> _services = new();

        public AppDatabase Db { get; }
        public ConfigRepository Configs { get; }
        public ReconnectCacheRepository Reconnect { get; }
        public LogRepository LogRepo { get; }
        public LogService LogService { get; }
        public SettingsService SettingsService { get; }
        public RuntimeService Runtime { get; }
        public FakeFfiRuntime Ffi { get; } = new();
        public string SettingsPath { get; }
        public ConcurrentQueue<ConfigServerStatus> StateEvents { get; } = new();
        public ConcurrentQueue<IReadOnlyList<RemoteSummary>> InstanceEvents { get; } = new();
        public ConcurrentQueue<string> Errors { get; } = new();

        public Fixture(TimeSpan? pollInterval = null)
        {
            _pollInterval = pollInterval ?? TimeSpan.FromMilliseconds(5);
            var paths = AppPaths.Resolve(_temp.Path);
            SettingsPath = paths.SettingsPath;
            SettingsService = new SettingsService(SettingsPath);
            SettingsService.Save(new AppSettings());
            Db = new AppDatabase(paths.DatabasePath);
            Configs = new ConfigRepository(Db);
            Reconnect = new ReconnectCacheRepository(Db);
            LogRepo = new LogRepository(Db);
            LogService = new LogService(LogRepo, () => SettingsService.Load());
            Runtime = new RuntimeService(Ffi, Configs, Reconnect, LogService, () => SettingsService.Load());
        }

        public ConfigServerService NewService()
        {
            var service = new ConfigServerService(Ffi, SettingsService, Runtime, LogService, _pollInterval);
            service.StateChanged += status => StateEvents.Enqueue(status);
            service.InstancesChanged += list => InstanceEvents.Enqueue(list);
            service.ErrorOccurred += message => Errors.Enqueue(message);
            _services.Add(service);
            return service;
        }

        public void SaveConfigServerSettings(ConfigServerSettings configServer, Action<AppSettings>? configure = null)
        {
            var app = SettingsService.Load();
            configure?.Invoke(app);
            app.ConfigServer = configServer;
            SettingsService.Save(app);
        }

        public async ValueTask DisposeAsync()
        {
            foreach (var service in _services)
            {
                try
                {
                    await service.DisposeAsync();
                }
                catch
                {
                    // Fixture cleanup is best effort.
                }
            }

            _temp.Dispose();
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition, string description, int timeoutMs = 3000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (!condition())
        {
            if (Environment.TickCount64 >= deadline)
            {
                throw new Xunit.Sdk.XunitException($"Timed out waiting for {description}");
            }

            await Task.Delay(10);
        }
    }

    private static async Task<ConfigServerStatus> WaitForStatusAsync(
        ConfigServerService service,
        Func<ConfigServerStatus, bool> predicate,
        string description,
        int timeoutMs = 3000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (true)
        {
            var status = await service.GetStatusAsync();
            if (predicate(status))
            {
                return status;
            }

            if (Environment.TickCount64 >= deadline)
            {
                throw new Xunit.Sdk.XunitException(
                    $"Timed out waiting for {description}; state={status.State}, connected={status.Connected}, remote={status.Remote.Count}, lastError={status.LastError}");
            }

            await Task.Delay(10);
        }
    }

    private static ConfigServerSettings ValidSettings(string? url = null, string machineId = "machine-1", bool autoConnect = false) => new()
    {
        Url = url ?? SecretUrl,
        Hostname = "client-host",
        MachineId = machineId,
        SecureMode = true,
        AutoConnect = autoConnect,
    };

    private static async Task<ConfigServerService> InitializeConnectedAsync(Fixture f)
    {
        var service = f.NewService();
        await service.InitializeAsync();
        f.Ffi.ConfigServerConnected = true;
        await service.ConnectAsync();
        await WaitForStatusAsync(service, s => s.State == ConfigServerState.Connected && s.Connected, "connected state");
        return service;
    }

    private static async Task RegisterRemoteAsync(
        Fixture f,
        ConfigServerService service,
        string instanceId,
        string instanceName,
        string networkName = "network-1")
    {
        f.Ffi.EmitConfigServerEvent(new ConfigServerEvent(
            "run_network_instance",
            true,
            instanceId,
            instanceName,
            networkName,
            null));
        await WaitUntilAsync(
            () => service.ContainsRemote(instanceName) &&
                  f.InstanceEvents.Any(list => list.Any(r => r.InstanceName == instanceName && r.InstanceId == instanceId)),
            $"{instanceName} tracked and instances changed raised");
    }

    [Fact]
    public async Task UpdateSettings_Persists_And_GeneratesMachineId_WhenEmpty()
    {
        await using var f = new Fixture();
        f.SaveConfigServerSettings(new ConfigServerSettings(), app => app.ThemeMode = "dark");
        var service = f.NewService();
        await service.InitializeAsync();

        var status = await service.UpdateSettingsAsync(new ConfigServerSettings
        {
            Url = SecretUrl,
            Hostname = "host-1",
            MachineId = "   ",
            SecureMode = true,
            AutoConnect = false,
        });

        Assert.Equal(ConfigServerState.Disconnected, status.State);
        Assert.False(status.Connected);
        Assert.Equal(SecretUrl, status.Url);
        Assert.Equal("host-1", status.Hostname);
        Assert.True(Guid.TryParse(status.MachineId, out _));
        Assert.True(status.SecureMode);
        Assert.False(status.AutoConnect);
        Assert.Null(status.LastError);

        var reloaded = f.SettingsService.Load();
        Assert.Equal("dark", reloaded.ThemeMode);
        Assert.Equal(SecretUrl, reloaded.ConfigServer.Url);
        Assert.Equal("host-1", reloaded.ConfigServer.Hostname);
        Assert.Equal(status.MachineId, reloaded.ConfigServer.MachineId);
        Assert.True(reloaded.ConfigServer.SecureMode);
        Assert.False(reloaded.ConfigServer.AutoConnect);
        Assert.Equal(0, f.Ffi.StartConfigServerCalls);
        Assert.Contains(f.StateEvents, s => s.State == ConfigServerState.Disconnected);
    }

    [Fact]
    public async Task UpdateSettings_Is_Rejected_While_Active()
    {
        await using var f = new Fixture();
        f.SaveConfigServerSettings(ValidSettings());
        var service = f.NewService();
        await service.InitializeAsync();
        var connecting = await service.ConnectAsync();
        Assert.Equal(ConfigServerState.Connecting, connecting.State);
        var before = File.ReadAllText(f.SettingsPath);

        var ex = await Assert.ThrowsAsync<DomainException>(() => service.UpdateSettingsAsync(new ConfigServerSettings
        {
            Url = "tcp://127.0.0.1:11010/changed",
            Hostname = "other",
            MachineId = "other-id",
            SecureMode = false,
            AutoConnect = true,
        }));

        Assert.Equal(ErrorCodes.ConfigServerActive, ex.Code);
        Assert.Equal(before, File.ReadAllText(f.SettingsPath));
        Assert.Equal(ValidSettings().Url, (await service.GetStatusAsync()).Url);
        await service.DisconnectAsync();
    }

    [Fact]
    public async Task Connect_WhenAlreadyActive_ThrowsConfigServerActive()
    {
        await using var f = new Fixture();
        f.SaveConfigServerSettings(ValidSettings());
        var service = f.NewService();
        await service.InitializeAsync();
        f.Ffi.ConfigServerConnected = false;
        await service.ConnectAsync();

        var ex = await Assert.ThrowsAsync<DomainException>(() => service.ConnectAsync());

        Assert.Equal(ErrorCodes.ConfigServerActive, ex.Code);
        Assert.Equal(1, f.Ffi.StartConfigServerCalls);
        await service.DisconnectAsync();
    }

    [Fact]
    public async Task Connect_UsesSavedSettings_Transitions_Connecting_Then_Connected_WhenFakeConnected()
    {
        await using var f = new Fixture();
        f.SaveConfigServerSettings(ValidSettings());
        var service = f.NewService();
        await service.InitializeAsync();
        f.Ffi.ConfigServerConnected = false;

        var status = await service.ConnectAsync();

        Assert.Equal(ConfigServerState.Connecting, status.State);
        Assert.False(status.Connected);
        Assert.Equal(1, f.Ffi.StartConfigServerCalls);
        var start = Assert.Single(f.Ffi.ConfigServerStarts);
        Assert.Equal(SecretUrl, start.Url);
        Assert.Equal("client-host", start.Hostname);
        Assert.Equal("machine-1", start.MachineId);
        Assert.True(start.SecureMode);
        Assert.Contains(f.StateEvents, s => s.State == ConfigServerState.Starting);
        Assert.Contains(f.StateEvents, s => s.State == ConfigServerState.Connecting);

        f.Ffi.ConfigServerConnected = true;
        var connected = await WaitForStatusAsync(service, s => s.State == ConfigServerState.Connected && s.Connected, "connected state");
        Assert.True(connected.Connected);
        await WaitUntilAsync(
            () => f.StateEvents.Any(s => s.State == ConfigServerState.Connected),
            "connected state event");
        Assert.Contains(f.StateEvents, s => s.State == ConfigServerState.Connected);

        f.Ffi.ConfigServerConnected = false;
        var lost = await WaitForStatusAsync(service, s => s.State == ConfigServerState.Connecting && !s.Connected, "reconnecting state");
        Assert.Equal(ConfigServerState.Connecting, lost.State);
        Assert.False(lost.Connected);
    }

    [Fact]
    public async Task Connect_WhenFfiThrows_ReturnsDisconnected_WithLastError_And_RethrowsFfiError()
    {
        await using var f = new Fixture();
        f.SaveConfigServerSettings(ValidSettings());
        var service = f.NewService();
        await service.InitializeAsync();
        f.Ffi.EnqueueConfigServerStartError(new DomainException(ErrorCodes.FfiError, $"connect failed for {SecretUrl}"));

        var ex = await Assert.ThrowsAsync<DomainException>(() => service.ConnectAsync());

        Assert.Equal(ErrorCodes.FfiError, ex.Code);
        Assert.DoesNotContain("secret-token", ex.Message, StringComparison.Ordinal);
        Assert.Contains("connect failed", ex.Message, StringComparison.Ordinal);
        var status = await service.GetStatusAsync();
        Assert.Equal(ConfigServerState.Disconnected, status.State);
        Assert.False(status.Connected);
        Assert.NotNull(status.LastError);
        Assert.DoesNotContain("secret-token", status.LastError, StringComparison.Ordinal);
        Assert.Contains(f.StateEvents, s => s.State == ConfigServerState.Starting);
        Assert.Equal(ConfigServerState.Disconnected, f.StateEvents.Last().State);
        Assert.Contains(f.LogService.List("all"), e => e.Level == LogLevel.Error && e.Message.Contains("connect failed", StringComparison.Ordinal));
        Assert.DoesNotContain(f.LogService.List("all"), e => e.Message.Contains("secret-token", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Connect_Generates_MachineId_WhenSavedEmpty_AndPersistsIt()
    {
        await using var f = new Fixture();
        f.SaveConfigServerSettings(ValidSettings(machineId: ""));
        var service = f.NewService();
        await service.InitializeAsync();
        f.Ffi.ConfigServerConnected = false;

        var status = await service.ConnectAsync();

        Assert.Equal(ConfigServerState.Connecting, status.State);
        Assert.True(Guid.TryParse(status.MachineId, out _));
        Assert.Equal(status.MachineId, f.SettingsService.Load().ConfigServer.MachineId);
        var start = Assert.Single(f.Ffi.ConfigServerStarts);
        Assert.Equal(status.MachineId, start.MachineId);
        f.Ffi.ConfigServerConnected = true;
        await WaitForStatusAsync(service, s => s.State == ConfigServerState.Connected, "connected state");
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("127.0.0.1:22020/secret-token")]
    [InlineData("http://127.0.0.1:22020/secret-token")]
    [InlineData("udp://127.0.0.1/secret-token")]
    [InlineData("udp://:22020/secret-token")]
    [InlineData("udp://127.0.0.1:0/secret-token")]
    [InlineData("udp://127.0.0.1:65536/secret-token")]
    [InlineData("udp://127.0.0.1:abc/secret-token")]
    [InlineData("udp://127.0.0.1:22020/has space")]
    [InlineData("udp://")]
    public async Task Connect_Rejects_Invalid_Url(string url)
    {
        await using var f = new Fixture();
        f.SaveConfigServerSettings(ValidSettings(url));
        var service = f.NewService();
        await service.InitializeAsync();

        var ex = await Assert.ThrowsAsync<DomainException>(() => service.ConnectAsync());

        Assert.Equal(ErrorCodes.ValidationFailed, ex.Code);
        Assert.DoesNotContain("secret-token", ex.Message, StringComparison.Ordinal);
        Assert.Equal(0, f.Ffi.StartConfigServerCalls);
        var status = await service.GetStatusAsync();
        Assert.Equal(ConfigServerState.Disconnected, status.State);
        Assert.False(status.Connected);
    }

    [Theory]
    [InlineData("udp://127.0.0.1:22020/secret-token")]
    [InlineData("tcp://127.0.0.1:22020/secret-token")]
    [InlineData("ws://127.0.0.1:80/secret-token")]
    [InlineData("wss://127.0.0.1:443/secret-token")]
    [InlineData("UDP://127.0.0.1:22020/secret-token")]
    public async Task Connect_Accepts_Supported_Schemes_With_Explicit_Port(string url)
    {
        await using var f = new Fixture();
        f.SaveConfigServerSettings(ValidSettings(url));
        var service = f.NewService();
        await service.InitializeAsync();

        var status = await service.ConnectAsync();

        Assert.Equal(ConfigServerState.Connecting, status.State);
        Assert.Equal(1, f.Ffi.StartConfigServerCalls);
        Assert.Equal(url, Assert.Single(f.Ffi.ConfigServerStarts).Url);
        await service.DisconnectAsync();
    }

    [Fact]
    public async Task RunEvent_RegistersRemote_And_RaisesInstancesChanged()
    {
        await using var f = new Fixture();
        f.SaveConfigServerSettings(ValidSettings());
        var service = await InitializeConnectedAsync(f);

        f.Ffi.EmitConfigServerEvent(new ConfigServerEvent(
            "run_network_instance",
            true,
            "id-1",
            "remote-A",
            "network-1",
            null));

        await WaitUntilAsync(() => service.ContainsRemote("remote-A"), "remote-A tracked");
        var status = await WaitForStatusAsync(service, s => s.Remote.Count == 1, "remote summary");

        var remote = Assert.Single(status.Remote);
        Assert.Equal("id-1", remote.InstanceId);
        Assert.Equal("remote-A", remote.InstanceName);
        Assert.Equal("network-1", remote.NetworkName);
        Assert.Equal(RunState.Starting, remote.State);
        Assert.Null(remote.StateMessage);
        Assert.True(remote.AddedAt > DateTimeOffset.UtcNow.AddMinutes(-1));
        var found = service.FindRemote("remote-A");
        Assert.NotNull(found);
        Assert.Equal("id-1", found!.InstanceId);
        Assert.Equal("network-1", found.NetworkName);
        Assert.Equal("remote-A", found.InstanceName);
        Assert.Equal(RunState.Starting, f.Runtime.GetState("remote-A"));
        Assert.Null(f.Configs.Get("remote-A"));
        Assert.False(service.ContainsRemote("missing"));
        Assert.Null(service.FindRemote("missing"));
        await WaitUntilAsync(() => f.InstanceEvents.Any(list => list.Any(r => r.InstanceName == "remote-A")), "instances changed event");
        Assert.Contains(f.InstanceEvents, list =>
            list.Count == 1 &&
            list[0].InstanceName == "remote-A" &&
            list[0].InstanceId == "id-1" &&
            list[0].NetworkName == "network-1");
        Assert.Contains(f.LogService.List("all"), e => e.Message.Contains("remote-A", StringComparison.Ordinal));
    }

    [Fact]
    public async Task CallbackEvent_OnlyEnqueues_And_Does_Not_Call_Ffi_Synchronously()
    {
        await using var f = new Fixture(TimeSpan.FromMilliseconds(250));
        f.SaveConfigServerSettings(ValidSettings());
        var service = await InitializeConnectedAsync(f);
        await WaitUntilAsync(() => f.StateEvents.Any(s => s.State == ConfigServerState.Connected), "connected event");
        var collectBefore = f.Ffi.CollectCalls;
        var startBefore = f.Ffi.StartConfigServerCalls;

        f.Ffi.EmitConfigServerEvent(new ConfigServerEvent(
            "run_network_instance",
            true,
            "id-callback",
            "remote-callback",
            "network-callback",
            null));

        Assert.Equal(collectBefore, f.Ffi.CollectCalls);
        Assert.Equal(startBefore, f.Ffi.StartConfigServerCalls);
        Assert.Equal(RunState.Stopped, f.Runtime.GetState("remote-callback"));
        Assert.False(service.ContainsRemote("remote-callback"));

        await WaitUntilAsync(() => service.ContainsRemote("remote-callback"), "callback event processed");
        Assert.True(f.Ffi.CollectCalls > collectBefore);
    }

    [Fact]
    public async Task RunEvent_Failure_DoesNotAddRemote_And_RaisesRedactedError()
    {
        await using var f = new Fixture();
        f.SaveConfigServerSettings(ValidSettings());
        var service = await InitializeConnectedAsync(f);

        f.Ffi.EmitConfigServerEvent(new ConfigServerEvent(
            "run_network_instance",
            false,
            "id-bad",
            "remote-bad",
            "network-bad",
            $"run failed for {SecretUrl}"));

        await WaitUntilAsync(() => f.Errors.Count == 1, "error event");
        var message = f.Errors.Single();
        Assert.Contains("run failed", message, StringComparison.Ordinal);
        Assert.DoesNotContain("secret-token", message, StringComparison.Ordinal);
        Assert.False(service.ContainsRemote("remote-bad"));
        Assert.Null(service.FindRemote("remote-bad"));
        Assert.Equal(RunState.Stopped, f.Runtime.GetState("remote-bad"));
        var status = await service.GetStatusAsync();
        Assert.Empty(status.Remote);
        Assert.Contains(f.LogService.List("all"), e => e.Level == LogLevel.Error);
        Assert.DoesNotContain(f.LogService.List("all"), e => e.Message.Contains("secret-token", StringComparison.Ordinal));
    }

    [Fact]
    public async Task RunEvent_Failure_RemovesExistingRemote()
    {
        await using var f = new Fixture();
        f.SaveConfigServerSettings(ValidSettings());
        var service = await InitializeConnectedAsync(f);
        await RegisterRemoteAsync(f, service, "id-1", "remote-A");
        f.InstanceEvents.Clear();
        f.Errors.Clear();

        f.Ffi.EmitConfigServerEvent(new ConfigServerEvent(
            "run_network_instance",
            true,
            "id-1",
            "remote-A",
            "network-1",
            "duplicate run failed"));

        await WaitUntilAsync(() => f.Errors.Count == 1 && !service.ContainsRemote("remote-A"), "failed run cleanup");
        Assert.Null(service.FindRemote("remote-A"));
        Assert.Equal(RunState.Stopped, f.Runtime.GetState("remote-A"));
        await WaitUntilAsync(() => f.InstanceEvents.Any(list => list.Count == 0), "empty instances changed event");
        Assert.Empty((await service.GetStatusAsync()).Remote);
        Assert.Contains(f.LogService.List("all"), e => e.Level == LogLevel.Error && e.Message.Contains("duplicate run failed", StringComparison.Ordinal));
    }

    [Fact]
    public async Task RunEvent_MissingIdentity_Is_Rejected()
    {
        await using var f = new Fixture();
        f.SaveConfigServerSettings(ValidSettings());
        var service = await InitializeConnectedAsync(f);

        f.Ffi.EmitConfigServerEvent(new ConfigServerEvent(
            "run_network_instance",
            true,
            "id-x",
            "",
            "network-x",
            null));

        await WaitUntilAsync(() => f.Errors.Count == 1, "malformed event error");
        Assert.False(service.ContainsRemote(""));
        Assert.Empty((await service.GetStatusAsync()).Remote);
        Assert.Equal(RunState.Stopped, f.Runtime.GetState(""));
        Assert.Equal(0, f.Ffi.RunCalls);
    }

    [Fact]
    public async Task DeleteEvent_RemovesRemote()
    {
        await using var f = new Fixture();
        f.SaveConfigServerSettings(ValidSettings());
        var service = await InitializeConnectedAsync(f);
        await RegisterRemoteAsync(f, service, "id-1", "remote-A");
        f.InstanceEvents.Clear();

        f.Ffi.EmitConfigServerEvent(new ConfigServerEvent(
            "delete_network_instance",
            true,
            "id-1",
            "remote-A",
            "network-1",
            null));

        await WaitUntilAsync(
            () => !service.ContainsRemote("remote-A") && f.Runtime.GetState("remote-A") == RunState.Stopped,
            "remote-A removed");
        Assert.Null(service.FindRemote("remote-A"));
        Assert.Equal(RunState.Stopped, f.Runtime.GetState("remote-A"));
        Assert.Empty((await service.GetStatusAsync()).Remote);
        await WaitUntilAsync(() => f.InstanceEvents.Any(list => list.Count == 0), "empty instances changed event");
        Assert.Contains(f.LogService.List("all"), e => e.Message.Contains("remote-A", StringComparison.Ordinal));
    }

    [Fact]
    public async Task DeleteEvent_MatchesRemote_ByInstanceId()
    {
        await using var f = new Fixture();
        f.SaveConfigServerSettings(ValidSettings());
        var service = await InitializeConnectedAsync(f);
        f.Ffi.EmitConfigServerEvent(new ConfigServerEvent(
            "run_network_instance",
            true,
            "id-by-name",
            "remote-by-id",
            "network-1",
            null));
        await WaitUntilAsync(() => service.ContainsRemote("remote-by-id"), "remote tracked");

        f.Ffi.EmitConfigServerEvent(new ConfigServerEvent(
            "delete_network_instance",
            true,
            "id-by-name",
            "unexpected-name",
            "network-1",
            null));

        await WaitUntilAsync(
            () => !service.ContainsRemote("remote-by-id") && f.Runtime.GetState("remote-by-id") == RunState.Stopped,
            "remote removed by id");
        Assert.Null(service.FindRemote("remote-by-id"));
        Assert.Equal(RunState.Stopped, f.Runtime.GetState("remote-by-id"));
    }

    [Fact]
    public async Task DeleteEvent_Failure_KeepsRemote_And_RaisesRedactedError()
    {
        await using var f = new Fixture();
        f.SaveConfigServerSettings(ValidSettings());
        var service = await InitializeConnectedAsync(f);
        await RegisterRemoteAsync(f, service, "id-1", "remote-A");
        f.Errors.Clear();
        f.InstanceEvents.Clear();

        f.Ffi.EmitConfigServerEvent(new ConfigServerEvent(
            "delete_network_instance",
            false,
            "id-1",
            "remote-A",
            "network-1",
            $"delete failed for {SecretUrl}"));

        await WaitUntilAsync(() => f.Errors.Count == 1, "delete failure error");
        var message = f.Errors.Single();
        Assert.Contains("delete failed", message, StringComparison.Ordinal);
        Assert.DoesNotContain("secret-token", message, StringComparison.Ordinal);
        Assert.True(service.ContainsRemote("remote-A"));
        Assert.NotNull(service.FindRemote("remote-A"));
        Assert.Equal(RunState.Starting, f.Runtime.GetState("remote-A"));
        Assert.Single((await service.GetStatusAsync()).Remote);
        Assert.Empty(f.InstanceEvents);
        Assert.Contains(f.LogService.List("all"), e => e.Level == LogLevel.Error);
        Assert.DoesNotContain(f.LogService.List("all"), e => e.Message.Contains("secret-token", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Disconnect_ClearsRemote_DoesNotChangeAutoConnect_And_ConnectedFalse()
    {
        await using var f = new Fixture();
        f.SaveConfigServerSettings(ValidSettings(autoConnect: true));
        f.Ffi.ConfigServerConnected = true;
        var service = f.NewService();
        await service.InitializeAsync();
        await WaitForStatusAsync(service, s => s.State == ConfigServerState.Connected && s.Connected, "auto-connected state");
        await RegisterRemoteAsync(f, service, "id-1", "remote-A");
        f.InstanceEvents.Clear();
        var settingsBefore = File.ReadAllText(f.SettingsPath);

        var status = await service.DisconnectAsync();

        Assert.Equal(ConfigServerState.Disconnected, status.State);
        Assert.False(status.Connected);
        Assert.Empty(status.Remote);
        Assert.Null(status.LastError);
        Assert.True(status.AutoConnect);
        Assert.Equal(SecretUrl, status.Url);
        Assert.False(service.ContainsRemote("remote-A"));
        Assert.Null(service.FindRemote("remote-A"));
        Assert.Equal(RunState.Stopped, f.Runtime.GetState("remote-A"));
        Assert.Equal(1, f.Ffi.StopConfigServerCalls);
        Assert.Equal(settingsBefore, File.ReadAllText(f.SettingsPath));
        Assert.True(f.SettingsService.Load().ConfigServer.AutoConnect);
        Assert.Contains(f.StateEvents, s => s.State == ConfigServerState.Stopping);
        Assert.Equal(ConfigServerState.Disconnected, f.StateEvents.Last().State);
        await WaitUntilAsync(() => f.InstanceEvents.Any(list => list.Count == 0), "empty instances changed event");
        Assert.Empty(f.Errors);
    }

    [Fact]
    public async Task Disconnect_WhileConnecting_Succeeds()
    {
        await using var f = new Fixture();
        f.SaveConfigServerSettings(ValidSettings());
        f.Ffi.ConfigServerConnected = false;
        var service = f.NewService();
        await service.InitializeAsync();
        var connecting = await service.ConnectAsync();
        Assert.Equal(ConfigServerState.Connecting, connecting.State);

        var status = await service.DisconnectAsync();

        Assert.Equal(ConfigServerState.Disconnected, status.State);
        Assert.False(status.Connected);
        Assert.Empty(status.Remote);
        Assert.Equal(1, f.Ffi.StopConfigServerCalls);
    }

    [Fact]
    public async Task Disconnect_WhenStopFails_StillDisconnects_ClearsRemotes_CallsCleanupDelete_AndRaisesError()
    {
        await using var f = new Fixture();
        f.SaveConfigServerSettings(ValidSettings(autoConnect: true));
        f.Ffi.ConfigServerConnected = true;
        var service = f.NewService();
        await service.InitializeAsync();
        await WaitForStatusAsync(service, s => s.State == ConfigServerState.Connected && s.Connected, "auto-connected state");
        await RegisterRemoteAsync(f, service, "id-1", "remote-A");
        f.Errors.Clear();
        f.InstanceEvents.Clear();
        f.Ffi.EnqueueConfigServerStopError(new DomainException(ErrorCodes.FfiError, $"stop failed for {SecretUrl}"));
        var settingsBefore = File.ReadAllText(f.SettingsPath);

        var status = await service.DisconnectAsync();

        Assert.Equal(ConfigServerState.Disconnected, status.State);
        Assert.False(status.Connected);
        Assert.Empty(status.Remote);
        Assert.NotNull(status.LastError);
        Assert.Contains("stop failed", status.LastError, StringComparison.Ordinal);
        Assert.DoesNotContain("secret-token", status.LastError, StringComparison.Ordinal);
        Assert.True(status.AutoConnect);
        Assert.False(service.ContainsRemote("remote-A"));
        Assert.Null(service.FindRemote("remote-A"));
        Assert.Equal(RunState.Stopped, f.Runtime.GetState("remote-A"));
        Assert.Equal(1, f.Ffi.StopConfigServerCalls);
        Assert.Contains("remote-A", f.Ffi.DeletedNames);
        Assert.Contains(f.Ffi.DeleteCallsList, names => names.Contains("remote-A"));
        Assert.Equal(settingsBefore, File.ReadAllText(f.SettingsPath));
        Assert.True(f.SettingsService.Load().ConfigServer.AutoConnect);
        Assert.Contains(f.StateEvents, s => s.State == ConfigServerState.Stopping);
        Assert.Equal(ConfigServerState.Disconnected, f.StateEvents.Last().State);
        await WaitUntilAsync(() => f.InstanceEvents.Any(list => list.Count == 0), "empty instances changed event");
        var error = Assert.Single(f.Errors);
        Assert.Contains("stop failed", error, StringComparison.Ordinal);
        Assert.DoesNotContain("secret-token", error, StringComparison.Ordinal);
        Assert.Contains(f.LogService.List("all"), e => e.Level == LogLevel.Error && e.Message.Contains("stop failed", StringComparison.Ordinal));
        Assert.DoesNotContain(f.LogService.List("all"), e => e.Message.Contains("secret-token", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Initialize_AutoConnects_WhenEnabled()
    {
        await using var f = new Fixture();
        f.SaveConfigServerSettings(ValidSettings(autoConnect: true));
        var service = f.NewService();

        await service.InitializeAsync();

        var status = await service.GetStatusAsync();
        Assert.Equal(ConfigServerState.Connecting, status.State);
        Assert.True(status.AutoConnect);
        Assert.Equal(1, f.Ffi.StartConfigServerCalls);
        var start = Assert.Single(f.Ffi.ConfigServerStarts);
        Assert.Equal(SecretUrl, start.Url);
        Assert.Equal("client-host", start.Hostname);
        Assert.Equal("machine-1", start.MachineId);
        Assert.True(start.SecureMode);
        Assert.Contains(f.StateEvents, s => s.State == ConfigServerState.Connecting);
        Assert.DoesNotContain(f.LogService.List("all"), e => e.Message.Contains("secret-token", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Initialize_AutoConnect_Failure_DoesNotThrow_And_ReportsRedactedError()
    {
        await using var f = new Fixture();
        f.SaveConfigServerSettings(ValidSettings(autoConnect: true));
        f.Ffi.EnqueueConfigServerStartError(new DomainException(ErrorCodes.FfiError, $"auto connect failed for {SecretUrl}"));
        var service = f.NewService();

        await service.InitializeAsync();

        var status = await service.GetStatusAsync();
        Assert.Equal(ConfigServerState.Disconnected, status.State);
        Assert.False(status.Connected);
        Assert.NotNull(status.LastError);
        Assert.DoesNotContain("secret-token", status.LastError, StringComparison.Ordinal);
        Assert.Equal(1, f.Ffi.StartConfigServerCalls);
        await WaitUntilAsync(() => f.Errors.Count == 1, "auto-connect error event");
        Assert.DoesNotContain("secret-token", f.Errors.Single(), StringComparison.Ordinal);
        Assert.DoesNotContain(f.LogService.List("all"), e => e.Message.Contains("secret-token", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Initialize_DoesNotAutoConnect_When_UrlEmpty()
    {
        await using var f = new Fixture();
        f.SaveConfigServerSettings(new ConfigServerSettings { Url = "", AutoConnect = true });
        var service = f.NewService();

        await service.InitializeAsync();

        Assert.Equal(0, f.Ffi.StartConfigServerCalls);
        var status = await service.GetStatusAsync();
        Assert.Equal(ConfigServerState.Disconnected, status.State);
        Assert.True(status.AutoConnect);
    }

    [Fact]
    public async Task Poll_FfiError_LogsAnd_KeepsState_AndLoopSurvives()
    {
        await using var f = new Fixture();
        f.SaveConfigServerSettings(ValidSettings());
        var service = f.NewService();
        await service.InitializeAsync();
        f.Ffi.ConfigServerConnected = false;
        await service.ConnectAsync();
        f.Ffi.EnqueueIsConnectedError(new DomainException(ErrorCodes.FfiError, $"poll failed for {SecretUrl}"));

        await WaitUntilAsync(
            () => f.LogService.List("all").Any(e => e.Level is LogLevel.Warning or LogLevel.Error && e.Message.Contains("poll failed", StringComparison.Ordinal)),
            "poll error log");

        var status = await service.GetStatusAsync();
        Assert.Equal(ConfigServerState.Connecting, status.State);
        Assert.False(status.Connected);
        Assert.DoesNotContain(f.LogService.List("all"), e => e.Message.Contains("secret-token", StringComparison.Ordinal));
        Assert.Empty(f.Errors);

        f.Ffi.ConfigServerConnected = true;
        await WaitForStatusAsync(service, s => s.State == ConfigServerState.Connected, "connected after poll error");
    }

    [Fact]
    public async Task StaleRunEvent_QueuedWhileDisconnected_IsIgnoredAfterConnect()
    {
        await using var f = new Fixture(TimeSpan.FromMilliseconds(100));
        f.SaveConfigServerSettings(ValidSettings());
        var service = f.NewService();
        await service.InitializeAsync();
        f.Ffi.ConfigServerConnected = true;
        await service.ConnectAsync();
        await WaitForStatusAsync(service, s => s.State == ConfigServerState.Connected && s.Connected, "first connected");
        await service.DisconnectAsync();
        Assert.Equal(ConfigServerState.Disconnected, (await service.GetStatusAsync()).State);
        f.Errors.Clear();
        f.InstanceEvents.Clear();

        f.Ffi.EmitConfigServerEvent(new ConfigServerEvent(
            "run_network_instance",
            true,
            "id-stale",
            "remote-stale",
            "network-stale",
            null));
        f.Ffi.ConfigServerConnected = false;
        var reconnecting = await service.ConnectAsync();
        Assert.Equal(ConfigServerState.Connecting, reconnecting.State);
        f.Ffi.ConfigServerConnected = true;
        await WaitForStatusAsync(service, s => s.State == ConfigServerState.Connected && s.Connected, "second connected");
        await Task.Delay(250);

        Assert.False(service.ContainsRemote("remote-stale"));
        Assert.Null(service.FindRemote("remote-stale"));
        Assert.Equal(RunState.Stopped, f.Runtime.GetState("remote-stale"));
        Assert.Empty((await service.GetStatusAsync()).Remote);
        Assert.DoesNotContain(f.InstanceEvents, list => list.Any(r => r.InstanceName == "remote-stale"));
        Assert.Empty(f.Errors);
    }

    [Fact]
    public async Task RunEvent_LocalNameCollision_IsIgnored_AndNotListedAsRemote()
    {
        await using var f = new Fixture();
        f.SaveConfigServerSettings(ValidSettings());
        f.Configs.Upsert(new NetworkConfig
        {
            InstanceName = "local-A",
            DisplayName = "local-A",
            Hostname = "local-host",
            NetworkName = "local-net",
            NetworkSecret = "super-secret-value",
        });
        await f.Runtime.StartAsync("local-A");
        Assert.Equal(RunState.Starting, f.Runtime.GetState("local-A"));
        var service = await InitializeConnectedAsync(f);
        f.Errors.Clear();
        f.InstanceEvents.Clear();

        f.Ffi.EmitConfigServerEvent(new ConfigServerEvent(
            "run_network_instance",
            true,
            "id-collision",
            "local-A",
            "remote-net",
            null));
        f.Ffi.EmitConfigServerEvent(new ConfigServerEvent(
            "run_network_instance",
            true,
            "id-sentinel",
            "remote-sentinel",
            "remote-net",
            null));

        await WaitUntilAsync(
            () => service.ContainsRemote("remote-sentinel") &&
                  f.InstanceEvents.Any(list => list.Any(r => r.InstanceName == "remote-sentinel")),
            "sentinel processed after collision event");

        Assert.False(service.ContainsRemote("local-A"));
        Assert.Null(service.FindRemote("local-A"));
        Assert.Equal(RunState.Starting, f.Runtime.GetState("local-A"));
        var status = await service.GetStatusAsync();
        var remote = Assert.Single(status.Remote);
        Assert.Equal("remote-sentinel", remote.InstanceName);
        Assert.DoesNotContain(f.InstanceEvents, list => list.Any(r => r.InstanceName == "local-A"));
        Assert.Empty(f.Errors);
        Assert.NotNull(f.Configs.Get("local-A"));
    }

    [Fact]
    public async Task RunEvent_StoppedLocalConfigCollision_IsRejected_AndLocalRemainsStartable()
    {
        await using var f = new Fixture();
        f.SaveConfigServerSettings(ValidSettings());
        f.Configs.Upsert(new NetworkConfig
        {
            InstanceName = "local-stopped",
            DisplayName = "Local Stopped",
            NetworkName = "local-net",
        });
        var service = await InitializeConnectedAsync(f);
        f.Errors.Clear();
        f.InstanceEvents.Clear();

        f.Ffi.EmitConfigServerEvent(new ConfigServerEvent(
            "run_network_instance",
            true,
            "id-collision",
            "local-stopped",
            "remote-net",
            null));
        f.Ffi.EmitConfigServerEvent(new ConfigServerEvent(
            "run_network_instance",
            true,
            "id-sentinel",
            "remote-sentinel",
            "remote-net",
            null));

        await WaitUntilAsync(
            () => service.ContainsRemote("remote-sentinel") &&
                  f.InstanceEvents.Any(list => list.Any(r => r.InstanceName == "remote-sentinel")),
            "sentinel processed after stopped-local collision event");

        Assert.False(service.ContainsRemote("local-stopped"));
        Assert.Null(service.FindRemote("local-stopped"));
        Assert.Equal(RunState.Stopped, f.Runtime.GetState("local-stopped"));
        var remote = Assert.Single((await service.GetStatusAsync()).Remote);
        Assert.Equal("remote-sentinel", remote.InstanceName);
        Assert.DoesNotContain(f.InstanceEvents, list => list.Any(r => r.InstanceName == "local-stopped"));
        Assert.Empty(f.Errors);
        Assert.Contains(
            f.LogService.List("all"),
            e => e.Level == LogLevel.Warning &&
                 e.Message.Contains("local-stopped", StringComparison.Ordinal) &&
                 e.Message.Contains("ignored", StringComparison.OrdinalIgnoreCase));
        Assert.NotNull(f.Configs.Get("local-stopped"));

        await f.Runtime.StartAsync("local-stopped");
        Assert.Equal(RunState.Starting, f.Runtime.GetState("local-stopped"));
        Assert.False(service.ContainsRemote("local-stopped"));
    }

    [Fact]
    public async Task RunEvent_ConcurrentWithLocalStart_LocalWinsAndRemainsEditable()
    {
        await using var f = new Fixture();
        f.SaveConfigServerSettings(ValidSettings());
        f.Configs.Upsert(new NetworkConfig
        {
            InstanceName = "local-race",
            DisplayName = "Local Race",
            NetworkName = "local-net",
        });
        var service = await InitializeConnectedAsync(f);
        f.Errors.Clear();
        f.InstanceEvents.Clear();

        f.Ffi.EmitConfigServerEvent(new ConfigServerEvent(
            "run_network_instance",
            true,
            "id-race",
            "local-race",
            "remote-net",
            null));
        var startTask = f.Runtime.StartAsync("local-race");
        f.Ffi.EmitConfigServerEvent(new ConfigServerEvent(
            "run_network_instance",
            true,
            "id-sentinel-race",
            "remote-sentinel-race",
            "remote-net",
            null));
        await startTask;
        await WaitUntilAsync(
            () => service.ContainsRemote("remote-sentinel-race") &&
                  f.InstanceEvents.Any(list => list.Any(r => r.InstanceName == "remote-sentinel-race")),
            "sentinel processed after concurrent collision");

        Assert.False(service.ContainsRemote("local-race"));
        Assert.Equal(RunState.Starting, f.Runtime.GetState("local-race"));
        Assert.NotNull(f.Configs.Get("local-race"));
        Assert.DoesNotContain(f.InstanceEvents, list => list.Any(r => r.InstanceName == "local-race"));
        Assert.DoesNotContain((await service.GetStatusAsync()).Remote, r => r.InstanceName == "local-race");

        await f.Runtime.StopAsync("local-race");
        await f.Runtime.StartAsync("local-race");
        Assert.Equal(RunState.Starting, f.Runtime.GetState("local-race"));
    }

    [Fact]
    public async Task StateChanged_Subscriber_Can_Reentrantly_Call_Service_WithoutDeadlock()
    {
        await using var f = new Fixture();
        f.SaveConfigServerSettings(ValidSettings());
        var service = f.NewService();
        var connectReentry = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var disconnectReentry = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        service.StateChanged += status =>
        {
            if (status.State == ConfigServerState.Connecting && !connectReentry.Task.IsCompleted)
            {
                try
                {
                    try
                    {
                        service.ConnectAsync().GetAwaiter().GetResult();
                        connectReentry.TrySetResult("connected");
                    }
                    catch (DomainException ex)
                    {
                        connectReentry.TrySetResult(ex.Code);
                    }
                }
                catch (Exception ex)
                {
                    connectReentry.TrySetException(ex);
                }
            }
            else if (status.State == ConfigServerState.Stopping && !disconnectReentry.Task.IsCompleted)
            {
                try
                {
                    var result = service.DisconnectAsync().GetAwaiter().GetResult();
                    disconnectReentry.TrySetResult(result.State.ToString());
                }
                catch (Exception ex)
                {
                    disconnectReentry.TrySetException(ex);
                }
            }
        };

        await service.InitializeAsync();
        f.Ffi.ConfigServerConnected = false;
        var connectTask = service.ConnectAsync();
        Assert.Same(connectTask, await Task.WhenAny(connectTask, Task.Delay(3000)));
        await connectTask;
        Assert.Same(connectReentry.Task, await Task.WhenAny(connectReentry.Task, Task.Delay(3000)));
        Assert.Equal(ErrorCodes.ConfigServerActive, await connectReentry.Task);

        var disconnectTask = service.DisconnectAsync();
        Assert.Same(disconnectTask, await Task.WhenAny(disconnectTask, Task.Delay(3000)));
        await disconnectTask;
        Assert.Same(disconnectReentry.Task, await Task.WhenAny(disconnectReentry.Task, Task.Delay(3000)));
        Assert.Equal(ConfigServerState.Disconnected.ToString(), await disconnectReentry.Task);
    }

    [Fact]
    public async Task RuntimeStateChanged_Subscriber_Can_Reentrantly_Disconnect_WithoutDeadlock()
    {
        await using var f = new Fixture();
        f.SaveConfigServerSettings(ValidSettings());
        var service = await InitializeConnectedAsync(f);
        var reentrant = new TaskCompletionSource<ConfigServerStatus>(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Runtime.StateChanged += change =>
        {
            if (change.InstanceName == "remote-reentrant" &&
                change.State == RunState.Starting &&
                !reentrant.Task.IsCompleted)
            {
                try
                {
                    reentrant.TrySetResult(service.DisconnectAsync().GetAwaiter().GetResult());
                }
                catch (Exception ex)
                {
                    reentrant.TrySetException(ex);
                }
            }
        };

        f.Ffi.EmitConfigServerEvent(new ConfigServerEvent(
            "run_network_instance",
            true,
            "id-reentrant",
            "remote-reentrant",
            "network-reentrant",
            null));

        Assert.Same(reentrant.Task, await Task.WhenAny(reentrant.Task, Task.Delay(3000)));
        var status = await reentrant.Task;
        Assert.Equal(ConfigServerState.Disconnected, status.State);
        Assert.False(service.ContainsRemote("remote-reentrant"));
        await WaitUntilAsync(() => f.Runtime.GetState("remote-reentrant") == RunState.Stopped, "remote runtime stopped");
        Assert.Equal(RunState.Stopped, f.Runtime.GetState("remote-reentrant"));
    }

    [Fact]
    public async Task Initialize_AfterManualConnect_DoesNotAutoConnectAgain_OrReportError()
    {
        await using var f = new Fixture();
        f.SaveConfigServerSettings(ValidSettings(autoConnect: true));
        f.Ffi.ConfigServerConnected = false;
        var service = f.NewService();

        var manual = await service.ConnectAsync();
        Assert.Equal(ConfigServerState.Connecting, manual.State);
        Assert.Equal(1, f.Ffi.StartConfigServerCalls);
        f.Ffi.ConfigServerConnected = true;

        await service.InitializeAsync();
        var status = await WaitForStatusAsync(service, s => s.State == ConfigServerState.Connected && s.Connected, "connected after initialize");

        Assert.Equal(1, f.Ffi.StartConfigServerCalls);
        Assert.Equal(ConfigServerState.Connected, status.State);
        Assert.Empty(f.Errors);
        Assert.DoesNotContain(
            f.LogService.List("all"),
            e => e.Message.Contains("auto-connect failed", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Startup_AfterReconnect_HasNoStaleRemoteEntries()
    {
        await using var f = new Fixture();
        f.SaveConfigServerSettings(ValidSettings());
        var first = f.NewService();
        await first.InitializeAsync();
        f.Ffi.ConfigServerConnected = true;
        await first.ConnectAsync();
        await WaitForStatusAsync(first, s => s.State == ConfigServerState.Connected, "first connected");
        await RegisterRemoteAsync(f, first, "id-1", "remote-A");
        await first.DisposeAsync();

        var second = f.NewService();
        var beforeInitialize = await second.GetStatusAsync();
        Assert.Empty(beforeInitialize.Remote);
        Assert.False(second.ContainsRemote("remote-A"));
        Assert.Null(second.FindRemote("remote-A"));
        Assert.Equal(RunState.Stopped, f.Runtime.GetState("remote-A"));

        await second.InitializeAsync();
        var status = await second.GetStatusAsync();
        Assert.Equal(ConfigServerState.Disconnected, status.State);
        Assert.Empty(status.Remote);
        Assert.False(second.ContainsRemote("remote-A"));
    }
}
