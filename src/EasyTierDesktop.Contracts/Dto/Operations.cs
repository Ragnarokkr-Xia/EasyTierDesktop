namespace EasyTierDesktop.Contracts.Dto;

public static class Operations
{
    public const string SystemHello = "system.hello";
    public const string SystemStop = "system.stop";

    public const string ConfigList = "config.list";
    public const string ConfigGet = "config.get";
    public const string ConfigCreate = "config.create";
    public const string ConfigSave = "config.save";
    public const string ConfigRename = "config.rename";
    public const string ConfigDelete = "config.delete";
    public const string ConfigReset = "config.reset";
    public const string ConfigImportFile = "config.importFile";
    public const string ConfigExportFile = "config.exportFile";

    public const string NetworkStart = "network.start";
    public const string NetworkStop = "network.stop";

    public const string RuntimeSnapshot = "runtime.snapshot";
    public const string RuntimeExportLogs = "runtime.exportLogs";

    public const string ConfigServerGetState = "configServer.getState";
    public const string ConfigServerUpdateSettings = "configServer.updateSettings";
    public const string ConfigServerConnect = "configServer.connect";
    public const string ConfigServerDisconnect = "configServer.disconnect";

    public const string LogList = "log.list";
    public const string LogClear = "log.clear";

    public const string SettingsGet = "settings.get";
    public const string SettingsUpdate = "settings.update";
}

public static class EventTopics
{
    public const string BackendStatusChanged = "backend.statusChanged";
    public const string RuntimeStateChanged = "runtime.stateChanged";
    public const string RuntimeLogsChanged = "runtime.logsChanged";
    public const string RuntimeSnapshotChanged = "runtime.snapshotChanged";
    public const string ConfigServerStateChanged = "configServer.stateChanged";
    public const string ConfigServerInstancesChanged = "configServer.instancesChanged";
    public const string ConfigServerError = "configServer.error";
    public const string ConfigListChanged = "config.listChanged";
}

public static class ErrorCodes
{
    public const string BadRequest = "bad_request";
    public const string ProtocolMismatch = "protocol_mismatch";
    public const string NotFound = "not_found";
    public const string ValidationFailed = "validation_failed";
    public const string ReadonlyInstance = "readonly_instance";
    public const string AlreadyRunning = "already_running";
    public const string NotRunning = "not_running";
    public const string FfiUnavailable = "ffi_unavailable";
    public const string FfiError = "ffi_error";
    public const string ConfigServerActive = "config_server_active";
    public const string ConfigServerNotActive = "config_server_not_active";
    public const string IoError = "io_error";
    public const string InternalError = "internal_error";
}
