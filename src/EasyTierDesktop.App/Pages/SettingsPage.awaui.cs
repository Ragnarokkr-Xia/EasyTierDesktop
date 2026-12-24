using System.Globalization;
using AwA.Arc;
using AwAUI.UI;
using EasyTierDesktop.App.Services;
using EasyTierDesktop.Contracts.Dto;

namespace EasyTierDesktop.App.Pages;

public partial class SettingsPage
{
    const string EasyTierUrl = "https://github.com/EasyTier/easytier";
    const string AwAUIUrl = "https://awaui.com";

    readonly State<string?> _maxEntriesText = new((string?)null);

    public AppStore Store { get; set; } = PreviewStore.ForDesignMode!;

    bool SettingsDisabled => Store.Settings.Value is null || Store.Busy.Value;

    bool IsAutoReconnect => Store.Settings.Value?.AutoReconnect ?? false;

    bool IsHideServerNodes => Store.Settings.Value?.HideServerNodes ?? false;

    string LogLevelValue => (Store.Settings.Value?.LogLevel ?? 0).ToString(CultureInfo.InvariantCulture);

    IReadOnlyList<SelectOption> LogLevelOptions =>
    [
        new SelectOption("0", Store.T("settings.logLevel.info")),
        new SelectOption("1", Store.T("settings.logLevel.warning")),
        new SelectOption("2", Store.T("settings.logLevel.error")),
        new SelectOption("3", Store.T("settings.logLevel.off")),
    ];

    string MaxEntriesText =>
        _maxEntriesText.Value ?? (Store.Settings.Value?.MaxLogEntries ?? 200).ToString(CultureInfo.InvariantCulture);

    string FfiVersionText => StringOrDash(Store.SystemInfo.Value?.FfiVersion);

    string BackendVersionText => StringOrDash(Store.SystemInfo.Value?.BackendVersion);

    string SocketPathText => StringOrDash(Store.SystemInfo.Value?.SocketPath);

    string BackendStateText => Store.T(ConnectionKey());

    string FfiLoadedText => Store.SystemInfo.Value is { } info
        ? YesNo(info.FfiLoaded)
        : "--";

    string PrivilegedText => Store.SystemInfo.Value is { } info
        ? YesNo(info.Privileged)
        : "--";

    void OnAutoReconnectChanged(bool value) => UpdateSettings(s => s.AutoReconnect = value);

    void OnHideServerNodesChanged(bool value) => UpdateSettings(s => s.HideServerNodes = value);

    void OnLogLevelChanged(string? value)
    {
        if (SettingsDisabled ||
            !int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
        {
            return;
        }

        var level = Math.Clamp(parsed, 0, 3);
        if (level == (Store.Settings.Value?.LogLevel ?? 0))
        {
            return;
        }

        UpdateSettings(s => s.LogLevel = level);
    }

    void OnMaxEntriesValueChanged(string? value)
    {
        var raw = value ?? "";
        _maxEntriesText.Value = raw;
        if (SettingsDisabled)
        {
            return;
        }

        if (int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) &&
            parsed >= 1 &&
            parsed <= 1000 &&
            parsed != (Store.Settings.Value?.MaxLogEntries ?? 200))
        {
            UpdateSettings(s => s.MaxLogEntries = parsed);
        }
    }

    void OnMaxEntriesChange(InputEvent e) => CommitMaxEntries(e.Value ?? "");

    void OnMaxEntriesSubmit(SubmitEvent e) => CommitMaxEntries(e.Value ?? "");

    void CommitMaxEntries(string raw)
    {
        if (Store.Settings.Value is not { } settings)
        {
            _maxEntriesText.Value = null;
            return;
        }

        if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
        {
            _maxEntriesText.Value = null;
            return;
        }

        var clamped = Math.Clamp(parsed, 1, 1000);
        _maxEntriesText.Value = clamped.ToString(CultureInfo.InvariantCulture);
        if (clamped != settings.MaxLogEntries && !SettingsDisabled)
        {
            UpdateSettings(s => s.MaxLogEntries = clamped);
        }
    }

    void UpdateSettings(Action<AppSettings> mutate)
    {
        if (SettingsDisabled || Store.Settings.Value is not { } current)
        {
            return;
        }

        var next = CopySettings(current);
        mutate(next);
        _ = SaveSettingsAsync(next);
    }

    async Task SaveSettingsAsync(AppSettings settings)
    {
        try
        {
            await Store.UpdateSettingsAsync(settings);
        }
        catch (Exception ex)
        {
            Store.ErrorMessage.Value = ErrorText(ex);
        }
    }

    void OpenLink(string url)
    {
        _ = OpenLinkAsync(url);
    }

    async Task OpenLinkAsync(string url)
    {
        try
        {
            if (Platform?.Launcher is { } launcher)
            {
                await launcher.LaunchUriAsync(new Uri(url));
            }
        }
        catch (Exception ex)
        {
            Store.ErrorMessage.Value = ErrorText(ex);
        }
    }

    string YesNo(bool value) => value ? Store.T("settings.yes") : Store.T("settings.no");

    static string StringOrDash(string? value) =>
        string.IsNullOrWhiteSpace(value) ? "--" : value;

    string ConnectionKey() => Store.Connection.Value switch
    {
        ConnectionState.Connected => "status.connected",
        ConnectionState.Connecting => "status.connecting",
        ConnectionState.Error => "status.error",
        _ => "status.disconnected",
    };

    static AppSettings CopySettings(AppSettings source) => new()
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

    string ErrorText(Exception ex) =>
        string.IsNullOrWhiteSpace(ex.Message) ? Store.T("error.generic") : ex.Message;
}
