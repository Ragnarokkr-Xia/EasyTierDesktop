using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using EasyTierDesktop.Backend.Domain;
using EasyTierDesktop.Backend.Interop;
using EasyTierDesktop.Contracts.Dto;
using Xunit;
using NativeKeyValuePair = EasyTierDesktop.Backend.Interop.KeyValuePair;

namespace EasyTierDesktop.Tests.Interop;

public class FfiRuntimeTests
{
    private sealed class FakeNativeFfi : INativeFfi
    {
        private readonly object _sync = new();
        private int _currentConcurrency;
        private int _maxConcurrency;
        private readonly HashSet<IntPtr> _allocated = new();

        public bool IsAvailable { get; set; } = true;
        public string? UnavailableReason { get; set; }
        public string Version { get; set; } = "test-version";

        public int ParseConfigResult { get; set; }
        public string? ErrorMessage { get; set; }
        public int ErrorMessageRequests { get; private set; }
        public int ParseConfigDelayMs { get; set; }
        public ManualResetEventSlim? ParseEntered { get; set; }
        public ManualResetEventSlim? ParseGate { get; set; }

        public int RunResult { get; set; }
        public int DeleteResult { get; set; }
        public int ListResult { get; set; }
        public int CollectResult { get; set; }
        public int StartResult { get; set; }
        public int StopResult { get; set; }
        public int StopCallCount { get; private set; }
        public Action? OnStop { get; set; }
        public int ConnectedResult { get; set; }
        public int RpcResult { get; set; }
        public string RpcResponseJson { get; set; } = "{}";

        public List<(string Name, string Id)> ListItems { get; } = new();
        public List<(string Name, string Json)> CollectItems { get; } = new();
        public bool CollectTruncatesAtCapacity { get; set; }
        public List<int> CollectCapacities { get; } = new();
        public List<string> Calls { get; } = new();
        public List<IReadOnlyList<string>> DeletedNames { get; } = new();
        public List<IntPtr> FreedStrings { get; } = new();
        public int DoubleFreeCount { get; private set; }
        public int MaxConcurrency => _maxConcurrency;
        public int ParseCallCount { get; private set; }

        public string? StartedUrl { get; private set; }
        public string? StartedHostname { get; private set; }
        public string? StartedMachineId { get; private set; }
        public bool StartedSecureMode { get; private set; }
        public IntPtr StartedUserData { get; private set; }
        public ConfigServerEventCallback? StoredCallback { get; private set; }

        public int ListInstances(NativeKeyValuePair[] infos, int maxLength)
        {
            Calls.Add("list:" + maxLength);
            if (ListResult != 0)
            {
                return ListResult;
            }

            var count = Math.Min(ListItems.Count, maxLength);
            for (var i = 0; i < count; i++)
            {
                infos[i] = new NativeKeyValuePair
                {
                    Key = AllocateUtf8(ListItems[i].Name),
                    Value = AllocateUtf8(ListItems[i].Id),
                };
            }

            return count;
        }

        public int CollectNetworkInfos(NativeKeyValuePair[] infos, int maxLength)
        {
            Calls.Add("collect:" + maxLength);
            CollectCapacities.Add(maxLength);
            if (CollectResult != 0)
            {
                return CollectResult;
            }

            var count = CollectTruncatesAtCapacity
                ? Math.Min(CollectItems.Count, maxLength)
                : CollectItems.Count;
            count = Math.Min(count, maxLength);
            for (var i = 0; i < count; i++)
            {
                infos[i] = new NativeKeyValuePair
                {
                    Key = AllocateUtf8(CollectItems[i].Name),
                    Value = AllocateUtf8(CollectItems[i].Json),
                };
            }

            return count;
        }

        public int CallJsonRpc(string serviceName, string methodName, string domainName, string payloadJson, out IntPtr responseJson)
        {
            Calls.Add($"rpc:{serviceName}:{methodName}:{domainName}:{payloadJson}");
            if (RpcResult != 0)
            {
                responseJson = IntPtr.Zero;
                return RpcResult;
            }

            responseJson = AllocateUtf8(RpcResponseJson);
            return 0;
        }

        public int ParseConfig(string cfgStr)
        {
            ParseCallCount++;
            var current = Interlocked.Increment(ref _currentConcurrency);
            UpdateMaxConcurrency(current);
            try
            {
                ParseEntered?.Set();
                if (ParseGate is not null)
                {
                    ParseGate.Wait(TimeSpan.FromSeconds(5));
                }

                if (ParseConfigDelayMs > 0)
                {
                    Thread.Sleep(ParseConfigDelayMs);
                }

                Calls.Add("parse:" + cfgStr);
                return ParseConfigResult;
            }
            finally
            {
                Interlocked.Decrement(ref _currentConcurrency);
            }
        }

        public int RunNetworkInstance(string cfgStr)
        {
            Calls.Add("run:" + cfgStr);
            return RunResult;
        }

        public int DeleteNetworkInstances(IReadOnlyList<string> names)
        {
            Calls.Add("delete:" + string.Join(",", names));
            DeletedNames.Add(names.ToArray());
            return DeleteResult;
        }

        public int StartConfigServerClient(string url, string hostname, string machineId, bool secureMode, ConfigServerEventCallback callback, IntPtr userData)
        {
            Calls.Add("start-config-server");
            StartedUrl = url;
            StartedHostname = hostname;
            StartedMachineId = machineId;
            StartedSecureMode = secureMode;
            StartedUserData = userData;
            StoredCallback = callback;
            return StartResult;
        }

        public int StopConfigServerClient()
        {
            Calls.Add("stop-config-server");
            StopCallCount++;
            OnStop?.Invoke();
            return StopResult;
        }

        public int IsConfigServerClientConnected()
        {
            Calls.Add("is-connected");
            return ConnectedResult;
        }

        public void GetErrorMessage(out IntPtr message)
        {
            ErrorMessageRequests++;
            message = ErrorMessage is null ? IntPtr.Zero : AllocateUtf8(ErrorMessage);
        }

        public void FreeString(IntPtr ptr)
        {
            if (ptr == IntPtr.Zero)
            {
                return;
            }

            FreedStrings.Add(ptr);
            if (!_allocated.Remove(ptr))
            {
                DoubleFreeCount++;
                return;
            }

            Marshal.FreeCoTaskMem(ptr);
        }

        public void EmitCallbackEvent(string eventJson)
        {
            var callback = StoredCallback ?? throw new InvalidOperationException("No callback registered.");
            EmitCallbackEvent(callback, StartedUserData, eventJson);
        }

        public void EmitCallbackEvent(ConfigServerEventCallback callback, IntPtr userData, string eventJson)
        {
            var ptr = Marshal.StringToCoTaskMemUTF8(eventJson);
            try
            {
                callback(ptr, userData);
            }
            finally
            {
                Marshal.FreeCoTaskMem(ptr);
            }
        }

        public void Dispose()
        {
        }

        private IntPtr AllocateUtf8(string value)
        {
            var ptr = Marshal.StringToCoTaskMemUTF8(value);
            _allocated.Add(ptr);
            return ptr;
        }

        private void UpdateMaxConcurrency(int current)
        {
            while (true)
            {
                var observed = Volatile.Read(ref _maxConcurrency);
                if (current <= observed)
                {
                    return;
                }

                if (Interlocked.CompareExchange(ref _maxConcurrency, current, observed) == observed)
                {
                    return;
                }
            }
        }
    }

    [Fact]
    public async Task NativeFailure_ThrowsFfiError_WithNativeMessage_AndFreesErrorMessage()
    {
        var fake = new FakeNativeFfi
        {
            ParseConfigResult = -1,
            ErrorMessage = "failed to parse config: expected value",
        };
        await using var runtime = new FfiRuntime(fake);

        var ex = await Assert.ThrowsAsync<DomainException>(() => runtime.ParseConfigAsync("bad"));

        Assert.Equal(ErrorCodes.FfiError, ex.Code);
        Assert.Equal("failed to parse config: expected value", ex.Message);
        Assert.Equal(1, fake.ErrorMessageRequests);
        Assert.Single(fake.FreedStrings);
        Assert.NotEqual(IntPtr.Zero, fake.FreedStrings[0]);
        Assert.Equal(0, fake.DoubleFreeCount);
    }

    [Fact]
    public async Task NativeFailure_WithNullErrorMessage_ThrowsFallbackMessage()
    {
        var fake = new FakeNativeFfi
        {
            RunResult = -1,
            ErrorMessage = null,
        };
        await using var runtime = new FfiRuntime(fake);

        var ex = await Assert.ThrowsAsync<DomainException>(() => runtime.RunNetworkInstanceAsync("bad"));

        Assert.Equal(ErrorCodes.FfiError, ex.Code);
        Assert.False(string.IsNullOrWhiteSpace(ex.Message));
        Assert.Equal(1, fake.ErrorMessageRequests);
        Assert.Empty(fake.FreedStrings);
    }

    [Fact]
    public async Task NativeFailure_WithEmptyErrorMessage_ThrowsFallbackMessage()
    {
        var fake = new FakeNativeFfi
        {
            DeleteResult = -1,
            ErrorMessage = "   ",
        };
        await using var runtime = new FfiRuntime(fake);

        var ex = await Assert.ThrowsAsync<DomainException>(
            () => runtime.DeleteNetworkInstancesAsync(new[] { "inst" }));

        Assert.Equal(ErrorCodes.FfiError, ex.Code);
        Assert.False(string.IsNullOrWhiteSpace(ex.Message));
        Assert.Single(fake.FreedStrings);
    }

    [Fact]
    public async Task CallJsonRpc_Success_CopiesResponse_ThenFreesIt()
    {
        var fake = new FakeNativeFfi
        {
            RpcResponseJson = "{\"status\":\"ok\"}",
        };
        await using var runtime = new FfiRuntime(fake);

        var response = await runtime.CallJsonRpcAsync("api.instance", "ListPeer", "tcp", "{\"instance\":\"a\"}");

        Assert.Equal("{\"status\":\"ok\"}", response);
        Assert.Contains("rpc:api.instance:ListPeer:tcp:{\"instance\":\"a\"}", fake.Calls);
        Assert.Single(fake.FreedStrings);
        Assert.Equal(0, fake.DoubleFreeCount);
    }

    [Fact]
    public async Task CallJsonRpc_Failure_ThrowsFfiError_AndFreesErrorMessage()
    {
        var fake = new FakeNativeFfi
        {
            RpcResult = -1,
            ErrorMessage = "RPC Error: unknown method",
        };
        await using var runtime = new FfiRuntime(fake);

        var ex = await Assert.ThrowsAsync<DomainException>(
            () => runtime.CallJsonRpcAsync("api", "missing", "tcp", "{}"));

        Assert.Equal(ErrorCodes.FfiError, ex.Code);
        Assert.Equal("RPC Error: unknown method", ex.Message);
        Assert.Single(fake.FreedStrings);
    }

    [Fact]
    public async Task ListInstances_CopiesPairs_AndFreesEveryReturnedStringOnce()
    {
        var fake = new FakeNativeFfi();
        fake.ListItems.Add(("inst-a", "11111111-1111-1111-1111-111111111111"));
        fake.ListItems.Add(("inst-b", "22222222-2222-2222-2222-222222222222"));
        await using var runtime = new FfiRuntime(fake);

        var instances = await runtime.ListInstancesAsync();

        Assert.Equal(2, instances.Count);
        Assert.Equal(new FfiInstanceRef("inst-a", "11111111-1111-1111-1111-111111111111"), instances[0]);
        Assert.Equal(new FfiInstanceRef("inst-b", "22222222-2222-2222-2222-222222222222"), instances[1]);
        Assert.Equal(4, fake.FreedStrings.Count);
        Assert.Equal(4, fake.FreedStrings.Distinct().Count());
        Assert.Equal(0, fake.DoubleFreeCount);
    }

    [Fact]
    public async Task ListInstances_Failure_ThrowsFfiError_AndFreesErrorMessage()
    {
        var fake = new FakeNativeFfi
        {
            ListResult = -1,
            ErrorMessage = "cannot list instances from config server callback",
        };
        await using var runtime = new FfiRuntime(fake);

        var ex = await Assert.ThrowsAsync<DomainException>(() => runtime.ListInstancesAsync());

        Assert.Equal(ErrorCodes.FfiError, ex.Code);
        Assert.Equal("cannot list instances from config server callback", ex.Message);
        Assert.Single(fake.FreedStrings);
    }

    [Fact]
    public async Task CollectNetworkInfos_RetriesWithLargerBuffer_WhenResultFillsCapacity()
    {
        var fake = new FakeNativeFfi
        {
            CollectTruncatesAtCapacity = true,
        };
        fake.CollectItems.Add(("inst-a", "{\"running\":true}"));
        fake.CollectItems.Add(("inst-b", "{\"running\":false}"));
        fake.CollectItems.Add(("inst-c", "{\"running\":true}"));
        await using var runtime = new FfiRuntime(fake);

        var infos = await runtime.CollectNetworkInfosAsync(max: 2);

        Assert.Equal(3, infos.Count);
        Assert.Equal(new FfiInstanceInfo("inst-a", "{\"running\":true}"), infos[0]);
        Assert.Equal(new FfiInstanceInfo("inst-c", "{\"running\":true}"), infos[2]);
        Assert.Equal(new[] { 2, 4 }, fake.CollectCapacities);
        Assert.Equal(10, fake.FreedStrings.Count);
        Assert.Equal(0, fake.DoubleFreeCount);
    }

    [Fact]
    public async Task CollectNetworkInfos_Failure_ThrowsFfiError()
    {
        var fake = new FakeNativeFfi
        {
            CollectResult = -1,
            ErrorMessage = "failed to collect network infos: manager error",
        };
        await using var runtime = new FfiRuntime(fake);

        var ex = await Assert.ThrowsAsync<DomainException>(() => runtime.CollectNetworkInfosAsync());

        Assert.Equal(ErrorCodes.FfiError, ex.Code);
        Assert.Equal("failed to collect network infos: manager error", ex.Message);
        Assert.Single(fake.FreedStrings);
    }

    [Fact]
    public async Task DeleteNetworkInstances_PassesNames_AndConvertsFailure()
    {
        var okFake = new FakeNativeFfi();
        await using (var runtime = new FfiRuntime(okFake))
        {
            await runtime.DeleteNetworkInstancesAsync(new[] { "a", "b" });
        }

        Assert.Single(okFake.DeletedNames);
        Assert.Equal(new[] { "a", "b" }, okFake.DeletedNames[0]);

        var failFake = new FakeNativeFfi
        {
            DeleteResult = -1,
            ErrorMessage = "failed to delete instances: boom",
        };
        await using (var runtime = new FfiRuntime(failFake))
        {
            var ex = await Assert.ThrowsAsync<DomainException>(
                () => runtime.DeleteNetworkInstancesAsync(new[] { "a" }));
            Assert.Equal(ErrorCodes.FfiError, ex.Code);
            Assert.Equal("failed to delete instances: boom", ex.Message);
            Assert.Single(failFake.FreedStrings);
        }
    }

    [Fact]
    public async Task Unavailable_PropertiesReflectNative_AndEveryOperationThrowsFfiUnavailable()
    {
        var fake = new FakeNativeFfi
        {
            IsAvailable = false,
            UnavailableReason = "libeasytier_ffi.so could not be loaded: not found",
            Version = "unavailable",
        };
        await using var runtime = new FfiRuntime(fake);

        Assert.False(runtime.IsAvailable);
        Assert.Equal("libeasytier_ffi.so could not be loaded: not found", runtime.UnavailableReason);
        Assert.Equal("unavailable", runtime.Version);

        var operations = new Func<Task>[]
        {
            () => runtime.ParseConfigAsync("x"),
            () => runtime.RunNetworkInstanceAsync("x"),
            () => runtime.DeleteNetworkInstancesAsync(new[] { "x" }),
            () => runtime.ListInstancesAsync(),
            () => runtime.CollectNetworkInfosAsync(),
            () => runtime.CallJsonRpcAsync("s", "m", "tcp", "{}"),
            () => runtime.StartConfigServerClientAsync("udp://127.0.0.1:1/test", "h", "id", false),
            () => runtime.StopConfigServerClientAsync(),
            () => runtime.IsConfigServerClientConnectedAsync(),
        };

        foreach (var operation in operations)
        {
            var ex = await Assert.ThrowsAsync<DomainException>(operation);
            Assert.Equal(ErrorCodes.FfiUnavailable, ex.Code);
            Assert.Equal(fake.UnavailableReason, ex.Message);
        }

        Assert.Empty(fake.Calls);
    }

    [Fact]
    public async Task StartConfigServer_PassesArguments_AndCallbackParsesSuccessEventWithNullError()
    {
        var fake = new FakeNativeFfi();
        await using var runtime = new FfiRuntime(fake);
        var events = new List<ConfigServerEvent>();
        runtime.ConfigServerEvent += events.Add;

        await runtime.StartConfigServerClientAsync(
            "udp://127.0.0.1:59999/test",
            "my-host",
            "11111111-1111-1111-1111-111111111111",
            secureMode: true);

        Assert.Equal("udp://127.0.0.1:59999/test", fake.StartedUrl);
        Assert.Equal("my-host", fake.StartedHostname);
        Assert.Equal("11111111-1111-1111-1111-111111111111", fake.StartedMachineId);
        Assert.True(fake.StartedSecureMode);
        Assert.NotEqual(IntPtr.Zero, fake.StartedUserData);

        fake.EmitCallbackEvent(
            "{\"event\":\"run_network_instance\",\"success\":true,\"instance_id\":\"22222222-2222-2222-2222-222222222222\",\"instance_name\":\"remote-1\",\"network_name\":\"net-1\",\"error\":null}");

        var evt = Assert.Single(events);
        Assert.Equal("run_network_instance", evt.Event);
        Assert.True(evt.Success);
        Assert.Equal("22222222-2222-2222-2222-222222222222", evt.InstanceId);
        Assert.Equal("remote-1", evt.InstanceName);
        Assert.Equal("net-1", evt.NetworkName);
        Assert.Null(evt.Error);
        Assert.Empty(fake.FreedStrings);
    }

    [Fact]
    public async Task Callback_ParsesFailureEvent_WithErrorString()
    {
        var fake = new FakeNativeFfi();
        await using var runtime = new FfiRuntime(fake);
        var events = new List<ConfigServerEvent>();
        runtime.ConfigServerEvent += events.Add;

        await runtime.StartConfigServerClientAsync("udp://127.0.0.1:59999/test", "h", "id", false);
        fake.EmitCallbackEvent(
            "{\"event\":\"delete_network_instance\",\"success\":false,\"instance_id\":\"abc\",\"instance_name\":\"remote-2\",\"network_name\":\"net-2\",\"error\":\"permission denied\"}");

        var evt = Assert.Single(events);
        Assert.Equal("delete_network_instance", evt.Event);
        Assert.False(evt.Success);
        Assert.Equal("abc", evt.InstanceId);
        Assert.Equal("remote-2", evt.InstanceName);
        Assert.Equal("net-2", evt.NetworkName);
        Assert.Equal("permission denied", evt.Error);
    }

    [Fact]
    public async Task Callback_IgnoresMalformedJson_AndKeepsDeliveringLaterEvents()
    {
        var fake = new FakeNativeFfi();
        await using var runtime = new FfiRuntime(fake);
        var events = new List<ConfigServerEvent>();
        runtime.ConfigServerEvent += events.Add;

        await runtime.StartConfigServerClientAsync("udp://127.0.0.1:59999/test", "h", "id", false);

        fake.EmitCallbackEvent("not json {");
        fake.EmitCallbackEvent("{\"event\":\"run_network_instance\",\"success\":true}");

        var evt = Assert.Single(events);
        Assert.Equal("run_network_instance", evt.Event);
        Assert.True(evt.Success);
        Assert.Null(evt.Error);
    }

    [Fact]
    public async Task Callback_AfterDispose_DoesNotThrow_AndDoesNotRaiseEvent()
    {
        var fake = new FakeNativeFfi();
        var runtime = new FfiRuntime(fake);
        var events = new List<ConfigServerEvent>();
        runtime.ConfigServerEvent += events.Add;
        await runtime.StartConfigServerClientAsync("udp://127.0.0.1:59999/test", "h", "id", false);

        await runtime.DisposeAsync();

        Assert.Equal(1, fake.StopCallCount);
        var ex = Record.Exception(() => fake.EmitCallbackEvent(
            "{\"event\":\"run_network_instance\",\"success\":true,\"instance_id\":\"abc\",\"instance_name\":\"n\",\"network_name\":\"net\",\"error\":null}"));
        Assert.Null(ex);
        Assert.Empty(events);
    }

    [Fact]
    public async Task Dispose_StopsActiveConfigServerClient_AndStaleCallbackDoesNotAffectNewRuntime()
    {
        var fake = new FakeNativeFfi();
        var first = new FfiRuntime(fake);
        var firstEvents = new List<ConfigServerEvent>();
        first.ConfigServerEvent += firstEvents.Add;
        await first.StartConfigServerClientAsync("udp://127.0.0.1:59999/test", "h1", "id1", false);

        var staleCallback = fake.StoredCallback!;
        var staleUserData = fake.StartedUserData;
        var eventsDuringStop = 0;
        fake.OnStop = () =>
        {
            fake.EmitCallbackEvent(
                staleCallback,
                staleUserData,
                "{\"event\":\"delete_network_instance\",\"success\":true,\"instance_id\":\"old\",\"instance_name\":\"old\",\"network_name\":\"old\",\"error\":null}");
            eventsDuringStop = firstEvents.Count;
        };

        await first.DisposeAsync();

        Assert.Equal(1, fake.StopCallCount);
        Assert.Equal(0, eventsDuringStop);
        Assert.Empty(firstEvents);

        await using var second = new FfiRuntime(fake);
        var secondEvents = new List<ConfigServerEvent>();
        second.ConfigServerEvent += secondEvents.Add;
        await second.StartConfigServerClientAsync("udp://127.0.0.1:59999/test", "h2", "id2", false);
        Assert.NotEqual(staleUserData, fake.StartedUserData);

        var staleEvent = "{\"event\":\"run_network_instance\",\"success\":true,\"instance_id\":\"stale\",\"instance_name\":\"stale\",\"network_name\":\"stale\",\"error\":null}";
        var ex = Record.Exception(() => fake.EmitCallbackEvent(staleCallback, staleUserData, staleEvent));
        Assert.Null(ex);
        Assert.Empty(firstEvents);
        Assert.Empty(secondEvents);

        fake.EmitCallbackEvent(
            "{\"event\":\"run_network_instance\",\"success\":true,\"instance_id\":\"new\",\"instance_name\":\"new\",\"network_name\":\"new\",\"error\":null}");
        Assert.Empty(firstEvents);
        var evt = Assert.Single(secondEvents);
        Assert.Equal("new", evt.InstanceName);
    }

    [Fact]
    public async Task Dispose_WhenConfigServerStopFails_StillDisposes_AndIgnoresLaterCallbacks()
    {
        var fake = new FakeNativeFfi
        {
            StopResult = -1,
            ErrorMessage = "failed to delete config server instances: partial",
        };
        var runtime = new FfiRuntime(fake);
        var events = new List<ConfigServerEvent>();
        runtime.ConfigServerEvent += events.Add;
        await runtime.StartConfigServerClientAsync("udp://127.0.0.1:59999/test", "h", "id", false);

        var ex = await Record.ExceptionAsync(async () => await runtime.DisposeAsync());

        Assert.Null(ex);
        Assert.Equal(1, fake.StopCallCount);
        var callbackEx = Record.Exception(() => fake.EmitCallbackEvent(
            "{\"event\":\"run_network_instance\",\"success\":true,\"instance_id\":\"abc\",\"instance_name\":\"n\",\"network_name\":\"net\",\"error\":null}"));
        Assert.Null(callbackEx);
        Assert.Empty(events);
    }

    [Fact]
    public async Task Dispose_WithoutConfigServerClient_DoesNotStopNativeClient()
    {
        var fake = new FakeNativeFfi();
        var runtime = new FfiRuntime(fake);

        await runtime.DisposeAsync();

        Assert.Equal(0, fake.StopCallCount);
    }

    [Fact]
    public async Task StopConfigServerClient_ThrowsFfiError_OnFailure()
    {
        var fake = new FakeNativeFfi
        {
            StopResult = -1,
            ErrorMessage = "failed to delete config server instances: partial",
        };
        await using var runtime = new FfiRuntime(fake);

        var ex = await Assert.ThrowsAsync<DomainException>(() => runtime.StopConfigServerClientAsync());

        Assert.Equal(ErrorCodes.FfiError, ex.Code);
        Assert.Equal("failed to delete config server instances: partial", ex.Message);
        Assert.Single(fake.FreedStrings);
    }

    [Fact]
    public async Task IsConfigServerClientConnected_MapsNativeFlag()
    {
        var fake = new FakeNativeFfi();
        await using var runtime = new FfiRuntime(fake);

        fake.ConnectedResult = 0;
        Assert.False(await runtime.IsConfigServerClientConnectedAsync());

        fake.ConnectedResult = 1;
        Assert.True(await runtime.IsConfigServerClientConnectedAsync());
    }

    [Fact]
    public async Task OverlappingCalls_AreSerialized_ByGate()
    {
        var fake = new FakeNativeFfi
        {
            ParseConfigDelayMs = 40,
        };
        await using var runtime = new FfiRuntime(fake);

        var tasks = Enumerable.Range(0, 6)
            .Select(i => Task.Run(() => runtime.ParseConfigAsync("cfg-" + i)))
            .ToArray();

        await Task.WhenAll(tasks);

        Assert.Equal(1, fake.MaxConcurrency);
        Assert.Equal(6, fake.ParseCallCount);
    }

    [Fact]
    public async Task CanceledWaiter_DoesNotInvokeNative_WhileGateHeld()
    {
        using var entered = new ManualResetEventSlim(false);
        using var gate = new ManualResetEventSlim(false);
        var fake = new FakeNativeFfi
        {
            ParseEntered = entered,
            ParseGate = gate,
        };
        await using var runtime = new FfiRuntime(fake);

        var first = Task.Run(() => runtime.ParseConfigAsync("first"));
        try
        {
            Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
            using var cts = new CancellationTokenSource(50);

            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => runtime.ParseConfigAsync("second", cts.Token));

            Assert.Equal(1, fake.ParseCallCount);
        }
        finally
        {
            gate.Set();
        }

        await first;
        Assert.Equal(1, fake.ParseCallCount);
    }
}
