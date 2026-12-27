using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;
using Microsoft.Win32;
using Watted.Setup.Engine;
using Watted.Setup.UI;

namespace Watted.Setup
{
    /// <summary>Wszystko, co instalator wie na starcie.</summary>
    public sealed class SetupContext
    {
        public SetupContext(Payload payload, SetupArgs args, ExistingInstall? existing, WindowsOps ops, SetupLog log)
        {
            Payload = payload;
            Args = args;
            Existing = existing;
            Ops = ops;
            Log = log;
        }

        public Payload Payload { get; }
        public SetupArgs Args { get; }
        public ExistingInstall? Existing { get; }
        public WindowsOps Ops { get; }
        public SetupLog Log { get; }

        public bool PawnPresent(string id) => id == Catalog.PawnIo && Ops.IsPawnIoInstalled();

        public static string DefaultDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Watted");

        /// <summary>Uruchamia instalację w osobnym wątku STA (skróty to obiekty COM powłoki).</summary>
        public void RunAsync(InstallPlan plan, IProgress<InstallProgress> progress, CancellationToken ct, Action<InstallResult> done)
        {
            var dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
            var t = new Thread(() =>
            {
                InstallResult r;
                try { r = new Installer(Payload, plan, Ops, Log).Run(progress, ct); }
                catch (Exception ex)
                {
                    Log.Write("Unexpected: " + ex);
                    r = new InstallResult { ErrorKey = "ErrGeneric", ErrorDetail = ex.Message };
                }
                dispatcher.BeginInvoke(new Action(() => done(r)));
            })
            { IsBackground = false, Name = "Watted.Setup" };
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
        }

        public static void Launch(string dir)
        {
            try
            {
                string exe = Path.Combine(dir, Installer.ExeName);
                Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = dir });
            }
            catch { }
        }

        /// <summary>
        /// Uruchamia Watted i czeka, aż pokaże pierwsze okno (ekran powitalny albo główne okno) albo się zakończy.
        /// Pierwsze uruchomienie nowego pliku trwa dłużej (Windows go sprawdza) - instalator do tego czasu pokazuje pasek ładowania.
        /// </summary>
        public static bool LaunchAndWait(string dir, TimeSpan timeout)
        {
            Process? p = null;
            try
            {
                string exe = Path.Combine(dir, Installer.ExeName);
                p = Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = dir });
            }
            catch { return false; }
            if (p == null) return false;
            using (p)
            {
                var until = DateTime.UtcNow + timeout;
                while (DateTime.UtcNow < until)
                {
                    try
                    {
                        if (p.HasExited) return false;          // np. druga kopia, która tylko pokazała pierwszą
                        if (HasVisibleWindow(p.Id)) return true;
                    }
                    catch { return false; }
                    Thread.Sleep(120);
                }
            }
            return false;
        }

        /// <summary>Czy proces ma już jakiekolwiek widoczne okno (także ekran powitalny bez paska zadań).</summary>
        private static bool HasVisibleWindow(int pid)
        {
            bool found = false;
            EnumWindows((h, _) =>
            {
                if (!IsWindowVisible(h)) return true;
                GetWindowThreadProcessId(h, out uint owner);
                if (owner != (uint)pid) return true;
                found = true;
                return false;
            }, IntPtr.Zero);
            return found;
        }

        private delegate bool EnumProc(IntPtr hwnd, IntPtr param);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumProc proc, IntPtr param);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hwnd);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    }

    public partial class App : Application
    {
        private const string AppMutex = "Watted_SingleInstance_7F3A";
        private Mutex? _single;

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            var args = SetupArgs.Parse(e.Args);
            if (args.Lang != null) S.Lang = args.Lang;
            Theme.Apply(Resources);
            KeyFocus.Init();

            // jeden instalator naraz
            _single = new Mutex(true, @"Global\Watted_Setup_Running", out bool first);
            if (!first)
            {
                if (args.Mode == UiMode.Full) MessageBox.Show(S.T("AlreadyRunning"), "Watted", MessageBoxButton.OK, MessageBoxImage.Information);
                Shutdown(3);
                return;
            }

            if (!OsSupported())
            {
                if (args.Mode != UiMode.VerySilent) MessageBox.Show(S.T("NeedsOs"), "Watted", MessageBoxButton.OK, MessageBoxImage.Error);
                Shutdown(4);
                return;
            }

            Payload payload;
            try
            {
                var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("payload.bin");
                if (stream == null) throw new InvalidDataException("no payload");
                payload = Payload.Open(stream);
            }
            catch
            {
                if (args.Mode != UiMode.VerySilent) MessageBox.Show(S.T("NoPayload"), "Watted", MessageBoxButton.OK, MessageBoxImage.Error);
                Shutdown(5);
                return;
            }

            var log = new SetupLog(Path.Combine(Path.GetTempPath(), "Watted-Setup.log"));
            log.Write($"Setup {payload.Version}, args: {string.Join(" ", e.Args)}");
            var ctx = new SetupContext(payload, args, WindowsOps.FindExisting(), new WindowsOps(), log);

            if (args.Mode == UiMode.Full)
            {
                var w = new MainWindow(ctx);
                w.Closed += (_, __) => Shutdown(w.ExitCode);
                w.Show();
                return;
            }

            // aktualizacja z Watted: poczekaj, aż program się zamknie (do 15 s)
            if (args.Relaunch) WaitForAppExit(TimeSpan.FromSeconds(15));
            var plan = SilentPlan(ctx);
            if (args.Mode == UiMode.Silent)
            {
                var sw = new SilentWindow();
                sw.Show();
                var progress = new Progress<InstallProgress>(p => sw.SetProgress(p.Fraction));
                ctx.RunAsync(plan, progress, CancellationToken.None, r => Finish(ctx, plan, r, sw));
            }
            else
            {
                var progress = new Progress<InstallProgress>(_ => { });
                ctx.RunAsync(plan, progress, CancellationToken.None, r => Finish(ctx, plan, r, null));
            }
        }

        private void Finish(SetupContext ctx, InstallPlan plan, InstallResult r, Window? w)
        {
            if (r.Ok && ctx.Args.Relaunch) SetupContext.Launch(plan.TargetDir);
            if (!r.Ok && ctx.Args.Mode == UiMode.Silent)
                MessageBox.Show(S.T(r.ErrorKey ?? "ErrGeneric") + "\n\n" + S.F("ErrDetail", r.ErrorDetail ?? "?"), "Watted", MessageBoxButton.OK, MessageBoxImage.Error);
            w?.Close();
            Shutdown(r.Ok ? 0 : r.Cancelled ? 2 : 1);
        }

        /// <summary>Plan bez pytań: folder i części jak dotąd (albo z wiersza poleceń).</summary>
        private static InstallPlan SilentPlan(SetupContext ctx)
        {
            var ex = ctx.Existing != null && ctx.Existing.HasExe ? ctx.Existing : null;
            var sel = ctx.Args.Components != null
                ? Catalog.Normalize(ctx.Args.Components.Concat(new[] { Catalog.Core }), ctx.PawnPresent)
                : ExistingInstall.DefaultSelection(ex, ctx.PawnPresent, silent: true);
            string dir = ctx.Args.Dir ?? ex?.Dir ?? SetupContext.DefaultDir;
            return new InstallPlan
            {
                TargetDir = Path.GetFullPath(dir),
                Components = sel,
                DesktopIcon = ctx.Args.DesktopIcon ?? (ex == null || WindowsOps.DesktopShortcutExists()),
                Autostart = ctx.Args.Autostart,
                IsUpgrade = ex != null,
                PreviousVersion = ex?.Version,
                PreviousDir = ex?.Dir,
            };
        }

        private static void WaitForAppExit(TimeSpan max)
        {
            var until = DateTime.UtcNow + max;
            while (DateTime.UtcNow < until)
            {
                try
                {
                    using (Mutex.OpenExisting(AppMutex)) { }
                }
                catch (WaitHandleCannotBeOpenedException) { return; }
                catch { return; }
                Thread.Sleep(300);
            }
        }

        /// <summary>64-bitowy Windows 10 1809 (kompilacja 17763) albo nowszy - tego wymaga .NET 8 w Watted.</summary>
        private static bool OsSupported()
        {
            if (!Environment.Is64BitOperatingSystem) return false;
            try
            {
                using (var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                    return key?.GetValue("CurrentBuildNumber") is string b && int.TryParse(b, out int build) && build >= 17763;
            }
            catch { return true; }
        }

        protected override void OnExit(ExitEventArgs e)
        {
            try { _single?.ReleaseMutex(); } catch { }
            base.OnExit(e);
        }
    }
}
