using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using EasyTierDesktop.Backend.Domain;
using EasyTierDesktop.Contracts.Dto;
using EasyTierDesktop.Contracts.Protocol;

namespace EasyTierDesktop.Backend.Storage;

public sealed class ConfigRepository
{
    private readonly AppDatabase _db;

    public ConfigRepository(AppDatabase db)
    {
        _db = db;
    }

    public IReadOnlyList<NetworkConfig> List(Action<string>? warning = null)
    {
        var configs = new List<NetworkConfig>();
        var warnings = new List<string>();
        using (var connection = _db.OpenConnection())
        using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                SELECT instance_name, config_json FROM network_configs
                ORDER BY created_at ASC, instance_name ASC
                """;

            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var instanceName = reader.GetString(0);
                var json = reader.GetString(1);
                try
                {
                    configs.Add(Deserialize(json));
                }
                catch (DomainException ex)
                {
                    warnings.Add($"Skipping malformed stored config '{instanceName}': {ex.Message}");
                }
            }
        }

        if (warning is not null)
        {
            foreach (var message in warnings)
            {
                try
                {
                    warning(message);
                }
                catch
                {
                    // Warning callbacks must not break config listing.
                }
            }
        }

        return configs;
    }

    public NetworkConfig? Get(string instanceName)
    {
        using var connection = _db.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT config_json FROM network_configs WHERE instance_name = $name";
        command.Parameters.AddWithValue("$name", instanceName);
        var result = command.ExecuteScalar();
        return result is string json ? Deserialize(json) : null;
    }

    public bool Exists(string instanceName)
    {
        using var connection = _db.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1 FROM network_configs WHERE instance_name = $name LIMIT 1";
        command.Parameters.AddWithValue("$name", instanceName);
        return command.ExecuteScalar() is not null;
    }

    public void Upsert(NetworkConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);

        var now = NowString();
        var json = JsonSerializer.Serialize(config, ProtocolJson.Options);

        using var connection = _db.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO network_configs (instance_name, display_name, config_json, created_at, updated_at)
            VALUES ($name, $displayName, $json, $now, $now)
            ON CONFLICT(instance_name) DO UPDATE SET
                display_name = excluded.display_name,
                config_json = excluded.config_json,
                updated_at = excluded.updated_at
            """;
        command.Parameters.AddWithValue("$name", config.InstanceName);
        command.Parameters.AddWithValue("$displayName", config.DisplayName ?? "");
        command.Parameters.AddWithValue("$json", json);
        command.Parameters.AddWithValue("$now", now);
        command.ExecuteNonQuery();
    }

    public bool Rename(string instanceName, string displayName)
    {
        using var connection = _db.OpenConnection();
        using var transaction = connection.BeginTransaction();

        string? json;
        using (var select = connection.CreateCommand())
        {
            select.Transaction = transaction;
            select.CommandText = "SELECT config_json FROM network_configs WHERE instance_name = $name";
            select.Parameters.AddWithValue("$name", instanceName);
            json = select.ExecuteScalar() as string;
        }

        if (json is null)
        {
            return false;
        }

        var config = Deserialize(json);
        config.DisplayName = displayName ?? "";

        using (var update = connection.CreateCommand())
        {
            update.Transaction = transaction;
            update.CommandText = """
                UPDATE network_configs
                SET display_name = $displayName, config_json = $json, updated_at = $now
                WHERE instance_name = $name
                """;
            update.Parameters.AddWithValue("$name", instanceName);
            update.Parameters.AddWithValue("$displayName", displayName ?? "");
            update.Parameters.AddWithValue("$json", JsonSerializer.Serialize(config, ProtocolJson.Options));
            update.Parameters.AddWithValue("$now", NowString());
            var affected = update.ExecuteNonQuery();
            transaction.Commit();
            return affected > 0;
        }
    }

    public bool Delete(string instanceName)
    {
        using var connection = _db.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM network_configs WHERE instance_name = $name";
        command.Parameters.AddWithValue("$name", instanceName);
        return command.ExecuteNonQuery() > 0;
    }

    public string GenerateUniqueInstanceName()
    {
        while (true)
        {
            var candidate = "ET-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(4)).ToLowerInvariant();
            if (!Exists(candidate))
            {
                return candidate;
            }
        }
    }

    private static NetworkConfig Deserialize(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            throw new DomainException(ErrorCodes.ValidationFailed, "Stored network config is empty.");
        }

        try
        {
            var config = JsonSerializer.Deserialize<NetworkConfig>(json, ProtocolJson.Options)
                ?? throw new DomainException(ErrorCodes.ValidationFailed, "Stored network config is empty.");
            return NetworkConfigNormalizer.Normalize(config);
        }
        catch (JsonException ex)
        {
            throw new DomainException(ErrorCodes.ValidationFailed, $"Stored network config is malformed: {ex.Message}");
        }
        catch (NotSupportedException ex)
        {
            throw new DomainException(ErrorCodes.ValidationFailed, $"Stored network config is malformed: {ex.Message}");
        }
    }

    private static string NowString() => DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);
}
