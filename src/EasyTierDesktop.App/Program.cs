using AwA.Arc;
using AwAUI;
using AwAUI.Desktop;
using AwAUI.Imaging;
using AwAUI.Platform;
using AwAUI.UI;
using EasyTierDesktop.App;

return AwAppBuilder.Create()
#if DEBUG
    .UseDevToolsPanel()
#endif
    .Run<EasyTierApplication>(args);

namespace EasyTierDesktop.App
{
    public sealed class EasyTierApplication : Application
    {
        public override void Initialize()
        {
            ArcTheme.Register();
            ArcControls.Register();
        }

        protected override Node CreateMainView() => new App();

        protected override void ConfigureMainWindow(WindowOptions options)
        {
            options.Title = "EasyTier Desktop";
            options.Size = new Size(1080, 720);
            options.MinWidth = 780;
            options.MinHeight = 560;
            var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "easytier-icon.png");
            if (File.Exists(iconPath))
            {
                try
                {
                    options.Icon = ImageDecoder.Load(iconPath);
                }
                catch
                {
                    // Window icon is decorative; keep startup resilient.
                }
            }
        }
    }
}
