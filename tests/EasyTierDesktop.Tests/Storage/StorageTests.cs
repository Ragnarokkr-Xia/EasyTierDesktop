using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using EasyTierDesktop.Backend;
using EasyTierDesktop.Backend.Storage;
using EasyTierDesktop.Contracts.Dto;
using EasyTierDesktop.Contracts.Protocol;
using Microsoft.Data.Sqlite;
using Xunit;

namespace EasyTierDesktop.Tests.Storage;

public class StorageTests
{
    [Fact]
    public void AppPaths_Resolve_Uses_Override_And_Does_Not_Create_Directory()
    {
        using var temp = new TempDirectory();
        var dataDir = Path.Combine(temp.Path, "data");
        var oldDataDir = Environment.GetEnvironmentVariable("EASYTIER_DESKTOP_DATA_DIR");
        var oldSocket = Environment.GetEnvironmentVariable("EASYTIER_DESKTOP_SOCKET");
        var oldRuntime = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");

        try
        {
            Environment.SetEnvironmentVariable("EASYTIER_DESKTOP_DATA_DIR", null);
            Environment.SetEnvironmentVariable("EASYTIER_DESKTOP_SOCKET", null);
            Environment.SetEnvironmentVariable("XDG_RUNTIME_DIR", null);

            var paths = AppPaths.Resolve(dataDir);

            Assert.Equal(dataDir, paths.DataDirectory);
            Assert.Equal(Path.Combine(dataDir, "easytier-desktop.db"), paths.DatabasePath);
            Assert.Equal(Path.Combine(dataDir, "settings.json"), paths.SettingsPath);
            Assert.Equal(Path.Combine(dataDir, "logs"), paths.LogsDirectory);
            Assert.False(Directory.Exists(dataDir));
            if (!OperatingSystem.IsWindows())
            {
                Assert.Equal(Path.Combine(dataDir, "backend.sock"), paths.SocketPath);
            }
            else
            {
                Assert.StartsWith(@"\\.\pipe\EasyTierDesktop-", paths.SocketPath);
            }

            Environment.SetEnvironmentVariable("XDG_RUNTIME_DIR", temp.Path);
            var withRuntime = AppPaths.Resolve(dataDir);
            if (!OperatingSystem.IsWindows())
            {
                Assert.Equal(
                    Path.Combine(temp.Path, "easytier-desktop", "backend.sock"),
                    withRuntime.SocketPath);
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("EASYTIER_DESKTOP_DATA_DIR", oldDataDir);
            Environment.SetEnvironmentVariable("EASYTIER_DESKTOP_SOCKET", oldSocket);
            Environment.SetEnvironmentVariable("XDG_RUNTIME_DIR", oldRuntime);
        }
    }

    [Fact]
    public void AppPaths_Resolve_Honors_Environment_Overrides_And_Explicit_Override_Wins_For_Data_Dir()
    {
        using var temp = new TempDirectory();
        var oldDataDir = Environment.GetEnvironmentVariable("EASYTIER_DESKTOP_DATA_DIR");
        var oldSocket = Environment.GetEnvironmentVariable("EASYTIER_DESKTOP_SOCKET");
        var envDataDir = Path.Combine(temp.Path, "env-data");
        var explicitDataDir = Path.Combine(temp.Path, "explicit-data");
        var socketOverride = OperatingSystem.IsWindows()
            ? "CustomSocket"
            : Path.Combine(temp.Path, "custom.sock");
        var expectedSocket = OperatingSystem.IsWindows()
            ? @"\\.\pipe\CustomSocket"
            : socketOverride;

        try
        {
            Environment.SetEnvironmentVariable("EASYTIER_DESKTOP_DATA_DIR", envDataDir);
            Environment.SetEnvironmentVariable("EASYTIER_DESKTOP_SOCKET", socketOverride);

            var fromEnv = AppPaths.Resolve();
            Assert.Equal(envDataDir, fromEnv.DataDirectory);
            Assert.Equal(expectedSocket, fromEnv.SocketPath);

            var fromOverride = AppPaths.Resolve(explicitDataDir);
            Assert.Equal(explicitDataDir, fromOverride.DataDirectory);
            Assert.Equal(expectedSocket, fromOverride.SocketPath);
            Assert.Equal(Path.Combine(explicitDataDir, "easytier-desktop.db"), fromOverride.DatabasePath);
        }
        finally
        {
            Environment.SetEnvironmentVariable("EASYTIER_DESKTOP_DATA_DIR", oldDataDir);
            Environment.SetEnvironmentVariable("EASYTIER_DESKTOP_SOCKET", oldSocket);
        }
    }

    [Fact]
    public void ConfigRepository_Upsert_Get_List_Survive_Reopen()
    {
        using var temp = new TempDirectory();
        var paths = AppPaths.Resolve(temp.Path);
        var db = new AppDatabase(paths.DatabasePath);
        db.Initialize();
        db.Initialize();
        var repo = new ConfigRepository(db);

        var alpha = new NetworkConfig
        {
            InstanceName = "ET-00000001",
            DisplayName = "Alpha",
            NetworkName = "net-alpha",
            Servers = { new ServerPeer { Uri = "tcp://1.1.1.1:11010", PublicKey = "pk" } },
            ProxyNetworks = { new ProxyNetwork { Cidr = "10.0.0.0/24" } },
        };
        var beta = new NetworkConfig
        {
            InstanceName = "ET-00000002",
            DisplayName = "Beta",
            Mtu = 1400,
        };

        repo.Upsert(alpha);
        repo.Upsert(beta);

        var list = repo.List();
        Assert.Equal(new[] { "ET-00000001", "ET-00000002" }, list.Select(c => c.InstanceName).ToArray());

        var got = repo.Get("ET-00000001");
        Assert.NotNull(got);
        Assert.Equal("Alpha", got!.DisplayName);
        Assert.Equal("net-alpha", got.NetworkName);
        var server = Assert.Single(got.Servers);
        Assert.Equal("tcp://1.1.1.1:11010", server.Uri);
        Assert.Equal("pk", server.PublicKey);
        Assert.Equal("10.0.0.0/24", Assert.Single(got.ProxyNetworks).Cidr);
        Assert.Null(repo.Get("missing"));

        var reopened = new ConfigRepository(new AppDatabase(paths.DatabasePath));
        Assert.Equal(2, reopened.List().Count);
        Assert.Equal("Beta", reopened.Get("ET-00000002")!.DisplayName);
        Assert.Equal(1400, reopened.Get("ET-00000002")!.Mtu);
    }

    [Fact]
    public void ConfigRepository_Upsert_Preserves_CreatedAt_And_Updates_Timestamp_And_Json()
    {
        using var temp = new TempDirectory();
        var paths = AppPaths.Resolve(temp.Path);
        var db = new AppDatabase(paths.DatabasePath);
        var repo = new ConfigRepository(db);

        var config = new NetworkConfig { InstanceName = "ET-11111111", DisplayName = "Initial" };
        repo.Upsert(config);

        (string CreatedAt, string UpdatedAt, string ConfigJson) ReadRow()
        {
            using var connection = new SqliteConnection($"Data Source={paths.DatabasePath};Pooling=False");
            connection.Open();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = "SELECT created_at, updated_at, config_json FROM network_configs WHERE instance_name = $name";
            cmd.Parameters.AddWithValue("$name", config.InstanceName);
            using var reader = cmd.ExecuteReader();
            Assert.True(reader.Read());
            return (reader.GetString(0), reader.GetString(1), reader.GetString(2));
        }

        var first = ReadRow();
        var firstConfig = JsonSerializer.Deserialize<NetworkConfig>(first.ConfigJson, ProtocolJson.Options);
        Assert.NotNull(firstConfig);
        Assert.Equal("Initial", firstConfig!.DisplayName);
        Assert.Equal(config.InstanceName, firstConfig.InstanceName);

        Thread.Sleep(20);
        config.DisplayName = "Updated";
        repo.Upsert(config);

        var second = ReadRow();
        Assert.Equal(first.CreatedAt, second.CreatedAt);
        Assert.NotEqual(first.UpdatedAt, second.UpdatedAt);
        var secondConfig = JsonSerializer.Deserialize<NetworkConfig>(second.ConfigJson, ProtocolJson.Options);
        Assert.NotNull(secondConfig);
        Assert.Equal("Updated", secondConfig!.DisplayName);
        Assert.Equal("Updated", repo.Get(config.InstanceName)!.DisplayName);
    }

    [Fact]
    public void ConfigRepository_Rename_Updates_DisplayName_And_Json_And_Delete_Returns_Result()
    {
        using var temp = new TempDirectory();
        var paths = AppPaths.Resolve(temp.Path);
        var db = new AppDatabase(paths.DatabasePath);
        var repo = new ConfigRepository(db);

        repo.Upsert(new NetworkConfig { InstanceName = "ET-22222222", DisplayName = "Old" });

        Assert.True(repo.Rename("ET-22222222", "New Name"));
        Assert.Equal("New Name", repo.Get("ET-22222222")!.DisplayName);
        Assert.False(repo.Rename("missing", "Nope"));

        using (var connection = new SqliteConnection($"Data Source={paths.DatabasePath};Pooling=False"))
        {
            connection.Open();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = "SELECT display_name, config_json FROM network_configs WHERE instance_name = $name";
            cmd.Parameters.AddWithValue("$name", "ET-22222222");
            using var reader = cmd.ExecuteReader();
            Assert.True(reader.Read());
            Assert.Equal("New Name", reader.GetString(0));
            var config = JsonSerializer.Deserialize<NetworkConfig>(reader.GetString(1), ProtocolJson.Options);
            Assert.Equal("New Name", config!.DisplayName);
            Assert.Equal("ET-22222222", config.InstanceName);
        }

        Assert.True(repo.Delete("ET-22222222"));
        Assert.False(repo.Delete("ET-22222222"));
        Assert.Empty(repo.List());
    }

    [Fact]
    public void ConfigRepository_GenerateUniqueInstanceName_Has_Expected_Format_And_Avoids_Collisions()
    {
        using var temp = new TempDirectory();
        var paths = AppPaths.Resolve(temp.Path);
        var repo = new ConfigRepository(new AppDatabase(paths.DatabasePath));

        var seen = new HashSet<string>();
        for (var i = 0; i < 25; i++)
        {
            var name = repo.GenerateUniqueInstanceName();
            Assert.Matches(new Regex("^ET-[0-9a-f]{8}$"), name);
            Assert.True(seen.Add(name), $"Duplicate generated name: {name}");
            Assert.Null(repo.Get(name));
        }
    }

    [Fact]
    public void LogRepository_Add_List_Filter_DeleteOldest_Clear()
    {
        using var temp = new TempDirectory();
        var paths = AppPaths.Resolve(temp.Path);
        var repo = new LogRepository(new AppDatabase(paths.DatabasePath));
        var start = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.FromHours(2));

        var id1 = repo.Add(start, LogLevel.Info, "svc", "first");
        var id2 = repo.Add(start.AddSeconds(1), LogLevel.Warning, "svc", "second");
        var id3 = repo.Add(start.AddSeconds(2), LogLevel.Error, "svc", "third");

        Assert.True(id1 > 0);
        Assert.True(id2 > id1);
        Assert.True(id3 > id2);
        Assert.Equal(3, repo.Count());

        var all = repo.List();
        Assert.Equal(new[] { "first", "second", "third" }, all.Select(e => e.Message).ToArray());
        Assert.Equal(new[] { id1, id2, id3 }, all.Select(e => e.Id).ToArray());
        Assert.Equal(LogLevel.Info, all[0].Level);
        Assert.Equal(start, all[0].Timestamp);
        Assert.Equal(start.Offset, all[0].Timestamp.Offset);
        Assert.Equal("svc", all[0].Source);

        var warnings = repo.List(LogLevel.Warning);
        Assert.Equal("second", Assert.Single(warnings).Message);

        repo.DeleteOldestBeyond(2);
        Assert.Equal(2, repo.Count());
        Assert.Equal(new[] { "second", "third" }, repo.List().Select(e => e.Message).ToArray());

        repo.DeleteOldestBeyond(10);
        Assert.Equal(2, repo.Count());

        repo.DeleteOldestBeyond(1);
        Assert.Equal("third", Assert.Single(repo.List()).Message);

        repo.DeleteOldestBeyond(0);
        Assert.Equal(0, repo.Count());

        repo.Add(start, LogLevel.Info, "svc", "again");
        repo.Clear();
        Assert.Equal(0, repo.Count());
    }

    [Fact]
    public void LogRepository_Reads_Level_Case_Insensitively()
    {
        using var temp = new TempDirectory();
        var paths = AppPaths.Resolve(temp.Path);
        var db = new AppDatabase(paths.DatabasePath);
        using (var connection = new SqliteConnection($"Data Source={paths.DatabasePath};Pooling=False"))
        {
            connection.Open();
            using var cmd = connection.CreateCommand();
            cmd.CommandText =
                "INSERT INTO app_logs(timestamp, level, source, message) VALUES('2026-01-01T00:00:00.0000000+00:00', 'WARNING', 's', 'm')";
            cmd.ExecuteNonQuery();
        }

        var repo = new LogRepository(db);
        var entry = Assert.Single(repo.List());
        Assert.Equal(LogLevel.Warning, entry.Level);
        Assert.Single(repo.List(LogLevel.Warning));
    }

    [Fact]
    public void ReconnectCacheRepository_Put_Remove_LoadAll_Clear()
    {
        using var temp = new TempDirectory();
        var paths = AppPaths.Resolve(temp.Path);
        var db = new AppDatabase(paths.DatabasePath);
        var repo = new ReconnectCacheRepository(db);

        Assert.Empty(repo.LoadAll());

        repo.Put("alpha", "{\"n\":1}");
        Thread.Sleep(15);
        repo.Put("beta", "{\"n\":2}");

        var loaded = repo.LoadAll();
        Assert.Equal(2, loaded.Count);
        Assert.Equal("{\"n\":1}", loaded["alpha"]);
        Assert.Equal("{\"n\":2}", loaded["beta"]);
        Assert.Equal(new[] { "alpha", "beta" }, loaded.Keys.ToArray());

        Thread.Sleep(15);
        repo.Put("alpha", "{\"n\":3}");
        Assert.Equal("{\"n\":3}", repo.LoadAll()["alpha"]);
        Assert.Equal(2, repo.LoadAll().Count);

        repo.Remove("alpha");
        Assert.False(repo.LoadAll().ContainsKey("alpha"));
        repo.Remove("missing");

        var reopened = new ReconnectCacheRepository(new AppDatabase(paths.DatabasePath));
        Assert.Equal("{\"n\":2}", Assert.Single(reopened.LoadAll()).Value);

        repo.Clear();
        Assert.Empty(repo.LoadAll());
        repo.Clear();
        Assert.Empty(repo.LoadAll());
    }
}
