using System;
using System.Linq;
using System.Windows;

namespace UsbDacStudioSetup
{
    public partial class App : Application
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            bool uninstallMode = e.Args.Any(a => a.Equals("--uninstall", StringComparison.OrdinalIgnoreCase));
            var win = new SetupWindow(uninstallMode);
            MainWindow = win;
            win.Show();
        }
    }
}
