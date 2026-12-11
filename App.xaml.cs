using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Watted.Core;

namespace Watted
{
    public partial class App : Application
    {
        // Ta sama nazwa jest w installer\Watted.iss (AppMutex) - instalator wykrywa działający program
        private const string MutexName = "Watted_SingleInstance_7F3A";
        private const string ShowEventName = @"Local\Watted_Show_7F3A";

        private Mutex? _mutex;
        private EventWaitHandle? _showEvent;
        private RegisteredWaitHandle? _showWait;

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            DispatcherUnhandledException += OnDispatcherException;
            AppDomain.CurrentDomain.UnhandledException += (_, ex) =>
                Log.Write("Unhandled: " + (ex.ExceptionObject as Exception)?.ToString());
            TaskScheduler.UnobservedTaskException += (_, ex) =>
            {
                Log.Write("Task", ex.Exception);
                ex.SetObserved();
            };

            // Polecenia dla instalatora / deinstalatora (bez okna)
            if (e.Args.Any(a => a.Equals("--register-autostart", StringComparison.OrdinalIgnoreCase)))
            {
                bool ok = Autostart.Enable();
                var s = AppSettings.Load();
                s.StartWithWindows = ok;
                s.Save();
                Shutdown(ok ? 0 : 1);
                return;
            }
            if (e.Args.Any(a => a.Equals("--uninstall", StringComparison.OrdinalIgnoreCase)))
            {
                Loc.Apply(AppSettings.Load().Language);
                bool quiet = e.Args.Any(a => a.Equals("--quiet", StringComparison.OrdinalIgnoreCase) || a.Equals("/S", StringComparison.OrdinalIgnoreCase));
                Shutdown(Uninstaller.Run(quiet));
                return;
            }
            if (e.Args.Any(a => a.Equals("--unregister-autostart", StringComparison.OrdinalIgnoreCase)))
            {
                Autostart.Disable();
                Shutdown(0);
                return;
            }

            // Jedna instancja: druga tylko pokazuje okno pierwszej i się zamyka
            _mutex = new Mutex(true, MutexName, out bool isFirst);
            if (!isFirst)
            {
                try
                {
                    using var ev = EventWaitHandle.OpenExisting(ShowEventName);
                    ev.Set();
                }
                catch { }
                Shutdown();
                return;
            }

            _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);

            bool autostart = e.Args.Any(a => a.Equals(Autostart.Argument, StringComparison.OrdinalIgnoreCase));
            var window = new MainWindow(startHidden: autostart);
            MainWindow = window;

            _showWait = ThreadPool.RegisterWaitForSingleObject(_showEvent, (_, _) =>
                Dispatcher.BeginInvoke(new Action(window.ShowFromTray)), null, Timeout.Infinite, false);

            window.Start();
        }

        private void OnDispatcherException(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            Log.Write("UI: " + e.Exception);
            e.Handled = true; // nie wywalaj aplikacji z powodu jednego błędu w UI
        }

        protected override void OnExit(ExitEventArgs e)
        {
            try { _showWait?.Unregister(null); } catch { }
            _showEvent?.Dispose();
            try { _mutex?.ReleaseMutex(); } catch { }
            _mutex?.Dispose();
            base.OnExit(e);
        }
    }
}
