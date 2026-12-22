using System;
using System.IO;
using System.Linq;
using EasyTierDesktop.Backend;
using EasyTierDesktop.Backend.Domain;
using EasyTierDesktop.Backend.Services;
using EasyTierDesktop.Backend.Storage;
using EasyTierDesktop.Contracts.Dto;
using EasyTierDesktop.Contracts.Protocol;
using Xunit;

namespace EasyTierDesktop.Tests.Storage;

public class LogServiceTests
{
    private sealed class Fixture : IDisposable
    {
        private readonly TempDirectory _temp = new();
        public AppSettings Settings { get; set; } = new();
        public LogRepository Repo { get; }
        public LogService Service { get; }
        public Fixture(AppSettings? initial = null)
        {
            Settings = initial ?? new AppSettings();
            var paths = AppPaths.Resolve(_temp.Path);
            Repo = new LogRepository(new AppDatabase(paths.DatabasePath));
            Service = new LogService(Repo, () => Settings);
        }
        public void Dispose() => _temp.Dispose();
    }

    [Fact]
    public void Threshold_Info_Is_Filtered_At_LogLevel_1()
    {
        using var f = new Fixture(new AppSettings { LogLevel = 1 });
        f.Service.Info("src", "info-msg");
        f.Service.Warning("src", "warn-msg");
        f.Service.Error("src", "error-msg");

        var entries = f.Service.List("all");
        Assert.Equal(new[] { LogLevel.Warning, LogLevel.Error }, entries.Select(e => e.Level).ToArray());
        Assert.Equal(new[] { "warn-msg", "error-msg" }, entries.Select(e => e.Message).ToArray());
    }

    [Fact]
    public void Threshold_Only_Error_At_LogLevel_2_And_Nothing_At_3()
    {
        using var f = new Fixture(new AppSettings { LogLevel = 2 });
        f.Service.Info("src", "info-msg");
        f.Service.Warning("src", "warn-msg");
        f.Service.Error("src", "error-msg");

        var entry = Assert.Single(f.Service.List("all"));
        Assert.Equal(LogLevel.Error, entry.Level);
        Assert.Equal("error-msg", entry.Message);

        f.Settings.LogLevel = 3;
        f.Service.Info("src", "i2");
        f.Service.Warning("src", "w2");
        f.Service.Error("src", "e2");
        Assert.Single(f.Service.List("all"));
    }

    [Fact]
    public void Threshold_All_Logged_At_LogLevel_0()
    {
        using var f = new Fixture(new AppSettings { LogLevel = 0 });
        f.Service.Info("src", "i");
        f.Service.Warning("src", "w");
        f.Service.Error("src", "e");

        var entries = f.Service.List("all");
        Assert.Equal(new[] { LogLevel.Info, LogLevel.Warning, LogLevel.Error }, entries.Select(e => e.Level).ToArray());
        Assert.Equal(new[] { "i", "w", "e" }, entries.Select(e => e.Message).ToArray());
        Assert.Equal("src", entries[0].Source);
    }

    [Fact]
    public void Retention_Trims_To_MaxLogEntries_Keeping_Newest()
    {
        using var f = new Fixture(new AppSettings { LogLevel = 0, MaxLogEntries = 3 });
        for (var i = 1; i <= 5; i++)
        {
            f.Service.Info("src", $"m{i}");
        }

        Assert.Equal(3, f.Repo.Count());
        var entries = f.Service.List("all");
        Assert.Equal(new[] { "m3", "m4", "m5" }, entries.Select(e => e.Message).ToArray());
    }

    [Fact]
    public void List_Filters_By_Level_And_Is_Chronological_And_Threshold_Independent()
    {
        using var f = new Fixture(new AppSettings { LogLevel = 0 });
        f.Service.Info("src", "info-entry");
        f.Service.Warning("src", "warn-entry");
        f.Service.Error("src", "error-entry");

        var warnings = f.Service.List("warning");
        Assert.Equal("warn-entry", Assert.Single(warnings).Message);
        Assert.Equal("warn-entry", Assert.Single(f.Service.List("warn")).Message);
        Assert.Equal("warn-entry", Assert.Single(f.Service.List("WARNING")).Message);
        Assert.Equal("info-entry", Assert.Single(f.Service.List("info")).Message);
        Assert.Equal("error-entry", Assert.Single(f.Service.List("error")).Message);
        Assert.Equal(3, f.Service.List("all").Count);
        Assert.Equal(3, f.Service.List("").Count);
        Assert.Equal(3, f.Service.List(null!).Count);

        // Raising the write threshold must not hide persisted entries from list.
        f.Settings.LogLevel = 3;
        var all = f.Service.List("all");
        Assert.Equal(3, all.Count);
        for (var i = 1; i < all.Count; i++)
        {
            Assert.True(all[i - 1].Timestamp <= all[i].Timestamp);
        }
        Assert.Equal(new[] { "info-entry", "warn-entry", "error-entry" }, all.Select(e => e.Message).ToArray());
    }

    [Fact]
    public void List_Unknown_Level_Filter_Throws_Validation_Failed()
    {
        using var f = new Fixture();

        var ex = Assert.Throws<DomainException>(() => f.Service.List("debug"));
        Assert.Equal(ErrorCodes.ValidationFailed, ex.Code);
    }

    [Fact]
    public void Clear_Clears_All_Entries()
    {
        using var f = new Fixture(new AppSettings { LogLevel = 0 });
        f.Service.Info("src", "a");
        f.Service.Error("src", "b");
        Assert.Equal(2, f.Repo.Count());

        f.Service.Clear();

        Assert.Equal(0, f.Repo.Count());
        Assert.Empty(f.Service.List("all"));
    }

    [Fact]
    public void RollingFileLog_CreatesDateStampedFile_WithMessage()
    {
        using var temp = new TempDirectory();
        var logsDir = Path.Combine(temp.Path, "logs");
        var repo = new LogRepository(new AppDatabase(Path.Combine(temp.Path, "app.db")));
        var now = new DateTimeOffset(2026, 12, 22, 10, 0, 0, TimeSpan.Zero);
        var service = new LogService(
            repo,
            () => new AppSettings { LogLevel = 0 },
            logsDir,
            maxFileBytes: 1024 * 1024,
            retentionDays: 7,
            now: () => now);

        service.Info("src", "hello-file");
        service.Warning("src", "warn-file");
        service.Error("src", "error-file");

        var file = Path.Combine(logsDir, "backend-20261222.log");
        Assert.True(File.Exists(file));
        var text = File.ReadAllText(file);
        Assert.Contains("hello-file", text, StringComparison.Ordinal);
        Assert.Contains("warn-file", text, StringComparison.Ordinal);
        Assert.Contains("error-file", text, StringComparison.Ordinal);
        Assert.Contains("[WARNING]", text, StringComparison.Ordinal);
        Assert.Contains("[ERROR]", text, StringComparison.Ordinal);
        Assert.Equal(3, repo.Count());
    }

    [Fact]
    public void ConsoleLog_WritesFormattedLines_EvenWhenSqliteThresholdIsOff()
    {
        using var temp = new TempDirectory();
        var repo = new LogRepository(new AppDatabase(Path.Combine(temp.Path, "app.db")));
        var now = new DateTimeOffset(2026, 12, 22, 10, 0, 0, TimeSpan.Zero);
        using var console = new StringWriter();
        var service = new LogService(
            repo,
            () => new AppSettings { LogLevel = 3 },
            logsDirectory: null,
            now: () => now,
            consoleOutput: console);

        service.Info("src", "console-info");
        service.Warning("src", "console-warn");
        service.Error("src", "console-error");

        var text = console.ToString();
        Assert.Contains("[2026-12-22T10:00:00.0000000+00:00] [INFO] src: console-info", text, StringComparison.Ordinal);
        Assert.Contains("[WARNING] src: console-warn", text, StringComparison.Ordinal);
        Assert.Contains("[ERROR] src: console-error", text, StringComparison.Ordinal);
        Assert.Equal(0, repo.Count());
    }

    [Fact]
    public void RollingFileLog_StillWritesFile_WhenSqliteThresholdIsOff()
    {
        using var temp = new TempDirectory();
        var logsDir = Path.Combine(temp.Path, "logs");
        var repo = new LogRepository(new AppDatabase(Path.Combine(temp.Path, "app.db")));
        var now = new DateTimeOffset(2026, 12, 22, 10, 0, 0, TimeSpan.Zero);
        var service = new LogService(
            repo,
            () => new AppSettings { LogLevel = 3 },
            logsDir,
            now: () => now);

        service.Info("src", "info-when-off");
        service.Error("src", "error-when-off");

        Assert.Equal(0, repo.Count());
        var text = File.ReadAllText(Path.Combine(logsDir, "backend-20261222.log"));
        Assert.Contains("info-when-off", text, StringComparison.Ordinal);
        Assert.Contains("error-when-off", text, StringComparison.Ordinal);
    }

    [Fact]
    public void RollingFileLog_RotatesWhenMaxSizeExceeded()
    {
        using var temp = new TempDirectory();
        var logsDir = Path.Combine(temp.Path, "logs");
        var repo = new LogRepository(new AppDatabase(Path.Combine(temp.Path, "app.db")));
        var now = new DateTimeOffset(2026, 12, 22, 10, 0, 0, TimeSpan.Zero);
        var service = new LogService(
            repo,
            () => new AppSettings { LogLevel = 0 },
            logsDir,
            maxFileBytes: 80,
            retentionDays: 7,
            now: () => now);

        for (var i = 0; i < 4; i++)
        {
            service.Info("src", $"message-{i}-padding");
        }

        var files = Directory.GetFiles(logsDir, "backend-20261222*.log");
        Assert.True(files.Length >= 2, $"Expected rotation, got {files.Length} file(s).");
        Assert.Contains(files, file => Path.GetFileName(file) == "backend-20261222.log");
        Assert.Contains(files, file => Path.GetFileName(file).StartsWith("backend-20261222-", StringComparison.Ordinal));
        var combined = string.Join("\n", files.Select(File.ReadAllText));
        for (var i = 0; i < 4; i++)
        {
            Assert.Contains($"message-{i}-padding", combined, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void RollingFileLog_PrunesFilesOlderThanRetention()
    {
        using var temp = new TempDirectory();
        var logsDir = Path.Combine(temp.Path, "logs");
        Directory.CreateDirectory(logsDir);
        var old = Path.Combine(logsDir, "backend-20261201.log");
        var oldRotated = Path.Combine(logsDir, "backend-20261202-1.log");
        var recent = Path.Combine(logsDir, "backend-20261221.log");
        File.WriteAllText(old, "old");
        File.WriteAllText(oldRotated, "old rotated");
        File.WriteAllText(recent, "recent");

        var repo = new LogRepository(new AppDatabase(Path.Combine(temp.Path, "app.db")));
        var now = new DateTimeOffset(2026, 12, 22, 10, 0, 0, TimeSpan.Zero);
        var service = new LogService(
            repo,
            () => new AppSettings { LogLevel = 0 },
            logsDir,
            retentionDays: 7,
            now: () => now);

        service.Info("src", "trigger-prune");

        Assert.False(File.Exists(old));
        Assert.False(File.Exists(oldRotated));
        Assert.True(File.Exists(recent));
        Assert.True(File.Exists(Path.Combine(logsDir, "backend-20261222.log")));
    }

    [Fact]
    public void RollingFileLog_IoError_DoesNotThrow_AndSqliteStillWorks()
    {
        using var temp = new TempDirectory();
        Directory.CreateDirectory(temp.Path);
        var blocked = Path.Combine(temp.Path, "not-a-directory");
        File.WriteAllText(blocked, "x");
        var repo = new LogRepository(new AppDatabase(Path.Combine(temp.Path, "app.db")));
        var service = new LogService(
            repo,
            () => new AppSettings { LogLevel = 0 },
            Path.Combine(blocked, "logs"));

        var ex = Record.Exception(() => service.Error("src", "still-logged"));

        Assert.Null(ex);
        var entry = Assert.Single(repo.List());
        Assert.Equal("still-logged", entry.Message);
    }
}
