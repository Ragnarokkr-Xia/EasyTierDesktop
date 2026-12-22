namespace EasyTierDesktop.Backend.Interop;

public sealed record FfiInstanceRef(string Name, string Id);

public sealed record FfiInstanceInfo(string Name, string Json);

public sealed record ConfigServerEvent(
    string Event,
    bool Success,
    string InstanceId,
    string InstanceName,
    string NetworkName,
    string? Error);

public interface IFfiRuntime : IAsyncDisposable
{
    bool IsAvailable { get; }

    string? UnavailableReason { get; }

    string Version { get; }

    event Action<ConfigServerEvent>? ConfigServerEvent;

    Task ParseConfigAsync(string toml, CancellationToken ct = default);

    Task RunNetworkInstanceAsync(string toml, CancellationToken ct = default);

    Task DeleteNetworkInstancesAsync(IReadOnlyList<string> names, CancellationToken ct = default);

    Task<IReadOnlyList<FfiInstanceRef>> ListInstancesAsync(int max = 64, CancellationToken ct = default);

    Task<IReadOnlyList<FfiInstanceInfo>> CollectNetworkInfosAsync(int max = 64, CancellationToken ct = default);

    Task<string> CallJsonRpcAsync(
        string service,
        string method,
        string domain,
        string payloadJson,
        CancellationToken ct = default);

    Task StartConfigServerClientAsync(
        string url,
        string hostname,
        string machineId,
        bool secureMode,
        CancellationToken ct = default);

    Task StopConfigServerClientAsync(CancellationToken ct = default);

    Task<bool> IsConfigServerClientConnectedAsync(CancellationToken ct = default);
}
