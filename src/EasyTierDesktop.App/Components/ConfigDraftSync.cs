using AwAUI.UI;
using EasyTierDesktop.App.Services;
using EasyTierDesktop.Contracts.Dto;

namespace EasyTierDesktop.App.Components;

/// <summary>
/// Watches Store.EditingConfig and notifies the editor when the store swaps or
/// updates the config being edited (selection changes, reset, rename, external reload).
/// </summary>
public sealed partial class ConfigDraftSync : Component
{
    public AppStore Store { get; set; } = PreviewStore.ForDesignMode!;
    public Action<NetworkConfig?>? OnEditingConfigChanged { get; set; }

    protected override Node Build()
    {
        var config = Store.EditingConfig.Value;
        UseEffect(() =>
        {
            OnEditingConfigChanged?.Invoke(config);
            return () => { };
        }, new object?[] { config?.InstanceName, config });

        return new Fragment();
    }
}
