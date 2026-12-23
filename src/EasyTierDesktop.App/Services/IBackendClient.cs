using System.Text.Json;
using EasyTierDesktop.Contracts.Dto;

namespace EasyTierDesktop.App.Services;

public sealed class DomainException : Exception
{
    public string Code { get; }

    public DomainException(string code, string message) : base(message)
    {
        Code = code;
    }
}

public interface IBackendClient : IAsyncDisposable
{
    event Action<string, JsonElement>? EventReceived;

    event Action? ConnectionLost;

    bool IsConnected { get; }

    string? LastError { get; }

    Task EnsureConnectedAsync(CancellationToken ct = default);

    Task StartBackendAndConnectAsync(CancellationToken ct = default);

    Task<SystemInfo> HelloAsync(CancellationToken ct = default);

    Task StopBackendAsync(CancellationToken ct = default);

    Task<ConfigListResult> ConfigListAsync(CancellationToken ct = default);

    Task<NetworkConfig> ConfigGetAsync(string instanceName, CancellationToken ct = default);

    Task<InstanceNameResult> ConfigCreateAsync(string? locale = null, CancellationToken ct = default);

    Task ConfigSaveAsync(NetworkConfig config, CancellationToken ct = default);

    Task ConfigRenameAsync(string instanceName, string displayName, CancellationToken ct = default);

    Task ConfigDeleteAsync(string instanceName, CancellationToken ct = default);

    Task<NetworkConfig> ConfigResetAsync(string instanceName, CancellationToken ct = default);

    Task<InstanceNameResult> ConfigImportFileAsync(string path, CancellationToken ct = default);

    Task<PathResult> ConfigExportFileAsync(string instanceName, string path, CancellationToken ct = default);

    Task<InstanceStateResult> NetworkStartAsync(string instanceName, CancellationToken ct = default);

    Task<InstanceStateResult> NetworkStopAsync(string instanceName, CancellationToken ct = default);

    Task<RuntimeSnapshot> RuntimeSnapshotAsync(string instanceName, CancellationToken ct = default);

    Task<PathResult> RuntimeExportLogsAsync(string instanceName, string path, CancellationToken ct = default);

    Task<ConfigServerStatus> ConfigServerGetStateAsync(CancellationToken ct = default);

    Task<ConfigServerStatus> ConfigServerUpdateSettingsAsync(ConfigServerSettings settings, CancellationToken ct = default);

    Task<ConfigServerStatus> ConfigServerConnectAsync(CancellationToken ct = default);

    Task<ConfigServerStatus> ConfigServerDisconnectAsync(CancellationToken ct = default);

    Task<List<AppLogEntry>> LogListAsync(string level = "all", int? limit = null, CancellationToken ct = default);

    Task LogClearAsync(CancellationToken ct = default);

    Task<AppSettings> SettingsGetAsync(CancellationToken ct = default);

    Task<AppSettings> SettingsUpdateAsync(AppSettings settings, CancellationToken ct = default);

    Task<JsonElement> SendAsync(string op, object? payload = null, CancellationToken ct = default);
}
