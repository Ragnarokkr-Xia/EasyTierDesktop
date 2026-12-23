using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using EasyTierDesktop.Backend;
using EasyTierDesktop.Backend.Domain;
using EasyTierDesktop.Backend.Interop;
using EasyTierDesktop.Backend.Ipc;
using EasyTierDesktop.Backend.Services;
using EasyTierDesktop.Backend.Storage;
using EasyTierDesktop.Contracts.Dto;
using EasyTierDesktop.Contracts.Protocol;
using WireProtocol = EasyTierDesktop.Contracts.Protocol.Protocol;
using EasyTierDesktop.Tests.Fakes;
using EasyTierDesktop.Tests.Storage;
using Microsoft.Data.Sqlite;
using Xunit;
using Xunit.Sdk;

namespace EasyTierDesktop.Tests.Ipc;

public class CommandRouterTests
{
    private const string RunningTrueJson = """{"running":true,"error_msg":"","my_node_info":{"peer_id":1001,"hostname":"host-ET-1","virtual_ipv4":{"address":{"addr":3232235777}},"listeners":[]},"routes":[{"peer_id":1001,"hostname":"host-ET-1","ipv4_addr":{"address":{"addr":3232235777}},"path_latency":0,"feature_flag":{"is_public_server":false}}],"peers":[],"events":[]}""";
    private const string RunningErrorJson = """{"running":true,"error_msg":"TUN permission denied"}""";

    private sealed class RecordingPublisher : IEventPublisher
    {
        public ConcurrentQueue<(string Topic, JsonElement Payload)> Events { get; } = new();

        public void Publish(string topic, object payload)
        {
            var element = payload is JsonElement json
                ? json.Clone()
                : JsonSerializer.SerializeToElement(payload, payload?.GetType() ?? typeof(object), ProtocolJson.Options);
            Events.Enqueue((topic, element));
        }

        public IReadOnlyList<(string Topic, JsonElement Payload)> Snapshot() => Events.ToList();
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly TempDirectory _temp = new();
        private readonly List<ConfigServerService> _services = new();

        public AppPaths Paths { get; }
        public AppDatabase Db { get; }
        public ConfigRepository Configs { get; }
        public ReconnectCacheRepository Reconnect { get; }
        public LogRepository LogRepo { get; }
        public SettingsService SettingsService { get; }
        public LogService LogService { get; }
        public FakeFfiRuntime Ffi { get; } = new();
        public RuntimeService Runtime { get; }
        public ConfigServerService ConfigServer { get; }
        public ConfigService ConfigService { get; }
        public RecordingPublisher Publisher { get; } = new();
        public CommandRouter Router { get; }
        public string TempPath => _temp.Path;

        public Fixture(string backendVersion = "1.2.3-test", Action? requestShutdown = null)
        {
            Paths = AppPaths.Resolve(_temp.Path) with
            {
                SocketPath = Path.Combine(_temp.Path, "backend.sock"),
            };
            Db = new AppDatabase(Paths.DatabasePath);
            Configs = new ConfigRepository(Db);
            Reconnect = new ReconnectCacheRepository(Db);
            LogRepo = new LogRepository(Db);
            SettingsService = new SettingsService(Paths.SettingsPath);
            SettingsService.Save(new AppSettings());
            LogService = new LogService(LogRepo, () => SettingsService.Load());
            Runtime = new RuntimeService(Ffi, Configs, Reconnect, LogService, () => SettingsService.Load());
            ConfigServer = new ConfigServerService(Ffi, SettingsService, Runtime, LogService, TimeSpan.FromMilliseconds(5));
            _services.Add(ConfigServer);
            ConfigService = new ConfigService(Configs, Reconnect);
            Router = new CommandRouter(
                Configs,
                ConfigService,
                Runtime,
                ConfigServer,
                LogService,
                SettingsService,
                Ffi,
                Publisher,
                Paths.SocketPath,
                backendVersion,
                privileged: true,
                requestShutdown: requestShutdown);
        }

        public async Task RegisterRemoteAsync(string name, string runningJson)
        {
            SettingsService.Save(new AppSettings
            {
                ConfigServer = new ConfigServerSettings
                {
                    Url = "udp://127.0.0.1:22020/secret-token",
                    Hostname = "host",
                    MachineId = "machine-id",
                    AutoConnect = false,
                },
            });
            await ConfigServer.InitializeAsync();
            await ConfigServer.ConnectAsync();
            Ffi.SetRunningInfo(name, runningJson);
            Ffi.EmitConfigServerEvent(new ConfigServerEvent(
                "run_network_instance",
                true,
                "id-" + name,
                name,
                "net-" + name,
                null));
            await WaitUntilAsync(() => ConfigServer.ContainsRemote(name), "remote registration");
            await WaitUntilAsync(() => Runtime.GetState(name) == RunState.Running, "remote running state");
        }

        public async Task WaitUntilAsync(Func<bool> condition, string description, int timeoutMs = 3000)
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

        public async Task<ConfigServerStatus> WaitForStatusAsync(
            Func<ConfigServerStatus, bool> predicate,
            string description,
            int timeoutMs = 3000)
        {
            var deadline = Environment.TickCount64 + timeoutMs;
            while (true)
            {
                var status = await ConfigServer.GetStatusAsync();
                if (predicate(status))
                {
                    return status;
                }

                if (Environment.TickCount64 >= deadline)
                {
                    throw new XunitException($"Timed out waiting for {description}");
                }

                await Task.Delay(10);
            }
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

            try
            {
                await Ffi.DisposeAsync();
            }
            catch
            {
                // Fixture cleanup is best effort.
            }

            _temp.Dispose();
        }
    }

    private static RequestEnvelope Request(string op, object? payload = null, long id = 1)
    {
        return new RequestEnvelope
        {
            Kind = "req",
            Id = id,
            Op = op,
            Payload = payload switch
            {
                null => ProtocolJson.EmptyObject,
                JsonElement element => element,
                _ => ProtocolJson.ToElement(payload),
            },
        };
    }

    private static T Payload<T>(ResponseEnvelope response)
    {
        Assert.True(response.Ok, response.Error?.Message);
        Assert.NotNull(response.Payload);
        return ProtocolJson.FromElement<T>(response.Payload!.Value)!;
    }

    private static void AssertError(ResponseEnvelope response, string expectedCode, long expectedId)
    {
        Assert.Equal("res", response.Kind);
        Assert.Equal(expectedId, response.Id);
        Assert.False(response.Ok);
        Assert.NotNull(response.Error);
        Assert.Equal(expectedCode, response.Error!.Code);
    }

    private static void InsertRawConfig(string databasePath, string instanceName, string displayName, string configJson)
    {
        using var connection = new SqliteConnection($"Data Source={databasePath};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT OR REPLACE INTO network_configs (instance_name, display_name, config_json, created_at, updated_at)
            VALUES ($name, $displayName, $json, $now, $now)
            """;
        command.Parameters.AddWithValue("$name", instanceName);
        command.Parameters.AddWithValue("$displayName", displayName);
        command.Parameters.AddWithValue("$json", configJson);
        command.Parameters.AddWithValue("$now", "2026-01-01T00:00:00.0000000+00:00");
        command.ExecuteNonQuery();
    }

    [Fact]
    public async Task SystemHello_ReturnsVersions_And_FfiFlags()
    {
        await using var f = new Fixture("9.9.9-test");
        var response = await f.Router.HandleAsync(Request(
            Operations.SystemHello,
            new HelloRequest { Protocol = 1, Client = "app", Version = "0.1.0" },
            5));

        Assert.Equal("res", response.Kind);
        Assert.Equal(5, response.Id);
        var info = Payload<SystemInfo>(response);
        Assert.Equal("9.9.9-test", info.BackendVersion);
        Assert.Equal(WireProtocol.ProtocolVersion, info.Protocol);
        Assert.Equal("2.7.2-fake", info.FfiVersion);
        Assert.True(info.FfiLoaded);
        Assert.True(info.Privileged);
        Assert.Equal(f.Paths.SocketPath, info.SocketPath);

        f.Ffi.IsAvailable = false;
        var unavailable = await f.Router.HandleAsync(Request(
            Operations.SystemHello,
            new HelloRequest { Protocol = 1, Client = "app", Version = "0.1.0" },
            6));
        var info2 = Payload<SystemInfo>(unavailable);
        Assert.False(info2.FfiLoaded);

        var mismatch = await f.Router.HandleAsync(Request(
            Operations.SystemHello,
            new HelloRequest { Protocol = 2, Client = "app", Version = "0.1.0" },
            7));
        AssertError(mismatch, ErrorCodes.ProtocolMismatch, 7);

        var missingPayload = await f.Router.HandleAsync(Request(Operations.SystemHello, null, 8));
        AssertError(missingPayload, ErrorCodes.ProtocolMismatch, 8);

        var malformedPayload = await f.Router.HandleAsync(Request(
            Operations.SystemHello,
            JsonSerializer.SerializeToElement(new { protocol = "1" }),
            9));
        AssertError(malformedPayload, ErrorCodes.ProtocolMismatch, 9);
    }

    [Fact]
    public async Task SystemStop_InvokesShutdownCallback_AndReturnsOk()
    {
        var stopCalls = 0;
        await using var f = new Fixture(requestShutdown: () => stopCalls++);

        var response = await f.Router.HandleAsync(Request(Operations.SystemStop, null, 42));

        Assert.True(response.Ok, response.Error?.Message);
        Assert.Equal(42, response.Id);
        Assert.True(Payload<OkResult>(response).Ok);
        Assert.Equal(1, stopCalls);
        Assert.Contains(
            f.LogService.List("all"),
            entry => entry.Message.Contains("stop requested", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task SystemStop_WithoutShutdownCallback_ReturnsInternalError()
    {
        await using var f = new Fixture();

        var response = await f.Router.HandleAsync(Request(Operations.SystemStop, null, 43));

        AssertError(response, ErrorCodes.InternalError, 43);
    }

    [Fact]
    public async Task RequestValidation_UnknownOperation_And_MalformedPayload()
    {
        await using var f = new Fixture();

        var unknown = await f.Router.HandleAsync(Request("favorite.list", null, 20));
        AssertError(unknown, ErrorCodes.BadRequest, 20);

        var wrongKind = new RequestEnvelope
        {
            Kind = "evt",
            Id = 21,
            Op = Operations.SettingsGet,
            Payload = ProtocolJson.EmptyObject,
        };
        AssertError(await f.Router.HandleAsync(wrongKind), ErrorCodes.BadRequest, 21);

        var malformed = await f.Router.HandleAsync(Request(Operations.ConfigGet, ProtocolJson.ToElement("not-an-object"), 22));
        AssertError(malformed, ErrorCodes.ValidationFailed, 22);
    }

    [Fact]
    public async Task ConfigCrud_RoundTrip()
    {
        await using var f = new Fixture();

        var createZh = await f.Router.HandleAsync(Request(
            Operations.ConfigCreate,
            new ConfigCreateRequest { Locale = "zh-CN" },
            10));
        Assert.Equal("res", createZh.Kind);
        var zhName = Payload<InstanceNameResult>(createZh).InstanceName;
        Assert.NotEmpty(zhName);
        Assert.Equal("新配置 1", f.Configs.Get(zhName)!.DisplayName);

        var createEn = await f.Router.HandleAsync(Request(
            Operations.ConfigCreate,
            new ConfigCreateRequest { Locale = "en" },
            11));
        var enName = Payload<InstanceNameResult>(createEn).InstanceName;
        Assert.Equal("New Configuration 1", f.Configs.Get(enName)!.DisplayName);

        var createZhTw = await f.Router.HandleAsync(Request(
            Operations.ConfigCreate,
            new ConfigCreateRequest { Locale = "zh-TW" },
            12));
        var zhTwName = Payload<InstanceNameResult>(createZhTw).InstanceName;
        Assert.Equal("新配置 2", f.Configs.Get(zhTwName)!.DisplayName);
        Assert.NotEqual(zhName, zhTwName);

        var listRes = await f.Router.HandleAsync(Request(Operations.ConfigList, null, 13));
        var list = Payload<ConfigListResult>(listRes);
        Assert.Equal(3, list.Local.Count);
        Assert.All(list.Local, summary => Assert.Equal(ConfigSource.Local, summary.Source));
        Assert.All(list.Local, summary => Assert.Equal(RunState.Stopped, summary.State));

        var getRes = await f.Router.HandleAsync(Request(
            Operations.ConfigGet,
            new ConfigFileRequest { InstanceName = zhName },
            14));
        var config = Payload<NetworkConfig>(getRes);
        Assert.Equal(zhName, config.InstanceName);
        Assert.Equal("新配置 1", config.DisplayName);

        config.Hostname = null!;
        config.NetworkName = "crud-net";
        config.NetworkSecret = null!;
        config.Servers = new List<ServerPeer>
        {
            null!,
            new ServerPeer { Uri = null!, PublicKey = null! },
        };
        config.ListenAddresses = null!;
        config.ProxyNetworks = new List<ProxyNetwork>
        {
            null!,
            new ProxyNetwork { Cidr = "10.20.0.0/24", MappedCidr = null, Allow = null! },
        };
        config.CustomRoutes = new List<string> { null!, "10.30.0.0/16" };
        config.ExitNodes = null!;
        config.ForeignNetworkWhitelist = null!;

        var saveRes = await f.Router.HandleAsync(Request(
            Operations.ConfigSave,
            new ConfigSaveRequest { Config = config },
            15));
        Assert.True(saveRes.Ok, saveRes.Error?.Message);
        Assert.Equal("res", saveRes.Kind);

        var saved = Payload<NetworkConfig>(await f.Router.HandleAsync(Request(
            Operations.ConfigGet,
            new ConfigFileRequest { InstanceName = zhName },
            16)));
        Assert.Equal(zhName, saved.InstanceName);
        Assert.Equal("新配置 1", saved.DisplayName);
        Assert.Equal("", saved.Hostname);
        Assert.Equal("crud-net", saved.NetworkName);
        Assert.Equal("", saved.NetworkSecret);
        Assert.Equal("aes-gcm", saved.EncryptionAlgorithm);
        Assert.Equal("tcp", saved.DefaultProtocol);
        Assert.True(saved.Dhcp);
        Assert.True(saved.EnableEncryption);
        Assert.Equal(1380, saved.Mtu);
        var peer = Assert.Single(saved.Servers);
        Assert.Equal("", peer.Uri);
        Assert.Null(peer.PublicKey);
        Assert.Empty(saved.ListenAddresses);
        var proxy = Assert.Single(saved.ProxyNetworks);
        Assert.Equal("10.20.0.0/24", proxy.Cidr);
        Assert.Null(proxy.MappedCidr);
        Assert.Equal(new[] { "tcp", "udp", "icmp" }, proxy.Allow);
        Assert.Equal(new[] { "", "10.30.0.0/16" }, saved.CustomRoutes);
        Assert.Empty(saved.ExitNodes);
        Assert.Empty(saved.ForeignNetworkWhitelist);

        var invalidConfig = Payload<NetworkConfig>(await f.Router.HandleAsync(Request(
            Operations.ConfigGet,
            new ConfigFileRequest { InstanceName = zhName },
            17)));
        invalidConfig.Hostname = "must-not-persist";
        invalidConfig.ProxyNetworks = new List<ProxyNetwork>
        {
            new ProxyNetwork { Cidr = "", Allow = new List<string> { "tcp" } },
        };
        var failedSave = await f.Router.HandleAsync(Request(
            Operations.ConfigSave,
            new ConfigSaveRequest { Config = invalidConfig },
            18));
        AssertError(failedSave, ErrorCodes.ValidationFailed, 18);
        var afterFailedSave = Payload<NetworkConfig>(await f.Router.HandleAsync(Request(
            Operations.ConfigGet,
            new ConfigFileRequest { InstanceName = zhName },
            19)));
        Assert.Equal("", afterFailedSave.Hostname);
        Assert.Equal("10.20.0.0/24", Assert.Single(afterFailedSave.ProxyNetworks).Cidr);

        var missingSave = await f.Router.HandleAsync(Request(
            Operations.ConfigSave,
            new ConfigSaveRequest
            {
                Config = new NetworkConfig { InstanceName = "ET-missing", DisplayName = "Missing" },
            },
            20));
        AssertError(missingSave, ErrorCodes.NotFound, 20);

        var emptySave = await f.Router.HandleAsync(Request(
            Operations.ConfigSave,
            new ConfigSaveRequest { Config = new NetworkConfig { InstanceName = "", DisplayName = "x" } },
            21));
        AssertError(emptySave, ErrorCodes.ValidationFailed, 21);

        var renameRes = await f.Router.HandleAsync(Request(
            Operations.ConfigRename,
            new ConfigRenameRequest { InstanceName = zhName, DisplayName = "我的配置" },
            22));
        Assert.True(renameRes.Ok, renameRes.Error?.Message);
        Assert.Equal("我的配置", Payload<NetworkConfig>(await f.Router.HandleAsync(Request(
            Operations.ConfigGet,
            new ConfigFileRequest { InstanceName = zhName },
            23))).DisplayName);

        var emptyRename = await f.Router.HandleAsync(Request(
            Operations.ConfigRename,
            new ConfigRenameRequest { InstanceName = zhName, DisplayName = "  " },
            24));
        AssertError(emptyRename, ErrorCodes.ValidationFailed, 24);

        var missingRename = await f.Router.HandleAsync(Request(
            Operations.ConfigRename,
            new ConfigRenameRequest { InstanceName = "ET-missing", DisplayName = "x" },
            25));
        AssertError(missingRename, ErrorCodes.NotFound, 25);

        var exportPathWithoutExtension = Path.Combine(f.TempPath, "exports", "without-ext");
        var exportRes = await f.Router.HandleAsync(Request(
            Operations.ConfigExportFile,
            new ConfigFileRequest { InstanceName = zhName, Path = exportPathWithoutExtension },
            26));
        var exportedPath = Payload<PathResult>(exportRes).Path;
        Assert.Equal(exportPathWithoutExtension + ".toml", exportedPath);
        Assert.True(File.Exists(exportedPath));
        var toml = await File.ReadAllTextAsync(exportedPath);
        Assert.DoesNotContain("instance_name", toml, StringComparison.Ordinal);
        var parsedToml = NetworkConfigToml.Read(toml, "x", "y");
        Assert.Equal("crud-net", parsedToml.NetworkName);
        Assert.Equal("10.20.0.0/24", Assert.Single(parsedToml.ProxyNetworks).Cidr);

        var explicitPath = Path.Combine(f.TempPath, "exports", "explicit.toml");
        var exportExplicit = await f.Router.HandleAsync(Request(
            Operations.ConfigExportFile,
            new ConfigFileRequest { InstanceName = zhName, Path = explicitPath },
            27));
        Assert.Equal(explicitPath, Payload<PathResult>(exportExplicit).Path);

        var missingExport = await f.Router.HandleAsync(Request(
            Operations.ConfigExportFile,
            new ConfigFileRequest { InstanceName = "ET-missing", Path = explicitPath },
            28));
        AssertError(missingExport, ErrorCodes.NotFound, 28);

        var emptyExportPath = await f.Router.HandleAsync(Request(
            Operations.ConfigExportFile,
            new ConfigFileRequest { InstanceName = zhName, Path = " " },
            29));
        AssertError(emptyExportPath, ErrorCodes.ValidationFailed, 29);

        var importRes = await f.Router.HandleAsync(Request(
            Operations.ConfigImportFile,
            new ConfigImportFileRequest { Path = exportedPath },
            30));
        var imported = Payload<InstanceNameResult>(importRes);
        Assert.NotEqual(zhName, imported.InstanceName);
        Assert.NotEqual(enName, imported.InstanceName);
        var importedConfig = Payload<NetworkConfig>(await f.Router.HandleAsync(Request(
            Operations.ConfigGet,
            new ConfigFileRequest { InstanceName = imported.InstanceName },
            31)));
        Assert.Equal("New Configuration 2", importedConfig.DisplayName);
        Assert.Equal("crud-net", importedConfig.NetworkName);

        var badTomlPath = Path.Combine(f.TempPath, "bad.toml");
        await File.WriteAllTextAsync(badTomlPath, "network_identity = [");
        var badTomlImport = await f.Router.HandleAsync(Request(
            Operations.ConfigImportFile,
            new ConfigImportFileRequest { Path = badTomlPath },
            32));
        AssertError(badTomlImport, ErrorCodes.ValidationFailed, 32);

        var invalidConfigPath = Path.Combine(f.TempPath, "invalid-fields.toml");
        await File.WriteAllTextAsync(invalidConfigPath, "[[proxy_network]]\ncidr = \"\"\n");
        var invalidImport = await f.Router.HandleAsync(Request(
            Operations.ConfigImportFile,
            new ConfigImportFileRequest { Path = invalidConfigPath },
            33));
        AssertError(invalidImport, ErrorCodes.ValidationFailed, 33);

        var missingImport = await f.Router.HandleAsync(Request(
            Operations.ConfigImportFile,
            new ConfigImportFileRequest { Path = Path.Combine(f.TempPath, "does-not-exist.toml") },
            34));
        AssertError(missingImport, ErrorCodes.IoError, 34);

        var emptyImport = await f.Router.HandleAsync(Request(
            Operations.ConfigImportFile,
            new ConfigImportFileRequest { Path = "" },
            35));
        AssertError(emptyImport, ErrorCodes.ValidationFailed, 35);

        var resetRes = await f.Router.HandleAsync(Request(
            Operations.ConfigReset,
            new ConfigFileRequest { InstanceName = zhName },
            36));
        var reset = Payload<NetworkConfig>(resetRes);
        Assert.Equal(zhName, reset.InstanceName);
        Assert.Equal("我的配置", reset.DisplayName);
        Assert.Equal("", reset.Hostname);
        Assert.Equal("", reset.NetworkName);
        Assert.Equal("", reset.NetworkSecret);
        Assert.True(reset.Dhcp);
        Assert.True(reset.EnableEncryption);
        Assert.Equal("aes-gcm", reset.EncryptionAlgorithm);
        Assert.Equal("tcp", reset.DefaultProtocol);
        Assert.Equal(1380, reset.Mtu);
        Assert.Empty(reset.Servers);
        Assert.Empty(reset.ListenAddresses);
        Assert.Empty(reset.ProxyNetworks);
        Assert.Empty(reset.CustomRoutes);
        Assert.Empty(reset.ExitNodes);
        Assert.Empty(reset.ForeignNetworkWhitelist);
        var resetStored = Payload<NetworkConfig>(await f.Router.HandleAsync(Request(
            Operations.ConfigGet,
            new ConfigFileRequest { InstanceName = zhName },
            37)));
        Assert.Equal("", resetStored.NetworkName);
        Assert.Equal("我的配置", resetStored.DisplayName);

        var missingReset = await f.Router.HandleAsync(Request(
            Operations.ConfigReset,
            new ConfigFileRequest { InstanceName = "ET-missing" },
            38));
        AssertError(missingReset, ErrorCodes.NotFound, 38);

        var deleteRes = await f.Router.HandleAsync(Request(
            Operations.ConfigDelete,
            new ConfigFileRequest { InstanceName = imported.InstanceName },
            39));
        Assert.True(deleteRes.Ok, deleteRes.Error?.Message);
        var afterDelete = await f.Router.HandleAsync(Request(
            Operations.ConfigGet,
            new ConfigFileRequest { InstanceName = imported.InstanceName },
            40));
        AssertError(afterDelete, ErrorCodes.NotFound, 40);

        var deleteAgain = await f.Router.HandleAsync(Request(
            Operations.ConfigDelete,
            new ConfigFileRequest { InstanceName = imported.InstanceName },
            41));
        AssertError(deleteAgain, ErrorCodes.NotFound, 41);

        var events = f.Publisher.Snapshot();
        Assert.Equal(8, events.Count);
        Assert.All(events, evt =>
        {
            Assert.Equal(EventTopics.ConfigListChanged, evt.Topic);
            Assert.Equal(JsonValueKind.Object, evt.Payload.ValueKind);
            Assert.Empty(evt.Payload.EnumerateObject());
        });
    }

    [Fact]
    public async Task RemoteInstance_AllLocalOps_Return_ReadonlyInstance()
    {
        await using var f = new Fixture();
        await f.RegisterRemoteAsync("remote-net", RunningTrueJson);

        var get = await f.Router.HandleAsync(Request(
            Operations.ConfigGet,
            new ConfigFileRequest { InstanceName = "remote-net" },
            100));
        AssertError(get, ErrorCodes.ReadonlyInstance, 100);

        var save = await f.Router.HandleAsync(Request(
            Operations.ConfigSave,
            new ConfigSaveRequest
            {
                Config = new NetworkConfig { InstanceName = "remote-net", DisplayName = "Remote" },
            },
            101));
        AssertError(save, ErrorCodes.ReadonlyInstance, 101);
        Assert.Null(f.Configs.Get("remote-net"));

        var rename = await f.Router.HandleAsync(Request(
            Operations.ConfigRename,
            new ConfigRenameRequest { InstanceName = "remote-net", DisplayName = "Renamed" },
            102));
        AssertError(rename, ErrorCodes.ReadonlyInstance, 102);

        var delete = await f.Router.HandleAsync(Request(
            Operations.ConfigDelete,
            new ConfigFileRequest { InstanceName = "remote-net" },
            103));
        AssertError(delete, ErrorCodes.ReadonlyInstance, 103);

        var reset = await f.Router.HandleAsync(Request(
            Operations.ConfigReset,
            new ConfigFileRequest { InstanceName = "remote-net" },
            104));
        AssertError(reset, ErrorCodes.ReadonlyInstance, 104);

        var export = await f.Router.HandleAsync(Request(
            Operations.ConfigExportFile,
            new ConfigFileRequest
            {
                InstanceName = "remote-net",
                Path = Path.Combine(f.TempPath, "remote.toml"),
            },
            105));
        AssertError(export, ErrorCodes.ReadonlyInstance, 105);

        var start = await f.Router.HandleAsync(Request(
            Operations.NetworkStart,
            new ConfigFileRequest { InstanceName = "remote-net" },
            106));
        AssertError(start, ErrorCodes.ReadonlyInstance, 106);

        var stop = await f.Router.HandleAsync(Request(
            Operations.NetworkStop,
            new ConfigFileRequest { InstanceName = "remote-net" },
            107));
        AssertError(stop, ErrorCodes.ReadonlyInstance, 107);

        Assert.Equal(0, f.Ffi.RunCalls);
        Assert.Equal(0, f.Ffi.DeleteCalls);
        Assert.True(f.ConfigServer.ContainsRemote("remote-net"));
    }

    [Fact]
    public async Task List_IncludesLocalAndRemote_WithStates()
    {
        await using var f = new Fixture();
        var localName = Payload<InstanceNameResult>(await f.Router.HandleAsync(Request(
            Operations.ConfigCreate,
            new ConfigCreateRequest { Locale = "en" },
            200))).InstanceName;
        var stoppedName = Payload<InstanceNameResult>(await f.Router.HandleAsync(Request(
            Operations.ConfigCreate,
            new ConfigCreateRequest { Locale = "en" },
            201))).InstanceName;

        var startRes = await f.Router.HandleAsync(Request(
            Operations.NetworkStart,
            new ConfigFileRequest { InstanceName = localName },
            202));
        Assert.True(startRes.Ok, startRes.Error?.Message);
        Assert.Equal(RunState.Starting, Payload<InstanceStateResult>(startRes).State);
        f.Ffi.SetRunningInfo(localName, RunningTrueJson);
        await f.Runtime.ReconcileAsync();

        await f.RegisterRemoteAsync("remote-net", RunningTrueJson);

        var list = Payload<ConfigListResult>(await f.Router.HandleAsync(Request(
            Operations.ConfigList,
            null,
            203)));
        Assert.Equal(2, list.Local.Count);

        var localSummary = Assert.Single(list.Local, item => item.InstanceName == localName);
        Assert.Equal("New Configuration 1", localSummary.DisplayName);
        Assert.Equal(ConfigSource.Local, localSummary.Source);
        Assert.Equal(RunState.Running, localSummary.State);
        Assert.Null(localSummary.StateMessage);

        var stoppedSummary = Assert.Single(list.Local, item => item.InstanceName == stoppedName);
        Assert.Equal("New Configuration 2", stoppedSummary.DisplayName);
        Assert.Equal(ConfigSource.Local, stoppedSummary.Source);
        Assert.Equal(RunState.Stopped, stoppedSummary.State);

        var remoteSummary = Assert.Single(list.Remote);
        Assert.Equal("remote-net", remoteSummary.InstanceName);
        Assert.Equal("id-remote-net", remoteSummary.InstanceId);
        Assert.Equal("net-remote-net", remoteSummary.NetworkName);
        Assert.Equal(RunState.Running, remoteSummary.State);
        Assert.Null(remoteSummary.StateMessage);
    }

    [Fact]
    public async Task RuntimeSnapshot_And_LogsEndpoints()
    {
        await using var f = new Fixture();
        var name = Payload<InstanceNameResult>(await f.Router.HandleAsync(Request(
            Operations.ConfigCreate,
            new ConfigCreateRequest { Locale = "zh-CN" },
            300))).InstanceName;

        var stoppedSnapshot = Payload<RuntimeSnapshot>(await f.Router.HandleAsync(Request(
            Operations.RuntimeSnapshot,
            new ConfigFileRequest { InstanceName = name },
            301)));
        Assert.Equal(name, stoppedSnapshot.InstanceName);
        Assert.Equal(RunState.Stopped, stoppedSnapshot.State);
        Assert.Null(stoppedSnapshot.StateMessage);
        Assert.Empty(stoppedSnapshot.Nodes);
        Assert.Empty(stoppedSnapshot.Logs);

        var startRes = await f.Router.HandleAsync(Request(
            Operations.NetworkStart,
            new ConfigFileRequest { InstanceName = name },
            302));
        Assert.True(startRes.Ok, startRes.Error?.Message);
        Assert.Equal(RunState.Starting, Payload<InstanceStateResult>(startRes).State);

        f.Ffi.SetRunningInfo(name, RunningTrueJson);
        await f.Runtime.ReconcileAsync();

        var snapshot = Payload<RuntimeSnapshot>(await f.Router.HandleAsync(Request(
            Operations.RuntimeSnapshot,
            new ConfigFileRequest { InstanceName = name },
            303)));
        Assert.Equal(name, snapshot.InstanceName);
        Assert.Equal(RunState.Running, snapshot.State);
        Assert.Null(snapshot.StateMessage);
        var node = Assert.Single(snapshot.Nodes);
        Assert.Equal("host-ET-1", node.Hostname);
        Assert.True(node.IsLocal);

        var logPath = Path.Combine(f.TempPath, "exports", "runtime.log");
        var exportRes = await f.Router.HandleAsync(Request(
            Operations.RuntimeExportLogs,
            new ConfigFileRequest { InstanceName = name, Path = logPath },
            304));
        Assert.True(exportRes.Ok, exportRes.Error?.Message);
        Assert.Equal(logPath, Payload<PathResult>(exportRes).Path);
        Assert.True(File.Exists(logPath));

        var unknownSnapshot = await f.Router.HandleAsync(Request(
            Operations.RuntimeSnapshot,
            new ConfigFileRequest { InstanceName = "ET-missing" },
            305));
        AssertError(unknownSnapshot, ErrorCodes.NotFound, 305);

        var unknownExport = await f.Router.HandleAsync(Request(
            Operations.RuntimeExportLogs,
            new ConfigFileRequest { InstanceName = "ET-missing", Path = logPath },
            306));
        AssertError(unknownExport, ErrorCodes.NotFound, 306);

        var stopRes = await f.Router.HandleAsync(Request(
            Operations.NetworkStop,
            new ConfigFileRequest { InstanceName = name },
            307));
        Assert.True(stopRes.Ok, stopRes.Error?.Message);
        Assert.Equal(RunState.Stopped, Payload<InstanceStateResult>(stopRes).State);
        Assert.Equal(RunState.Stopped, f.Runtime.GetState(name));
        Assert.Contains(name, f.Ffi.DeletedNames);

        var stopAgain = await f.Router.HandleAsync(Request(
            Operations.NetworkStop,
            new ConfigFileRequest { InstanceName = name },
            308));
        AssertError(stopAgain, ErrorCodes.NotRunning, 308);

        await f.RegisterRemoteAsync("remote-snap", RunningTrueJson);
        var remoteSnapshot = Payload<RuntimeSnapshot>(await f.Router.HandleAsync(Request(
            Operations.RuntimeSnapshot,
            new ConfigFileRequest { InstanceName = "remote-snap" },
            309)));
        Assert.Equal("remote-snap", remoteSnapshot.InstanceName);
        Assert.Equal(RunState.Running, remoteSnapshot.State);
        Assert.Single(remoteSnapshot.Nodes);

        var remoteLogPath = Path.Combine(f.TempPath, "exports", "remote-runtime.log");
        var remoteExport = await f.Router.HandleAsync(Request(
            Operations.RuntimeExportLogs,
            new ConfigFileRequest { InstanceName = "remote-snap", Path = remoteLogPath },
            310));
        Assert.True(remoteExport.Ok, remoteExport.Error?.Message);
        Assert.Equal(remoteLogPath, Payload<PathResult>(remoteExport).Path);
        Assert.True(File.Exists(remoteLogPath));
    }

    [Fact]
    public async Task LogList_FiltersAndClear()
    {
        await using var f = new Fixture();
        f.LogService.Info("test", "info-1");
        f.LogService.Warning("test", "warn-1");
        f.LogService.Error("test", "error-1");
        f.LogService.Info("test", "info-2");

        var all = Payload<List<AppLogEntry>>(await f.Router.HandleAsync(Request(
            Operations.LogList,
            new LogListRequest(),
            400)));
        Assert.Equal(4, all.Count);
        Assert.Equal(new[] { "info-1", "warn-1", "error-1", "info-2" }, all.Select(e => e.Message).ToArray());

        var warnings = Payload<List<AppLogEntry>>(await f.Router.HandleAsync(Request(
            Operations.LogList,
            new LogListRequest { Level = "warning" },
            401)));
        Assert.Equal("warn-1", Assert.Single(warnings).Message);

        var errors = Payload<List<AppLogEntry>>(await f.Router.HandleAsync(Request(
            Operations.LogList,
            new LogListRequest { Level = "error" },
            402)));
        Assert.Equal("error-1", Assert.Single(errors).Message);

        var limited = Payload<List<AppLogEntry>>(await f.Router.HandleAsync(Request(
            Operations.LogList,
            new LogListRequest { Level = "all", Limit = 2 },
            403)));
        Assert.Equal(new[] { "error-1", "info-2" }, limited.Select(e => e.Message).ToArray());

        var zeroLimit = Payload<List<AppLogEntry>>(await f.Router.HandleAsync(Request(
            Operations.LogList,
            new LogListRequest { Level = "all", Limit = 0 },
            404)));
        Assert.Empty(zeroLimit);

        var negativeLimit = Payload<List<AppLogEntry>>(await f.Router.HandleAsync(Request(
            Operations.LogList,
            new LogListRequest { Level = "all", Limit = -3 },
            405)));
        Assert.Empty(negativeLimit);

        var invalidLevel = await f.Router.HandleAsync(Request(
            Operations.LogList,
            new LogListRequest { Level = "verbose" },
            406));
        AssertError(invalidLevel, ErrorCodes.ValidationFailed, 406);

        var clearRes = await f.Router.HandleAsync(Request(Operations.LogClear, null, 407));
        Assert.True(clearRes.Ok, clearRes.Error?.Message);

        var afterClear = Payload<List<AppLogEntry>>(await f.Router.HandleAsync(Request(
            Operations.LogList,
            null,
            408)));
        Assert.Empty(afterClear);
    }

    [Fact]
    public async Task SettingsUpdate_NormalizesAndPersists()
    {
        await using var f = new Fixture();

        var initial = Payload<AppSettings>(await f.Router.HandleAsync(Request(
            Operations.SettingsGet,
            null,
            500)));
        Assert.Equal("auto", initial.ThemeMode);
        Assert.Equal("system", initial.Language);
        Assert.Equal(200, initial.MaxLogEntries);

        var updateRes = await f.Router.HandleAsync(Request(
            Operations.SettingsUpdate,
            new SettingsUpdateRequest
            {
                Settings = new AppSettings
                {
                    ThemeMode = "DARK",
                    Language = "zh-cn",
                    AutoReconnect = true,
                    HideServerNodes = true,
                    LogLevel = 99,
                    MaxLogEntries = 0,
                    ConfigServer = null!,
                },
            },
            501));
        var saved = Payload<AppSettings>(updateRes);
        Assert.Equal("dark", saved.ThemeMode);
        Assert.Equal("zh-CN", saved.Language);
        Assert.True(saved.AutoReconnect);
        Assert.True(saved.HideServerNodes);
        Assert.Equal(3, saved.LogLevel);
        Assert.Equal(1, saved.MaxLogEntries);
        Assert.NotNull(saved.ConfigServer);
        Assert.Equal("", saved.ConfigServer.Url);

        var reloaded = f.SettingsService.Load();
        Assert.Equal("dark", reloaded.ThemeMode);
        Assert.Equal("zh-CN", reloaded.Language);
        Assert.True(reloaded.AutoReconnect);
        Assert.True(reloaded.HideServerNodes);
        Assert.Equal(3, reloaded.LogLevel);
        Assert.Equal(1, reloaded.MaxLogEntries);
        Assert.NotNull(reloaded.ConfigServer);

        if (!OperatingSystem.IsWindows())
        {
            var mode = File.GetUnixFileMode(f.Paths.SettingsPath);
            var permissionMask = UnixFileMode.UserRead | UnixFileMode.UserWrite |
                UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute |
                UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, mode & permissionMask);
        }

        var secondRes = await f.Router.HandleAsync(Request(
            Operations.SettingsUpdate,
            new SettingsUpdateRequest
            {
                Settings = new AppSettings
                {
                    ThemeMode = "bogus",
                    Language = "bogus",
                    LogLevel = -5,
                    MaxLogEntries = 5000,
                },
            },
            502));
        var saved2 = Payload<AppSettings>(secondRes);
        Assert.Equal("auto", saved2.ThemeMode);
        Assert.Equal("system", saved2.Language);
        Assert.Equal(0, saved2.LogLevel);
        Assert.Equal(1000, saved2.MaxLogEntries);

        var missingSettingsRes = await f.Router.HandleAsync(Request(Operations.SettingsUpdate, null, 503));
        AssertError(missingSettingsRes, ErrorCodes.ValidationFailed, 503);

        var nullSettingsRes = await f.Router.HandleAsync(Request(
            Operations.SettingsUpdate,
            ProtocolJson.ToElement(new SettingsUpdateRequest { Settings = null! }),
            504));
        AssertError(nullSettingsRes, ErrorCodes.ValidationFailed, 504);

        var afterInvalid = f.SettingsService.Load();
        Assert.Equal("auto", afterInvalid.ThemeMode);
        Assert.Equal("system", afterInvalid.Language);
        Assert.Equal(0, afterInvalid.LogLevel);
        Assert.Equal(1000, afterInvalid.MaxLogEntries);
        Assert.NotNull(afterInvalid.ConfigServer);
    }

    [Fact]
    public async Task ConfigList_Get_Delete_IsolateMalformedStoredRow()
    {
        await using var f = new Fixture();
        var created = Payload<InstanceNameResult>(await f.Router.HandleAsync(Request(
            Operations.ConfigCreate,
            new ConfigCreateRequest { Locale = "en" },
            700)));
        InsertRawConfig(f.Paths.DatabasePath, "ET-corrupt", "Corrupt", "{not valid json");

        var list = Payload<ConfigListResult>(await f.Router.HandleAsync(Request(
            Operations.ConfigList,
            null,
            701)));
        var valid = Assert.Single(list.Local);
        Assert.Equal(created.InstanceName, valid.InstanceName);
        Assert.Contains(
            f.LogService.List("all"),
            e => e.Message.Contains("Skipping malformed stored config", StringComparison.Ordinal));

        var get = await f.Router.HandleAsync(Request(
            Operations.ConfigGet,
            new ConfigFileRequest { InstanceName = "ET-corrupt" },
            702));
        AssertError(get, ErrorCodes.ValidationFailed, 702);
        Assert.Contains("malformed", get.Error!.Message, StringComparison.OrdinalIgnoreCase);

        var delete = await f.Router.HandleAsync(Request(
            Operations.ConfigDelete,
            new ConfigFileRequest { InstanceName = "ET-corrupt" },
            703));
        Assert.True(delete.Ok, delete.Error?.Message);
        Assert.False(f.Configs.Exists("ET-corrupt"));

        var afterDelete = Payload<ConfigListResult>(await f.Router.HandleAsync(Request(
            Operations.ConfigList,
            null,
            704)));
        Assert.Equal(created.InstanceName, Assert.Single(afterDelete.Local).InstanceName);
    }

    [Fact]
    public async Task ConfigOps_NullCollectionsInStoredJson_NormalizedWithoutInternalErrors()
    {
        await using var f = new Fixture();
        InsertRawConfig(
            f.Paths.DatabasePath,
            "ET-null",
            "Nulls",
            """
            {
              "instanceName": "ET-null",
              "displayName": "Nulls",
              "hostname": null,
              "networkName": "null-net",
              "networkSecret": null,
              "servers": null,
              "listenAddresses": null,
              "proxyNetworks": null,
              "customRoutes": null,
              "exitNodes": null,
              "foreignNetworkWhitelist": null,
              "encryptionAlgorithm": null,
              "defaultProtocol": null
            }
            """);

        var list = Payload<ConfigListResult>(await f.Router.HandleAsync(Request(
            Operations.ConfigList,
            null,
            710)));
        Assert.Equal("ET-null", Assert.Single(list.Local).InstanceName);

        var config = Payload<NetworkConfig>(await f.Router.HandleAsync(Request(
            Operations.ConfigGet,
            new ConfigFileRequest { InstanceName = "ET-null" },
            711)));
        Assert.Equal("", config.Hostname);
        Assert.Equal("", config.NetworkSecret);
        Assert.Empty(config.Servers);
        Assert.Empty(config.ListenAddresses);
        Assert.Empty(config.ProxyNetworks);
        Assert.Empty(config.CustomRoutes);
        Assert.Empty(config.ExitNodes);
        Assert.Empty(config.ForeignNetworkWhitelist);
        Assert.Equal("aes-gcm", config.EncryptionAlgorithm);
        Assert.Equal("tcp", config.DefaultProtocol);
        Assert.Equal(1380, config.Mtu);

        config.Hostname = "fixed-host";
        var save = await f.Router.HandleAsync(Request(
            Operations.ConfigSave,
            new ConfigSaveRequest { Config = config },
            712));
        Assert.True(save.Ok, save.Error?.Message);

        var exportPath = Path.Combine(f.TempPath, "null-export.toml");
        var export = await f.Router.HandleAsync(Request(
            Operations.ConfigExportFile,
            new ConfigFileRequest { InstanceName = "ET-null", Path = exportPath },
            713));
        Assert.True(export.Ok, export.Error?.Message);
        Assert.True(File.Exists(exportPath));

        var start = await f.Router.HandleAsync(Request(
            Operations.NetworkStart,
            new ConfigFileRequest { InstanceName = "ET-null" },
            714));
        Assert.True(start.Ok, start.Error?.Message);
        Assert.Equal(RunState.Starting, Payload<InstanceStateResult>(start).State);
    }

    [Fact]
    public async Task ConfigServerOps_DelegateAndMapErrors()
    {
        await using var f = new Fixture();
        await f.ConfigServer.InitializeAsync();

        var initial = Payload<ConfigServerStatus>(await f.Router.HandleAsync(Request(
            Operations.ConfigServerGetState,
            null,
            600)));
        Assert.Equal(ConfigServerState.Disconnected, initial.State);
        Assert.False(initial.Connected);
        Assert.Empty(initial.Remote);

        var url = "udp://127.0.0.1:22020/secret-token";
        var updateRes = await f.Router.HandleAsync(Request(
            Operations.ConfigServerUpdateSettings,
            new ConfigServerSettings
            {
                Url = url,
                Hostname = "host-a",
                MachineId = "",
                SecureMode = true,
                AutoConnect = true,
            },
            601));
        var updated = Payload<ConfigServerStatus>(updateRes);
        Assert.Equal(ConfigServerState.Disconnected, updated.State);
        Assert.Equal(url, updated.Url);
        Assert.Equal("host-a", updated.Hostname);
        Assert.False(string.IsNullOrWhiteSpace(updated.MachineId));
        Assert.True(Guid.TryParse(updated.MachineId, out _));
        Assert.True(updated.SecureMode);
        Assert.True(updated.AutoConnect);
        Assert.Equal(0, f.Ffi.StartConfigServerCalls);

        var stateAfterUpdate = Payload<ConfigServerStatus>(await f.Router.HandleAsync(Request(
            Operations.ConfigServerGetState,
            null,
            602)));
        Assert.Equal(url, stateAfterUpdate.Url);
        Assert.Equal("host-a", stateAfterUpdate.Hostname);
        Assert.True(stateAfterUpdate.AutoConnect);

        var connectRes = await f.Router.HandleAsync(Request(
            Operations.ConfigServerConnect,
            null,
            603));
        var connecting = Payload<ConfigServerStatus>(connectRes);
        Assert.Equal(ConfigServerState.Connecting, connecting.State);
        Assert.False(connecting.Connected);
        Assert.Equal(1, f.Ffi.StartConfigServerCalls);
        Assert.Equal(url, f.Ffi.ConfigServerStarts[0].Url);
        Assert.Equal("host-a", f.Ffi.ConfigServerStarts[0].Hostname);
        Assert.True(f.Ffi.ConfigServerStarts[0].SecureMode);

        var activeUpdate = await f.Router.HandleAsync(Request(
            Operations.ConfigServerUpdateSettings,
            new ConfigServerSettings { Url = "tcp://127.0.0.1:11010/other", Hostname = "h" },
            604));
        AssertError(activeUpdate, ErrorCodes.ConfigServerActive, 604);

        var activeConnect = await f.Router.HandleAsync(Request(
            Operations.ConfigServerConnect,
            null,
            605));
        AssertError(activeConnect, ErrorCodes.ConfigServerActive, 605);

        f.Ffi.ConfigServerConnected = true;
        var connected = await f.WaitForStatusAsync(
            status => status.State == ConfigServerState.Connected && status.Connected,
            "config server connected");
        Assert.Equal(ConfigServerState.Connected, connected.State);

        var connectedState = Payload<ConfigServerStatus>(await f.Router.HandleAsync(Request(
            Operations.ConfigServerGetState,
            null,
            606)));
        Assert.Equal(ConfigServerState.Connected, connectedState.State);
        Assert.True(connectedState.Connected);

        var disconnectRes = await f.Router.HandleAsync(Request(
            Operations.ConfigServerDisconnect,
            null,
            607));
        var disconnected = Payload<ConfigServerStatus>(disconnectRes);
        Assert.Equal(ConfigServerState.Disconnected, disconnected.State);
        Assert.False(disconnected.Connected);
        Assert.Empty(disconnected.Remote);
        Assert.True(f.Ffi.StopConfigServerCalls >= 1);

        var disconnectAgain = await f.Router.HandleAsync(Request(
            Operations.ConfigServerDisconnect,
            null,
            608));
        Assert.True(disconnectAgain.Ok, disconnectAgain.Error?.Message);
        Assert.Equal(ConfigServerState.Disconnected, Payload<ConfigServerStatus>(disconnectAgain).State);

        var clearUrl = await f.Router.HandleAsync(Request(
            Operations.ConfigServerUpdateSettings,
            new ConfigServerSettings { Url = "", Hostname = "", MachineId = "fixed-id" },
            609));
        Assert.True(clearUrl.Ok, clearUrl.Error?.Message);

        var invalidConnect = await f.Router.HandleAsync(Request(
            Operations.ConfigServerConnect,
            null,
            610));
        AssertError(invalidConnect, ErrorCodes.ValidationFailed, 610);

        var restoreUrl = await f.Router.HandleAsync(Request(
            Operations.ConfigServerUpdateSettings,
            new ConfigServerSettings
            {
                Url = "tcp://127.0.0.1:11010/secret-token",
                Hostname = "host-b",
                MachineId = "fixed-id",
            },
            611));
        Assert.True(restoreUrl.Ok, restoreUrl.Error?.Message);

        f.Ffi.EnqueueConfigServerStartError(new InvalidOperationException(
            "connect failed for tcp://127.0.0.1:11010/secret-token"));
        var ffiFailure = await f.Router.HandleAsync(Request(
            Operations.ConfigServerConnect,
            null,
            612));
        AssertError(ffiFailure, ErrorCodes.FfiError, 612);
        Assert.DoesNotContain("secret-token", ffiFailure.Error!.Message, StringComparison.Ordinal);

        var nullPayload = JsonDocument.Parse("null").RootElement.Clone();
        var invalidSettings = await f.Router.HandleAsync(new RequestEnvelope
        {
            Kind = "req",
            Id = 613,
            Op = Operations.ConfigServerUpdateSettings,
            Payload = nullPayload,
        });
        AssertError(invalidSettings, ErrorCodes.ValidationFailed, 613);
    }

    [Fact]
    public async Task ConfigDelete_StopsRunningInstance_AndWorksAfterError()
    {
        await using var f = new Fixture();
        var runningName = Payload<InstanceNameResult>(await f.Router.HandleAsync(Request(
            Operations.ConfigCreate,
            new ConfigCreateRequest { Locale = "en" },
            700))).InstanceName;
        var startRes = await f.Router.HandleAsync(Request(
            Operations.NetworkStart,
            new ConfigFileRequest { InstanceName = runningName },
            701));
        Assert.True(startRes.Ok, startRes.Error?.Message);
        f.Ffi.SetRunningInfo(runningName, RunningTrueJson);
        await f.Runtime.ReconcileAsync();
        Assert.Equal(RunState.Running, f.Runtime.GetState(runningName));
        Assert.True(f.Reconnect.LoadAll().ContainsKey(runningName));

        var deleteRes = await f.Router.HandleAsync(Request(
            Operations.ConfigDelete,
            new ConfigFileRequest { InstanceName = runningName },
            702));
        Assert.True(deleteRes.Ok, deleteRes.Error?.Message);
        Assert.Equal(RunState.Stopped, f.Runtime.GetState(runningName));
        Assert.Contains(runningName, f.Ffi.DeletedNames);
        Assert.Null(f.Configs.Get(runningName));
        Assert.False(f.Reconnect.LoadAll().ContainsKey(runningName));
        Assert.Contains(f.Publisher.Snapshot(), evt => evt.Topic == EventTopics.ConfigListChanged);

        var errorName = Payload<InstanceNameResult>(await f.Router.HandleAsync(Request(
            Operations.ConfigCreate,
            new ConfigCreateRequest { Locale = "en" },
            703))).InstanceName;
        var startErrorRes = await f.Router.HandleAsync(Request(
            Operations.NetworkStart,
            new ConfigFileRequest { InstanceName = errorName },
            704));
        Assert.True(startErrorRes.Ok, startErrorRes.Error?.Message);
        f.Ffi.SetRunningInfo(errorName, RunningErrorJson);
        await f.Runtime.ReconcileAsync();
        Assert.Equal(RunState.Error, f.Runtime.GetState(errorName));
        Assert.Empty(f.Reconnect.LoadAll());

        f.Ffi.EnqueueDeleteError(new InvalidOperationException("instance already gone"));
        var deleteErrorRes = await f.Router.HandleAsync(Request(
            Operations.ConfigDelete,
            new ConfigFileRequest { InstanceName = errorName },
            705));
        Assert.True(deleteErrorRes.Ok, deleteErrorRes.Error?.Message);
        Assert.Equal(RunState.Stopped, f.Runtime.GetState(errorName));
        Assert.Null(f.Configs.Get(errorName));

        var snapshotAfterDelete = await f.Router.HandleAsync(Request(
            Operations.RuntimeSnapshot,
            new ConfigFileRequest { InstanceName = errorName },
            706));
        AssertError(snapshotAfterDelete, ErrorCodes.NotFound, 706);
    }
}
