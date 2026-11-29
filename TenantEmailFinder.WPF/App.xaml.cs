using System.Windows;
using Wpf.Ui.Appearance;

namespace TenantEmailFinder;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ApplicationThemeManager.ApplySystemTheme();
    }
}
