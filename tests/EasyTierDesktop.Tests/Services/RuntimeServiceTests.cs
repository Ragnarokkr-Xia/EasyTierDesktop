using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using EasyTierDesktop.Backend;
using EasyTierDesktop.Backend.Domain;
using EasyTierDesktop.Backend.Services;
using EasyTierDesktop.Backend.Storage;
using EasyTierDesktop.Contracts.Dto;
using EasyTierDesktop.Contracts.Protocol;
using EasyTierDesktop.Tests.Fakes;
using EasyTierDesktop.Tests.Storage;
using Microsoft.Data.Sqlite;
using Xunit;

namespace EasyTierDesktop.Tests.Services;

public class RuntimeServiceTests
{
    private sealed class Fixture : IDisposable
    {
        private readonly TempDirectory _temp = new();

        public AppSettings Settings { get; set; } = new();
        public DateTimeOffset Now { get; set; } = new(2026, 4, 5, 8, 0, 0, TimeSpan.Zero);
        public AppDatabase Db { get; }
        public ConfigRepository Configs { get; }
        public ReconnectCacheRepository Reconnect { get; }
        public LogRepository LogRepo { get; }
        public LogService LogService { get; }
        public FakeFfiRuntime Ffi { get; } = new();
        public RuntimeService Runtime { get; }
        public List<RuntimeStateChange> StateEvents { get; } = new();
        public List<string> LogEvents { get; } = new();
        public List<string> SnapshotEvents { get; } = new();
        public string TempPath => _temp.Path;

        public Fixture()
        {
            var paths = AppPaths.Resolve(_temp.Path);
            Db = new AppDatabase(paths.DatabasePath);
            Configs = new ConfigRepository(Db);
            Reconnect = new ReconnectCacheRepository(Db);
            LogRepo = new LogRepository(Db);
            LogService = new LogService(LogRepo, () => Settings);
            Runtime = new RuntimeService(Ffi, Configs, Reconnect, LogService, () => Settings, () => Now);
            Runtime.StateChanged += change => StateEvents.Add(change);
            Runtime.LogsChanged += name => LogEvents.Add(name);
            Runtime.SnapshotChanged += name => SnapshotEvents.Add(name);
        }

        public NetworkConfig AddConfig(string name)
        {
            var config = new NetworkConfig
            {
                InstanceName = name,
                DisplayName = name,
                Hostname = "host-" + name,
                NetworkName = "test-net",
                NetworkSecret = "super-secret-value",
            };
            Configs.Upsert(config);
            return config;
        }

        public void CacheConfig(string name)
        {
            var config = Configs.Get(name) ?? AddConfig(name);
            Reconnect.Put(name, JsonSerializer.Serialize(config, ProtocolJson.Options));
        }

        public void Dispose() => _temp.Dispose();
    }

    private const string RunningTrueJson = """{"running":true,"error_msg":"","my_node_info":{"peer_id":1001,"hostname":"host-ET-1","virtual_ipv4":{"address":{"addr":3232235777}},"listeners":[]},"routes":[{"peer_id":1001,"hostname":"host-ET-1","ipv4_addr":{"address":{"addr":3232235777}},"path_latency":0,"feature_flag":{"is_public_server":false}}],"peers":[],"events":[]}""";

    private const string SnapshotInfoJson = """
        {
          "running": true,
          "error_msg": "",
          "my_node_info": {
            "peer_id": 1001,
            "hostname": "local-host",
            "virtual_ipv4": { "address": { "addr": 3232235777 } },
            "listeners": [ { "url": "tcp://0.0.0.0:11010" } ]
          },
          "routes": [
            { "peer_id": 1001, "hostname": "local-host", "ipv4_addr": { "address": { "addr": 3232235777 } }, "path_latency": 0, "proxy_cidrs": [ "192.168.10.0/24" ], "feature_flag": { "is_public_server": false } },
            { "peer_id": 1002, "hostname": "p2p-host", "ipv4_addr": { "address": { "addr": 3232235778 } }, "path_latency": 150, "feature_flag": { "is_public_server": false } },
            { "peer_id": 1004, "hostname": "server-host", "ipv4_addr": { "address": { "addr": 3232235780 } }, "path_latency": 10, "feature_flag": { "is_public_server": true } }
          ],
          "peers": [
            { "peer_id": 1002, "conns": [ { "tunnel": { "tunnel_type": "tcp" }, "stats": { "latency_us": 45000 } } ] },
            { "peer_id": 1004, "conns": [ { "tunnel": { "tunnel_type": "udp" }, "stats": { "latency_us": 10000 } } ] }
          ],
          "events": [
            "{\"time\":\"2026-04-05T08:53:05\",\"event\":{\"ConnectError\":[\"udp://1.2.3.4:11010\",\"connection refused\"]}}",
            "{\"time\":\"2026-04-05T08:53:04\",\"event\":{\"Connecting\":\"udp://1.2.3.4:11010\"}}",
            "{\"time\":\"2026-04-05T08:53:03\",\"event\":{\"PeerConnAdded\":{\"peer_id\":1002,\"tunnel\":{\"tunnel_type\":\"tcp\",\"remote_addr\":{\"url\":\"tcp://10.0.0.2:11010\"}}}}}",
            "{\"time\":\"2026-04-05T08:53:02\",\"event\":{\"PeerAdded\":1002}}",
            "{\"time\":\"2026-04-05T08:53:01\",\"event\":{\"TunDeviceReady\":\"tun0\"}}"
          ]
        }
        """;

    [Fact]
    public async Task Start_Success_Tracks_Starting_And_Caches_Config()
    {
        using var f = new Fixture();
        f.AddConfig("ET-1");

        var state = await f.Runtime.StartAsync("ET-1");

        Assert.Equal(RunState.Starting, state);
        Assert.Equal(RunState.Starting, f.Runtime.GetState("ET-1"));
        Assert.Equal(1, f.Ffi.RunCalls);
        Assert.Contains("instance_name = \"ET-1\"", f.Ffi.LastToml, StringComparison.Ordinal);
        Assert.DoesNotContain(f.LogService.List("all"), e => e.Message.Contains("super-secret-value", StringComparison.Ordinal));
        Assert.True(f.Reconnect.LoadAll().ContainsKey("ET-1"));
        var started = Assert.Single(f.StateEvents);
        Assert.Equal("ET-1", started.InstanceName);
        Assert.Equal(RunState.Starting, started.State);
        Assert.Null(started.StateMessage);

        f.Ffi.SetRunningInfo("ET-1", RunningTrueJson);
        await f.Runtime.ReconcileAsync();

        Assert.Equal(RunState.Running, f.Runtime.GetState("ET-1"));
        Assert.Equal(RunState.Running, f.StateEvents[^1].State);
        Assert.Null(f.StateEvents[^1].StateMessage);
        Assert.True(f.Reconnect.LoadAll().ContainsKey("ET-1"));
    }

    [Fact]
    public async Task Reconcile_ErrorInfo_Moves_To_Error_And_Removes_Cache()
    {
        using var f = new Fixture();
        f.AddConfig("ET-1");
        await f.Runtime.StartAsync("ET-1");
        f.Ffi.SetRunningInfo("ET-1", """{"running":true,"error_msg":"TUN permission denied"}""");

        await f.Runtime.ReconcileAsync();

        Assert.Equal(RunState.Error, f.Runtime.GetState("ET-1"));
        var snapshot = await f.Runtime.GetSnapshotAsync("ET-1");
        Assert.Equal(RunState.Error, snapshot.State);
        Assert.Equal("TUN permission denied", snapshot.StateMessage);
        Assert.Empty(f.Reconnect.LoadAll());
        Assert.Contains(f.LogService.List("all"), e => e.Level == LogLevel.Error);
        Assert.Equal(RunState.Error, f.StateEvents[^1].State);
        Assert.Equal("TUN permission denied", f.StateEvents[^1].StateMessage);

        // Error retry is allowed and re-populates the cache.
        f.Ffi.RemoveRunningInfo("ET-1");
        var retry = await f.Runtime.StartAsync("ET-1");

        Assert.Equal(RunState.Starting, retry);
        Assert.Equal(2, f.Ffi.RunCalls);
        Assert.True(f.Reconnect.LoadAll().ContainsKey("ET-1"));
    }

    [Fact]
    public async Task Reconcile_StartTimeout_After_15s_Is_Error()
    {
        using var f = new Fixture();
        f.AddConfig("ET-1");
        await f.Runtime.StartAsync("ET-1");
        f.Ffi.SetRunningInfo("ET-1", """{"running":false,"error_msg":""}""");

        f.Now = f.Now.AddSeconds(14);
        await f.Runtime.ReconcileAsync();
        Assert.Equal(RunState.Starting, f.Runtime.GetState("ET-1"));
        Assert.True(f.Reconnect.LoadAll().ContainsKey("ET-1"));

        f.Now = f.Now.AddSeconds(2);
        await f.Runtime.ReconcileAsync();
        Assert.Equal(RunState.Error, f.Runtime.GetState("ET-1"));
        var snapshot = await f.Runtime.GetSnapshotAsync("ET-1");
        Assert.Equal(RunState.Error, snapshot.State);
        Assert.NotNull(snapshot.StateMessage);
        Assert.Contains("timed out", snapshot.StateMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(f.Reconnect.LoadAll());
        Assert.Contains(f.LogService.List("all"), e => e.Level == LogLevel.Error);
    }

    [Fact]
    public async Task Reconcile_StartTimeout_When_Missing_After_15s_Is_Error()
    {
        using var f = new Fixture();
        f.AddConfig("ET-1");
        await f.Runtime.StartAsync("ET-1");

        f.Now = f.Now.AddSeconds(16);
        await f.Runtime.ReconcileAsync();

        Assert.Equal(RunState.Error, f.Runtime.GetState("ET-1"));
        Assert.Empty(f.Reconnect.LoadAll());
    }

    [Fact]
    public async Task Reconcile_Missing_Running_Instance_Is_Error()
    {
        using var f = new Fixture();
        f.AddConfig("ET-1");
        await f.Runtime.StartAsync("ET-1");
        f.Ffi.SetRunningInfo("ET-1", RunningTrueJson);
        await f.Runtime.ReconcileAsync();
        Assert.Equal(RunState.Running, f.Runtime.GetState("ET-1"));

        f.Ffi.RemoveRunningInfo("ET-1");
        await f.Runtime.ReconcileAsync();

        Assert.Equal(RunState.Error, f.Runtime.GetState("ET-1"));
        Assert.Empty(f.Reconnect.LoadAll());
        var snapshot = await f.Runtime.GetSnapshotAsync("ET-1");
        Assert.Equal(RunState.Error, snapshot.State);
        Assert.False(string.IsNullOrWhiteSpace(snapshot.StateMessage));
        Assert.Contains(f.LogService.List("all"), e => e.Level == LogLevel.Error);
    }

    [Fact]
    public async Task Stop_WhileRunning_Deletes_RemovesCache_And_EmitsStopped()
    {
        using var f = new Fixture();
        f.AddConfig("ET-1");
        await f.Runtime.StartAsync("ET-1");
        f.Ffi.SetRunningInfo("ET-1", RunningTrueJson);
        await f.Runtime.ReconcileAsync();
        f.StateEvents.Clear();

        await f.Runtime.StopAsync("ET-1");

        Assert.Equal(RunState.Stopped, f.Runtime.GetState("ET-1"));
        Assert.Equal(1, f.Ffi.DeleteCalls);
        Assert.Contains("ET-1", f.Ffi.DeletedNames);
        Assert.Empty(f.Reconnect.LoadAll());
        Assert.Contains(f.StateEvents, e => e.State == RunState.Stopping);
        Assert.Equal(RunState.Stopped, f.StateEvents[^1].State);
        Assert.Null(f.StateEvents[^1].StateMessage);

        var snapshot = await f.Runtime.GetSnapshotAsync("ET-1");
        Assert.Equal(RunState.Stopped, snapshot.State);
        Assert.Empty(snapshot.Nodes);
        Assert.Empty(snapshot.Logs);
    }

    [Fact]
    public async Task Stop_WhenStopped_Throws_NotRunning()
    {
        using var f = new Fixture();
        f.AddConfig("ET-1");

        var local = await Assert.ThrowsAsync<DomainException>(() => f.Runtime.StopAsync("ET-1"));
        Assert.Equal(ErrorCodes.NotRunning, local.Code);

        var unknown = await Assert.ThrowsAsync<DomainException>(() => f.Runtime.StopAsync("does-not-exist"));
        Assert.Equal(ErrorCodes.NotRunning, unknown.Code);
        Assert.Equal(0, f.Ffi.DeleteCalls);
    }

    [Fact]
    public async Task Start_Tracked_Remote_Throws_ReadonlyInstance()
    {
        using var f = new Fixture();
        f.Runtime.RegisterRemote("remote-A", "id-1", "net-1");

        var ex = await Assert.ThrowsAsync<DomainException>(() => f.Runtime.StartAsync("remote-A"));

        Assert.Equal(ErrorCodes.ReadonlyInstance, ex.Code);
        Assert.Equal(0, f.Ffi.RunCalls);
        Assert.Equal(RunState.Starting, f.Runtime.GetState("remote-A"));
    }

    [Fact]
    public async Task Start_WhileAlreadyRunning_Throws_AlreadyRunning()
    {
        using var f = new Fixture();
        f.AddConfig("ET-1");
        await f.Runtime.StartAsync("ET-1");

        var whileStarting = await Assert.ThrowsAsync<DomainException>(() => f.Runtime.StartAsync("ET-1"));
        Assert.Equal(ErrorCodes.AlreadyRunning, whileStarting.Code);

        f.Ffi.SetRunningInfo("ET-1", RunningTrueJson);
        await f.Runtime.ReconcileAsync();
        var whileRunning = await Assert.ThrowsAsync<DomainException>(() => f.Runtime.StartAsync("ET-1"));
        Assert.Equal(ErrorCodes.AlreadyRunning, whileRunning.Code);
        Assert.Equal(1, f.Ffi.RunCalls);
    }

    [Fact]
    public async Task Start_Missing_Config_Throws_NotFound_And_FfiFailure_DoesNotCache_Or_Start()
    {
        using var f = new Fixture();

        var missing = await Assert.ThrowsAsync<DomainException>(() => f.Runtime.StartAsync("missing"));
        Assert.Equal(ErrorCodes.NotFound, missing.Code);
        Assert.Equal(0, f.Ffi.RunCalls);

        f.AddConfig("ET-1");
        f.Ffi.EnqueueRunError(new DomainException(ErrorCodes.FfiError, "run failed"));
        var failed = await Assert.ThrowsAsync<DomainException>(() => f.Runtime.StartAsync("ET-1"));
        Assert.Equal(ErrorCodes.FfiError, failed.Code);
        Assert.Equal(RunState.Stopped, f.Runtime.GetState("ET-1"));
        Assert.Empty(f.Reconnect.LoadAll());
        Assert.Contains(f.LogService.List("all"), e => e.Level == LogLevel.Error);
    }

    [Fact]
    public async Task Stop_FromError_Clears_Cache_And_Transitions_Stopped()
    {
        using var f = new Fixture();
        f.AddConfig("ET-1");
        await f.Runtime.StartAsync("ET-1");
        f.Ffi.SetRunningInfo("ET-1", """{"running":false,"error_msg":"boom"}""");
        await f.Runtime.ReconcileAsync();
        Assert.Equal(RunState.Error, f.Runtime.GetState("ET-1"));
        f.StateEvents.Clear();

        await f.Runtime.StopAsync("ET-1");

        Assert.Equal(RunState.Stopped, f.Runtime.GetState("ET-1"));
        Assert.Equal(1, f.Ffi.DeleteCalls);
        Assert.Empty(f.Reconnect.LoadAll());
        Assert.Equal(RunState.Stopped, f.StateEvents[^1].State);
    }

    [Fact]
    public async Task Stop_FromError_With_FfiFailure_Still_Transitions_Stopped_And_Logs()
    {
        using var f = new Fixture();
        f.AddConfig("ET-1");
        await f.Runtime.StartAsync("ET-1");
        f.Ffi.SetRunningInfo("ET-1", """{"running":false,"error_msg":"boom"}""");
        await f.Runtime.ReconcileAsync();
        Assert.Equal(RunState.Error, f.Runtime.GetState("ET-1"));
        f.Ffi.EnqueueDeleteError(new DomainException(ErrorCodes.FfiError, "delete failed"));
        f.StateEvents.Clear();

        await f.Runtime.StopAsync("ET-1");

        Assert.Equal(RunState.Stopped, f.Runtime.GetState("ET-1"));
        Assert.Empty(f.Reconnect.LoadAll());
        Assert.Equal(RunState.Stopped, f.StateEvents[^1].State);
        Assert.Contains(f.LogService.List("all"), e => e.Level == LogLevel.Error);
    }

    [Fact]
    public async Task Stop_FfiFailure_Logs_RemovesCache_SetsError_And_Rethrows()
    {
        using var f = new Fixture();
        f.AddConfig("ET-1");
        await f.Runtime.StartAsync("ET-1");
        f.Ffi.EnqueueDeleteError(new DomainException(ErrorCodes.FfiError, "delete failed"));

        var ex = await Assert.ThrowsAsync<DomainException>(() => f.Runtime.StopAsync("ET-1"));

        Assert.Equal(ErrorCodes.FfiError, ex.Code);
        Assert.Equal(RunState.Error, f.Runtime.GetState("ET-1"));
        Assert.Empty(f.Reconnect.LoadAll());
        Assert.Contains(f.LogService.List("all"), e => e.Level == LogLevel.Error);
    }

    [Fact]
    public async Task StopAll_BestEffort_Stops_Tracked_Local_Instances_And_Swallows_Failures()
    {
        using var f = new Fixture();
        f.AddConfig("A");
        f.AddConfig("B");
        await f.Runtime.StartAsync("A");
        await f.Runtime.StartAsync("B");
        f.Ffi.EnqueueDeleteSuccess();
        f.Ffi.EnqueueDeleteError(new DomainException(ErrorCodes.FfiError, "boom"));

        await f.Runtime.StopAllAsync();

        Assert.Equal(2, f.Ffi.DeleteCalls);
        Assert.Contains(f.Runtime.GetState("A"), new[] { RunState.Stopped, RunState.Error });
        Assert.Contains(f.Runtime.GetState("B"), new[] { RunState.Stopped, RunState.Error });
        Assert.Empty(f.Reconnect.LoadAll());
    }

    [Fact]
    public async Task ReconnectCached_RunsAll_And_RemovesFailures()
    {
        using var f = new Fixture();
        f.AddConfig("A");
        f.AddConfig("B");
        f.CacheConfig("A");
        f.CacheConfig("B");
        f.Ffi.EnqueueRunResult(null);
        f.Ffi.EnqueueRunResult(new DomainException(ErrorCodes.FfiError, "reconnect failed"));

        await f.Runtime.ReconnectCachedAsync();

        Assert.Equal(2, f.Ffi.RunCalls);
        Assert.Equal(RunState.Starting, f.Runtime.GetState("A"));
        Assert.Equal(RunState.Stopped, f.Runtime.GetState("B"));
        var cache = f.Reconnect.LoadAll();
        Assert.True(cache.ContainsKey("A"));
        Assert.False(cache.ContainsKey("B"));
        Assert.Contains(f.LogService.List("all"), e => e.Level == LogLevel.Error && e.Message.Contains("B", StringComparison.Ordinal));
        Assert.Contains(f.StateEvents, e => e.InstanceName == "A" && e.State == RunState.Starting);
    }

    [Fact]
    public async Task ReconnectCached_Missing_Config_Removes_Cache_Without_Running()
    {
        using var f = new Fixture();
        f.Reconnect.Put("gone", """{"InstanceName":"gone","DisplayName":"gone"}""");

        await f.Runtime.ReconnectCachedAsync();

        Assert.Empty(f.Reconnect.LoadAll());
        Assert.Equal(0, f.Ffi.RunCalls);
        Assert.Equal(RunState.Stopped, f.Runtime.GetState("gone"));
        Assert.Contains(f.LogService.List("all"), e => e.Level is LogLevel.Warning or LogLevel.Error);
    }

    [Fact]
    public async Task ReconnectCached_MalformedStoredConfig_IsRemovedAndLaterEntriesContinue()
    {
        using var f = new Fixture();
        var dbPath = AppPaths.Resolve(f.TempPath).DatabasePath;
        using (var connection = new SqliteConnection($"Data Source={dbPath};Pooling=False"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO network_configs (instance_name, display_name, config_json, created_at, updated_at)
                VALUES ('A', 'A', '{broken json', '2026-01-01T00:00:00.0000000+00:00', '2026-01-01T00:00:00.0000000+00:00')
                """;
            command.ExecuteNonQuery();
        }

        f.Reconnect.Put("A", """{"InstanceName":"A","DisplayName":"A"}""");
        f.AddConfig("B");
        f.CacheConfig("B");

        await f.Runtime.ReconnectCachedAsync();

        var cache = f.Reconnect.LoadAll();
        Assert.False(cache.ContainsKey("A"));
        Assert.True(cache.ContainsKey("B"));
        Assert.Equal(RunState.Stopped, f.Runtime.GetState("A"));
        Assert.Equal(RunState.Starting, f.Runtime.GetState("B"));
        Assert.Equal(1, f.Ffi.RunCalls);
        Assert.Contains(
            f.LogService.List("all"),
            e => e.Level == LogLevel.Error && e.Message.Contains("'A'", StringComparison.Ordinal));
    }

    [Fact]
    public async Task RegisterRemote_Reconcile_UpdatesRemoteState_NoCache()
    {
        using var f = new Fixture();

        f.Runtime.RegisterRemote("remote-A", "id-1", "net-1");

        Assert.Equal(RunState.Starting, f.Runtime.GetState("remote-A"));
        Assert.Empty(f.Reconnect.LoadAll());
        f.StateEvents.Clear();

        f.Ffi.SetRunningInfo("remote-A", """{"running":true}""");
        await f.Runtime.ReconcileAsync();

        Assert.Equal(RunState.Running, f.Runtime.GetState("remote-A"));
        Assert.Empty(f.Reconnect.LoadAll());
        var change = Assert.Single(f.StateEvents);
        Assert.Equal("remote-A", change.InstanceName);
        Assert.Equal(RunState.Running, change.State);
        Assert.Null(change.StateMessage);

        f.Ffi.SetRunningInfo("remote-A", """{"running":false,"error_msg":"remote error"}""");
        await f.Runtime.ReconcileAsync();
        Assert.Equal(RunState.Error, f.Runtime.GetState("remote-A"));
        Assert.Empty(f.Reconnect.LoadAll());
    }

    [Fact]
    public async Task RegisterRemote_Does_Not_Clobber_Local_Instance()
    {
        using var f = new Fixture();
        f.AddConfig("ET-1");
        await f.Runtime.StartAsync("ET-1");
        f.Ffi.SetRunningInfo("ET-1", RunningTrueJson);
        await f.Runtime.ReconcileAsync();
        Assert.Equal(RunState.Running, f.Runtime.GetState("ET-1"));

        f.Runtime.RegisterRemote("ET-1", "id-remote", "remote-net");

        Assert.Equal(RunState.Running, f.Runtime.GetState("ET-1"));
        await f.Runtime.ReconcileAsync();
        Assert.Equal(RunState.Running, f.Runtime.GetState("ET-1"));
        Assert.True(f.Reconnect.LoadAll().ContainsKey("ET-1"));
    }

    [Fact]
    public async Task ClearRemote_RemovesAll_And_RemoveRemote_RemovesOne_Without_Touching_Local()
    {
        using var f = new Fixture();
        f.AddConfig("local");
        await f.Runtime.StartAsync("local");
        f.Runtime.RegisterRemote("remote-A", "id-A", "net-A");
        f.Runtime.RegisterRemote("remote-B", "id-B", "net-B");

        f.Runtime.RemoveRemote("remote-A");
        Assert.Equal(RunState.Stopped, f.Runtime.GetState("remote-A"));
        Assert.Equal(RunState.Starting, f.Runtime.GetState("remote-B"));
        Assert.Equal(RunState.Starting, f.Runtime.GetState("local"));

        f.Runtime.RegisterRemote("remote-C", "id-C", "net-C");
        f.Runtime.ClearRemote();

        Assert.Equal(RunState.Stopped, f.Runtime.GetState("remote-B"));
        Assert.Equal(RunState.Stopped, f.Runtime.GetState("remote-C"));
        Assert.Equal(RunState.Starting, f.Runtime.GetState("local"));
        Assert.True(f.Reconnect.LoadAll().ContainsKey("local"));

        var snapshot = await Assert.ThrowsAsync<DomainException>(() => f.Runtime.GetSnapshotAsync("remote-B"));
        Assert.Equal(ErrorCodes.NotFound, snapshot.Code);
    }

    [Fact]
    public async Task GetSnapshot_Stopped_ReturnsEmpty_And_Unknown_Throws_NotFound()
    {
        using var f = new Fixture();
        f.AddConfig("ET-1");

        var snapshot = await f.Runtime.GetSnapshotAsync("ET-1");

        Assert.Equal("ET-1", snapshot.InstanceName);
        Assert.Equal(RunState.Stopped, snapshot.State);
        Assert.Null(snapshot.StateMessage);
        Assert.Empty(snapshot.Nodes);
        Assert.Empty(snapshot.Logs);
        Assert.Equal(0, f.Ffi.CollectCalls);

        var unknown = await Assert.ThrowsAsync<DomainException>(() => f.Runtime.GetSnapshotAsync("nope"));
        Assert.Equal(ErrorCodes.NotFound, unknown.Code);
    }

    [Fact]
    public async Task GetSnapshot_UsesCollectedData_And_FiltersServerNodes_FromSettings()
    {
        using var f = new Fixture();
        f.AddConfig("ET-1");
        await f.Runtime.StartAsync("ET-1");
        f.Settings.HideServerNodes = false;
        f.Ffi.SetRunningInfo("ET-1", SnapshotInfoJson);

        // No cached info yet, so snapshot triggers one reconcile.
        var snapshot = await f.Runtime.GetSnapshotAsync("ET-1");

        Assert.Equal(1, f.Ffi.CollectCalls);
        Assert.Equal(RunState.Running, snapshot.State);
        Assert.Equal(new[] { "tcp://0.0.0.0:11010" }, snapshot.Listeners.ToArray());
        Assert.Equal(new[] { "192.168.10.0/24" }, snapshot.ProxyCidrs.ToArray());
        Assert.Equal(3, snapshot.Nodes.Count);
        Assert.Contains(snapshot.Nodes, n => n.IsLocal && n.ConnectionType == NodeConnectionType.Local);
        Assert.Contains(snapshot.Nodes, n => n.IsPublicServer && n.ConnectionType == NodeConnectionType.Server);
        Assert.Equal(5, snapshot.Logs.Count);
        Assert.True(string.CompareOrdinal(snapshot.Logs[0].Timestamp, snapshot.Logs[^1].Timestamp) < 0);
        Assert.Equal(LogLevel.Error, snapshot.Logs[^1].Level);
        Assert.Contains("ET-1", f.LogEvents);

        f.Settings.HideServerNodes = true;
        var filtered = await f.Runtime.GetSnapshotAsync("ET-1");
        Assert.Equal(1, f.Ffi.CollectCalls);
        Assert.Equal(2, filtered.Nodes.Count);
        Assert.DoesNotContain(filtered.Nodes, n => n.IsPublicServer);
        Assert.DoesNotContain(filtered.Nodes, n => n.Hostname == "server-host");
    }

    private const string ExtendedSnapshotInfoJson = """
        {
          "running": true,
          "error_msg": "",
          "my_node_info": {
            "peer_id": 1001,
            "hostname": "local-host",
            "version": "2.7.2",
            "virtual_ipv4": { "address": { "addr": 3232235777 } },
            "virtual_ipv6": { "address": { "part1": 4244635648, "part4": 1 }, "network_length": 64 },
            "stun_info": { "udp_nat_type": "FullCone", "public_ip": [ "203.0.113.5" ], "min_port": 11010, "max_port": 12000 },
            "listeners": [ { "url": "tcp://0.0.0.0:11010" } ]
          },
          "routes": [
            { "peer_id": 1001, "hostname": "local-host", "ipv4_addr": { "address": { "addr": 3232235777 } }, "proxy_cidrs": [ "192.168.10.0/24" ], "feature_flag": { "is_public_server": false } },
            {
              "peer_id": 1002,
              "hostname": "p2p-host",
              "version": "2.7.1",
              "ipv4_addr": { "address": { "addr": 3232235778 } },
              "next_hop_peer_id": 1001,
              "cost": 1,
              "path_latency": 30,
              "feature_flag": { "is_public_server": false, "need_p2p": true },
              "stun_info": { "udp_nat_type": 6, "tcp_nat_type": "PortRestricted", "public_ip": [ "198.51.100.9" ], "min_port": 40000, "max_port": 40010 }
            },
            { "peer_id": 1003, "hostname": "relay-host", "ipv4_addr": { "address": { "addr": 3232235779 } }, "path_latency": 90, "feature_flag": { "is_public_server": false } }
          ],
          "peers": [
            {
              "peer_id": 1002,
              "conns": [
                {
                  "tunnel": { "tunnel_type": "tcp", "local_addr": { "url": "tcp://10.0.0.1:11010" }, "remote_addr": { "url": "tcp://10.0.0.2:11010" } },
                  "stats": { "rx_bytes": 2048, "tx_bytes": 4096, "rx_packets": 2, "tx_packets": 4, "latency_us": 25000 },
                  "loss_rate": 0.01,
                  "fec": { "active": true, "tx_repairs": 1, "rx_repairs": 2, "recovered": 3 }
                }
              ]
            }
          ],
          "events": []
        }
        """;

    [Fact]
    public async Task GetSnapshot_Parses_Extended_Node_Connections_Stun_And_NextHop()
    {
        using var f = new Fixture();
        f.AddConfig("ET-1");
        await f.Runtime.StartAsync("ET-1");
        f.Settings.HideServerNodes = false;
        f.Ffi.SetRunningInfo("ET-1", ExtendedSnapshotInfoJson);

        var snapshot = await f.Runtime.GetSnapshotAsync("ET-1");

        Assert.Equal(new[] { "tcp://0.0.0.0:11010" }, snapshot.Listeners.ToArray());
        Assert.Equal(new[] { "192.168.10.0/24" }, snapshot.ProxyCidrs.ToArray());
        Assert.Equal(3, snapshot.Nodes.Count);

        var local = snapshot.Nodes.Single(n => n.IsLocal);
        Assert.Equal("1001", local.PeerId);
        Assert.Equal("2.7.2", local.Version);
        Assert.Equal("fd00::1", local.Ipv6);
        Assert.Equal("FullCone", local.StunInfo!.UdpNatType);

        var p2p = snapshot.Nodes.Single(n => n.PeerId == "1002");
        Assert.Equal(NodeConnectionType.P2P, p2p.ConnectionType);
        Assert.Equal(25, p2p.LatencyMs);
        Assert.Equal(30, p2p.PathLatencyMs);
        Assert.Equal(1, p2p.Cost);
        Assert.Equal("1001", p2p.NextHopPeerId);
        Assert.Equal("local-host", p2p.NextHopName);
        Assert.True(p2p.FeatureFlags.NeedP2p);
        Assert.Equal("Symmetric", p2p.StunInfo!.UdpNatType);
        Assert.Equal("PortRestricted", p2p.StunInfo.TcpNatType);
        var conn = Assert.Single(p2p.Conns);
        Assert.Equal("TCP", conn.TunnelType);
        Assert.Equal("tcp://10.0.0.1:11010", conn.LocalAddr);
        Assert.Equal(25000, conn.LatencyUs);
        Assert.Equal(0.01, conn.LossRate!.Value, 6);
        Assert.Equal(2048ul, conn.RxBytes);
        Assert.True(conn.Fec!.Active);
        Assert.Equal(3ul, conn.Fec.Recovered);

        var relay = snapshot.Nodes.Single(n => n.PeerId == "1003");
        Assert.Equal(NodeConnectionType.Relay, relay.ConnectionType);
        Assert.Empty(relay.Conns);
        Assert.Equal(90, relay.LatencyMs);
    }

    [Fact]
    public async Task Reconcile_NodeInfoChange_Without_NewEvents_Raises_SnapshotChanged()
    {
        using var f = new Fixture();
        f.AddConfig("ET-1");
        await f.Runtime.StartAsync("ET-1");
        f.Ffi.SetRunningInfo("ET-1", RunningTrueJson);
        await f.Runtime.ReconcileAsync();
        f.StateEvents.Clear();
        f.LogEvents.Clear();
        f.SnapshotEvents.Clear();

        f.Ffi.SetRunningInfo("ET-1", RunningTrueJson.Replace("host-ET-1", "host-ET-2"));
        await f.Runtime.ReconcileAsync();

        Assert.Equal(new[] { "ET-1" }, f.SnapshotEvents.ToArray());
        Assert.Empty(f.LogEvents);
        Assert.Empty(f.StateEvents);
        Assert.Equal(RunState.Running, f.Runtime.GetState("ET-1"));

        await f.Runtime.ReconcileAsync();
        Assert.Single(f.SnapshotEvents);
    }

    [Fact]
    public async Task Reconcile_NewEvents_Raises_LogsChanged_Only_When_Buffer_Changes()
    {
        using var f = new Fixture();
        f.AddConfig("ET-1");
        await f.Runtime.StartAsync("ET-1");
        f.Ffi.SetRunningInfo("ET-1", SnapshotInfoJson);

        await f.Runtime.ReconcileAsync();
        await f.Runtime.ReconcileAsync();

        Assert.Equal(new[] { "ET-1" }, f.LogEvents.ToArray());

        var snapshot = await f.Runtime.GetSnapshotAsync("ET-1");
        Assert.Equal(5, snapshot.Logs.Count);
    }

    [Fact]
    public async Task ExportLogs_WritesTextFile_With_Chronological_Lines()
    {
        using var f = new Fixture();
        f.AddConfig("ET-1");
        await f.Runtime.StartAsync("ET-1");
        f.Ffi.SetRunningInfo("ET-1", SnapshotInfoJson);
        await f.Runtime.ReconcileAsync();
        var path = Path.Combine(f.TempPath, "logs", "ET-1.log");

        var result = await f.Runtime.ExportLogsAsync("ET-1", path);

        Assert.Equal(path, result);
        Assert.True(File.Exists(path));
        var text = File.ReadAllText(path);
        Assert.Contains("tun0", text);
        Assert.Contains("[ERROR]", text);
        Assert.Contains("connection refused", text);
        var tunIndex = text.IndexOf("tun0", StringComparison.Ordinal);
        var errorIndex = text.IndexOf("connection refused", StringComparison.Ordinal);
        Assert.True(tunIndex >= 0 && errorIndex > tunIndex);
        Assert.Equal(5, text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length);

        var missing = await Assert.ThrowsAsync<DomainException>(() => f.Runtime.ExportLogsAsync("nope", path));
        Assert.Equal(ErrorCodes.NotFound, missing.Code);
    }

    [Fact]
    public async Task Monitor_Reconciles_Background_And_Stops_Cleanly()
    {
        using var f = new Fixture();
        f.AddConfig("ET-1");
        await f.Runtime.StartAsync("ET-1");
        f.Ffi.SetRunningInfo("ET-1", RunningTrueJson);

        f.Runtime.StartMonitor(TimeSpan.FromMilliseconds(10));
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (f.Runtime.GetState("ET-1") != RunState.Running && DateTime.UtcNow < deadline)
        {
            await Task.Delay(10);
        }

        await f.Runtime.StopMonitorAsync();
        Assert.Equal(RunState.Running, f.Runtime.GetState("ET-1"));
        var calls = f.Ffi.CollectCalls;
        await Task.Delay(50);
        Assert.Equal(calls, f.Ffi.CollectCalls);
        await f.Runtime.StopMonitorAsync();
    }
}
