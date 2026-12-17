using System;
using System.Linq;
using System.Threading;
using System.Windows;

namespace BravoHDModernCPL
{
    public partial class App : Application
    {
        private const string MutexName = "Local\\BravoHDModernCPL_SingleInstance_Mutex";
        private const string ShowEventName = "Local\\BravoHDModernCPL_ShowWindow_Event";

        private Mutex _mutex;
        private bool _ownsMutex;
        private EventWaitHandle _showEvent;

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            bool createdNew;
            _mutex = new Mutex(true, MutexName, out createdNew);
            _ownsMutex = createdNew;

            if (!createdNew)
            {
                try
                {
                    using (var ev = EventWaitHandle.OpenExisting(ShowEventName))
                    {
                        ev.Set();
                    }
                }
                catch { }
                Shutdown();
                return;
            }

            _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);

            Services.Loc.Initialize(this, "Themes/Strings.zh.xaml");

            bool startMinimized = e.Args.Any(a => a.Equals("--minimized", StringComparison.OrdinalIgnoreCase));
            var mainWin = new MainWindow(startMinimized);
            MainWindow = mainWin;

            var listener = new Thread(() =>
            {
                while (_showEvent != null)
                {
                    try
                    {
                        if (_showEvent.WaitOne())
                        {
                            Dispatcher.BeginInvoke(new Action(() => mainWin.ShowAndActivate()));
                        }
                    }
                    catch { break; }
                }
            }) { IsBackground = true };
            listener.Start();

            if (!startMinimized)
            {
                mainWin.Show();
            }
        }

        protected override void OnExit(ExitEventArgs e)
        {
            try
            {
                if (_showEvent != null) { _showEvent.Dispose(); _showEvent = null; }
            }
            catch { }
            try
            {
                if (_mutex != null)
                {
                    if (_ownsMutex) _mutex.ReleaseMutex();
                    _mutex.Dispose();
                    _mutex = null;
                }
            }
            catch { }
            base.OnExit(e);
        }
    }
}
