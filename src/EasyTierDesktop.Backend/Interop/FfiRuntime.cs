using System.Runtime.InteropServices;
using System.Text.Json;
using EasyTierDesktop.Backend.Domain;
using EasyTierDesktop.Contracts.Dto;

namespace EasyTierDesktop.Backend.Interop;

public sealed class FfiRuntime : IFfiRuntime
{
    private const int MaxPairCapacity = 4096;

    // Static, permanently rooted callback so the native function pointer stays
    // valid for the lifetime of the library.
    private static readonly ConfigServerEventCallback NativeCallback = OnNativeEvent;

    private static readonly object CallbackTableSync = new();
    private static readonly Dictionary<long, WeakReference<FfiRuntime>> CallbackTable = new();
    private static long s_nextCallbackToken;

    private readonly INativeFfi _native;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly long _callbackToken;
    private bool _configServerStarted;
    private int _disposed;

    public FfiRuntime() : this(new NativeEasyTierFfi())
    {
    }

    internal FfiRuntime(INativeFfi native)
    {
        _native = native;
        lock (CallbackTableSync)
        {
            _callbackToken = ++s_nextCallbackToken;
            CallbackTable[_callbackToken] = new WeakReference<FfiRuntime>(this);
        }
    }

    public bool IsAvailable => _native.IsAvailable;

    public string? UnavailableReason => _native.UnavailableReason;

    public string Version => _native.Version;

    public event Action<ConfigServerEvent>? ConfigServerEvent;

    public async Task ParseConfigAsync(string toml, CancellationToken ct = default)
    {
        using (await EnterAsync(ct).ConfigureAwait(false))
        {
            ThrowIfFailed(_native.ParseConfig(toml), "EasyTier FFI call failed: parse_config");
        }
    }

    public async Task RunNetworkInstanceAsync(string toml, CancellationToken ct = default)
    {
        using (await EnterAsync(ct).ConfigureAwait(false))
        {
            ThrowIfFailed(_native.RunNetworkInstance(toml), "EasyTier FFI call failed: run_network_instance");
        }
    }

    public async Task DeleteNetworkInstancesAsync(IReadOnlyList<string> names, CancellationToken ct = default)
    {
        using (await EnterAsync(ct).ConfigureAwait(false))
        {
            ThrowIfFailed(_native.DeleteNetworkInstances(names), "EasyTier FFI call failed: delete_network_instance");
        }
    }

    public async Task<IReadOnlyList<FfiInstanceRef>> ListInstancesAsync(int max = 64, CancellationToken ct = default)
    {
        using (await EnterAsync(ct).ConfigureAwait(false))
        {
            return ReadPairs(
                max,
                _native.ListInstances,
                static (name, id) => new FfiInstanceRef(name, id),
                "EasyTier FFI call failed: list_instance");
        }
    }

    public async Task<IReadOnlyList<FfiInstanceInfo>> CollectNetworkInfosAsync(int max = 64, CancellationToken ct = default)
    {
        using (await EnterAsync(ct).ConfigureAwait(false))
        {
            return ReadPairs(
                max,
                _native.CollectNetworkInfos,
                static (name, json) => new FfiInstanceInfo(name, json),
                "EasyTier FFI call failed: collect_network_infos");
        }
    }

    public async Task<string> CallJsonRpcAsync(
        string service,
        string method,
        string domain,
        string payloadJson,
        CancellationToken ct = default)
    {
        using (await EnterAsync(ct).ConfigureAwait(false))
        {
            var result = _native.CallJsonRpc(service, method, domain, payloadJson, out var responsePtr);
            try
            {
                if (result != 0)
                {
                    ThrowIfFailed(result, "EasyTier FFI call failed: call_json_rpc");
                }

                return CopyNativeString(responsePtr);
            }
            finally
            {
                FreeIfNeeded(responsePtr);
            }
        }
    }

    public async Task StartConfigServerClientAsync(
        string url,
        string hostname,
        string machineId,
        bool secureMode,
        CancellationToken ct = default)
    {
        using (await EnterAsync(ct).ConfigureAwait(false))
        {
            var result = _native.StartConfigServerClient(
                url,
                hostname,
                machineId,
                secureMode,
                NativeCallback,
                new IntPtr(_callbackToken));
            ThrowIfFailed(result, "EasyTier FFI call failed: start_config_server_client");
            _configServerStarted = true;
        }
    }

    public async Task StopConfigServerClientAsync(CancellationToken ct = default)
    {
        using (await EnterAsync(ct).ConfigureAwait(false))
        {
            ThrowIfFailed(_native.StopConfigServerClient(), "EasyTier FFI call failed: stop_config_server_client");
            _configServerStarted = false;
        }
    }

    public async Task<bool> IsConfigServerClientConnectedAsync(CancellationToken ct = default)
    {
        using (await EnterAsync(ct).ConfigureAwait(false))
        {
            var result = _native.IsConfigServerClientConnected();
            if (result < 0)
            {
                ThrowIfFailed(result, "EasyTier FFI call failed: is_config_server_client_connected");
            }

            return result > 0;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_configServerStarted && _native.IsAvailable)
            {
                try
                {
                    _native.StopConfigServerClient();
                }
                catch
                {
                    // Best-effort teardown; native errors must not prevent disposal.
                }

                _configServerStarted = false;
            }

            lock (CallbackTableSync)
            {
                CallbackTable.Remove(_callbackToken);
            }

            _native.Dispose();
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<IDisposable> EnterAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        if (Volatile.Read(ref _disposed) != 0)
        {
            _gate.Release();
            throw new ObjectDisposedException(nameof(FfiRuntime));
        }

        if (!_native.IsAvailable)
        {
            _gate.Release();
            throw new DomainException(
                ErrorCodes.FfiUnavailable,
                _native.UnavailableReason ?? "EasyTier FFI library is unavailable.");
        }

        return new GateScope(_gate);
    }

    private List<T> ReadPairs<T>(
        int initialMax,
        Func<KeyValuePair[], int, int> invoke,
        Func<string, string, T> map,
        string fallback)
    {
        var capacity = Math.Max(1, initialMax);
        while (true)
        {
            var buffer = new KeyValuePair[capacity];
            var count = invoke(buffer, capacity);
            var retry = false;
            List<T>? result = null;
            try
            {
                if (count < 0)
                {
                    ThrowIfFailed(count, fallback);
                }

                if (count > capacity)
                {
                    count = capacity;
                }

                if (count == capacity && capacity < MaxPairCapacity)
                {
                    capacity = Math.Min(capacity * 2, MaxPairCapacity);
                    retry = true;
                }
                else
                {
                    result = new List<T>(count);
                    for (var i = 0; i < count; i++)
                    {
                        var keyPtr = buffer[i].Key;
                        var valuePtr = buffer[i].Value;
                        try
                        {
                            var key = CopyNativeString(keyPtr);
                            var value = CopyNativeString(valuePtr);
                            result.Add(map(key, value));
                        }
                        finally
                        {
                            FreeIfNeeded(keyPtr);
                            FreeIfNeeded(valuePtr);
                            buffer[i] = default;
                        }
                    }
                }
            }
            finally
            {
                FreePairs(buffer);
            }

            if (!retry)
            {
                return result!;
            }
        }
    }

    private void FreePairs(KeyValuePair[] buffer)
    {
        for (var i = 0; i < buffer.Length; i++)
        {
            var keyPtr = buffer[i].Key;
            var valuePtr = buffer[i].Value;
            buffer[i] = default;
            FreeIfNeeded(keyPtr);
            FreeIfNeeded(valuePtr);
        }
    }

    private void FreeIfNeeded(IntPtr ptr)
    {
        if (ptr != IntPtr.Zero)
        {
            _native.FreeString(ptr);
        }
    }

    private string CopyNativeString(IntPtr ptr)
    {
        if (ptr == IntPtr.Zero)
        {
            return string.Empty;
        }

        return Marshal.PtrToStringUTF8(ptr) ?? string.Empty;
    }

    private void ThrowIfFailed(int result, string fallback)
    {
        if (result == 0)
        {
            return;
        }

        string? message = null;
        _native.GetErrorMessage(out var ptr);
        if (ptr != IntPtr.Zero)
        {
            try
            {
                message = Marshal.PtrToStringUTF8(ptr);
            }
            finally
            {
                _native.FreeString(ptr);
            }
        }

        if (string.IsNullOrWhiteSpace(message))
        {
            message = fallback;
        }

        throw new DomainException(ErrorCodes.FfiError, message);
    }

    private static void OnNativeEvent(IntPtr eventJson, IntPtr userData)
    {
        try
        {
            if (eventJson == IntPtr.Zero || userData == IntPtr.Zero)
            {
                return;
            }

            var token = userData.ToInt64();
            FfiRuntime? target;
            lock (CallbackTableSync)
            {
                target = CallbackTable.TryGetValue(token, out var weak) &&
                         weak.TryGetTarget(out var runtime)
                    ? runtime
                    : null;
            }

            if (target is null || Volatile.Read(ref target._disposed) != 0)
            {
                return;
            }

            var json = Marshal.PtrToStringUTF8(eventJson);
            if (string.IsNullOrWhiteSpace(json) || !TryParseCallbackEvent(json, out var evt))
            {
                return;
            }

            target.RaiseConfigServerEvent(evt);
        }
        catch
        {
            // Never let an exception cross the native callback boundary.
        }
    }

    private static bool TryParseCallbackEvent(string json, out ConfigServerEvent evt)
    {
        evt = default!;
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            if (!root.TryGetProperty("event", out var eventElement) ||
                eventElement.ValueKind != JsonValueKind.String)
            {
                return false;
            }

            var eventName = eventElement.GetString();
            if (string.IsNullOrEmpty(eventName))
            {
                return false;
            }

            var success = root.TryGetProperty("success", out var successElement) &&
                          successElement.ValueKind == JsonValueKind.True;
            var instanceId = GetString(root, "instance_id");
            var instanceName = GetString(root, "instance_name");
            var networkName = GetString(root, "network_name");
            string? error = null;
            if (root.TryGetProperty("error", out var errorElement) &&
                errorElement.ValueKind == JsonValueKind.String)
            {
                error = errorElement.GetString();
            }

            evt = new ConfigServerEvent(
                eventName,
                success,
                instanceId,
                instanceName,
                networkName,
                error);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static string GetString(JsonElement root, string propertyName)
    {
        return root.TryGetProperty(propertyName, out var element) &&
               element.ValueKind == JsonValueKind.String
            ? element.GetString() ?? string.Empty
            : string.Empty;
    }

    private void RaiseConfigServerEvent(ConfigServerEvent evt)
    {
        try
        {
            ConfigServerEvent?.Invoke(evt);
        }
        catch
        {
            // Subscriber failures must not cross the native callback boundary.
        }
    }

    private sealed class GateScope : IDisposable
    {
        private SemaphoreSlim? _gate;

        public GateScope(SemaphoreSlim gate)
        {
            _gate = gate;
        }

        public void Dispose()
        {
            var gate = Interlocked.Exchange(ref _gate, null);
            gate?.Release();
        }
    }
}
