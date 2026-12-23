using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using EasyTierDesktop.Backend;
using EasyTierDesktop.Backend.Ipc;
using EasyTierDesktop.Backend.Services;
using EasyTierDesktop.Backend.Storage;
using EasyTierDesktop.Contracts.Dto;
using EasyTierDesktop.Contracts.Protocol;
using WireProtocol = EasyTierDesktop.Contracts.Protocol.Protocol;
using EasyTierDesktop.Tests.Fakes;
using EasyTierDesktop.Tests.Storage;
using Xunit;
using Xunit.Sdk;

namespace EasyTierDesktop.Tests.Ipc;

public class IpcServerTests
{
    private sealed class RelayPublisher : IEventPublisher
    {
        public IEventPublisher? Target { get; set; }

        public void Publish(string topic, object payload) => Target?.Publish(topic, payload);
    }

    private sealed class ServerFixture : IAsyncDisposable
    {
        private readonly TempDirectory _temp = new();

        public AppPaths Paths { get; }
        public AppDatabase Db { get; }
        public ConfigRepository Configs { get; }
        public ReconnectCacheRepository Reconnect { get; }
        public LogRepository LogRepo { get; }
        public SettingsService SettingsService { get; }
        public LogService LogService { get; }
        public FakeFfiRuntime Ffi { get; } = new();
        public RuntimeService Runtime { get; }
        public ConfigServerService ConfigServer { get; }
        public ConfigService ConfigService { get; }
        public CommandRouter Router { get; }
        public IpcServer Server { get; }
        public string SocketPath => Paths.SocketPath;

        public ServerFixture(SocketPermissions? permissions = null)
        {
            Paths = AppPaths.Resolve(_temp.Path) with
            {
                SocketPath = Path.Combine(_temp.Path, "run", "backend.sock"),
            };
            Db = new AppDatabase(Paths.DatabasePath);
            Configs = new ConfigRepository(Db);
            Reconnect = new ReconnectCacheRepository(Db);
            LogRepo = new LogRepository(Db);
            SettingsService = new SettingsService(Paths.SettingsPath);
            SettingsService.Save(new AppSettings());
            LogService = new LogService(LogRepo, () => SettingsService.Load());
            Runtime = new RuntimeService(Ffi, Configs, Reconnect, LogService, () => SettingsService.Load());
            ConfigServer = new ConfigServerService(Ffi, SettingsService, Runtime, LogService, TimeSpan.FromMilliseconds(5));
            ConfigService = new ConfigService(Configs, Reconnect);
            var relay = new RelayPublisher();
            Router = new CommandRouter(
                Configs,
                ConfigService,
                Runtime,
                ConfigServer,
                LogService,
                SettingsService,
                Ffi,
                relay,
                Paths.SocketPath,
                "ipc-test",
                privileged: false);
            Server = new IpcServer(IpcEndpoint.FromPath(Paths.SocketPath), Router, permissions);
            relay.Target = Server;
        }

        public Task StartAsync() => Server.StartAsync(CancellationToken.None);

        public async Task WaitUntilAsync(Func<bool> condition, string description, int timeoutMs = 3000)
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

        public async ValueTask DisposeAsync()
        {
            try
            {
                await Server.DisposeAsync();
            }
            catch
            {
                // Fixture cleanup is best effort.
            }

            try
            {
                await ConfigServer.DisposeAsync();
            }
            catch
            {
                // Fixture cleanup is best effort.
            }

            try
            {
                await Ffi.DisposeAsync();
            }
            catch
            {
                // Fixture cleanup is best effort.
            }

            _temp.Dispose();
        }
    }

    private sealed class RawClient : IAsyncDisposable
    {
        private readonly Socket _socket;
        private readonly FrameReader _reader = new();
        private readonly byte[] _buffer = new byte[8192];

        public RawClient(string socketPath)
        {
            _socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            _socket.Connect(new UnixDomainSocketEndPoint(socketPath));
        }

        public async Task SendRawAsync(ReadOnlyMemory<byte> data, CancellationToken ct = default)
        {
            var offset = 0;
            while (offset < data.Length)
            {
                var sent = await _socket.SendAsync(data[offset..], SocketFlags.None, ct);
                if (sent <= 0)
                {
                    throw new IOException("Socket send failed.");
                }

                offset += sent;
            }
        }

        public Task SendFrameAsync(byte[] payload, CancellationToken ct = default) =>
            SendRawAsync(FrameCodec.Encode(payload), ct);

        public Task SendRequestAsync(RequestEnvelope request, CancellationToken ct = default)
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(request, ProtocolJson.Options);
            return SendFrameAsync(bytes, ct);
        }

        public async Task<JsonElement?> TryReadAsync(CancellationToken ct = default)
        {
            while (true)
            {
                var status = _reader.TryRead(out var payload);
                if (status == FrameReadStatus.Frame)
                {
                    using var doc = JsonDocument.Parse(payload);
                    return doc.RootElement.Clone();
                }

                if (status == FrameReadStatus.Invalid)
                {
                    throw new InvalidDataException("Server sent an invalid frame.");
                }

                var read = await _socket.ReceiveAsync(_buffer.AsMemory(), SocketFlags.None, ct);
                if (read == 0)
                {
                    return null;
                }

                _reader.Append(_buffer.AsSpan(0, read));
            }
        }

        public ValueTask DisposeAsync()
        {
            try
            {
                _socket.Shutdown(SocketShutdown.Both);
            }
            catch
            {
                // Best effort.
            }

            _socket.Dispose();
            return ValueTask.CompletedTask;
        }
    }

    private static T Payload<T>(ResponseEnvelope response)
    {
        Assert.True(response.Ok, response.Error?.Message);
        Assert.NotNull(response.Payload);
        return ProtocolJson.FromElement<T>(response.Payload!.Value)!;
    }

    private static ResponseEnvelope AsResponse(JsonElement frame) =>
        ProtocolJson.FromElement<ResponseEnvelope>(frame)!;

    private static EventEnvelope AsEvent(JsonElement frame) =>
        ProtocolJson.FromElement<EventEnvelope>(frame)!;

    private static string KindOf(JsonElement frame) =>
        frame.TryGetProperty("kind", out var kind) ? kind.GetString() ?? "" : "";

    private static async Task HandshakeAsync(RawClient client, long id = 1)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await client.SendRequestAsync(new RequestEnvelope
        {
            Kind = "req",
            Id = id,
            Op = Operations.SystemHello,
            Payload = ProtocolJson.ToElement(new HelloRequest
            {
                Protocol = WireProtocol.ProtocolVersion,
                Client = "test",
                Version = "0.1.0",
            }),
        }, cts.Token);

        var frame = await client.TryReadAsync(cts.Token);
        Assert.NotNull(frame);
        Assert.Equal("res", KindOf(frame!.Value));
        var response = AsResponse(frame.Value);
        Assert.Equal(id, response.Id);
        Assert.True(response.Ok, response.Error?.Message);
    }

    private static async Task<(ResponseEnvelope Response, List<EventEnvelope> Events)> ReadUntilResponseAsync(
        RawClient client,
        long expectedId)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var events = new List<EventEnvelope>();
        while (true)
        {
            var frame = await client.TryReadAsync(cts.Token);
            if (frame is null)
            {
                throw new XunitException($"Connection closed before response {expectedId}.");
            }

            var kind = KindOf(frame.Value);
            if (kind == "res")
            {
                var response = AsResponse(frame.Value);
                if (response.Id == expectedId)
                {
                    return (response, events);
                }

                throw new XunitException($"Unexpected response id {response.Id}, expected {expectedId}.");
            }

            if (kind == "evt")
            {
                events.Add(AsEvent(frame.Value));
                continue;
            }

            throw new XunitException($"Unexpected envelope kind '{kind}'.");
        }
    }

    private static async Task AssertConfigListWorksAsync(RawClient client, long id)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await client.SendRequestAsync(new RequestEnvelope
        {
            Kind = "req",
            Id = id,
            Op = Operations.ConfigList,
            Payload = ProtocolJson.EmptyObject,
        }, cts.Token);
        var frame = await client.TryReadAsync(cts.Token);
        Assert.NotNull(frame);
        var response = AsResponse(frame!.Value);
        Assert.Equal(id, response.Id);
        Assert.True(response.Ok, response.Error?.Message);
        Assert.NotNull(response.Payload);
    }

    [Fact]
    public async Task Start_AppliesConfiguredSocketDirectoryAndFilePermissions()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        const UnixFileMode mask =
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
            UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute |
            UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;
        var permissions = new SocketPermissions(
            (UnixFileMode)Convert.ToInt32("770", 8),
            (UnixFileMode)Convert.ToInt32("660", 8),
            DirectoryModeExplicit: true,
            FileModeExplicit: true);

        await using var f = new ServerFixture(permissions);
        var runDirectory = Path.GetDirectoryName(f.SocketPath)!;
        Directory.CreateDirectory(runDirectory);
        File.SetUnixFileMode(runDirectory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        await f.StartAsync();

        Assert.Equal((UnixFileMode)Convert.ToInt32("770", 8), File.GetUnixFileMode(runDirectory) & mask);
        Assert.Equal((UnixFileMode)Convert.ToInt32("660", 8), File.GetUnixFileMode(f.SocketPath) & mask);
    }

    [Fact]
    public async Task Handshake_ConfigCreate_ResponseAndBroadcastEvent()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        await using var f = new ServerFixture();
        await f.StartAsync();

        var socketMode = File.GetUnixFileMode(f.SocketPath);
        var permissionMask = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
            UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute |
            UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, socketMode & permissionMask);
        var directoryMode = File.GetUnixFileMode(Path.GetDirectoryName(f.SocketPath)!);
        Assert.Equal(
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute,
            directoryMode & permissionMask);

        await using var clientA = new RawClient(f.SocketPath);
        await using var clientB = new RawClient(f.SocketPath);
        await HandshakeAsync(clientA, 1);
        await HandshakeAsync(clientB, 2);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await clientA.SendRequestAsync(new RequestEnvelope
        {
            Kind = "req",
            Id = 3,
            Op = Operations.ConfigCreate,
            Payload = ProtocolJson.ToElement(new ConfigCreateRequest { Locale = "zh-CN" }),
        }, cts.Token);

        var (response, events) = await ReadUntilResponseAsync(clientA, 3);
        var name = Payload<InstanceNameResult>(response).InstanceName;
        Assert.NotEmpty(name);

        while (!events.Any(evt => evt.Topic == EventTopics.ConfigListChanged))
        {
            var frame = await clientA.TryReadAsync(cts.Token);
            Assert.NotNull(frame);
            Assert.Equal("evt", KindOf(frame!.Value));
            events.Add(AsEvent(frame.Value));
        }

        var createEvent = Assert.Single(events, evt => evt.Topic == EventTopics.ConfigListChanged);
        Assert.Equal("evt", createEvent.Kind);
        Assert.Equal(JsonValueKind.Object, createEvent.Payload.ValueKind);

        var frameB = await clientB.TryReadAsync(cts.Token);
        Assert.NotNull(frameB);
        Assert.Equal("evt", KindOf(frameB!.Value));
        var eventB = AsEvent(frameB.Value);
        Assert.Equal(EventTopics.ConfigListChanged, eventB.Topic);

        var created = f.Configs.Get(name);
        Assert.NotNull(created);
        Assert.Equal("新配置 1", created!.DisplayName);
    }

    [Fact]
    public async Task PipelinedRequests_GetResponsesWithMatchingIds()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        await using var f = new ServerFixture();
        await f.StartAsync();
        await using var client = new RawClient(f.SocketPath);
        await HandshakeAsync(client, 1);

        var requestA = new RequestEnvelope
        {
            Kind = "req",
            Id = 10,
            Op = Operations.SettingsGet,
            Payload = ProtocolJson.EmptyObject,
        };
        var requestB = new RequestEnvelope
        {
            Kind = "req",
            Id = 11,
            Op = Operations.ConfigList,
            Payload = ProtocolJson.EmptyObject,
        };
        var frameA = FrameCodec.Encode(JsonSerializer.SerializeToUtf8Bytes(requestA, ProtocolJson.Options));
        var frameB = FrameCodec.Encode(JsonSerializer.SerializeToUtf8Bytes(requestB, ProtocolJson.Options));
        var combined = new byte[frameA.Length + frameB.Length];
        Buffer.BlockCopy(frameA, 0, combined, 0, frameA.Length);
        Buffer.BlockCopy(frameB, 0, combined, frameA.Length, frameB.Length);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await client.SendRawAsync(combined, cts.Token);

        var responses = new Dictionary<long, ResponseEnvelope>();
        for (var i = 0; i < 2; i++)
        {
            var frame = await client.TryReadAsync(cts.Token);
            Assert.NotNull(frame);
            Assert.Equal("res", KindOf(frame!.Value));
            var response = AsResponse(frame.Value);
            responses[response.Id] = response;
        }

        Assert.Equal(2, responses.Count);
        var settings = Payload<AppSettings>(responses[10]);
        Assert.Equal("auto", settings.ThemeMode);
        var list = Payload<ConfigListResult>(responses[11]);
        Assert.Empty(list.Local);
        Assert.Empty(list.Remote);
    }

    [Fact]
    public async Task PartialFrame_SplitHeaderAndPayload_Works()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        await using var f = new ServerFixture();
        await f.StartAsync();
        await using var client = new RawClient(f.SocketPath);
        await HandshakeAsync(client, 1);

        var request = new RequestEnvelope
        {
            Kind = "req",
            Id = 20,
            Op = Operations.ConfigList,
            Payload = ProtocolJson.EmptyObject,
        };
        var frame = FrameCodec.Encode(JsonSerializer.SerializeToUtf8Bytes(request, ProtocolJson.Options));
        var payloadLength = frame.Length - WireProtocol.HeaderSize;
        var half = payloadLength / 2;

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await client.SendRawAsync(frame.AsMemory(0, 2), cts.Token);
        await Task.Delay(30, cts.Token);
        await client.SendRawAsync(frame.AsMemory(2, WireProtocol.HeaderSize - 2), cts.Token);
        await Task.Delay(30, cts.Token);
        await client.SendRawAsync(frame.AsMemory(WireProtocol.HeaderSize, half), cts.Token);
        await Task.Delay(30, cts.Token);
        await client.SendRawAsync(frame.AsMemory(WireProtocol.HeaderSize + half, payloadLength - half), cts.Token);

        var (response, _) = await ReadUntilResponseAsync(client, 20);
        Assert.True(response.Ok, response.Error?.Message);
        Assert.NotNull(response.Payload);
    }

    [Fact]
    public async Task InvalidFrames_CloseThatClient_WhileSecondClientStillWorks()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        await using var f = new ServerFixture();
        await f.StartAsync();
        await using var good = new RawClient(f.SocketPath);
        await HandshakeAsync(good, 1);
        await AssertConfigListWorksAsync(good, 2);

        await using (var zeroLength = new RawClient(f.SocketPath))
        {
            await HandshakeAsync(zeroLength, 10);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await zeroLength.SendRawAsync(new byte[] { 0, 0, 0, 0 }, cts.Token);
            var eof = await zeroLength.TryReadAsync(cts.Token);
            Assert.Null(eof);
        }

        await AssertConfigListWorksAsync(good, 3);

        await using (var oversized = new RawClient(f.SocketPath))
        {
            await HandshakeAsync(oversized, 11);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await oversized.SendRawAsync(new byte[] { 0x7F, 0xFF, 0xFF, 0xFF }, cts.Token);
            var eof = await oversized.TryReadAsync(cts.Token);
            Assert.Null(eof);
        }

        await AssertConfigListWorksAsync(good, 4);

        await using (var malformed = new RawClient(f.SocketPath))
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await malformed.SendFrameAsync(Encoding.UTF8.GetBytes("{not-json"), cts.Token);
            var eof = await malformed.TryReadAsync(cts.Token);
            Assert.Null(eof);
        }

        await AssertConfigListWorksAsync(good, 5);
    }

    [Fact]
    public async Task FirstFrameNotHello_ReturnsProtocolMismatchThenCloses()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        await using var f = new ServerFixture();
        await f.StartAsync();

        await using (var client = new RawClient(f.SocketPath))
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await client.SendRequestAsync(new RequestEnvelope
            {
                Kind = "req",
                Id = 7,
                Op = Operations.ConfigList,
                Payload = ProtocolJson.EmptyObject,
            }, cts.Token);

            var frame = await client.TryReadAsync(cts.Token);
            Assert.NotNull(frame);
            Assert.Equal("res", KindOf(frame!.Value));
            var response = AsResponse(frame.Value);
            Assert.Equal(7, response.Id);
            Assert.False(response.Ok);
            Assert.NotNull(response.Error);
            Assert.Equal(ErrorCodes.ProtocolMismatch, response.Error!.Code);

            var eof = await client.TryReadAsync(cts.Token);
            Assert.Null(eof);
        }

        await using (var client = new RawClient(f.SocketPath))
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await client.SendRequestAsync(new RequestEnvelope
            {
                Kind = "req",
                Id = 8,
                Op = Operations.SystemHello,
                Payload = ProtocolJson.ToElement(new HelloRequest
                {
                    Protocol = WireProtocol.ProtocolVersion + 1,
                    Client = "test",
                    Version = "0.1.0",
                }),
            }, cts.Token);

            var frame = await client.TryReadAsync(cts.Token);
            Assert.NotNull(frame);
            var response = AsResponse(frame!.Value);
            Assert.Equal(8, response.Id);
            Assert.False(response.Ok);
            Assert.Equal(ErrorCodes.ProtocolMismatch, response.Error!.Code);
            Assert.Null(await client.TryReadAsync(cts.Token));
        }

        await using (var client = new RawClient(f.SocketPath))
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await client.SendRequestAsync(new RequestEnvelope
            {
                Kind = "req",
                Id = 9,
                Op = Operations.SystemHello,
                Payload = JsonSerializer.SerializeToElement(new { protocol = "1" }),
            }, cts.Token);

            var frame = await client.TryReadAsync(cts.Token);
            Assert.NotNull(frame);
            Assert.Equal("res", KindOf(frame!.Value));
            var response = AsResponse(frame.Value);
            Assert.Equal(9, response.Id);
            Assert.False(response.Ok);
            Assert.Equal(ErrorCodes.ProtocolMismatch, response.Error!.Code);
            Assert.Null(await client.TryReadAsync(cts.Token));
        }

        await using (var client = new RawClient(f.SocketPath))
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await client.SendRequestAsync(new RequestEnvelope
            {
                Kind = "evt",
                Id = 10,
                Op = Operations.SystemHello,
                Payload = ProtocolJson.ToElement(new HelloRequest
                {
                    Protocol = WireProtocol.ProtocolVersion,
                    Client = "test",
                    Version = "0.1.0",
                }),
            }, cts.Token);

            var frame = await client.TryReadAsync(cts.Token);
            Assert.NotNull(frame);
            Assert.Equal("res", KindOf(frame!.Value));
            var response = AsResponse(frame.Value);
            Assert.Equal(10, response.Id);
            Assert.False(response.Ok);
            Assert.Equal(ErrorCodes.ProtocolMismatch, response.Error!.Code);
            Assert.Null(await client.TryReadAsync(cts.Token));
        }

        await using (var healthy = new RawClient(f.SocketPath))
        {
            await HandshakeAsync(healthy, 11);
            await AssertConfigListWorksAsync(healthy, 12);
        }
    }

    [Fact]
    public async Task SlowClient_OutboundQueueIsBounded_AndWriterFailureClosesOnlyThatClient()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        await using var f = new ServerFixture();
        await f.StartAsync();
        var slow = new RawClient(f.SocketPath);
        await HandshakeAsync(slow, 1);

        var payload = new string('x', 256 * 1024);
        for (var i = 0; i < 100; i++)
        {
            f.Server.Publish("test.flood", JsonSerializer.SerializeToElement(new { Data = payload }));
        }

        Assert.True(f.Server.QueuedFrameCount <= IpcConnection.OutboundCapacity,
            $"Queued frames {f.Server.QueuedFrameCount} exceeded capacity {IpcConnection.OutboundCapacity}.");
        Assert.True(f.Server.DroppedEventCount > 0, "Expected best-effort events to be dropped for a slow client.");

        await slow.DisposeAsync();
        await f.WaitUntilAsync(
            () => f.Server.ActiveConnectionCount == 0,
            "slow connection cleanup after writer failure");

        await using var healthy = new RawClient(f.SocketPath);
        await HandshakeAsync(healthy, 2);
        await AssertConfigListWorksAsync(healthy, 3);
    }

    [Fact]
    public async Task ClientDisconnectMidFlight_CleanupCompletesWithoutHang()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        await using var f = new ServerFixture();
        await f.StartAsync();
        var slow = new RawClient(f.SocketPath);
        await HandshakeAsync(slow, 1);

        var payload = new string('y', 256 * 1024);
        for (var i = 0; i < 80; i++)
        {
            f.Server.Publish("test.flood", JsonSerializer.SerializeToElement(new { Data = payload }));
        }

        Assert.True(f.Server.QueuedFrameCount > 0, "Expected queued frames for an unresponsive client.");

        await slow.DisposeAsync();
        var disposeTask = f.Server.DisposeAsync().AsTask();
        await disposeTask.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.False(File.Exists(f.SocketPath));
        Assert.Equal(0, f.Server.ActiveConnectionCount);
    }
}
