using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Watted.Core;
using Watted.UI;

namespace Watted
{
    public partial class App : Application
    {
        // Tej nazwy używa instalator (installer\Setup) - aktualizacja czeka, aż program się zamknie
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

            // Osobny proces roboczy modułu, np. test karty graficznej z modułu Testy ("--gpu-worker"):
            // bez okna, a błąd sterownika nie zamyka głównego programu
            if (e.Args.Any(a => a.StartsWith("--", StringComparison.Ordinal) && a.EndsWith("-worker", StringComparison.OrdinalIgnoreCase)))
            {
                var worker = Watted.Core.Modules.ModuleManager.WorkerFor(e.Args);
                Shutdown(worker?.RunWorker(e.Args) ?? 2);
                return;
            }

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
                bool removeDriver = e.Args.Any(a => a.Equals("--remove-driver", StringComparison.OrdinalIgnoreCase));
                Shutdown(Uninstaller.Run(quiet, removeDriver));
                return;
            }
            if (e.Args.Any(a => a.Equals("--unregister-autostart", StringComparison.OrdinalIgnoreCase)))
            {
                Autostart.Disable();
                Shutdown(0);
                return;
            }

            // Ponowne uruchomienie (po imporcie / przywróceniu ustawień): poczekaj, aż poprzednia kopia się zamknie
            var wait = e.Args.FirstOrDefault(a => a.StartsWith("--restart-wait=", StringComparison.OrdinalIgnoreCase));
            if (wait != null && int.TryParse(wait["--restart-wait=".Length..], out int oldPid))
            {
                try
                {
                    using var old = System.Diagnostics.Process.GetProcessById(oldPid);
                    old.WaitForExit(15000);
                }
                catch { /* już się zamknęła */ }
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

            // moduły odinstalowane w Ustawieniach: pliki znikają teraz, zanim cokolwiek je wczyta
            try { Watted.Core.Modules.ModuleManager.ApplyPendingRemovals(); }
            catch (Exception ex) { Log.Write("Module cleanup", ex); }

            bool autostart = e.Args.Any(a => a.Equals(Autostart.Argument, StringComparison.OrdinalIgnoreCase));

            StartupTrace.Mark("start");
            // ekran powitalny (nie przy starcie z Windows - wtedy program startuje po cichu)
            Splash? splash = null;
            try
            {
                var st = AppSettings.Load();
                Loc.Apply(st.Language);
                if (!autostart && st.UiSplash)
                {
                    var style = AppStyles.Resolve(st.Style, st.StyleAuto, st.StyleAuto && ThemeManager.SystemAppsUseLightTheme());
                    var ver = typeof(App).Assembly.GetName().Version;
                    splash = Splash.Show(style, ThemeManager.AccentSample(st.Accent, style), ver != null ? "v" + ver.ToString(3) : "");
                }
            }
            catch (Exception ex) { Log.Write("Splash start", ex); }

            StartupTrace.Mark("ekran powitalny");
            splash?.Status(Loc.T("SplashWindow"));
            var window = new MainWindow(startHidden: autostart);
            MainWindow = window;
            if (splash != null)
            {
                window.StartupStatus = splash.Status;
                window.ContentRendered += (_, _) =>
                {
                    splash.Status(Loc.T("SplashReady"));
                    splash.Close();
                };
                // zabezpieczenie: okno się nie pokazało - ekran i tak znika
                var guard = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
                guard.Tick += (_, _) => { guard.Stop(); splash.Close(); };
                guard.Start();
            }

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
