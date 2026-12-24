using System.Text.Json;
using AwAUI.UI;
using EasyTierDesktop.Contracts.Dto;
using EasyTierDesktop.Contracts.Protocol;

namespace EasyTierDesktop.App.Services;

/// <summary>
/// Creates a seeded in-memory store so components that require an injected
/// <see cref="AppStore"/> can render in the AwAUI IDE design-time preview.
/// </summary>
internal static class PreviewStore
{
    private static readonly Lazy<AppStore> s_store = new(Create, LazyThreadSafetyMode.ExecutionAndPublication);

    public static AppStore? ForDesignMode => DesignMode.IsInDesignMode ? s_store.Value : null;

    private static AppStore Create()
    {
        var backend = new PreviewBackendClient();
        var store = new AppStore(backend, dispatch: action => action());
        var settings = backend.Settings;
        var configs = backend.LocalConfigs;
        var runtime = backend.RuntimeSnapshots[configs[0].InstanceName];
        var configServer = backend.ConfigServerStatus;

        store.Page.Value = AppPage.Network;
        store.Connection.Value = ConnectionState.Connected;
        store.Settings.Value = settings;
        store.SystemInfo.Value = backend.SystemInfo;
        store.Configs.Value = backend.BuildSummaries().Local;
        store.SelectedInstance.Value = configs[0].InstanceName;
        store.EditingConfig.Value = configs[0];
        store.Runtime.Value = runtime;
        store.SelectedRunState.Value = runtime.State;
        store.ShowRuntime.Value = true;
        store.ShowEditor.Value = false;
        store.SelectedIsRemote.Value = false;
        store.ConfigServer.Value = configServer;
        store.ConfigServerEditable.Value = true;
        store.Logs.Value = backend.Logs.ToList();
        store.LogTotalCount.Value = backend.Logs.Count;
        store.LogInfoCount.Value = backend.Logs.Count(l => l.Level == LogLevel.Info);
        store.LogWarningCount.Value = backend.Logs.Count(l => l.Level == LogLevel.Warning);
        store.LogErrorCount.Value = backend.Logs.Count(l => l.Level == LogLevel.Error);
        return store;
    }

    private sealed class PreviewBackendClient : IBackendClient
    {
        private int _nextConfigId = 1;

        public event Action<string, JsonElement>? EventReceived
        {
            add { }
            remove { }
        }

        public event Action? ConnectionLost
        {
            add { }
            remove { }
        }

        public bool IsConnected => true;

        public string? LastError => null;

        public AppSettings Settings { get; private set; } = new()
        {
            ThemeMode = "dark",
            Language = "zh-CN",
            AutoReconnect = true,
            HideServerNodes = false,
            LogLevel = 0,
            MaxLogEntries = 500,
            ConfigServer = new ConfigServerSettings
            {
                Url = "wss://config.example.com:22020",
                Hostname = "hq-alpha",
                MachineId = "8f3c2a91d4e64b7c",
                SecureMode = false,
                AutoConnect = false,
            },
        };

        public SystemInfo SystemInfo { get; } = new()
        {
            BackendVersion = AppVersion.Current,
            Protocol = Protocol.ProtocolVersion,
            FfiVersion = "2.7.2",
            FfiLoaded = true,
            Privileged = false,
            SocketPath = "/tmp/easytier-desktop/backend.sock",
        };

        public List<NetworkConfig> LocalConfigs { get; } =
        [
            new NetworkConfig
            {
                InstanceName = "ET-preview01",
                DisplayName = "总部节点",
                Hostname = "hq-alpha",
                NetworkName = "studio-mesh",
                NetworkSecret = "demo-secret-2026",
                Dhcp = false,
                Ipv4 = "10.144.0.1/24",
                LatencyFirst = true,
                PrivateMode = true,
                NoTun = true,
                EnableEncryption = true,
                EncryptionAlgorithm = "aes-gcm",
                Mtu = 1380,
                ListenAddresses = ["tcp://0.0.0.0:11010", "udp://0.0.0.0:11010"],
                ProxyNetworks =
                [
                    new ProxyNetwork { Cidr = "192.168.50.0/24", Allow = ["tcp", "udp", "icmp"] },
                    new ProxyNetwork { Cidr = "10.20.0.0/16", Allow = ["tcp"] },
                ],
                CustomRoutes = ["10.20.0.0/16"],
                DataCompressAlgo = "Zstd",
                EnableUdpFec = true,
                EnableKcpProxy = true,
                EnableQuicProxy = true,
                AcceptDns = true,
                DnsDomain = "studio.local",
                StunServers = ["stun.l.google.com:19302"],
                DnsZones =
                [
                    new DnsZone
                    {
                        Origin = "studio.local",
                        Ttl = 300,
                        Records =
                        [
                            new DnsRecord { Name = "hq", Type = "A", Ttl = 60, Value = "10.144.0.1" },
                            new DnsRecord { Name = "nas", Type = "A", Ttl = 60, Value = "10.144.0.10" },
                        ],
                    },
                ],
                PortForwards =
                [
                    new PortForwardRule
                    {
                        BindAddr = "127.0.0.1:18080",
                        DstAddr = "10.144.0.10:80",
                        Proto = "tcp",
                        Comment = "NAS 管理页面",
                    },
                ],
            },
            new NetworkConfig
            {
                InstanceName = "ET-preview02",
                DisplayName = "分支节点",
                Hostname = "branch-beta",
                NetworkName = "studio-mesh",
                NetworkSecret = "demo-secret-2026",
                Dhcp = false,
                Ipv4 = "10.144.0.2/24",
                NoTun = true,
                EnableEncryption = true,
                EncryptionAlgorithm = "aes-gcm",
                Mtu = 1380,
                ListenAddresses = ["tcp://0.0.0.0:11011", "udp://0.0.0.0:11011"],
                DataCompressAlgo = "Zstd",
                AcceptDns = true,
                DnsDomain = "branch.local",
            },
        ];

        public Dictionary<string, RuntimeSnapshot> RuntimeSnapshots { get; }

        public List<AppLogEntry> Logs { get; } =
        [
            new AppLogEntry
            {
                Id = 1,
                Timestamp = new DateTimeOffset(2026, 12, 24, 10, 39, 39, TimeSpan.FromHours(8)),
                Level = LogLevel.Info,
                Source = "runtime",
                Message = "Instance 'ET-preview01' is running.",
            },
            new AppLogEntry
            {
                Id = 2,
                Timestamp = new DateTimeOffset(2026, 12, 24, 10, 39, 40, TimeSpan.FromHours(8)),
                Level = LogLevel.Info,
                Source = "router",
                Message = "Saved config 'ET-preview01'.",
            },
            new AppLogEntry
            {
                Id = 3,
                Timestamp = new DateTimeOffset(2026, 12, 24, 10, 39, 41, TimeSpan.FromHours(8)),
                Level = LogLevel.Warning,
                Source = "config-server",
                Message = "Config Server client connection lost; reconnecting.",
            },
        ];

        public ConfigServerStatus ConfigServerStatus { get; private set; } = new()
        {
            State = ConfigServerState.Disconnected,
            Connected = false,
            Url = "wss://config.example.com:22020",
            Hostname = "hq-alpha",
            MachineId = "8f3c2a91d4e64b7c",
            SecureMode = false,
            AutoConnect = false,
        };

        public PreviewBackendClient()
        {
            RuntimeSnapshots = new Dictionary<string, RuntimeSnapshot>(StringComparer.Ordinal)
            {
                ["ET-preview01"] = new RuntimeSnapshot
                {
                    InstanceName = "ET-preview01",
                    State = RunState.Running,
                    Listeners = ["tcp://0.0.0.0:11010", "udp://0.0.0.0:11010"],
                    ProxyCidrs = ["192.168.50.0/24", "10.20.0.0/16"],
                    Nodes =
                    [
                        new NodeInfo
                        {
                            Ip = "10.144.0.1",
                            Hostname = "hq-alpha",
                            ConnectionType = NodeConnectionType.Local,
                            LatencyMs = 0,
                            Protocol = "TCP,UDP",
                            IsLocal = true,
                            PeerId = "1958976875",
                            Version = "2.7.2-preview",
                            StunInfo = new NodeStunInfo
                            {
                                UdpNatType = "Symmetric",
                                TcpNatType = "Symmetric",
                                PublicIps = ["61.171.216.102"],
                                MinPort = 23143,
                                MaxPort = 23284,
                            },
                        },
                    ],
                    Logs =
                    [
                        new RuntimeLogLine
                        {
                            Timestamp = "2026-12-24T10:39:42+08:00",
                            Level = LogLevel.Info,
                            Message = "Listener added: tcp://0.0.0.0:11010",
                        },
                        new RuntimeLogLine
                        {
                            Timestamp = "2026-12-24T10:39:43+08:00",
                            Level = LogLevel.Info,
                            Message = "Proxy CIDRs added: 10.20.0.0/16",
                        },
                    ],
                },
                ["ET-preview02"] = new RuntimeSnapshot
                {
                    InstanceName = "ET-preview02",
                    State = RunState.Stopped,
                },
            };
        }

        public ConfigListResult BuildSummaries()
        {
            var local = LocalConfigs.Select(config =>
            {
                var state = RuntimeSnapshots.TryGetValue(config.InstanceName, out var snapshot)
                    ? snapshot.State
                    : RunState.Stopped;
                return new ConfigSummary
                {
                    InstanceName = config.InstanceName,
                    DisplayName = config.DisplayName,
                    Source = ConfigSource.Local,
                    State = state,
                    NetworkName = config.NetworkName,
                };
            }).ToList();

            return new ConfigListResult { Local = local, Remote = [] };
        }

        public Task EnsureConnectedAsync(CancellationToken ct = default) => Task.CompletedTask;

        public Task StartBackendAndConnectAsync(CancellationToken ct = default) => Task.CompletedTask;

        public Task<SystemInfo> HelloAsync(CancellationToken ct = default) => Task.FromResult(CloneInfo());

        public Task StopBackendAsync(CancellationToken ct = default) => Task.CompletedTask;

        public Task<ConfigListResult> ConfigListAsync(CancellationToken ct = default) =>
            Task.FromResult(BuildSummaries());

        public Task<NetworkConfig> ConfigGetAsync(string instanceName, CancellationToken ct = default)
        {
            var config = LocalConfigs.FirstOrDefault(c => c.InstanceName == instanceName)
                ?? throw new DomainException(ErrorCodes.NotFound, $"Config not found: {instanceName}");
            return Task.FromResult(config);
        }

        public Task<InstanceNameResult> ConfigCreateAsync(string? locale = null, CancellationToken ct = default)
        {
            var name = "ET-preview" + (++_nextConfigId).ToString("00");
            var chinese = (locale ?? "").TrimStart().StartsWith("zh", StringComparison.OrdinalIgnoreCase);
            var config = new NetworkConfig
            {
                InstanceName = name,
                DisplayName = chinese ? "新配置" : "New Configuration",
            };
            LocalConfigs.Add(config);
            RuntimeSnapshots[name] = new RuntimeSnapshot { InstanceName = name, State = RunState.Stopped };
            return Task.FromResult(new InstanceNameResult { InstanceName = name });
        }

        public Task ConfigSaveAsync(NetworkConfig config, CancellationToken ct = default)
        {
            var index = LocalConfigs.FindIndex(c => c.InstanceName == config.InstanceName);
            if (index < 0)
            {
                throw new DomainException(ErrorCodes.NotFound, $"Config not found: {config.InstanceName}");
            }

            LocalConfigs[index] = config;
            return Task.CompletedTask;
        }

        public Task ConfigRenameAsync(string instanceName, string displayName, CancellationToken ct = default)
        {
            var config = LocalConfigs.FirstOrDefault(c => c.InstanceName == instanceName)
                ?? throw new DomainException(ErrorCodes.NotFound, $"Config not found: {instanceName}");
            config.DisplayName = displayName;
            return Task.CompletedTask;
        }

        public Task ConfigDeleteAsync(string instanceName, CancellationToken ct = default)
        {
            LocalConfigs.RemoveAll(c => c.InstanceName == instanceName);
            RuntimeSnapshots.Remove(instanceName);
            return Task.CompletedTask;
        }

        public Task<NetworkConfig> ConfigResetAsync(string instanceName, CancellationToken ct = default)
        {
            var existing = LocalConfigs.FirstOrDefault(c => c.InstanceName == instanceName)
                ?? throw new DomainException(ErrorCodes.NotFound, $"Config not found: {instanceName}");
            var reset = new NetworkConfig
            {
                InstanceName = existing.InstanceName,
                DisplayName = existing.DisplayName,
            };
            LocalConfigs[LocalConfigs.IndexOf(existing)] = reset;
            return Task.FromResult(reset);
        }

        public Task<InstanceNameResult> ConfigImportFileAsync(string path, CancellationToken ct = default)
        {
            var name = "ET-import" + (++_nextConfigId).ToString("00");
            LocalConfigs.Add(new NetworkConfig
            {
                InstanceName = name,
                DisplayName = "Imported Configuration",
            });
            RuntimeSnapshots[name] = new RuntimeSnapshot { InstanceName = name, State = RunState.Stopped };
            return Task.FromResult(new InstanceNameResult { InstanceName = name });
        }

        public Task<PathResult> ConfigExportFileAsync(string instanceName, string path, CancellationToken ct = default)
        {
            var finalPath = path.EndsWith(".toml", StringComparison.OrdinalIgnoreCase) ? path : path + ".toml";
            return Task.FromResult(new PathResult { Path = finalPath });
        }

        public Task<InstanceStateResult> NetworkStartAsync(string instanceName, CancellationToken ct = default)
        {
            RuntimeSnapshots[instanceName] = new RuntimeSnapshot
            {
                InstanceName = instanceName,
                State = RunState.Running,
                Listeners = ["tcp://0.0.0.0:11010"],
            };
            return Task.FromResult(new InstanceStateResult { State = RunState.Running });
        }

        public Task<InstanceStateResult> NetworkStopAsync(string instanceName, CancellationToken ct = default)
        {
            RuntimeSnapshots[instanceName] = new RuntimeSnapshot
            {
                InstanceName = instanceName,
                State = RunState.Stopped,
            };
            return Task.FromResult(new InstanceStateResult { State = RunState.Stopped });
        }

        public Task<RuntimeSnapshot> RuntimeSnapshotAsync(string instanceName, CancellationToken ct = default)
        {
            if (RuntimeSnapshots.TryGetValue(instanceName, out var snapshot))
            {
                return Task.FromResult(snapshot);
            }

            return Task.FromResult(new RuntimeSnapshot
            {
                InstanceName = instanceName,
                State = RunState.Stopped,
            });
        }

        public Task<PathResult> RuntimeExportLogsAsync(string instanceName, string path, CancellationToken ct = default) =>
            Task.FromResult(new PathResult { Path = path });

        public Task<ConfigServerStatus> ConfigServerGetStateAsync(CancellationToken ct = default) =>
            Task.FromResult(CloneServerStatus());

        public Task<ConfigServerStatus> ConfigServerUpdateSettingsAsync(ConfigServerSettings settings, CancellationToken ct = default)
        {
            ConfigServerStatus.Url = settings.Url ?? "";
            ConfigServerStatus.Hostname = settings.Hostname ?? "";
            ConfigServerStatus.MachineId = string.IsNullOrWhiteSpace(settings.MachineId)
                ? Guid.NewGuid().ToString()
                : settings.MachineId;
            ConfigServerStatus.SecureMode = settings.SecureMode;
            ConfigServerStatus.AutoConnect = settings.AutoConnect;
            ConfigServerStatus.LastError = null;
            Settings.ConfigServer = new ConfigServerSettings
            {
                Url = ConfigServerStatus.Url,
                Hostname = ConfigServerStatus.Hostname,
                MachineId = ConfigServerStatus.MachineId,
                SecureMode = ConfigServerStatus.SecureMode,
                AutoConnect = ConfigServerStatus.AutoConnect,
            };
            return Task.FromResult(CloneServerStatus());
        }

        public Task<ConfigServerStatus> ConfigServerConnectAsync(CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(ConfigServerStatus.Url))
            {
                throw new DomainException(ErrorCodes.ValidationFailed, "Config Server URL is required.");
            }

            ConfigServerStatus.State = ConfigServerState.Connected;
            ConfigServerStatus.Connected = true;
            ConfigServerStatus.LastError = null;
            return Task.FromResult(CloneServerStatus());
        }

        public Task<ConfigServerStatus> ConfigServerDisconnectAsync(CancellationToken ct = default)
        {
            ConfigServerStatus.State = ConfigServerState.Disconnected;
            ConfigServerStatus.Connected = false;
            ConfigServerStatus.Remote.Clear();
            ConfigServerStatus.LastError = null;
            return Task.FromResult(CloneServerStatus());
        }

        public Task<List<AppLogEntry>> LogListAsync(string level = "all", int? limit = null, CancellationToken ct = default)
        {
            IEnumerable<AppLogEntry> entries = Logs;
            if (level is "info" or "warning" or "error")
            {
                var parsed = level switch
                {
                    "warning" => LogLevel.Warning,
                    "error" => LogLevel.Error,
                    _ => LogLevel.Info,
                };
                entries = entries.Where(e => e.Level == parsed);
            }

            var result = entries.ToList();
            if (limit is int max && max > 0 && result.Count > max)
            {
                result = result.Skip(result.Count - max).ToList();
            }

            return Task.FromResult(result);
        }

        public Task LogClearAsync(CancellationToken ct = default)
        {
            Logs.Clear();
            return Task.CompletedTask;
        }

        public Task<AppSettings> SettingsGetAsync(CancellationToken ct = default) =>
            Task.FromResult(CopySettings(Settings));

        public Task<AppSettings> SettingsUpdateAsync(AppSettings settings, CancellationToken ct = default)
        {
            Settings = CopySettings(settings);
            return Task.FromResult(CopySettings(Settings));
        }

        public Task<JsonElement> SendAsync(string op, object? payload = null, CancellationToken ct = default) =>
            throw new DomainException(ErrorCodes.BadRequest, $"Preview does not support operation '{op}'.");

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        private SystemInfo CloneInfo() => new()
        {
            BackendVersion = SystemInfo.BackendVersion,
            Protocol = SystemInfo.Protocol,
            FfiVersion = SystemInfo.FfiVersion,
            FfiLoaded = SystemInfo.FfiLoaded,
            Privileged = SystemInfo.Privileged,
            SocketPath = SystemInfo.SocketPath,
        };

        private ConfigServerStatus CloneServerStatus() => new()
        {
            State = ConfigServerStatus.State,
            Connected = ConfigServerStatus.Connected,
            Url = ConfigServerStatus.Url,
            Hostname = ConfigServerStatus.Hostname,
            MachineId = ConfigServerStatus.MachineId,
            SecureMode = ConfigServerStatus.SecureMode,
            AutoConnect = ConfigServerStatus.AutoConnect,
            Remote = ConfigServerStatus.Remote.ToList(),
            LastError = ConfigServerStatus.LastError,
        };

        private static AppSettings CopySettings(AppSettings source) => new()
        {
            ThemeMode = source.ThemeMode,
            Language = source.Language,
            AutoReconnect = source.AutoReconnect,
            HideServerNodes = source.HideServerNodes,
            LogLevel = source.LogLevel,
            MaxLogEntries = source.MaxLogEntries,
            ConfigServer = source.ConfigServer is null
                ? new ConfigServerSettings()
                : new ConfigServerSettings
                {
                    Url = source.ConfigServer.Url,
                    Hostname = source.ConfigServer.Hostname,
                    MachineId = source.ConfigServer.MachineId,
                    SecureMode = source.ConfigServer.SecureMode,
                    AutoConnect = source.ConfigServer.AutoConnect,
                },
        };
    }
}
