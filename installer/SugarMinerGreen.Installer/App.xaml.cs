using System.Windows;

namespace SugarMinerGreen.Installer;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        bool isUninstall = e.Args.Any(a => a.Equals("--uninstall", StringComparison.OrdinalIgnoreCase));
        var win = new MainWindow(isUninstall);
        MainWindow = win;
        win.Show();
    }
}
