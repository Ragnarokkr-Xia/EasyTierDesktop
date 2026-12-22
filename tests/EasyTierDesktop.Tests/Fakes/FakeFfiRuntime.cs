using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using EasyTierDesktop.Backend.Interop;

namespace EasyTierDesktop.Tests.Fakes;

/// <summary>
/// In-memory, scriptable <see cref="IFfiRuntime"/> for service tests.
/// All state is guarded by a single lock; async methods complete synchronously.
/// </summary>
public sealed class FakeFfiRuntime : IFfiRuntime
{
    private readonly object _sync = new();
    private readonly Dictionary<string, string> _runningInfos = new(StringComparer.Ordinal);
    private readonly Queue<Exception?> _runQueue = new();
    private readonly Queue<Exception?> _deleteQueue = new();
    private readonly Queue<(IReadOnlyList<FfiInstanceInfo>? Result, Exception? Error)> _collectQueue = new();
    private readonly Queue<Exception?> _parseQueue = new();
    private readonly Queue<(string? Result, Exception? Error)> _rpcQueue = new();
    private readonly Queue<Exception?> _configServerStartQueue = new();
    private readonly Queue<Exception?> _configServerStopQueue = new();
    private readonly Queue<bool> _connectedQueue = new();
    private readonly Queue<Exception?> _connectedErrorQueue = new();
    private readonly List<string> _runTomls = new();
    private readonly List<IReadOnlyList<string>> _deleteNameHistory = new();
    private readonly List<string> _deletedNames = new();
    private readonly List<(string Url, string Hostname, string MachineId, bool SecureMode)> _configServerStarts = new();

    private int _runCalls;
    private int _deleteCalls;
    private int _collectCalls;
    private int _parseConfigCalls;
    private int _listInstancesCalls;
    private int _callJsonRpcCalls;
    private int _startConfigServerCalls;
    private int _stopConfigServerCalls;
    private int _isConfigServerClientConnectedCalls;

    public bool IsAvailable { get; set; } = true;
    public string? UnavailableReason { get; set; }
    public string Version { get; set; } = "2.7.1-fake";
    public bool ConfigServerConnected { get; set; }
    public bool ConfigServerStarted { get; private set; }
    public bool Disposed { get; private set; }
    public string? LastParsedToml { get; private set; }
    public string? LastJsonRpcService { get; private set; }
    public string? LastJsonRpcMethod { get; private set; }
    public string? LastJsonRpcDomain { get; private set; }
    public string? LastJsonRpcPayload { get; private set; }

    public event Action<ConfigServerEvent>? ConfigServerEvent;

    public int RunCalls => Volatile.Read(ref _runCalls);
    public int DeleteCalls => Volatile.Read(ref _deleteCalls);
    public int CollectCalls => Volatile.Read(ref _collectCalls);
    public int ParseConfigCalls => Volatile.Read(ref _parseConfigCalls);
    public int ListInstancesCalls => Volatile.Read(ref _listInstancesCalls);
    public int CallJsonRpcCalls => Volatile.Read(ref _callJsonRpcCalls);
    public int StartConfigServerCalls => Volatile.Read(ref _startConfigServerCalls);
    public int StopConfigServerCalls => Volatile.Read(ref _stopConfigServerCalls);
    public int IsConfigServerClientConnectedCalls => Volatile.Read(ref _isConfigServerClientConnectedCalls);

    public IReadOnlyList<string> RunTomls
    {
        get { lock (_sync) return _runTomls.ToList(); }
    }

    public string LastToml
    {
        get { lock (_sync) return _runTomls.Count > 0 ? _runTomls[^1] : ""; }
    }

    public IReadOnlyList<IReadOnlyList<string>> DeleteCallsList
    {
        get { lock (_sync) return _deleteNameHistory.ToList(); }
    }

    public IReadOnlyList<string> DeletedNames
    {
        get { lock (_sync) return _deletedNames.ToList(); }
    }

    public IReadOnlyList<(string Url, string Hostname, string MachineId, bool SecureMode)> ConfigServerStarts
    {
        get { lock (_sync) return _configServerStarts.ToList(); }
    }

    public void SetRunningInfo(string name, string json)
    {
        lock (_sync) _runningInfos[name] = json;
    }

    public void RemoveRunningInfo(string name)
    {
        lock (_sync) _runningInfos.Remove(name);
    }

    public void ClearRunningInfos()
    {
        lock (_sync) _runningInfos.Clear();
    }

    public bool HasRunningInfo(string name)
    {
        lock (_sync) return _runningInfos.ContainsKey(name);
    }

    public IReadOnlyDictionary<string, string> RunningInfoSnapshot
    {
        get { lock (_sync) return new Dictionary<string, string>(_runningInfos, StringComparer.Ordinal); }
    }

    public void EnqueueRunSuccess() => EnqueueRunResult(null);

    public void EnqueueRunError(Exception error) => EnqueueRunResult(error);

    public void EnqueueRunResult(Exception? error)
    {
        lock (_sync) _runQueue.Enqueue(error);
    }

    public void EnqueueDeleteSuccess() => EnqueueDeleteResult(null);

    public void EnqueueDeleteError(Exception error) => EnqueueDeleteResult(error);

    public void EnqueueDeleteResult(Exception? error)
    {
        lock (_sync) _deleteQueue.Enqueue(error);
    }

    public void EnqueueCollectError(Exception error)
    {
        lock (_sync) _collectQueue.Enqueue((null, error));
    }

    public void EnqueueCollectResult(IEnumerable<FfiInstanceInfo> result)
    {
        lock (_sync) _collectQueue.Enqueue((result.ToList(), null));
    }

    public void EnqueueParseConfigError(Exception error)
    {
        lock (_sync) _parseQueue.Enqueue(error);
    }

    public void EnqueueJsonRpcResult(string result)
    {
        lock (_sync) _rpcQueue.Enqueue((result, null));
    }

    public void EnqueueJsonRpcError(Exception error)
    {
        lock (_sync) _rpcQueue.Enqueue((null, error));
    }

    public void EnqueueConfigServerStartError(Exception error)
    {
        lock (_sync) _configServerStartQueue.Enqueue(error);
    }

    public void EnqueueConfigServerStopError(Exception error)
    {
        lock (_sync) _configServerStopQueue.Enqueue(error);
    }

    public void EnqueueIsConnectedResult(bool connected)
    {
        lock (_sync) _connectedQueue.Enqueue(connected);
    }

    public void EnqueueIsConnectedError(Exception error)
    {
        lock (_sync) _connectedErrorQueue.Enqueue(error);
    }

    public void EmitConfigServerEvent(ConfigServerEvent evt)
    {
        ConfigServerEvent?.Invoke(evt);
    }

    public Task ParseConfigAsync(string toml, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        Interlocked.Increment(ref _parseConfigCalls);
        Exception? error = null;
        lock (_sync)
        {
            LastParsedToml = toml;
            if (_parseQueue.Count > 0)
            {
                error = _parseQueue.Dequeue();
            }
        }

        if (error is not null)
        {
            throw error;
        }

        return Task.CompletedTask;
    }

    public Task RunNetworkInstanceAsync(string toml, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        Interlocked.Increment(ref _runCalls);
        Exception? error = null;
        lock (_sync)
        {
            _runTomls.Add(toml);
            if (_runQueue.Count > 0)
            {
                error = _runQueue.Dequeue();
            }
        }

        if (error is not null)
        {
            throw error;
        }

        return Task.CompletedTask;
    }

    public Task DeleteNetworkInstancesAsync(IReadOnlyList<string> names, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        Interlocked.Increment(ref _deleteCalls);
        Exception? error = null;
        lock (_sync)
        {
            var copy = names.ToList();
            _deleteNameHistory.Add(copy);
            _deletedNames.AddRange(copy);
            if (_deleteQueue.Count > 0)
            {
                error = _deleteQueue.Dequeue();
            }

            if (error is null)
            {
                foreach (var name in copy)
                {
                    _runningInfos.Remove(name);
                }
            }
        }

        if (error is not null)
        {
            throw error;
        }

        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<FfiInstanceRef>> ListInstancesAsync(int max = 64, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        Interlocked.Increment(ref _listInstancesCalls);
        List<FfiInstanceRef> result;
        lock (_sync)
        {
            result = _runningInfos.Keys
                .OrderBy(name => name, StringComparer.Ordinal)
                .Take(max)
                .Select(name => new FfiInstanceRef(name, "id-" + name))
                .ToList();
        }

        return Task.FromResult<IReadOnlyList<FfiInstanceRef>>(result);
    }

    public Task<IReadOnlyList<FfiInstanceInfo>> CollectNetworkInfosAsync(int max = 64, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        Interlocked.Increment(ref _collectCalls);
        IReadOnlyList<FfiInstanceInfo> result;
        lock (_sync)
        {
            if (_collectQueue.Count > 0)
            {
                var step = _collectQueue.Dequeue();
                if (step.Error is not null)
                {
                    throw step.Error;
                }

                result = step.Result!;
            }
            else
            {
                result = _runningInfos
                    .OrderBy(kv => kv.Key, StringComparer.Ordinal)
                    .Take(max)
                    .Select(kv => new FfiInstanceInfo(kv.Key, kv.Value))
                    .ToList();
            }
        }

        return Task.FromResult(result);
    }

    public Task<string> CallJsonRpcAsync(
        string service,
        string method,
        string domain,
        string payloadJson,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        Interlocked.Increment(ref _callJsonRpcCalls);
        string result;
        lock (_sync)
        {
            LastJsonRpcService = service;
            LastJsonRpcMethod = method;
            LastJsonRpcDomain = domain;
            LastJsonRpcPayload = payloadJson;
            if (_rpcQueue.Count > 0)
            {
                var step = _rpcQueue.Dequeue();
                if (step.Error is not null)
                {
                    throw step.Error;
                }

                result = step.Result!;
            }
            else
            {
                result = "{}";
            }
        }

        return Task.FromResult(result);
    }

    public Task StartConfigServerClientAsync(
        string url,
        string hostname,
        string machineId,
        bool secureMode,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        Interlocked.Increment(ref _startConfigServerCalls);
        Exception? error = null;
        lock (_sync)
        {
            _configServerStarts.Add((url, hostname, machineId, secureMode));
            if (_configServerStartQueue.Count > 0)
            {
                error = _configServerStartQueue.Dequeue();
            }
            else
            {
                ConfigServerStarted = true;
            }
        }

        if (error is not null)
        {
            throw error;
        }

        return Task.CompletedTask;
    }

    public Task StopConfigServerClientAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        Interlocked.Increment(ref _stopConfigServerCalls);
        Exception? error = null;
        lock (_sync)
        {
            if (_configServerStopQueue.Count > 0)
            {
                error = _configServerStopQueue.Dequeue();
            }
            else
            {
                ConfigServerStarted = false;
            }
        }

        if (error is not null)
        {
            throw error;
        }

        return Task.CompletedTask;
    }

    public Task<bool> IsConfigServerClientConnectedAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        Interlocked.Increment(ref _isConfigServerClientConnectedCalls);
        Exception? error = null;
        bool result;
        lock (_sync)
        {
            if (_connectedErrorQueue.Count > 0)
            {
                error = _connectedErrorQueue.Dequeue();
            }

            if (error is not null)
            {
                result = false;
            }
            else if (_connectedQueue.Count > 0)
            {
                result = _connectedQueue.Dequeue();
            }
            else
            {
                result = ConfigServerConnected;
            }
        }

        if (error is not null)
        {
            throw error;
        }

        return Task.FromResult(result);
    }

    public ValueTask DisposeAsync()
    {
        Disposed = true;
        return ValueTask.CompletedTask;
    }
}
