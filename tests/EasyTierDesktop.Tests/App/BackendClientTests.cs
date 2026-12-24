using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using EasyTierDesktop.App.Services;
using EasyTierDesktop.Contracts.Dto;
using EasyTierDesktop.Contracts.Protocol;
using WireProtocol = EasyTierDesktop.Contracts.Protocol.Protocol;
using EasyTierDesktop.Tests.Storage;
using Xunit;
using Xunit.Sdk;

namespace EasyTierDesktop.Tests.App;

public class BackendClientTests
{
    private sealed class TestBackendServer : IAsyncDisposable
    {
        private readonly TempDirectory _temp = new();
        private readonly Socket _listener;
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _acceptLoop;
        private readonly SemaphoreSlim _writeGate = new(1, 1);
        private readonly object _sync = new();
        private readonly List<RequestEnvelope> _requests = new();
        private Stream? _currentStream;

        public string SocketPath { get; }
        public Func<RequestEnvelope, ResponseEnvelope?> Handler { get; set; }

        public TestBackendServer(Func<RequestEnvelope, ResponseEnvelope?> handler)
        {
            Handler = handler;
            SocketPath = Path.Combine(_temp.Path, "backend.sock");
            Directory.CreateDirectory(_temp.Path);
            _listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            _listener.Bind(new UnixDomainSocketEndPoint(SocketPath));
            _listener.Listen(8);
            _acceptLoop = Task.Run(AcceptLoopAsync);
        }

        public IReadOnlyList<RequestEnvelope> Requests
        {
            get
            {
                lock (_sync)
                {
                    return _requests.ToList();
                }
            }
        }

        public async Task SendEventAsync(string topic, object payload, CancellationToken ct = default)
        {
            Stream? stream;
            lock (_sync)
            {
                stream = _currentStream;
            }

            if (stream is null)
            {
                throw new InvalidOperationException("No active client connection.");
            }

            var envelope = new EventEnvelope
            {
                Kind = "evt",
                Topic = topic,
                Payload = payload is JsonElement element ? element.Clone() : ProtocolJson.ToElement(payload),
            };
            var bytes = JsonSerializer.SerializeToUtf8Bytes(envelope, ProtocolJson.Options);
            await SendFrameAsync(stream, FrameCodec.Encode(bytes), ct);
        }

        private async Task AcceptLoopAsync()
        {
            try
            {
                while (!_cts.IsCancellationRequested)
                {
                    Socket accepted;
                    try
                    {
                        accepted = await _listener.AcceptAsync(_cts.Token);
                    }
                    catch
                    {
                        break;
                    }

                    _ = Task.Run(() => HandleConnectionAsync(accepted));
                }
            }
            catch
            {
                // Test server teardown is best effort.
            }
        }

        private async Task HandleConnectionAsync(Socket accepted)
        {
            using var stream = new NetworkStream(accepted, ownsSocket: true);
            lock (_sync)
            {
                _currentStream = stream;
            }

            var reader = new FrameReader();
            var buffer = new byte[8192];
            try
            {
                while (!_cts.IsCancellationRequested)
                {
                    var read = await stream.ReadAsync(buffer.AsMemory(), _cts.Token);
                    if (read <= 0)
                    {
                        break;
                    }

                    reader.Append(buffer.AsSpan(0, read));
                    while (true)
                    {
                        var status = reader.TryRead(out var payload);
                        if (status == FrameReadStatus.NeedMoreData)
                        {
                            break;
                        }

                        if (status == FrameReadStatus.Invalid)
                        {
                            return;
                        }

                        RequestEnvelope request;
                        using (var doc = JsonDocument.Parse(payload))
                        {
                            request = doc.RootElement.Deserialize<RequestEnvelope>(ProtocolJson.Options)!;
                        }

                        request.Payload = request.Payload.ValueKind == JsonValueKind.Undefined
                            ? ProtocolJson.EmptyObject.Clone()
                            : request.Payload.Clone();
                        lock (_sync)
                        {
                            _requests.Add(request);
                        }

                        var response = Handler(request);
                        if (response is null)
                        {
                            return;
                        }

                        await SendFrameAsync(
                            stream,
                            FrameCodec.Encode(JsonSerializer.SerializeToUtf8Bytes(response, ProtocolJson.Options)),
                            _cts.Token);
                    }
                }
            }
            catch
            {
                // Connection teardown is expected in these tests.
            }
            finally
            {
                lock (_sync)
                {
                    if (ReferenceEquals(_currentStream, stream))
                    {
                        _currentStream = null;
                    }
                }
            }
        }

        private async Task SendFrameAsync(Stream stream, byte[] frame, CancellationToken ct)
        {
            await _writeGate.WaitAsync(ct);
            try
            {
                await stream.WriteAsync(frame, ct);
                await stream.FlushAsync(ct);
            }
            finally
            {
                _writeGate.Release();
            }
        }

        public async ValueTask DisposeAsync()
        {
            try
            {
                _cts.Cancel();
            }
            catch
            {
            }

            try
            {
                _listener.Dispose();
            }
            catch
            {
            }

            try
            {
                await _acceptLoop.WaitAsync(TimeSpan.FromSeconds(2));
            }
            catch
            {
            }

            _writeGate.Dispose();
            _cts.Dispose();
            _temp.Dispose();
        }
    }

    private static ResponseEnvelope Ok(long id, object? payload = null) => new()
    {
        Kind = "res",
        Id = id,
        Ok = true,
        Payload = payload is null
            ? ProtocolJson.EmptyObject.Clone()
            : payload is JsonElement element ? element.Clone() : ProtocolJson.ToElement(payload),
    };

    private static ResponseEnvelope Fail(long id, string code, string message) => new()
    {
        Kind = "res",
        Id = id,
        Ok = false,
        Error = new ErrorPayload { Code = code, Message = message },
    };

    private static SystemInfo DefaultInfo(string socketPath) => new()
    {
        BackendVersion = "test-backend",
        Protocol = WireProtocol.ProtocolVersion,
        FfiVersion = "ffi-test",
        FfiLoaded = true,
        Privileged = false,
        SocketPath = socketPath,
    };

    private static async Task WaitUntilAsync(Func<bool> condition, string description, int timeoutMs = 2000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (!condition())
        {
            if (Environment.TickCount64 >= deadline)
            {
                throw new XunitException($"Timed out waiting for {description}");
            }

            await Task.Delay(10);
        }
    }

    [Fact]
    public void WindowsPipeName_DefaultIsFixedAndConfigurable()
    {
        var oldSocket = Environment.GetEnvironmentVariable("EASYTIER_DESKTOP_SOCKET");
        var oldPipeName = Environment.GetEnvironmentVariable(EasyTierDesktop.Contracts.Platform.WindowsPipeIdentity.PipeNameEnvironmentVariable);
        try
        {
            Environment.SetEnvironmentVariable("EASYTIER_DESKTOP_SOCKET", null);
            Environment.SetEnvironmentVariable(EasyTierDesktop.Contracts.Platform.WindowsPipeIdentity.PipeNameEnvironmentVariable, null);

            const string expected = @"\\.\pipe\EasyTierDesktop-Backend";
            Assert.Equal(expected, EasyTierDesktop.Contracts.Platform.WindowsPipeIdentity.DefaultPipePath());
            Assert.Equal(expected, BackendEndpoint.DefaultWindowsPipePath());
            Assert.Equal(expected, EasyTierDesktop.Backend.AppPaths.DefaultWindowsPipePath());
            Assert.True(BackendEndpoint.IsPipePath(expected));

            Assert.Equal(
                @"\\.\pipe\CustomPipe",
                EasyTierDesktop.Contracts.Platform.WindowsPipeIdentity.ResolvePipePath("CustomPipe", null));
            Assert.Equal(
                @"\\.\pipe\CustomPipe",
                EasyTierDesktop.Contracts.Platform.WindowsPipeIdentity.ResolvePipePath(null, "CustomPipe"));
            Assert.Equal(
                @"\\.\pipe\SocketWins",
                EasyTierDesktop.Contracts.Platform.WindowsPipeIdentity.ResolvePipePath("SocketWins", "PipeLoses"));
            Assert.Throws<ArgumentException>(() =>
                EasyTierDesktop.Contracts.Platform.WindowsPipeIdentity.NormalizePipePath("  "));

            Environment.SetEnvironmentVariable(
                EasyTierDesktop.Contracts.Platform.WindowsPipeIdentity.PipeNameEnvironmentVariable,
                "EnvPipe");
            Assert.Equal(@"\\.\pipe\EnvPipe", BackendEndpoint.DefaultWindowsPipePath());
            Assert.Equal(@"\\.\pipe\EnvPipe", EasyTierDesktop.Backend.AppPaths.DefaultWindowsPipePath());

            Environment.SetEnvironmentVariable("EASYTIER_DESKTOP_SOCKET", "SocketEnv");
            Assert.Equal(@"\\.\pipe\SocketEnv", BackendEndpoint.DefaultWindowsPipePath());
            Assert.Equal(@"\\.\pipe\SocketEnv", EasyTierDesktop.Backend.AppPaths.DefaultWindowsPipePath());
        }
        finally
        {
            Environment.SetEnvironmentVariable("EASYTIER_DESKTOP_SOCKET", oldSocket);
            Environment.SetEnvironmentVariable(EasyTierDesktop.Contracts.Platform.WindowsPipeIdentity.PipeNameEnvironmentVariable, oldPipeName);
        }
    }

    [Fact]
    public void WindowsPipeName_NormalizesFullPathToStreamName()
    {
        const string expectedStreamName = "EasyTierDesktop-Backend";
        var fullPath = EasyTierDesktop.Contracts.Platform.WindowsPipeIdentity.DefaultPipePath();

        Assert.Equal(@"\\.\pipe\EasyTierDesktop-Backend", fullPath);
        Assert.Equal(
            expectedStreamName,
            EasyTierDesktop.Contracts.Platform.WindowsPipeIdentity.NormalizePipeName(fullPath));
        Assert.Equal(
            expectedStreamName,
            EasyTierDesktop.Contracts.Platform.WindowsPipeIdentity.NormalizePipeName(expectedStreamName));
        Assert.Equal(
            expectedStreamName,
            EasyTierDesktop.Contracts.Platform.WindowsPipeIdentity.NormalizePipeName(@"\\.\PIPE\EasyTierDesktop-Backend"));
        Assert.Equal(
            @"\\.\pipe\Custom",
            EasyTierDesktop.Contracts.Platform.WindowsPipeIdentity.NormalizePipePath("Custom"));
    }

    [Fact]
    public async Task DisposeWhileConnectRetrying_CompletesPromptly_AndStaysDisposed()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var handlerEntered = new ManualResetEventSlim(false);
        using var releaseHandler = new ManualResetEventSlim(false);
        await using var server = new TestBackendServer(req =>
        {
            if (req.Op == Operations.SystemHello)
            {
                // Keep the handshake in flight until the test releases it.
                handlerEntered.Set();
                releaseHandler.Wait(TimeSpan.FromSeconds(5));
                return null;
            }

            return Fail(req.Id, ErrorCodes.BadRequest, "unexpected");
        });

        await using var client = new BackendClient(new BackendEndpoint(server.SocketPath));
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try
        {
            var ensureTask = client.EnsureConnectedAsync(cts.Token);
            Assert.True(handlerEntered.Wait(TimeSpan.FromSeconds(3)), "handshake should start");
            Assert.False(ensureTask.IsCompleted);

            var stopwatch = Stopwatch.StartNew();
            await client.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(2));
            var error = await Assert.ThrowsAsync<DomainException>(() => ensureTask.WaitAsync(TimeSpan.FromSeconds(2)));
            stopwatch.Stop();

            Assert.Equal(ErrorCodes.IoError, error.Code);
            Assert.Contains("disposed", error.Message, StringComparison.OrdinalIgnoreCase);
            Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(1.5), $"Dispose unwind took {stopwatch.Elapsed}.");
            Assert.False(client.IsConnected);

            await client.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(1));
            await Assert.ThrowsAsync<DomainException>(() => client.EnsureConnectedAsync(cts.Token));
            await Assert.ThrowsAsync<DomainException>(() => client.ConfigListAsync(cts.Token));
        }
        finally
        {
            releaseHandler.Set();
        }

        await Task.Delay(50);
        Assert.Equal(1, server.Requests.Count(r => r.Op == Operations.SystemHello));
    }

    private static (string Script, string Marker) CreateLaunchMarkerScript(TempDirectory temp)
    {
        Directory.CreateDirectory(temp.Path);
        var marker = Path.Combine(temp.Path, "backend-launched");
        var script = Path.Combine(temp.Path, "fake-backend.sh");
        File.WriteAllText(script, $"#!/bin/sh\ntouch \"{marker}\"\n");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(
                script,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        return (script, marker);
    }

    [Fact]
    public async Task EnsureConnectedAsync_Unavailable_DoesNotLaunchBackend()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var temp = new TempDirectory();
        var (script, marker) = CreateLaunchMarkerScript(temp);
        var oldBackend = Environment.GetEnvironmentVariable("EASYTIER_DESKTOP_BACKEND");
        try
        {
            Environment.SetEnvironmentVariable("EASYTIER_DESKTOP_BACKEND", script);
            await using var client = new BackendClient(
                new BackendEndpoint(Path.Combine(temp.Path, "missing.sock")));
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));

            var error = await Assert.ThrowsAsync<DomainException>(() => client.EnsureConnectedAsync(cts.Token));

            Assert.Equal(ErrorCodes.IoError, error.Code);
            Assert.False(File.Exists(marker));
        }
        finally
        {
            Environment.SetEnvironmentVariable("EASYTIER_DESKTOP_BACKEND", oldBackend);
        }
    }

    [Fact]
    public async Task StartBackendAndConnectAsync_LaunchesBackendOnlyWhenRequested()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var temp = new TempDirectory();
        var (script, marker) = CreateLaunchMarkerScript(temp);
        var oldBackend = Environment.GetEnvironmentVariable("EASYTIER_DESKTOP_BACKEND");
        try
        {
            Environment.SetEnvironmentVariable("EASYTIER_DESKTOP_BACKEND", script);
            await using var client = new BackendClient(
                new BackendEndpoint(Path.Combine(temp.Path, "missing.sock")));
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));

            var connectTask = client.StartBackendAndConnectAsync(cts.Token);
            await WaitUntilAsync(() => File.Exists(marker), "backend launch marker", 3000);
            cts.Cancel();

            var error = await Assert.ThrowsAnyAsync<Exception>(
                () => connectTask.WaitAsync(TimeSpan.FromSeconds(3)));
            Assert.True(error is OperationCanceledException or DomainException);
            Assert.False(client.IsConnected);
        }
        finally
        {
            Environment.SetEnvironmentVariable("EASYTIER_DESKTOP_BACKEND", oldBackend);
        }
    }

    [Fact]
    public async Task Handshake_SendsHelloAndCachesSystemInfo()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        SystemInfo? info = null;
        await using var server = new TestBackendServer(req =>
        {
            if (req.Op == Operations.SystemHello)
            {
                info = DefaultInfo("ignored");
                return Ok(req.Id, info);
            }

            return Fail(req.Id, ErrorCodes.BadRequest, "unexpected");
        });

        await using var client = new BackendClient(new BackendEndpoint(server.SocketPath));
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        Assert.False(client.IsConnected);
        await client.EnsureConnectedAsync(cts.Token);
        Assert.True(client.IsConnected);
        Assert.Null(client.LastError);

        var hello = await client.HelloAsync(cts.Token);
        Assert.Equal("test-backend", hello.BackendVersion);
        Assert.Equal("ffi-test", hello.FfiVersion);
        Assert.True(hello.FfiLoaded);

        var request = Assert.Single(server.Requests);
        Assert.Equal("req", request.Kind);
        Assert.Equal(Operations.SystemHello, request.Op);
        Assert.Equal(WireProtocol.ProtocolVersion, request.Payload.GetProperty("protocol").GetInt32());
        Assert.Equal("app", request.Payload.GetProperty("client").GetString());
        Assert.Equal(AppVersion.Current, request.Payload.GetProperty("version").GetString());
        Assert.NotEmpty(request.Payload.GetProperty("version").GetString()!);
    }

    [Fact]
    public async Task HelloAsync_WithoutEnsure_ConnectsAndHandshakes()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        await using var server = new TestBackendServer(req =>
            req.Op == Operations.SystemHello
                ? Ok(req.Id, DefaultInfo("/tmp/test.sock"))
                : Fail(req.Id, ErrorCodes.BadRequest, "unexpected"));

        await using var client = new BackendClient(new BackendEndpoint(server.SocketPath));
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var info = await client.HelloAsync(cts.Token);
        Assert.Equal("test-backend", info.BackendVersion);
        Assert.True(client.IsConnected);
    }

    [Fact]
    public async Task TypedRequests_RoundTripAndMapErrors()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        await using var server = new TestBackendServer(req =>
        {
            switch (req.Op)
            {
                case Operations.SystemHello:
                    return Ok(req.Id, DefaultInfo("/tmp/test.sock"));
                case Operations.ConfigCreate:
                    return Ok(req.Id, new InstanceNameResult { InstanceName = "ET-abc12345" });
                case Operations.ConfigList:
                    return Ok(req.Id, new ConfigListResult
                    {
                        Local = new List<ConfigSummary>
                        {
                            new() { InstanceName = "ET-abc12345", DisplayName = "Local", Source = ConfigSource.Local },
                        },
                        Remote = new List<RemoteSummary>
                        {
                            new()
                            {
                                InstanceId = "remote-id",
                                InstanceName = "remote-1",
                                NetworkName = "net-1",
                                State = RunState.Running,
                            },
                        },
                    });
                case Operations.RuntimeSnapshot:
                    return Ok(req.Id, new RuntimeSnapshot
                    {
                        InstanceName = "ET-abc12345",
                        State = RunState.Running,
                        Nodes = new List<NodeInfo>
                        {
                            new() { Ip = "10.0.0.1", Hostname = "node", ConnectionType = NodeConnectionType.Local, IsLocal = true },
                        },
                    });
                case Operations.ConfigServerUpdateSettings:
                    return Ok(req.Id, new ConfigServerStatus
                    {
                        State = ConfigServerState.Disconnected,
                        Url = req.Payload.ValueKind == JsonValueKind.Object &&
                              req.Payload.TryGetProperty("url", out var url) ? url.GetString() ?? "" : "",
                        AutoConnect = true,
                    });
                case Operations.LogList:
                    return Ok(req.Id, new List<AppLogEntry>
                    {
                        new() { Id = 1, Level = LogLevel.Info, Source = "test", Message = "hello" },
                    });
                case Operations.ConfigDelete:
                    return Fail(req.Id, ErrorCodes.NotFound, "Config not found: ET-missing");
                case Operations.SystemStop:
                    return Ok(req.Id, new OkResult());
                default:
                    return Fail(req.Id, ErrorCodes.BadRequest, "unexpected op " + req.Op);
            }
        });

        await using var client = new BackendClient(new BackendEndpoint(server.SocketPath));
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await client.EnsureConnectedAsync(cts.Token);

        var created = await client.ConfigCreateAsync("zh-CN", cts.Token);
        Assert.Equal("ET-abc12345", created.InstanceName);

        var list = await client.ConfigListAsync(cts.Token);
        Assert.Single(list.Local);
        Assert.Single(list.Remote);

        var snapshot = await client.RuntimeSnapshotAsync("ET-abc12345", cts.Token);
        Assert.Equal(RunState.Running, snapshot.State);
        Assert.Single(snapshot.Nodes);

        var status = await client.ConfigServerUpdateSettingsAsync(
            new ConfigServerSettings
            {
                Url = "udp://127.0.0.1:22020/token",
                Hostname = "host",
                MachineId = "machine",
                SecureMode = true,
                AutoConnect = true,
            },
            cts.Token);
        Assert.Equal("udp://127.0.0.1:22020/token", status.Url);
        Assert.True(status.AutoConnect);

        var logs = await client.LogListAsync("warning", 10, cts.Token);
        var logEntry = Assert.Single(logs);
        Assert.Equal("hello", logEntry.Message);

        var error = await Assert.ThrowsAsync<DomainException>(() => client.ConfigDeleteAsync("ET-missing", cts.Token));
        Assert.Equal(ErrorCodes.NotFound, error.Code);
        Assert.Contains("ET-missing", error.Message);

        await client.StopBackendAsync(cts.Token);

        var createRequest = Assert.Single(server.Requests, r => r.Op == Operations.ConfigCreate);
        Assert.Equal("zh-CN", createRequest.Payload.GetProperty("locale").GetString());

        var snapshotRequest = Assert.Single(server.Requests, r => r.Op == Operations.RuntimeSnapshot);
        Assert.Equal("ET-abc12345", snapshotRequest.Payload.GetProperty("instanceName").GetString());

        var settingsRequest = Assert.Single(server.Requests, r => r.Op == Operations.ConfigServerUpdateSettings);
        Assert.Equal("udp://127.0.0.1:22020/token", settingsRequest.Payload.GetProperty("url").GetString());
        Assert.True(settingsRequest.Payload.GetProperty("autoConnect").GetBoolean());

        var logRequest = Assert.Single(server.Requests, r => r.Op == Operations.LogList);
        Assert.Equal("warning", logRequest.Payload.GetProperty("level").GetString());
        Assert.Equal(10, logRequest.Payload.GetProperty("limit").GetInt32());

        Assert.Single(server.Requests, r => r.Op == Operations.SystemStop);

        Assert.True(client.IsConnected);
    }

    [Fact]
    public async Task Events_AreDispatched_AndThrowingSubscriberDoesNotBreakConnection()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        await using var server = new TestBackendServer(req =>
        {
            switch (req.Op)
            {
                case Operations.SystemHello:
                    return Ok(req.Id, DefaultInfo("/tmp/test.sock"));
                case Operations.ConfigList:
                    return Ok(req.Id, new ConfigListResult());
                default:
                    return Fail(req.Id, ErrorCodes.BadRequest, "unexpected");
            }
        });

        await using var client = new BackendClient(new BackendEndpoint(server.SocketPath));
        client.EventReceived += (_, _) => throw new InvalidOperationException("subscriber failure");

        var received = new TaskCompletionSource<(string Topic, JsonElement Payload)>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        client.EventReceived += (topic, payload) => received.TrySetResult((topic, payload.Clone()));

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await client.EnsureConnectedAsync(cts.Token);

        await server.SendEventAsync(
            EventTopics.RuntimeStateChanged,
            new RuntimeStateChange { InstanceName = "ET-1", State = RunState.Running },
            cts.Token);

        var (eventTopic, eventPayload) = await received.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(EventTopics.RuntimeStateChanged, eventTopic);
        Assert.Equal("ET-1", eventPayload.GetProperty("instanceName").GetString());
        Assert.Equal("running", eventPayload.GetProperty("state").GetString());

        var list = await client.ConfigListAsync(cts.Token);
        Assert.NotNull(list);
        Assert.True(client.IsConnected);
    }

    [Fact]
    public async Task ServerClose_FailsPendingRequestCleanly_AndMarksDisconnected()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        await using var server = new TestBackendServer(req =>
        {
            if (req.Op == Operations.SystemHello)
            {
                return Ok(req.Id, DefaultInfo("/tmp/test.sock"));
            }

            // Returning null closes the connection without responding.
            return null;
        });

        await using var client = new BackendClient(new BackendEndpoint(server.SocketPath));
        var connectionLost = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        client.ConnectionLost += () => connectionLost.TrySetResult(true);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await client.EnsureConnectedAsync(cts.Token);

        var pending = client.ConfigListAsync(cts.Token);
        var error = await Assert.ThrowsAsync<DomainException>(() => pending.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(ErrorCodes.IoError, error.Code);

        await WaitUntilAsync(() => !client.IsConnected, "client to observe closed connection");
        Assert.Same(connectionLost.Task, await Task.WhenAny(connectionLost.Task, Task.Delay(TimeSpan.FromSeconds(2))));
        Assert.True(await connectionLost.Task);
        Assert.False(client.IsConnected);
        Assert.False(string.IsNullOrWhiteSpace(client.LastError));
        Assert.Contains("closed", client.LastError!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Dispose_DoesNotRaiseConnectionLost()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        await using var server = new TestBackendServer(req =>
            req.Op == Operations.SystemHello
                ? Ok(req.Id, DefaultInfo("/tmp/test.sock"))
                : Fail(req.Id, ErrorCodes.BadRequest, "unexpected"));

        var client = new BackendClient(new BackendEndpoint(server.SocketPath));
        var lost = 0;
        client.ConnectionLost += () => Interlocked.Increment(ref lost);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await client.EnsureConnectedAsync(cts.Token);

        await client.DisposeAsync();
        await Task.Delay(100);

        Assert.Equal(0, Volatile.Read(ref lost));
    }

    [Fact]
    public async Task ProtocolMismatch_SetsActionableError_AndLeavesBackendAlive()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var mismatch = true;
        await using var server = new TestBackendServer(req =>
        {
            if (req.Op != Operations.SystemHello)
            {
                return Fail(req.Id, ErrorCodes.BadRequest, "unexpected");
            }

            if (mismatch)
            {
                return Fail(req.Id, ErrorCodes.ProtocolMismatch, "Protocol mismatch: client protocol 2, backend protocol 1.");
            }

            return Ok(req.Id, new SystemInfo
            {
                BackendVersion = "test-backend",
                Protocol = WireProtocol.ProtocolVersion,
                FfiVersion = "ffi-test",
                FfiLoaded = true,
                SocketPath = "/tmp/test.sock",
            });
        });

        await using var client = new BackendClient(new BackendEndpoint(server.SocketPath));
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        var error = await Assert.ThrowsAsync<DomainException>(() => client.EnsureConnectedAsync(cts.Token));
        Assert.Equal(ErrorCodes.ProtocolMismatch, error.Code);
        Assert.False(client.IsConnected);
        Assert.NotNull(client.LastError);
        Assert.Contains(server.SocketPath, client.LastError!);
        Assert.Contains("another client", client.LastError!, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("older backend", client.LastError!, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("stop", client.LastError!, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("restart", client.LastError!, StringComparison.OrdinalIgnoreCase);
        Assert.Single(server.Requests);

        // The backend was not killed: a later handshake against the same server succeeds.
        mismatch = false;
        await client.EnsureConnectedAsync(cts.Token);
        Assert.True(client.IsConnected);
        var info = await client.HelloAsync(cts.Token);
        Assert.Equal("test-backend", info.BackendVersion);
    }
}
