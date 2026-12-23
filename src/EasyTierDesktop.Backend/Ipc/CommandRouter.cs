using System.Text;
using System.Text.Json;
using EasyTierDesktop.Backend.Domain;
using EasyTierDesktop.Backend.Interop;
using EasyTierDesktop.Backend.Services;
using EasyTierDesktop.Backend.Storage;
using EasyTierDesktop.Contracts.Dto;
using EasyTierDesktop.Contracts.Protocol;

namespace EasyTierDesktop.Backend.Ipc;

public sealed class CommandRouter
{
    private readonly ConfigRepository _configs;
    private readonly ConfigService _configService;
    private readonly RuntimeService _runtime;
    private readonly ConfigServerService _configServer;
    private readonly LogService _log;
    private readonly SettingsService _settings;
    private readonly IFfiRuntime _ffi;
    private readonly IEventPublisher _publisher;
    private readonly string _socketPath;
    private readonly string _backendVersion;
    private readonly bool _privileged;
    private readonly Action? _requestShutdown;

    public CommandRouter(
        ConfigRepository configs,
        ConfigService configService,
        RuntimeService runtime,
        ConfigServerService configServer,
        LogService log,
        SettingsService settings,
        IFfiRuntime ffi,
        IEventPublisher publisher,
        string socketPath,
        string backendVersion,
        bool privileged,
        Action? requestShutdown = null)
    {
        _configs = configs ?? throw new ArgumentNullException(nameof(configs));
        _configService = configService ?? throw new ArgumentNullException(nameof(configService));
        _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
        _configServer = configServer ?? throw new ArgumentNullException(nameof(configServer));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _ffi = ffi ?? throw new ArgumentNullException(nameof(ffi));
        _publisher = publisher ?? throw new ArgumentNullException(nameof(publisher));
        _socketPath = socketPath ?? "";
        _backendVersion = backendVersion ?? "";
        _privileged = privileged;
        _requestShutdown = requestShutdown;
    }

    public async Task<ResponseEnvelope> HandleAsync(RequestEnvelope request, CancellationToken ct = default)
    {
        if (request is null)
        {
            return Failure(0, ErrorCodes.BadRequest, "Request is required.");
        }

        try
        {
            if (!string.Equals(request.Kind, "req", StringComparison.Ordinal))
            {
                throw new DomainException(
                    ErrorCodes.BadRequest,
                    $"Invalid request envelope kind: {request.Kind}");
            }

            var op = request.Op ?? "";
            object? result;
            switch (op)
            {
                case Operations.SystemHello:
                    result = HandleHello(request.Payload);
                    break;

                case Operations.SystemStop:
                {
                    if (_requestShutdown is null)
                    {
                        throw new DomainException(
                            ErrorCodes.InternalError,
                            "Backend shutdown is not available.");
                    }

                    SafeLogInfo("Backend stop requested.");
                    _requestShutdown();
                    result = new OkResult();
                    break;
                }

                case Operations.ConfigList:
                    result = await HandleConfigListAsync(ct).ConfigureAwait(false);
                    break;

                case Operations.ConfigGet:
                {
                    var name = ParseInstanceName(request.Payload);
                    EnsureNotRemote(name);
                    result = _configService.Get(name);
                    break;
                }

                case Operations.ConfigCreate:
                {
                    var create = ProtocolJson.FromElement<ConfigCreateRequest>(request.Payload);
                    var created = _configService.Create(create?.Locale ?? "");
                    _publisher.Publish(EventTopics.ConfigListChanged, ProtocolJson.EmptyObject);
                    SafeLogInfo($"Created config '{created.InstanceName}'.");
                    result = new InstanceNameResult { InstanceName = created.InstanceName };
                    break;
                }

                case Operations.ConfigSave:
                {
                    var save = ProtocolJson.FromElement<ConfigSaveRequest>(request.Payload)
                        ?? throw new DomainException(ErrorCodes.ValidationFailed, "Config payload is required.");
                    if (save.Config is null)
                    {
                        throw new DomainException(ErrorCodes.ValidationFailed, "Config payload is required.");
                    }

                    EnsureNotRemote(save.Config.InstanceName);
                    var saved = _configService.Save(save.Config);
                    _publisher.Publish(EventTopics.ConfigListChanged, ProtocolJson.EmptyObject);
                    SafeLogInfo($"Saved config '{saved.InstanceName}'.");
                    result = new OkResult();
                    break;
                }

                case Operations.ConfigRename:
                {
                    var rename = ProtocolJson.FromElement<ConfigRenameRequest>(request.Payload)
                        ?? throw new DomainException(ErrorCodes.ValidationFailed, "Rename payload is required.");
                    EnsureNotRemote(rename.InstanceName);
                    _configService.Rename(rename.InstanceName, rename.DisplayName);
                    _publisher.Publish(EventTopics.ConfigListChanged, ProtocolJson.EmptyObject);
                    SafeLogInfo($"Renamed config '{rename.InstanceName}'.");
                    result = new OkResult();
                    break;
                }

                case Operations.ConfigDelete:
                {
                    var name = ParseInstanceName(request.Payload);
                    EnsureNotRemote(name);
                    if (!_configs.Exists(name))
                    {
                        throw new DomainException(ErrorCodes.NotFound, $"Config not found: {name}");
                    }

                    try
                    {
                        await _runtime.StopAsync(name).ConfigureAwait(false);
                    }
                    catch (DomainException ex) when (ex.Code == ErrorCodes.NotRunning)
                    {
                        // A stopped or never-started config can be deleted directly.
                    }

                    _configService.Delete(name);
                    _publisher.Publish(EventTopics.ConfigListChanged, ProtocolJson.EmptyObject);
                    SafeLogInfo($"Deleted config '{name}'.");
                    result = new OkResult();
                    break;
                }

                case Operations.ConfigReset:
                {
                    var name = ParseInstanceName(request.Payload);
                    EnsureNotRemote(name);
                    var reset = _configService.Reset(name);
                    _publisher.Publish(EventTopics.ConfigListChanged, ProtocolJson.EmptyObject);
                    SafeLogInfo($"Reset config '{reset.InstanceName}'.");
                    result = reset;
                    break;
                }

                case Operations.ConfigImportFile:
                {
                    var import = ProtocolJson.FromElement<ConfigImportFileRequest>(request.Payload)
                        ?? throw new DomainException(ErrorCodes.ValidationFailed, "Import payload is required.");
                    var imported = _configService.ImportFile(import.Path);
                    _publisher.Publish(EventTopics.ConfigListChanged, ProtocolJson.EmptyObject);
                    SafeLogInfo($"Imported config '{imported.InstanceName}'.");
                    result = new InstanceNameResult { InstanceName = imported.InstanceName };
                    break;
                }

                case Operations.ConfigExportFile:
                {
                    var export = ProtocolJson.FromElement<ConfigFileRequest>(request.Payload)
                        ?? throw new DomainException(ErrorCodes.ValidationFailed, "Export payload is required.");
                    EnsureNotRemote(export.InstanceName);
                    var finalPath = _configService.ExportFile(export.InstanceName, export.Path);
                    result = new PathResult { Path = finalPath };
                    break;
                }

                case Operations.NetworkStart:
                {
                    var name = ParseInstanceName(request.Payload);
                    EnsureNotRemote(name);
                    var state = await _runtime.StartAsync(name).ConfigureAwait(false);
                    result = new InstanceStateResult { State = state };
                    break;
                }

                case Operations.NetworkStop:
                {
                    var name = ParseInstanceName(request.Payload);
                    EnsureNotRemote(name);
                    await _runtime.StopAsync(name).ConfigureAwait(false);
                    result = new InstanceStateResult { State = RunState.Stopped };
                    break;
                }

                case Operations.RuntimeSnapshot:
                {
                    var name = ParseInstanceName(request.Payload);
                    result = await HandleSnapshotAsync(name).ConfigureAwait(false);
                    break;
                }

                case Operations.RuntimeExportLogs:
                {
                    var export = ProtocolJson.FromElement<ConfigFileRequest>(request.Payload)
                        ?? throw new DomainException(ErrorCodes.ValidationFailed, "Export payload is required.");
                    result = await HandleExportLogsAsync(export).ConfigureAwait(false);
                    break;
                }

                case Operations.ConfigServerGetState:
                    result = await _configServer.GetStatusAsync().ConfigureAwait(false);
                    break;

                case Operations.ConfigServerUpdateSettings:
                {
                    var serverSettings = ProtocolJson.FromElement<ConfigServerSettings>(request.Payload)
                        ?? throw new DomainException(
                            ErrorCodes.ValidationFailed,
                            "Config Server settings are required.");
                    result = await _configServer.UpdateSettingsAsync(serverSettings).ConfigureAwait(false);
                    break;
                }

                case Operations.ConfigServerConnect:
                    result = await _configServer.ConnectAsync().ConfigureAwait(false);
                    break;

                case Operations.ConfigServerDisconnect:
                    result = await _configServer.DisconnectAsync().ConfigureAwait(false);
                    break;

                case Operations.LogList:
                {
                    var list = ProtocolJson.FromElement<LogListRequest>(request.Payload);
                    var entries = _log.List(list?.Level ?? "all");
                    var resultEntries = entries.ToList();
                    if (list?.Limit is int limit)
                    {
                        if (limit <= 0)
                        {
                            resultEntries.Clear();
                        }
                        else if (resultEntries.Count > limit)
                        {
                            resultEntries = resultEntries.Skip(resultEntries.Count - limit).ToList();
                        }
                    }

                    result = resultEntries;
                    break;
                }

                case Operations.LogClear:
                    _log.Clear();
                    result = new OkResult();
                    break;

                case Operations.SettingsGet:
                    result = _settings.Load();
                    break;

                case Operations.SettingsUpdate:
                {
                    if (request.Payload.ValueKind != JsonValueKind.Object ||
                        !TryGetProperty(request.Payload, "settings", out var settingsElement) ||
                        settingsElement.ValueKind != JsonValueKind.Object)
                    {
                        throw new DomainException(
                            ErrorCodes.ValidationFailed,
                            "Settings payload is required.");
                    }

                    var update = ProtocolJson.FromElement<SettingsUpdateRequest>(request.Payload);
                    if (update?.Settings is null)
                    {
                        throw new DomainException(
                            ErrorCodes.ValidationFailed,
                            "Settings payload is required.");
                    }

                    result = _settings.Save(update.Settings);
                    break;
                }

                default:
                    throw new DomainException(ErrorCodes.BadRequest, $"Unknown operation: {op}");
            }

            return Success(request.Id, result);
        }
        catch (DomainException ex)
        {
            return Failure(request.Id, ex.Code, ex.Message);
        }
        catch (JsonException)
        {
            return Failure(request.Id, ErrorCodes.ValidationFailed, "Invalid request payload.");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            SafeLogError($"Unhandled error handling request '{request.Op}': {ex.GetType().Name}");
            return Failure(request.Id, ErrorCodes.InternalError, "Internal error");
        }
    }

    private SystemInfo HandleHello(JsonElement payload)
    {
        HelloRequest? hello;
        try
        {
            hello = payload.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null
                ? null
                : ProtocolJson.FromElement<HelloRequest>(payload);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            throw new DomainException(ErrorCodes.ProtocolMismatch, "Invalid system.hello payload.");
        }

        if (hello is null ||
            payload.ValueKind != JsonValueKind.Object ||
            !TryGetProperty(payload, "protocol", out var protocolElement))
        {
            throw new DomainException(
                ErrorCodes.ProtocolMismatch,
                "Protocol mismatch: system.hello payload is missing protocol.");
        }

        if (protocolElement.ValueKind != JsonValueKind.Number ||
            !protocolElement.TryGetInt32(out var protocol))
        {
            throw new DomainException(ErrorCodes.ProtocolMismatch, "Invalid system.hello protocol.");
        }

        if (protocol != Protocol.ProtocolVersion)
        {
            throw new DomainException(
                ErrorCodes.ProtocolMismatch,
                $"Protocol mismatch: client protocol {protocol}, backend protocol {Protocol.ProtocolVersion}.");
        }

        return new SystemInfo
        {
            BackendVersion = _backendVersion,
            Protocol = Protocol.ProtocolVersion,
            FfiVersion = _ffi.Version,
            FfiLoaded = _ffi.IsAvailable,
            Privileged = _privileged,
            SocketPath = _socketPath,
        };
    }

    private async Task<ConfigListResult> HandleConfigListAsync(CancellationToken ct)
    {
        var local = new List<ConfigSummary>();
        foreach (var config in _configs.List(SafeLogWarning))
        {
            var state = _runtime.GetState(config.InstanceName);
            string? stateMessage = null;
            if (state != RunState.Stopped)
            {
                try
                {
                    var snapshot = await _runtime.GetSnapshotAsync(config.InstanceName).ConfigureAwait(false);
                    state = snapshot.State;
                    stateMessage = snapshot.StateMessage;
                }
                catch
                {
                    stateMessage = null;
                }
            }

            local.Add(new ConfigSummary
            {
                InstanceName = config.InstanceName,
                DisplayName = config.DisplayName,
                Source = ConfigSource.Local,
                State = state,
                StateMessage = stateMessage,
            });
        }

        var status = await _configServer.GetStatusAsync().ConfigureAwait(false);
        return new ConfigListResult
        {
            Local = local,
            Remote = status.Remote?.ToList() ?? new List<RemoteSummary>(),
        };
    }

    private async Task<RuntimeSnapshot> HandleSnapshotAsync(string name)
    {
        try
        {
            return await _runtime.GetSnapshotAsync(name).ConfigureAwait(false);
        }
        catch (DomainException ex) when (ex.Code == ErrorCodes.NotFound)
        {
            var remote = _configServer.FindRemote(name);
            if (remote is not null)
            {
                return new RuntimeSnapshot
                {
                    InstanceName = name,
                    State = remote.State,
                    StateMessage = remote.StateMessage,
                };
            }

            throw;
        }
    }

    private async Task<PathResult> HandleExportLogsAsync(ConfigFileRequest request)
    {
        try
        {
            var finalPath = await _runtime.ExportLogsAsync(request.InstanceName, request.Path)
                .ConfigureAwait(false);
            return new PathResult { Path = finalPath };
        }
        catch (DomainException ex) when (ex.Code == ErrorCodes.NotFound)
        {
            if (_configServer.FindRemote(request.InstanceName) is null)
            {
                throw;
            }

            return new PathResult { Path = WriteEmptyLogFile(request.Path) };
        }
    }

    private static string WriteEmptyLogFile(string path)
    {
        try
        {
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            File.WriteAllText(path, "", new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            return path;
        }
        catch (ArgumentException ex)
        {
            throw new DomainException(ErrorCodes.ValidationFailed, $"Invalid log export path: {ex.Message}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            throw new DomainException(ErrorCodes.IoError, $"Failed to export logs: {ex.Message}");
        }
    }

    private void EnsureNotRemote(string instanceName)
    {
        if (_configServer.ContainsRemote(instanceName))
        {
            throw new DomainException(
                ErrorCodes.ReadonlyInstance,
                $"Config Server instance is read-only: {instanceName}");
        }
    }

    private static string ParseInstanceName(JsonElement payload)
    {
        var request = ProtocolJson.FromElement<ConfigFileRequest>(payload)
            ?? throw new DomainException(ErrorCodes.ValidationFailed, "Request payload is required.");
        return request.InstanceName ?? "";
    }

    private static bool TryGetProperty(JsonElement element, string name, out JsonElement value)
    {
        foreach (var property in element.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    private static ResponseEnvelope Success(long id, object? payload)
    {
        return new ResponseEnvelope
        {
            Kind = "res",
            Id = id,
            Ok = true,
            Payload = payload is null ? ProtocolJson.EmptyObject : ProtocolJson.ToElement(payload),
        };
    }

    private static ResponseEnvelope Failure(long id, string code, string message)
    {
        return new ResponseEnvelope
        {
            Kind = "res",
            Id = id,
            Ok = false,
            Error = new ErrorPayload
            {
                Code = code,
                Message = message,
            },
        };
    }

    private void SafeLogInfo(string message)
    {
        try
        {
            _log.Info("router", message);
        }
        catch
        {
            // Logging failures must not break request handling.
        }
    }

    private void SafeLogWarning(string message)
    {
        try
        {
            _log.Warning("router", message);
        }
        catch
        {
            // Logging failures must not break request handling.
        }
    }

    private void SafeLogError(string message)
    {
        try
        {
            _log.Error("router", message);
        }
        catch
        {
            // Logging failures must not break request handling.
        }
    }
}
