using AwAUI.UI;
using EasyTierDesktop.App.Services;

namespace EasyTierDesktop.App.Components;

/// <summary>
/// Watches Config Server status and notifies the page when the backend status
/// or pending-edit state changes, so the draft can follow external updates.
/// </summary>
public sealed partial class ConfigServerSync : Component
{
    public AppStore Store { get; set; } = PreviewStore.ForDesignMode!;
    public Action? OnConfigServerChanged { get; set; }

    protected override Node Build()
    {
        var status = Store.ConfigServer.Value;
        var pending = Store.PendingConfigServerSettings.Value;
        var editable = Store.ConfigServerEditable.Value;
        UseEffect(() =>
        {
            OnConfigServerChanged?.Invoke();
            return () => { };
        }, new object?[]
        {
            status?.State,
            status?.Url,
            status?.Hostname,
            status?.MachineId,
            status?.SecureMode,
            status?.AutoConnect,
            pending,
            editable,
        });

        return new Fragment();
    }
}
