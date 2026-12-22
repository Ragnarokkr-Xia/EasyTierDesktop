using System.Globalization;
using System.Text;
using EasyTierDesktop.Contracts.Dto;

namespace EasyTierDesktop.Backend.Services;

public sealed class RollingFileLogWriter
{
    public const long DefaultMaxFileBytes = 5 * 1024 * 1024;
    public const int DefaultRetentionDays = 7;

    private readonly object _sync = new();
    private readonly string _logsDirectory;
    private readonly long _maxFileBytes;
    private readonly int _retentionDays;

    public RollingFileLogWriter(
        string logsDirectory,
        long maxFileBytes = DefaultMaxFileBytes,
        int retentionDays = DefaultRetentionDays)
    {
        if (string.IsNullOrWhiteSpace(logsDirectory))
        {
            throw new ArgumentException("Logs directory is required.", nameof(logsDirectory));
        }

        _logsDirectory = logsDirectory;
        _maxFileBytes = maxFileBytes > 0 ? maxFileBytes : DefaultMaxFileBytes;
        _retentionDays = retentionDays >= 0 ? retentionDays : DefaultRetentionDays;

        lock (_sync)
        {
            TryEnsureDirectory();
        }
    }

    public void Write(DateTimeOffset timestamp, LogLevel level, string source, string message)
    {
        try
        {
            var line = FormatLine(timestamp, level, source, message);
            var bytes = Encoding.UTF8.GetByteCount(line);

            lock (_sync)
            {
                if (!TryPrepareAndPrune(timestamp))
                {
                    return;
                }

                var path = ResolveWritablePath(timestamp, bytes);
                using var stream = new FileStream(
                    path,
                    FileMode.Append,
                    FileAccess.Write,
                    FileShare.ReadWrite);
                using var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                writer.Write(line);
                writer.Flush();
            }
        }
        catch
        {
            // File logging is best effort and must never break the application.
        }
    }

    private bool TryEnsureDirectory()
    {
        try
        {
            Directory.CreateDirectory(_logsDirectory);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private bool TryPrepareAndPrune(DateTimeOffset timestamp)
    {
        if (!TryEnsureDirectory())
        {
            return false;
        }

        try
        {
            PruneOldFiles(timestamp);
        }
        catch
        {
            // Pruning failures must not stop new log lines from being written.
        }

        return true;
    }

    private void PruneOldFiles(DateTimeOffset timestamp)
    {
        var cutoff = DateOnly.FromDateTime(timestamp.UtcDateTime).AddDays(-_retentionDays);
        foreach (var file in Directory.EnumerateFiles(_logsDirectory, "backend-*.log"))
        {
            if (!TryParseFileDate(file, out var fileDate) || fileDate >= cutoff)
            {
                continue;
            }

            try
            {
                File.Delete(file);
            }
            catch
            {
                // Old log cleanup is best effort.
            }
        }
    }

    private string ResolveWritablePath(DateTimeOffset timestamp, int newLineBytes)
    {
        var date = timestamp.UtcDateTime.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        var baseName = $"backend-{date}";
        var basePath = Path.Combine(_logsDirectory, baseName + ".log");
        if (CanAppend(basePath, newLineBytes))
        {
            return basePath;
        }

        for (var index = 1; index < 100000; index++)
        {
            var candidate = Path.Combine(_logsDirectory, $"{baseName}-{index}.log");
            if (CanAppend(candidate, newLineBytes))
            {
                return candidate;
            }
        }

        return basePath;
    }

    private bool CanAppend(string path, int newLineBytes)
    {
        var info = new FileInfo(path);
        if (!info.Exists)
        {
            return true;
        }

        return info.Length + newLineBytes <= _maxFileBytes;
    }

    private static bool TryParseFileDate(string path, out DateOnly date)
    {
        date = default;
        var fileName = Path.GetFileName(path);
        const string prefix = "backend-";
        const string suffix = ".log";
        if (!fileName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
            !fileName.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var middle = fileName[prefix.Length..^suffix.Length];
        if (middle.Length < 8)
        {
            return false;
        }

        return DateOnly.TryParseExact(
            middle[..8],
            "yyyyMMdd",
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out date);
    }

    internal static string FormatLine(DateTimeOffset timestamp, LogLevel level, string source, string message)
    {
        var levelName = level switch
        {
            LogLevel.Error => "ERROR",
            LogLevel.Warning => "WARNING",
            _ => "INFO",
        };
        return $"[{timestamp.ToString("O", CultureInfo.InvariantCulture)}] [{levelName}] {source ?? ""}: {message ?? ""}\n";
    }
}
