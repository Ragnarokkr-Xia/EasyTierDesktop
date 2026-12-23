using System;
using System.IO;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using EasyTierDesktop.Backend;
using EasyTierDesktop.Backend.Hosting;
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

namespace EasyTierDesktop.Tests.Hosting;

public class BackendHostTests
{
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

        public async Task SendRequestAsync(RequestEnvelope request, CancellationToken ct = default)
        {
            var payload = JsonSerializer.SerializeToUtf8Bytes(request, ProtocolJson.Options);
            var frame = FrameCodec.Encode(payload);
            var offset = 0;
            while (offset < frame.Length)
            {
                var sent = await _socket.SendAsync(frame.AsMemory(offset), SocketFlags.None, ct);
                if (sent <= 0)
                {
                    throw new IOException("Socket send failed.");
                }

                offset += sent;
            }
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

    private static async Task<SystemInfo> HandshakeAsync(RawClient client, long id = 1)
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
        if (frame is null)
        {
            throw new XunitException("Connection closed during handshake.");
        }

        var response = ProtocolJson.FromElement<ResponseEnvelope>(frame.Value)!;
        Assert.Equal(id, response.Id);
        return Payload<SystemInfo>(response);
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
        var response = ProtocolJson.FromElement<ResponseEnvelope>(frame!.Value)!;
        Assert.Equal(id, response.Id);
        var list = Payload<ConfigListResult>(response);
        Assert.NotNull(list.Local);
    }

    private static AppPaths ResolveTestPaths(TempDirectory temp)
    {
        return AppPaths.Resolve(temp.Path) with
        {
            SocketPath = Path.Combine(temp.Path, "backend.sock"),
        };
    }

    [Fact]
    public async Task SecondHost_SamePaths_ReturnsFalse_DoesNotStealLockOrSocket()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var temp = new TempDirectory();
        var paths = ResolveTestPaths(temp);
        var ffi1 = new FakeFfiRuntime();
        var ffi2 = new FakeFfiRuntime();
        var host1 = new BackendHost(paths, ffi1, "1.0.0-test");
        var host2 = new BackendHost(paths, ffi2, "1.0.0-test");
        try
        {
            Assert.True(await host1.StartAsync());
            Assert.NotNull(host1.ConfigServer);
            Assert.True(File.Exists(paths.SocketPath));

            Assert.False(await host2.StartAsync());
            Assert.Null(host2.ConfigServer);
            Assert.True(File.Exists(paths.SocketPath));
            Assert.True(File.Exists(paths.SocketPath + ".lock"));

            await using var client = new RawClient(paths.SocketPath);
            var info = await HandshakeAsync(client, 1);
            Assert.Equal("1.0.0-test", info.BackendVersion);
            await AssertConfigListWorksAsync(client, 2);

            await host2.DisposeAsync();
            Assert.True(File.Exists(paths.SocketPath));
            await AssertConfigListWorksAsync(client, 3);

            await using var secondClient = new RawClient(paths.SocketPath);
            await HandshakeAsync(secondClient, 4);
            await AssertConfigListWorksAsync(secondClient, 5);
        }
        finally
        {
            try
            {
                await host2.DisposeAsync();
            }
            catch
            {
                // Best effort.
            }

            try
            {
                await host1.DisposeAsync();
            }
            catch
            {
                // Best effort.
            }
        }

        Assert.False(File.Exists(paths.SocketPath));
    }

    [Fact]
    public async Task SystemStop_RespondsAndStopsHost()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var temp = new TempDirectory();
        var paths = ResolveTestPaths(temp);
        var ffi = new FakeFfiRuntime();
        await using var host = new BackendHost(paths, ffi, "1.0.0-test");
        Assert.True(await host.StartAsync());

        await using (var client = new RawClient(paths.SocketPath))
        {
            await HandshakeAsync(client, 1);

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await client.SendRequestAsync(new RequestEnvelope
            {
                Kind = "req",
                Id = 2,
                Op = Operations.SystemStop,
                Payload = ProtocolJson.EmptyObject,
            }, cts.Token);

            var frame = await client.TryReadAsync(cts.Token);
            Assert.NotNull(frame);
            var response = ProtocolJson.FromElement<ResponseEnvelope>(frame!.Value)!;
            Assert.Equal(2, response.Id);
            Assert.True(response.Ok, response.Error?.Message);
            Assert.True(Payload<OkResult>(response).Ok);
        }

        var shutdown = await Task.WhenAny(
            host.WaitForShutdownAsync(),
            Task.Delay(TimeSpan.FromSeconds(5)));
        Assert.Same(host.WaitForShutdownAsync(), shutdown);
        Assert.False(host.IsStarted);
        Assert.False(File.Exists(paths.SocketPath));
        Assert.True(ffi.Disposed);
    }

    [Fact]
    public async Task Start_CorruptDatabase_BacksUpRecreatesAndServesConfigOps()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var temp = new TempDirectory();
        var paths = ResolveTestPaths(temp);
        Directory.CreateDirectory(paths.DataDirectory);
        File.WriteAllBytes(paths.DatabasePath, new byte[] { 0xDE, 0xAD, 0xBE, 0xEF, 0x00, 0x01, 0x02 });
        File.WriteAllText(paths.DatabasePath + "-wal", "garbage-wal");
        File.WriteAllText(paths.DatabasePath + "-shm", "garbage-shm");

        var ffi = new FakeFfiRuntime();
        await using var host = new BackendHost(paths, ffi, "1.0.0-test");
        Assert.True(await host.StartAsync());
        Assert.True(File.Exists(paths.SocketPath));

        var backups = Directory.GetFiles(paths.DataDirectory, "easytier-desktop.db.corrupt-*");
        Assert.NotEmpty(backups);
        Assert.False(File.Exists(paths.DatabasePath + "-wal"));
        Assert.False(File.Exists(paths.DatabasePath + "-shm"));
        Assert.Contains(
            host.Log!.List("all"),
            entry => entry.Level == LogLevel.Warning &&
                     entry.Message.Contains("corrupt", StringComparison.OrdinalIgnoreCase));
        var logFiles = Directory.GetFiles(paths.LogsDirectory, "backend-*.log");
        Assert.NotEmpty(logFiles);
        Assert.Contains(
            logFiles,
            file => File.ReadAllText(file).Contains("corrupt", StringComparison.OrdinalIgnoreCase));

        await using var client = new RawClient(paths.SocketPath);
        await HandshakeAsync(client, 1);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await client.SendRequestAsync(new RequestEnvelope
        {
            Kind = "req",
            Id = 2,
            Op = Operations.ConfigCreate,
            Payload = ProtocolJson.ToElement(new ConfigCreateRequest { Locale = "en" }),
        }, cts.Token);
        InstanceNameResult? created = null;
        while (created is null)
        {
            var frame = await client.TryReadAsync(cts.Token);
            Assert.NotNull(frame);
            var kind = frame!.Value.TryGetProperty("kind", out var kindElement)
                ? kindElement.GetString()
                : null;
            if (kind != "res")
            {
                continue;
            }

            var response = ProtocolJson.FromElement<ResponseEnvelope>(frame.Value)!;
            if (response.Id != 2)
            {
                continue;
            }

            created = Payload<InstanceNameResult>(response);
        }

        await client.SendRequestAsync(new RequestEnvelope
        {
            Kind = "req",
            Id = 3,
            Op = Operations.ConfigList,
            Payload = ProtocolJson.EmptyObject,
        }, cts.Token);
        while (true)
        {
            var frame = await client.TryReadAsync(cts.Token);
            Assert.NotNull(frame);
            var kind = frame!.Value.TryGetProperty("kind", out var kindElement)
                ? kindElement.GetString()
                : null;
            if (kind != "res")
            {
                continue;
            }

            var response = ProtocolJson.FromElement<ResponseEnvelope>(frame.Value)!;
            if (response.Id != 3)
            {
                continue;
            }

            var list = Payload<ConfigListResult>(response);
            var summary = Assert.Single(list.Local);
            Assert.Equal(created!.InstanceName, summary.InstanceName);
            break;
        }
    }

    [Fact]
    public async Task Start_AutoConnectsConfigServer_AndRelaysEvents()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var temp = new TempDirectory();
        var paths = ResolveTestPaths(temp);
        var settings = new SettingsService(paths.SettingsPath);
        settings.Save(new AppSettings
        {
            ConfigServer = new ConfigServerSettings
            {
                Url = "udp://127.0.0.1:22020/secret-token",
                Hostname = "host-auto",
                MachineId = "machine-auto",
                SecureMode = true,
                AutoConnect = true,
            },
        });

        var ffi = new FakeFfiRuntime();
        await using var host = new BackendHost(paths, ffi, "1.0.0-test");
        Assert.True(await host.StartAsync());
        Assert.NotNull(host.ConfigServer);
        Assert.Equal(1, ffi.StartConfigServerCalls);
        Assert.Equal("udp://127.0.0.1:22020/secret-token", ffi.ConfigServerStarts[0].Url);
        Assert.Equal("host-auto", ffi.ConfigServerStarts[0].Hostname);
        Assert.Equal("machine-auto", ffi.ConfigServerStarts[0].MachineId);
        Assert.True(ffi.ConfigServerStarts[0].SecureMode);

        var status = await host.ConfigServer!.GetStatusAsync();
        Assert.Equal(ConfigServerState.Connecting, status.State);
        Assert.False(status.Connected);
        Assert.True(status.AutoConnect);
        Assert.Equal("host-auto", status.Hostname);

        await using var client = new RawClient(paths.SocketPath);
        await HandshakeAsync(client, 1);

        await host.ConfigServer!.DisconnectAsync();

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var disconnectedStatus = default(ConfigServerStatus);
        for (var i = 0; i < 8 && disconnectedStatus is null; i++)
        {
            var frame = await client.TryReadAsync(cts.Token);
            Assert.NotNull(frame);
            var kind = frame!.Value.TryGetProperty("kind", out var kindElement) ? kindElement.GetString() : null;
            Assert.Equal("evt", kind);
            var evt = ProtocolJson.FromElement<EventEnvelope>(frame.Value)!;
            if (evt.Topic != EventTopics.ConfigServerStateChanged)
            {
                continue;
            }

            var eventStatus = ProtocolJson.FromElement<ConfigServerStatus>(evt.Payload);
            if (eventStatus is not null && eventStatus.State == ConfigServerState.Disconnected)
            {
                disconnectedStatus = eventStatus;
            }
        }

        Assert.NotNull(disconnectedStatus);
        Assert.False(disconnectedStatus!.Connected);
        Assert.True(ffi.StopConfigServerCalls >= 1);
    }

    [Fact]
    public async Task Start_CreatesFreshSocketParentDirectoryWith0700Mode()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var temp = new TempDirectory();
        var dataDirectory = Path.Combine(temp.Path, "data");
        Assert.False(Directory.Exists(dataDirectory));
        var paths = AppPaths.Resolve(dataDirectory) with
        {
            SocketPath = Path.Combine(dataDirectory, "backend.sock"),
        };

        var ffi = new FakeFfiRuntime();
        await using var host = new BackendHost(paths, ffi, "1.0.0-test");
        Assert.True(await host.StartAsync());

        Assert.True(Directory.Exists(dataDirectory));
        var mask = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
            UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute |
            UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;
        Assert.Equal(
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute,
            File.GetUnixFileMode(dataDirectory) & mask);
        Assert.Equal(
            UnixFileMode.UserRead | UnixFileMode.UserWrite,
            File.GetUnixFileMode(paths.SocketPath) & mask);
    }

    [Fact]
    public async Task Start_AppliesConfiguredSocketPermissions()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var temp = new TempDirectory();
        const UnixFileMode mask =
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
            UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute |
            UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;
        var socketDirectory = Path.Combine(temp.Path, "run");
        Directory.CreateDirectory(socketDirectory);
        File.SetUnixFileMode(socketDirectory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var paths = AppPaths.Resolve(Path.Combine(temp.Path, "data")) with
        {
            SocketPath = Path.Combine(socketDirectory, "backend.sock"),
        };
        var permissions = new SocketPermissions(
            (UnixFileMode)Convert.ToInt32("750", 8),
            (UnixFileMode)Convert.ToInt32("640", 8),
            DirectoryModeExplicit: true,
            FileModeExplicit: true);

        var ffi = new FakeFfiRuntime();
        await using var host = new BackendHost(paths, ffi, "1.0.0-test", socketPermissions: permissions);
        Assert.True(await host.StartAsync());

        Assert.Equal((UnixFileMode)Convert.ToInt32("750", 8), File.GetUnixFileMode(socketDirectory) & mask);
        Assert.Equal((UnixFileMode)Convert.ToInt32("640", 8), File.GetUnixFileMode(paths.SocketPath) & mask);
    }

    [Fact]
    public async Task Start_WithFfiUnavailable_DoesNotReconnectOrWipeCache()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var temp = new TempDirectory();
        var paths = ResolveTestPaths(temp);
        new SettingsService(paths.SettingsPath).Save(new AppSettings { AutoReconnect = true });

        var db = new AppDatabase(paths.DatabasePath);
        var configs = new ConfigRepository(db);
        var reconnect = new ReconnectCacheRepository(db);
        var seeded = new NetworkConfig
        {
            InstanceName = "ET-seed",
            DisplayName = "Seed",
            NetworkName = "seed-net",
        };
        configs.Upsert(seeded);
        reconnect.Put("ET-seed", JsonSerializer.Serialize(seeded, ProtocolJson.Options));

        var ffi = new FakeFfiRuntime
        {
            IsAvailable = false,
            UnavailableReason = "libeasytier_ffi missing",
        };

        await using var host = new BackendHost(paths, ffi, "1.0.0-test");
        Assert.True(await host.StartAsync());
        Assert.Equal(0, ffi.RunCalls);
        Assert.True(reconnect.LoadAll().ContainsKey("ET-seed"));

        await using (var client = new RawClient(paths.SocketPath))
        {
            var info = await HandshakeAsync(client, 1);
            Assert.False(info.FfiLoaded);
            Assert.Equal(ffi.Version, info.FfiVersion);

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await client.SendRequestAsync(new RequestEnvelope
            {
                Kind = "req",
                Id = 2,
                Op = Operations.ConfigList,
                Payload = ProtocolJson.EmptyObject,
            }, cts.Token);
            var frame = await client.TryReadAsync(cts.Token);
            Assert.NotNull(frame);
            var response = ProtocolJson.FromElement<ResponseEnvelope>(frame!.Value)!;
            Assert.Equal(2, response.Id);
            var list = Payload<ConfigListResult>(response);
            var item = Assert.Single(list.Local);
            Assert.Equal("ET-seed", item.InstanceName);
            Assert.Equal(RunState.Stopped, item.State);
        }

        await host.DisposeAsync();
        Assert.True(reconnect.LoadAll().ContainsKey("ET-seed"));
        Assert.True(ffi.Disposed);
    }
}
