using AwAUI.Platform;
using AwAUI.UI;
using EasyTierDesktop.App.Services;
using EasyTierDesktop.Contracts.Dto;

namespace EasyTierDesktop.App.Pages;

public partial class NetworkPage
{
    readonly State<ConfigSummary?> _renameTarget = new((ConfigSummary?)null);
    readonly State<ConfigSummary?> _deleteTarget = new((ConfigSummary?)null);
    readonly State<int> _editorRevision = new(0);

    public AppStore Store { get; set; } = PreviewStore.ForDesignMode!;

    string EditorKey =>
        (Store.SelectedInstance.Value ?? "") + ":" +
        (Store.EditingConfig.Value?.InstanceName ?? "") + ":" +
        _editorRevision.Value;

    string RuntimeKey => "runtime:" + (Store.SelectedInstance.Value ?? "");

    bool CanShowEditor =>
        Store.ShowEditor.Value &&
        Store.EditingConfig.Value is { } editing &&
        string.Equals(editing.InstanceName, Store.SelectedInstance.Value, StringComparison.Ordinal);

    protected override void OnUnmount()
    {
        _ = FlushOnUnmountAsync();
    }

    async Task FlushOnUnmountAsync()
    {
        try
        {
            await Store.FlushSaveAsync();
        }
        catch
        {
        }
    }

    static string RowKey(ConfigSummary item) =>
        item.Source == ConfigSource.ConfigServer
            ? "R:" + (item.InstanceId ?? item.InstanceName)
            : "L:" + item.InstanceName;

    static string RowName(ConfigSummary item) =>
        string.IsNullOrWhiteSpace(item.DisplayName) ? item.InstanceName : item.DisplayName;

    string RowClass(ConfigSummary item)
    {
        var selected = Store.SelectedInstance.Value == item.InstanceName;
        return selected ? "net-row net-row-selected" : "net-row";
    }

    static string StateKey(RunState state) => state switch
    {
        RunState.Starting => "starting",
        RunState.Running => "running",
        RunState.Stopping => "stopping",
        RunState.Error => "error",
        _ => "stopped",
    };

    static string StateText(ConfigSummary item) => "state." + StateKey(item.State);

    string StateTextLocalized(ConfigSummary item) => Store.T(StateText(item));

    static string StateDotClass(ConfigSummary item) =>
        "net-row-dot net-row-dot-" + StateKey(item.State);

    void SelectRow(string instanceName)
    {
        if (Store.SelectedInstance.Value == instanceName)
        {
            return;
        }

        _ = SelectRowAsync(instanceName);
    }

    async Task SelectRowAsync(string instanceName)
    {
        try
        {
            await Store.FlushSaveAsync();
            await Store.SelectConfigAsync(instanceName);
        }
        catch (Exception ex)
        {
            Store.ErrorMessage.Value = ErrorText(ex);
        }
    }

    void CreateConfig()
    {
        _ = CreateConfigAsync();
    }

    async Task CreateConfigAsync()
    {
        if (Store.Busy.Value)
        {
            return;
        }

        try
        {
            await Store.FlushSaveAsync();
            await Store.CreateConfigAsync();
        }
        catch (Exception ex)
        {
            Store.ErrorMessage.Value = ErrorText(ex);
        }
    }

    void ImportConfig()
    {
        _ = ImportConfigAsync();
    }

    async Task ImportConfigAsync()
    {
        if (Store.Busy.Value)
        {
            return;
        }

        try
        {
            await Store.FlushSaveAsync();
            var options = new FilePickerOptions
            {
                Title = Store.T("network.import"),
                AllowMultiple = false,
            };
            var type = new FilePickerFileType("TOML");
            type.Patterns.Add("*.toml");
            options.FileTypes.Add(type);

            var result = await Platform.Files.PickFilesAsync(options);
            switch (result.Status)
            {
                case PickerStatus.Ok:
                    if (result.Value is { Count: > 0 } files)
                    {
                        var path = files[0]?.Path;
                        if (!string.IsNullOrWhiteSpace(path))
                        {
                            await Store.ImportConfigFileAsync(path);
                        }
                    }

                    break;
                case PickerStatus.Unsupported:
                    Store.ErrorMessage.Value = Store.T("error.pickerUnsupported");
                    break;
                case PickerStatus.Failed:
                    Store.ErrorMessage.Value = result.Error?.Message ?? Store.T("error.pickerFailed");
                    break;
            }
        }
        catch (Exception ex)
        {
            Store.ErrorMessage.Value = ErrorText(ex);
        }
    }

    void ToggleRow(ConfigSummary item)
    {
        _ = ToggleRowAsync(item);
    }

    async Task ToggleRowAsync(ConfigSummary item)
    {
        if (item.Source == ConfigSource.ConfigServer || Store.Busy.Value)
        {
            return;
        }

        try
        {
            await Store.FlushSaveAsync();
            if (item.State is RunState.Stopped or RunState.Error)
            {
                await Store.StartAsync(item.InstanceName);
            }
            else
            {
                await Store.StopAsync(item.InstanceName);
            }
        }
        catch (Exception ex)
        {
            Store.ErrorMessage.Value = ErrorText(ex);
        }
    }

    void StopRow(ConfigSummary item)
    {
        _ = StopRowAsync(item);
    }

    async Task StopRowAsync(ConfigSummary item)
    {
        if (item.Source == ConfigSource.ConfigServer || Store.Busy.Value)
        {
            return;
        }

        try
        {
            await Store.FlushSaveAsync();
            await Store.StopAsync(item.InstanceName);
        }
        catch (Exception ex)
        {
            Store.ErrorMessage.Value = ErrorText(ex);
        }
    }

    void OpenRename(ConfigSummary item)
    {
        if (Store.Busy.Value || item.Source == ConfigSource.ConfigServer)
        {
            return;
        }

        _renameTarget.Value = item;
    }

    void CancelRename()
    {
        _renameTarget.Value = null;
    }

    void ConfirmRename(string value)
    {
        var item = _renameTarget.Value;
        _renameTarget.Value = null;
        if (item is null)
        {
            return;
        }

        _ = RenameAsync(item.InstanceName, value);
    }

    async Task RenameAsync(string instanceName, string value)
    {
        var trimmed = value.Trim();
        if (trimmed.Length == 0)
        {
            Store.ErrorMessage.Value = Store.T("error.validation");
            return;
        }

        try
        {
            await Store.FlushSaveAsync();
            await Store.RenameConfigAsync(instanceName, trimmed);
            _editorRevision.Value++;
        }
        catch (Exception ex)
        {
            Store.ErrorMessage.Value = ErrorText(ex);
        }
    }

    void OpenDelete(ConfigSummary item)
    {
        if (Store.Busy.Value || item.Source == ConfigSource.ConfigServer)
        {
            return;
        }

        _deleteTarget.Value = item;
    }

    void CancelDelete()
    {
        _deleteTarget.Value = null;
    }

    void ConfirmDelete()
    {
        var item = _deleteTarget.Value;
        _deleteTarget.Value = null;
        if (item is null)
        {
            return;
        }

        _ = DeleteAsync(item.InstanceName);
    }

    async Task DeleteAsync(string instanceName)
    {
        try
        {
            await Store.FlushSaveAsync();
            await Store.DeleteConfigAsync(instanceName);
        }
        catch (Exception ex)
        {
            Store.ErrorMessage.Value = ErrorText(ex);
        }
    }

    string ErrorText(Exception ex) =>
        string.IsNullOrWhiteSpace(ex.Message) ? Store.T("error.generic") : ex.Message;
}
