using System.Globalization;
using EasyTierDesktop.Contracts.Dto;

namespace EasyTierDesktop.Backend.Storage;

public sealed class LogRepository
{
    private readonly AppDatabase _db;

    public LogRepository(AppDatabase db)
    {
        _db = db;
    }

    public long Add(DateTimeOffset ts, LogLevel level, string source, string message)
    {
        using var connection = _db.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO app_logs (timestamp, level, source, message)
            VALUES ($timestamp, $level, $source, $message);
            SELECT last_insert_rowid();
            """;
        command.Parameters.AddWithValue("$timestamp", ts.ToString("O", CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("$level", level.ToString().ToLowerInvariant());
        command.Parameters.AddWithValue("$source", source ?? "");
        command.Parameters.AddWithValue("$message", message ?? "");
        return (long)command.ExecuteScalar()!;
    }

    public IReadOnlyList<AppLogEntry> List(LogLevel? level = null)
    {
        using var connection = _db.OpenConnection();
        using var command = connection.CreateCommand();
        if (level is null)
        {
            command.CommandText = """
                SELECT id, timestamp, level, source, message FROM app_logs
                ORDER BY id ASC
                """;
        }
        else
        {
            command.CommandText = """
                SELECT id, timestamp, level, source, message FROM app_logs
                WHERE LOWER(level) = $level
                ORDER BY id ASC
                """;
            command.Parameters.AddWithValue("$level", level.Value.ToString().ToLowerInvariant());
        }

        var entries = new List<AppLogEntry>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            entries.Add(new AppLogEntry
            {
                Id = reader.GetInt64(0),
                Timestamp = ParseTimestamp(reader.GetString(1)),
                Level = ParseLevel(reader.GetString(2)),
                Source = reader.GetString(3),
                Message = reader.GetString(4),
            });
        }

        return entries;
    }

    public int Count()
    {
        using var connection = _db.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM app_logs";
        return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    public void DeleteOldestBeyond(int max)
    {
        using var connection = _db.OpenConnection();
        using var command = connection.CreateCommand();
        if (max <= 0)
        {
            command.CommandText = "DELETE FROM app_logs";
        }
        else
        {
            command.CommandText = """
                DELETE FROM app_logs
                WHERE id NOT IN (SELECT id FROM app_logs ORDER BY id DESC LIMIT $max)
                """;
            command.Parameters.AddWithValue("$max", max);
        }

        command.ExecuteNonQuery();
    }

    public void Clear()
    {
        using var connection = _db.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM app_logs";
        command.ExecuteNonQuery();
    }

    private static DateTimeOffset ParseTimestamp(string value) =>
        DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);

    private static LogLevel ParseLevel(string value) =>
        Enum.TryParse<LogLevel>(value, ignoreCase: true, out var level) ? level : LogLevel.Info;
}
