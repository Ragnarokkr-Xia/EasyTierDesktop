using EasyTierDesktop.Backend.Domain;
using EasyTierDesktop.Backend.Storage;
using EasyTierDesktop.Contracts.Dto;
using EasyTierDesktop.Contracts.Protocol;

namespace EasyTierDesktop.Backend.Services;

public sealed class LogService
{
    private readonly LogRepository _repo;
    private readonly Func<AppSettings> _settings;
    private readonly RollingFileLogWriter? _fileWriter;
    private readonly Func<DateTimeOffset> _now;
    private readonly TextWriter? _consoleOutput;
    private readonly object _consoleSync = new();

    public LogService(LogRepository repo, Func<AppSettings> settings)
        : this(repo, settings, logsDirectory: null)
    {
    }

    public LogService(
        LogRepository repo,
        Func<AppSettings> settings,
        string? logsDirectory,
        long maxFileBytes = RollingFileLogWriter.DefaultMaxFileBytes,
        int retentionDays = RollingFileLogWriter.DefaultRetentionDays,
        Func<DateTimeOffset>? now = null,
        TextWriter? consoleOutput = null)
    {
        _repo = repo;
        _settings = settings;
        _now = now ?? (() => DateTimeOffset.UtcNow);
        _fileWriter = string.IsNullOrWhiteSpace(logsDirectory)
            ? null
            : new RollingFileLogWriter(logsDirectory!, maxFileBytes, retentionDays);
        _consoleOutput = consoleOutput;
    }

    public void Info(string source, string message) => Write(LogLevel.Info, source, message);

    public void Warning(string source, string message) => Write(LogLevel.Warning, source, message);

    public void Error(string source, string message) => Write(LogLevel.Error, source, message);

    public IReadOnlyList<AppLogEntry> List(string levelFilter)
    {
        LogLevel? level;
        var normalized = levelFilter?.Trim() ?? "";
        if (normalized.Length == 0 || normalized.Equals("all", StringComparison.OrdinalIgnoreCase))
        {
            level = null;
        }
        else if (normalized.Equals("info", StringComparison.OrdinalIgnoreCase))
        {
            level = LogLevel.Info;
        }
        else if (normalized.Equals("warning", StringComparison.OrdinalIgnoreCase)
                 || normalized.Equals("warn", StringComparison.OrdinalIgnoreCase))
        {
            level = LogLevel.Warning;
        }
        else if (normalized.Equals("error", StringComparison.OrdinalIgnoreCase))
        {
            level = LogLevel.Error;
        }
        else
        {
            throw new DomainException(ErrorCodes.ValidationFailed, $"Invalid log level filter: {levelFilter}");
        }

        return _repo.List(level)
            .OrderBy(entry => entry.Timestamp)
            .ThenBy(entry => entry.Id)
            .ToList();
    }

    public void Clear() => _repo.Clear();

    private void Write(LogLevel level, string source, string message)
    {
        var current = _settings();
        var now = _now();
        var safeSource = source ?? "";
        var safeMessage = message ?? "";
        _fileWriter?.Write(now, level, safeSource, safeMessage);
        WriteConsole(now, level, safeSource, safeMessage);

        var threshold = Math.Clamp(current.LogLevel, 0, 3);
        if ((int)level < threshold)
        {
            return;
        }

        _repo.Add(now, level, safeSource, safeMessage);
        _repo.DeleteOldestBeyond(Math.Clamp(current.MaxLogEntries, 1, 1000));
    }

    private void WriteConsole(DateTimeOffset timestamp, LogLevel level, string source, string message)
    {
        if (_consoleOutput is null)
        {
            return;
        }

        try
        {
            var line = RollingFileLogWriter.FormatLine(timestamp, level, source, message);
            lock (_consoleSync)
            {
                _consoleOutput.Write(line);
                _consoleOutput.Flush();
            }
        }
        catch
        {
            // Console logging is best effort and must never break the application.
        }
    }
}
