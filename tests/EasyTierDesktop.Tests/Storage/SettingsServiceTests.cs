using System;
using System.IO;
using System.Text.Json;
using EasyTierDesktop.Backend.Services;
using EasyTierDesktop.Contracts.Dto;
using Xunit;

namespace EasyTierDesktop.Tests.Storage;

public class SettingsServiceTests
{
    [Fact]
    public void Load_Missing_File_Returns_Defaults_Without_Creating_File()
    {
        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Path, "nested", "settings.json");
        var service = new SettingsService(path);

        var loaded = service.Load();

        Assert.Equal("auto", loaded.ThemeMode);
        Assert.Equal("system", loaded.Language);
        Assert.False(loaded.AutoReconnect);
        Assert.False(loaded.HideServerNodes);
        Assert.Equal(0, loaded.LogLevel);
        Assert.Equal(200, loaded.MaxLogEntries);
        Assert.NotNull(loaded.ConfigServer);
        Assert.Equal("", loaded.ConfigServer.Url);
        Assert.Equal("", loaded.ConfigServer.Hostname);
        Assert.Equal("", loaded.ConfigServer.MachineId);
        Assert.False(loaded.ConfigServer.SecureMode);
        Assert.False(loaded.ConfigServer.AutoConnect);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void Load_Corrupt_File_Returns_Defaults_And_Does_Not_Overwrite_Until_Save()
    {
        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Path, "settings.json");
        Directory.CreateDirectory(temp.Path);
        File.WriteAllText(path, "{ this is not json");

        var service = new SettingsService(path);
        var loaded = service.Load();
        Assert.Equal("auto", loaded.ThemeMode);
        Assert.Equal("system", loaded.Language);
        Assert.Equal(200, loaded.MaxLogEntries);
        Assert.Equal("{ this is not json", File.ReadAllText(path));

        var saved = service.Save(loaded);
        Assert.Equal("auto", saved.ThemeMode);
        Assert.NotEqual("{ this is not json", File.ReadAllText(path));
        Assert.Equal(loaded.MaxLogEntries, service.Load().MaxLogEntries);
    }

    [Fact]
    public void Load_Wrong_Types_Returns_Defaults()
    {
        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Path, "settings.json");
        Directory.CreateDirectory(temp.Path);
        File.WriteAllText(path, "{\"maxLogEntries\":\"not a number\",\"logLevel\":true}");

        var loaded = new SettingsService(path).Load();

        Assert.Equal(200, loaded.MaxLogEntries);
        Assert.Equal(0, loaded.LogLevel);
        Assert.Equal("auto", loaded.ThemeMode);
    }

    [Fact]
    public void Load_Out_Of_Range_And_Null_Values_Are_Normalized()
    {
        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Path, "settings.json");
        Directory.CreateDirectory(temp.Path);
        File.WriteAllText(path,
            """
            {
              "themeMode": "DARK",
              "language": "zh-cn",
              "autoReconnect": true,
              "hideServerNodes": true,
              "logLevel": 99,
              "maxLogEntries": 9999,
              "configServer": null
            }
            """);

        var loaded = new SettingsService(path).Load();

        Assert.Equal("dark", loaded.ThemeMode);
        Assert.Equal("zh-CN", loaded.Language);
        Assert.True(loaded.AutoReconnect);
        Assert.True(loaded.HideServerNodes);
        Assert.Equal(3, loaded.LogLevel);
        Assert.Equal(1000, loaded.MaxLogEntries);
        Assert.NotNull(loaded.ConfigServer);
        Assert.Equal("", loaded.ConfigServer.Url);
        Assert.Equal("", loaded.ConfigServer.Hostname);
        Assert.Equal("", loaded.ConfigServer.MachineId);
    }

    [Fact]
    public void Save_Writes_CamelCase_Json_With_0600_Permissions_And_Round_Trips()
    {
        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Path, "nested", "settings.json");
        var service = new SettingsService(path);

        var saved = service.Save(new AppSettings
        {
            ThemeMode = "DARK",
            Language = "EN",
            AutoReconnect = true,
            HideServerNodes = true,
            LogLevel = 2,
            MaxLogEntries = 50,
            ConfigServer = new ConfigServerSettings
            {
                Url = "https://config.example",
                Hostname = "",
                MachineId = "machine-1",
                SecureMode = true,
                AutoConnect = true,
            },
        });

        Assert.True(File.Exists(path));
        Assert.Equal("dark", saved.ThemeMode);
        Assert.Equal("en", saved.Language);

        var json = File.ReadAllText(path);
        using (var doc = JsonDocument.Parse(json))
        {
            var root = doc.RootElement;
            Assert.True(root.TryGetProperty("themeMode", out _));
            Assert.True(root.TryGetProperty("language", out _));
            Assert.True(root.TryGetProperty("autoReconnect", out _));
            Assert.True(root.TryGetProperty("hideServerNodes", out _));
            Assert.True(root.TryGetProperty("logLevel", out _));
            Assert.True(root.TryGetProperty("maxLogEntries", out _));
            Assert.True(root.TryGetProperty("configServer", out var configServer));
            Assert.True(configServer.TryGetProperty("autoConnect", out _));
            Assert.True(configServer.TryGetProperty("machineId", out _));
            Assert.False(root.TryGetProperty("ThemeMode", out _));
            Assert.False(root.TryGetProperty("MaxLogEntries", out _));
        }

        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(
                UnixFileMode.UserRead | UnixFileMode.UserWrite,
                File.GetUnixFileMode(path));
        }

        var reloaded = service.Load();
        Assert.Equal("dark", reloaded.ThemeMode);
        Assert.Equal("en", reloaded.Language);
        Assert.True(reloaded.AutoReconnect);
        Assert.True(reloaded.HideServerNodes);
        Assert.Equal(2, reloaded.LogLevel);
        Assert.Equal(50, reloaded.MaxLogEntries);
        Assert.Equal("https://config.example", reloaded.ConfigServer.Url);
        Assert.Equal("", reloaded.ConfigServer.Hostname);
        Assert.Equal("machine-1", reloaded.ConfigServer.MachineId);
        Assert.True(reloaded.ConfigServer.SecureMode);
        Assert.True(reloaded.ConfigServer.AutoConnect);
    }

    [Fact]
    public void Save_Overwriting_Existing_Permissive_File_Ends_With_0600()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Path, "settings.json");
        Directory.CreateDirectory(temp.Path);
        File.WriteAllText(path, "{}");
        File.SetUnixFileMode(path,
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead);

        var service = new SettingsService(path);
        service.Save(new AppSettings { MaxLogEntries = 25 });

        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
        Assert.Equal(25, service.Load().MaxLogEntries);
    }

    [Fact]
    public void Normalize_Handles_Null_And_Clamps_Values()
    {
        var defaults = SettingsService.Normalize(null!);
        Assert.Equal("auto", defaults.ThemeMode);
        Assert.Equal("system", defaults.Language);
        Assert.Equal(0, defaults.LogLevel);
        Assert.Equal(200, defaults.MaxLogEntries);
        Assert.NotNull(defaults.ConfigServer);
        Assert.Equal("", defaults.ConfigServer.Hostname);

        var low = SettingsService.Normalize(new AppSettings
        {
            ThemeMode = "neon",
            Language = "klingon",
            LogLevel = -5,
            MaxLogEntries = 0,
            ConfigServer = null!,
        });
        Assert.Equal("auto", low.ThemeMode);
        Assert.Equal("system", low.Language);
        Assert.Equal(0, low.LogLevel);
        Assert.Equal(1, low.MaxLogEntries);
        Assert.NotNull(low.ConfigServer);

        var high = SettingsService.Normalize(new AppSettings
        {
            ThemeMode = "LiGhT",
            Language = "ZH-tw",
            LogLevel = 10,
            MaxLogEntries = 5000,
            ConfigServer = new ConfigServerSettings
            {
                Url = null!,
                Hostname = "",
                MachineId = null!,
            },
        });
        Assert.Equal("light", high.ThemeMode);
        Assert.Equal("zh-TW", high.Language);
        Assert.Equal(3, high.LogLevel);
        Assert.Equal(1000, high.MaxLogEntries);
        Assert.Equal("", high.ConfigServer.Url);
        Assert.Equal("", high.ConfigServer.Hostname);
        Assert.Equal("", high.ConfigServer.MachineId);
    }

    [Fact]
    public void Normalize_Theme_And_Language_Accept_Case_Insensitive_Canonical_Values()
    {
        Assert.Equal("system", SettingsService.Normalize(new AppSettings { Language = "SYSTEM" }).Language);
        Assert.Equal("zh-CN", SettingsService.Normalize(new AppSettings { Language = "Zh-Cn" }).Language);
        Assert.Equal("zh-TW", SettingsService.Normalize(new AppSettings { Language = "ZH-TW" }).Language);
        Assert.Equal("en", SettingsService.Normalize(new AppSettings { Language = "EN" }).Language);
        Assert.Equal("system", SettingsService.Normalize(new AppSettings { Language = "" }).Language);

        Assert.Equal("dark", SettingsService.Normalize(new AppSettings { ThemeMode = "Dark" }).ThemeMode);
        Assert.Equal("auto", SettingsService.Normalize(new AppSettings { ThemeMode = "   " }).ThemeMode);
    }
}
