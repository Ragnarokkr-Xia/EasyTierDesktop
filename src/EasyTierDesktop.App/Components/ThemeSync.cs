using AwA.Arc;
using AwAUI.Platform;
using AwAUI.UI;
using EasyTierDesktop.App.Services;

namespace EasyTierDesktop.App.Components;

public sealed partial class ThemeSync : Component
{
    public AppStore Store { get; set; } = PreviewStore.ForDesignMode!;

    protected override Node Build()
    {
        var mode = Store.Settings.Value?.ThemeMode ?? "auto";
        var dark = ResolveDark(mode);
        UseEffect(() =>
        {
            if (Root is not null)
            {
                ArcTheme.Attach(Root);
                ArcTheme.Apply(t => t.Dark(dark));
            }

            return () => { };
        }, new object[] { mode, dark });
        return new Fragment();
    }

    bool ResolveDark(string mode)
    {
        if (string.Equals(mode, "dark", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (string.Equals(mode, "light", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        try
        {
            return Platform?.Get<IAppearancePreference>()?.PrefersDark ?? false;
        }
        catch
        {
            return false;
        }
    }
}
