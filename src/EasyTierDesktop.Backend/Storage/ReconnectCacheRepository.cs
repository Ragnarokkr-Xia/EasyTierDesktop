using System.Globalization;

namespace EasyTierDesktop.Backend.Storage;

public sealed class ReconnectCacheRepository
{
    private readonly AppDatabase _db;

    public ReconnectCacheRepository(AppDatabase db)
    {
        _db = db;
    }

    public IReadOnlyDictionary<string, string> LoadAll()
    {
        // Schema has only updated_at; order deterministically by update time then name.
        using var connection = _db.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT instance_name, config_json FROM reconnect_cache
            ORDER BY updated_at ASC, instance_name ASC
            """;

        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            result[reader.GetString(0)] = reader.GetString(1);
        }

        return result;
    }

    public void Put(string name, string configJson)
    {
        using var connection = _db.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO reconnect_cache (instance_name, config_json, updated_at)
            VALUES ($name, $json, $now)
            ON CONFLICT(instance_name) DO UPDATE SET
                config_json = excluded.config_json,
                updated_at = excluded.updated_at
            """;
        command.Parameters.AddWithValue("$name", name);
        command.Parameters.AddWithValue("$json", configJson ?? "");
        command.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        command.ExecuteNonQuery();
    }

    public void Remove(string name)
    {
        using var connection = _db.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM reconnect_cache WHERE instance_name = $name";
        command.Parameters.AddWithValue("$name", name);
        command.ExecuteNonQuery();
    }

    public void Clear()
    {
        using var connection = _db.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM reconnect_cache";
        command.ExecuteNonQuery();
    }
}
