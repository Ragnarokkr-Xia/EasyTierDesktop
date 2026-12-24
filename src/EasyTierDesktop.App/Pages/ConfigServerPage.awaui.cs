using AwA.Arc;
using AwAUI.UI;
using EasyTierDesktop.App.Services;
using EasyTierDesktop.Contracts.Dto;

namespace EasyTierDesktop.App.Pages;

public partial class ConfigServerPage
{
    readonly State<ConfigServerSettings> _draft = new(new ConfigServerSettings());

    public AppStore Store { get; set; } = PreviewStore.ForDesignMode!;

    ConfigServerState State => Store.ConfigServer.Value?.State ?? ConfigServerState.Disconnected;

    bool Editable => Store.ConfigServerEditable.Value;

    bool IsActive => State != ConfigServerState.Disconnected;

    bool IsStopping => State == ConfigServerState.Stopping;

    string? LastError => Store.ConfigServer.Value?.LastError;

    string StateText => Store.T("configServer.state." + StateKey(State));

    string StatusDotClass
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(LastError))
            {
                return "config-status-dot config-status-dot-error";
            }

            return "config-status-dot config-status-dot-" + StateKey(State);
        }
    }

    string DraftUrl => _draft.Value.Url ?? "";

    string DraftHostname => _draft.Value.Hostname ?? "";

    string DraftMachineId => _draft.Value.MachineId ?? "";

    bool DraftSecureMode => _draft.Value.SecureMode;

    bool DraftAutoConnect => _draft.Value.AutoConnect;

    bool UrlInvalid => !string.IsNullOrWhiteSpace(DraftUrl) && !AppStore.IsValidConfigServerUrl(DraftUrl);

    bool CanConnect => !Store.Busy.Value && Editable && AppStore.IsValidConfigServerUrl(DraftUrl);

    IReadOnlyList<RemoteSummary> ManagedInstances =>
        Store.ConfigServer.Value?.Remote ?? new List<RemoteSummary>();

    string EmptyManagedTitle => State == ConfigServerState.Disconnected
        ? Store.T("configServer.disconnectedHint")
        : Store.T("configServer.managedEmpty");

    protected override void OnMount()
    {
        SyncDraftFromStore(force: true);
    }

    protected override void OnUnmount()
    {
        _ = FlushOnUnmountAsync();
    }

    async Task FlushOnUnmountAsync()
    {
        try
        {
            await Store.FlushConfigServerSettingsAsync();
        }
        catch
        {
        }
    }

    void OnStoreConfigServerChanged()
    {
        SyncDraftFromStore(force: false);
    }

    void SyncDraftFromStore(bool force)
    {
        if (Store.PendingConfigServerSettings.Value is not null)
        {
            return;
        }

        if (!force && !Store.ConfigServerEditable.Value)
        {
            return;
        }

        var source = SettingsFromStatus(Store.ConfigServer.Value) ?? Store.Settings.Value?.ConfigServer;
        if (source is null)
        {
            return;
        }

        var current = _draft.Value;
        if (!force && SettingsEqual(current, source))
        {
            return;
        }

        _draft.Value = Copy(source);
    }

    void UpdateDraft(Action<ConfigServerSettings> mutate)
    {
        if (!Editable)
        {
            return;
        }

        var next = Copy(_draft.Value);
        mutate(next);
        _draft.Value = next;
        _ = SaveDraftAsync(next);
    }

    async Task SaveDraftAsync(ConfigServerSettings settings)
    {
        try
        {
            await Store.UpdateConfigServerSettingsDebouncedAsync(settings);
        }
        catch (Exception ex)
        {
            Store.ErrorMessage.Value = ErrorText(ex);
        }
    }

    void OnUrlChanged(string? value) => UpdateDraft(s => s.Url = value ?? "");

    void OnHostnameChanged(string? value) => UpdateDraft(s => s.Hostname = value ?? "");

    void OnMachineIdChanged(string? value) => UpdateDraft(s => s.MachineId = value ?? "");

    void OnSecureModeChanged(bool value) => UpdateDraft(s => s.SecureMode = value);

    void OnAutoConnectChanged(bool value) => UpdateDraft(s => s.AutoConnect = value);

    void RegenerateMachineId()
    {
        _ = RegenerateMachineIdAsync();
    }

    async Task RegenerateMachineIdAsync()
    {
        if (!Editable || Store.Busy.Value)
        {
            return;
        }

        try
        {
            var newId = await Store.RegenerateConfigServerMachineIdAsync();
            if (!Editable)
            {
                return;
            }

            var next = Copy(_draft.Value);
            next.MachineId = newId;
            _draft.Value = next;
        }
        catch (Exception ex)
        {
            Store.ErrorMessage.Value = ErrorText(ex);
        }
    }

    void Connect()
    {
        _ = ConnectAsync();
    }

    async Task ConnectAsync()
    {
        if (!CanConnect)
        {
            return;
        }

        try
        {
            await Store.ConnectConfigServerAsync();
        }
        catch (Exception ex)
        {
            Store.ErrorMessage.Value = ErrorText(ex);
        }
    }

    void Disconnect()
    {
        _ = DisconnectAsync();
    }

    async Task DisconnectAsync()
    {
        if (!IsActive || IsStopping || Store.Busy.Value)
        {
            return;
        }

        try
        {
            await Store.DisconnectConfigServerAsync();
        }
        catch (Exception ex)
        {
            Store.ErrorMessage.Value = ErrorText(ex);
        }
    }

    void ViewInNetwork(string instanceName)
    {
        _ = ViewInNetworkAsync(instanceName);
    }

    async Task ViewInNetworkAsync(string instanceName)
    {
        if (Store.Busy.Value)
        {
            return;
        }

        try
        {
            await Store.OpenRemoteInNetworkAsync(instanceName);
        }
        catch (Exception ex)
        {
            Store.ErrorMessage.Value = ErrorText(ex);
        }
    }

    string RemoteName(RemoteSummary item) =>
        string.IsNullOrWhiteSpace(item.InstanceName) ? item.NetworkName : item.InstanceName;

    static string RemoteKey(RemoteSummary item) =>
        (item.InstanceId ?? "") + ":" + item.InstanceName;

    static string StateKey(ConfigServerState state) => state switch
    {
        ConfigServerState.Starting => "starting",
        ConfigServerState.Connecting => "connecting",
        ConfigServerState.Connected => "connected",
        ConfigServerState.Stopping => "stopping",
        _ => "disconnected",
    };

    static string StateKey(RunState state) => state switch
    {
        RunState.Starting => "starting",
        RunState.Running => "running",
        RunState.Stopping => "stopping",
        RunState.Error => "error",
        _ => "stopped",
    };

    static BadgeVariant RemoteBadgeVariant(RunState state) => state switch
    {
        RunState.Running => BadgeVariant.Success,
        RunState.Starting or RunState.Stopping => BadgeVariant.Warning,
        RunState.Error => BadgeVariant.Danger,
        _ => BadgeVariant.Secondary,
    };

    static ConfigServerSettings? SettingsFromStatus(ConfigServerStatus? status) =>
        status is null
            ? null
            : new ConfigServerSettings
            {
                Url = status.Url ?? "",
                Hostname = status.Hostname ?? "",
                MachineId = status.MachineId ?? "",
                SecureMode = status.SecureMode,
                AutoConnect = status.AutoConnect,
            };

    static ConfigServerSettings Copy(ConfigServerSettings source) => new()
    {
        Url = source.Url ?? "",
        Hostname = source.Hostname ?? "",
        MachineId = source.MachineId ?? "",
        SecureMode = source.SecureMode,
        AutoConnect = source.AutoConnect,
    };

    static bool SettingsEqual(ConfigServerSettings left, ConfigServerSettings right) =>
        string.Equals(left.Url ?? "", right.Url ?? "", StringComparison.Ordinal) &&
        string.Equals(left.Hostname ?? "", right.Hostname ?? "", StringComparison.Ordinal) &&
        string.Equals(left.MachineId ?? "", right.MachineId ?? "", StringComparison.Ordinal) &&
        left.SecureMode == right.SecureMode &&
        left.AutoConnect == right.AutoConnect;

    string ErrorText(Exception ex) =>
        string.IsNullOrWhiteSpace(ex.Message) ? Store.T("error.generic") : ex.Message;
}
