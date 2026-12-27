using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace Watted.Setup.Engine
{
    /// <summary>Operacje na systemie (rejestr, skróty, procesy) - osobno, żeby resztę dało się przetestować.</summary>
    public interface ISystemOps
    {
        bool IsPawnIoInstalled();
        /// <summary>Zamyka Watted uruchomiony z tego pliku (Menedżer ponownego uruchamiania, jak przy aktualizacjach Windows).</summary>
        void CloseRunning(string exePath, SetupLog log);
        /// <summary>Uruchamia program i czeka; zwraca kod wyjścia albo -1 po przekroczeniu czasu.</summary>
        int Run(string exe, string args, int timeoutMs);
        void WriteUninstallEntry(string dir, string version, long sizeBytes, IEnumerable<string> components);
        /// <summary>Tworzy albo usuwa skrót Watted w menu Start / na pulpicie.</summary>
        void Shortcut(bool desktop, string? target);
        long FreeSpace(string dir);
    }

    public enum InstallStep { Close, Files, Driver, Register, Done }

    public sealed class InstallProgress
    {
        public InstallProgress(InstallStep step, double fraction, string detail, bool canCancel)
        {
            Step = step;
            Fraction = fraction;
            Detail = detail;
            CanCancel = canCancel;
        }

        public InstallStep Step { get; }
        /// <summary>Postęp całości 0..1.</summary>
        public double Fraction { get; }
        public string Detail { get; }
        /// <summary>Można jeszcze przerwać (przed podmianą plików).</summary>
        public bool CanCancel { get; }
    }

    public sealed class InstallResult
    {
        public bool Ok { get; set; }
        public bool Cancelled { get; set; }
        /// <summary>Klucz tekstu błędu (Strings) albo null.</summary>
        public string? ErrorKey { get; set; }
        public string? ErrorDetail { get; set; }
        /// <summary>Instalacja się udała, ale sterownik nie (kod wyjścia).</summary>
        public int? DriverFailed { get; set; }
        /// <summary>Sterownik jest zainstalowany, ale zacznie działać po ponownym uruchomieniu komputera.</summary>
        public bool DriverNeedsRestart { get; set; }
    }

    /// <summary>Błąd z kluczem tekstu dla użytkownika.</summary>
    public sealed class SetupException : Exception
    {
        public SetupException(string key, string detail, Exception? inner = null) : base(detail, inner) => Key = key;
        public string Key { get; }
    }

    /// <summary>
    /// Instalacja: pliki są najpierw wypakowane obok (folder .watted-setup), sprawdzone sumą SHA-256,
    /// a dopiero potem podmieniane. Gdy podmiana się nie uda, wszystko wraca do stanu sprzed instalacji -
    /// przerwana aktualizacja nie zostawia popsutego Watted.
    /// </summary>
    public sealed class Installer
    {
        public const string ExeName = "Watted.exe";
        private const int RestartNeeded = 3010;
        public const string StagingName = ".watted-setup";
        // udziały w pasku postępu
        private const double WClose = 0.03, WFiles = 0.82, WCommit = 0.05, WDriver = 0.06;

        private readonly Payload _payload;
        private readonly InstallPlan _plan;
        private readonly ISystemOps _sys;
        private readonly SetupLog _log;
        private IProgress<InstallProgress>? _progress;
        private bool _committing;

        public Installer(Payload payload, InstallPlan plan, ISystemOps sys, SetupLog log)
        {
            _payload = payload;
            _plan = plan;
            _sys = sys;
            _log = log;
        }

        /// <summary>Pliki, które trafią do folderu programu (rdzeń i wybrane moduły).</summary>
        public List<PayloadEntry> AppFiles() =>
            _payload.Entries.Where(e => e.Component == Catalog.Core || (Catalog.Modules.Contains(e.Component) && _plan.Has(e.Component))).ToList();

        /// <summary>Miejsce potrzebne na dysku (pliki + chwilowa kopia zapasowa nie jest potrzebna - to przeniesienia).</summary>
        public long RequiredBytes() => AppFiles().Sum(e => e.Size) + (_plan.Has(Catalog.PawnIo) ? _payload.SizeOf(Catalog.PawnIo) : 0);

        public InstallResult Run(IProgress<InstallProgress>? progress, CancellationToken ct)
        {
            _progress = progress;
            var result = new InstallResult();
            string target = _plan.TargetDir;
            string staging = Path.Combine(target, StagingName);
            bool createdTarget = !Directory.Exists(target);
            string? tempDir = null;
            _log.Write($"Install {_payload.Version} -> {target} [{string.Join(",", _plan.Components.OrderBy(x => x))}] upgrade={_plan.IsUpgrade} from={_plan.PreviousVersion}");
            try
            {
                // 1. Watted (i proces testu grafiki) musi być zamknięty
                Report(InstallStep.Close, 0, "");
                _sys.CloseRunning(Path.Combine(target, ExeName), _log);
                if (_plan.PreviousDir != null && !SameDir(_plan.PreviousDir, target))
                    _sys.CloseRunning(Path.Combine(_plan.PreviousDir, ExeName), _log);
                Report(InstallStep.Close, WClose, "");

                // 2. wypakowanie obok
                Directory.CreateDirectory(target);
                long free = _sys.FreeSpace(target);
                long need = RequiredBytes() + (16 << 20);
                if (free >= 0 && free < need)
                    throw new SetupException("ErrSpace", $"free {free}, need {need}");
                if (Directory.Exists(staging)) TryDelete(staging);
                var newDir = Path.Combine(staging, "new");
                Directory.CreateDirectory(newDir);
                TryHide(staging);

                var files = AppFiles();
                long total = files.Sum(f => f.Size) + (_plan.Has(Catalog.PawnIo) ? _payload.SizeOf(Catalog.PawnIo) : 0);
                long done = 0;
                foreach (var e in files)
                {
                    ct.ThrowIfCancellationRequested();
                    string dest = Path.Combine(newDir, Rel(e.Path));
                    Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                    using (var fs = new FileStream(dest, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16))
                        _payload.Extract(e, fs, n => { done += n; ReportFiles(done, total, e.Path); }, ct);
                }
                if (_plan.Has(Catalog.PawnIo))
                {
                    tempDir = Path.Combine(Path.GetTempPath(), "Watted-Setup-" + Guid.NewGuid().ToString("N").Substring(0, 8));
                    Directory.CreateDirectory(tempDir);
                    foreach (var e in _payload.Of(Catalog.PawnIo))
                        using (var fs = new FileStream(Path.Combine(tempDir, Path.GetFileName(e.Path)), FileMode.Create, FileAccess.Write))
                            _payload.Extract(e, fs, n => { done += n; ReportFiles(done, total, e.Path); }, ct);
                }
                ct.ThrowIfCancellationRequested();

                // 3. podmiana (od tej chwili bez przerywania)
                _committing = true;
                Commit(target, staging, files);
                Report(InstallStep.Files, WClose + WFiles + WCommit, "");

                // 4. sterownik PawnIO (tylko gdy go nie ma - nie instalujemy drugi raz)
                if (_plan.Has(Catalog.PawnIo) && tempDir != null && !_sys.IsPawnIoInstalled())
                {
                    Report(InstallStep.Driver, WClose + WFiles + WCommit, "PawnIO");
                    string setup = Directory.GetFiles(tempDir, "*.exe").FirstOrDefault() ?? "";
                    int code = setup.Length > 0 ? _sys.Run(setup, "-install -silent", 180_000) : -2;
                    _log.Write("PawnIO setup exit code " + code);
                    // 3010 = zainstalowany, potrzebne ponowne uruchomienie (np. zaraz po odinstalowaniu poprzedniego)
                    if ((code != 0 && code != RestartNeeded) || !_sys.IsPawnIoInstalled()) result.DriverFailed = code;
                    else result.DriverNeedsRestart = code == RestartNeeded;
                }

                // 5. rejestracja: "Aplikacje", menu Start, pulpit, autostart
                Report(InstallStep.Register, WClose + WFiles + WCommit + WDriver, "");
                long size = Directory.EnumerateFiles(target, "*", SearchOption.AllDirectories)
                    .Where(f => f.IndexOf(StagingName, StringComparison.OrdinalIgnoreCase) < 0)
                    .Sum(f => { try { return new FileInfo(f).Length; } catch { return 0L; } });
                var installed = new List<string> { Catalog.Core };
                installed.AddRange(Catalog.Modules.Where(_plan.Has));
                if (_sys.IsPawnIoInstalled()) installed.Add(Catalog.PawnIo);
                _sys.WriteUninstallEntry(target, _payload.Version, size, installed);
                string exe = Path.Combine(target, ExeName);
                _sys.Shortcut(false, exe);
                _sys.Shortcut(true, _plan.DesktopIcon ? exe : null);
                if (_plan.Autostart is bool auto)
                {
                    int code = _sys.Run(exe, auto ? "--register-autostart" : "--unregister-autostart", 30_000);
                    _log.Write($"Autostart {auto}: {code}");
                }
                if (_plan.PreviousDir != null && !SameDir(_plan.PreviousDir, target)) RemoveOldCopy(_plan.PreviousDir);

                Report(InstallStep.Done, 1, "");
                result.Ok = true;
                _log.Write("Install OK" + (result.DriverFailed is int d ? $" (PawnIO failed: {d})" : ""));
            }
            catch (OperationCanceledException)
            {
                _log.Write("Cancelled");
                result.Cancelled = true;
                if (createdTarget) TryDelete(target);
            }
            catch (SetupException ex)
            {
                _log.Write($"Error {ex.Key}: {ex.Message} {ex.InnerException}");
                result.ErrorKey = ex.Key;
                result.ErrorDetail = ex.InnerException?.Message ?? ex.Message;
                if (createdTarget && !File.Exists(Path.Combine(target, ExeName))) TryDelete(target);
            }
            catch (Exception ex)
            {
                _log.Write("Error: " + ex);
                result.ErrorKey = ex is InvalidDataException ? "ErrCorrupt" : ex is UnauthorizedAccessException ? "ErrAccess" : "ErrGeneric";
                result.ErrorDetail = ex.Message;
                if (createdTarget && !File.Exists(Path.Combine(target, ExeName))) TryDelete(target);
            }
            finally
            {
                TryDelete(staging);
                if (tempDir != null) TryDelete(tempDir);
            }
            return result;
        }

        // ------------------------------------------------------------------ podmiana z wycofaniem

        private void Commit(string target, string staging, List<PayloadEntry> files)
        {
            string newDir = Path.Combine(staging, "new"), oldDir = Path.Combine(staging, "old");
            // dziennik: (plik docelowy, kopia starego albo null)
            var journal = new List<(string Dest, string? Backup)>();
            try
            {
                int i = 0;
                foreach (var e in files)
                {
                    string dest = Path.Combine(target, Rel(e.Path)), src = Path.Combine(newDir, Rel(e.Path));
                    string? backup = null;
                    if (File.Exists(dest))
                    {
                        backup = Path.Combine(oldDir, Rel(e.Path));
                        Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
                        Move(dest, backup);
                    }
                    journal.Add((dest, backup));
                    Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                    Move(src, dest);
                    Report(InstallStep.Files, WClose + WFiles + WCommit * (++i) / Math.Max(1, files.Count), e.Path);
                }
                // moduły odznaczone w instalatorze znikają (też te pobrane wcześniej w Watted)
                foreach (var id in Catalog.Modules.Where(id => !_plan.Has(id)))
                {
                    string dest = Path.Combine(target, "modules", Catalog.ModuleFile(id));
                    if (!File.Exists(dest)) continue;
                    string backup = Path.Combine(oldDir, "modules", Catalog.ModuleFile(id));
                    Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
                    Move(dest, backup);
                    journal.Add((dest, backup));
                    _log.Write("Removed module " + id);
                }
            }
            catch (Exception ex)
            {
                _log.Write("Commit failed, rolling back: " + ex.Message);
                for (int j = journal.Count - 1; j >= 0; j--)
                {
                    var (dest, backup) = journal[j];
                    try
                    {
                        if (File.Exists(dest) && backup != null && File.Exists(backup)) File.Delete(dest);
                        else if (File.Exists(dest) && backup == null) File.Delete(dest);
                        if (backup != null && File.Exists(backup)) File.Move(backup, dest);
                    }
                    catch (Exception rex) { _log.Write("Rollback " + dest + ": " + rex.Message); }
                }
                throw new SetupException(ex is UnauthorizedAccessException ? "ErrAccess" : "ErrInUse", ex.Message, ex);
            }

            // po udanej podmianie: zaplanowane usunięcia z Watted, niedokończone pobrania, deinstalator Inno Setup
            var modules = Path.Combine(target, "modules");
            if (Directory.Exists(modules))
            {
                TryDeleteFile(Path.Combine(modules, "remove.txt"));
                foreach (var f in SafeFiles(modules, "*.download")) TryDeleteFile(f);
                if (!Directory.EnumerateFileSystemEntries(modules).Any()) TryDelete(modules);
            }
            foreach (var pat in new[] { "unins*.exe", "unins*.dat", "unins*.msg" })
                foreach (var f in SafeFiles(target, pat)) TryDeleteFile(f);
        }

        /// <summary>Instalacja przeniesiona do innego folderu: stara kopia znika (bez dwóch Watted na dysku).</summary>
        private void RemoveOldCopy(string dir)
        {
            if (!File.Exists(Path.Combine(dir, ExeName))) return;
            _log.Write("Removing old copy in " + dir);
            foreach (var pat in OwnFiles)
                foreach (var f in SafeFiles(dir, pat)) TryDeleteFile(f);
            TryDelete(Path.Combine(dir, "modules"));
            try { if (!Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir); } catch { }
        }

        /// <summary>Pliki należące do Watted w folderze programu (deinstalator w Watted używa tej samej listy).</summary>
        public static readonly string[] OwnFiles =
        {
            "Watted.exe", "Watted.Shelf.exe", "Watted.pdb", "*_cor3.dll", "*MonoPosixHelper.dll", "LICENSE.txt", "THIRD-PARTY-NOTICES.md",
            "unins*.exe", "unins*.dat", "unins*.msg",
        };

        private static void Move(string from, string to)
        {
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    if (File.Exists(to)) File.Delete(to);
                    File.Move(from, to);
                    return;
                }
                catch (IOException) when (attempt < 8)
                {
                    // antywirus albo indeksowanie trzyma plik chwilę po zapisie
                    Thread.Sleep(250 + attempt * 150);
                }
                catch (UnauthorizedAccessException) when (attempt < 4)
                {
                    try { File.SetAttributes(from, FileAttributes.Normal); if (File.Exists(to)) File.SetAttributes(to, FileAttributes.Normal); } catch { }
                    Thread.Sleep(300);
                }
            }
        }

        // ------------------------------------------------------------------ pomocnicze

        private void Report(InstallStep step, double fraction, string detail) =>
            _progress?.Report(new InstallProgress(step, Math.Max(0, Math.Min(1, fraction)), detail, !_committing));

        private long _lastReportTicks;

        private void ReportFiles(long done, long total, string file)
        {
            long now = DateTime.UtcNow.Ticks;
            if (now - _lastReportTicks < TimeSpan.TicksPerMillisecond * 40 && done < total) return;
            _lastReportTicks = now;
            Report(InstallStep.Files, WClose + WFiles * (total == 0 ? 1 : (double)done / total), file);
        }

        /// <summary>Ścieżka z paczki ("modules\x.dll") w zapisie systemu (w Windows bez zmian).</summary>
        private static string Rel(string p) => p.Replace('\\', Path.DirectorySeparatorChar);

        public static bool SameDir(string a, string b)
        {
            try
            {
                return string.Equals(Path.GetFullPath(a).TrimEnd('\\', '/'), Path.GetFullPath(b).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        private static IEnumerable<string> SafeFiles(string dir, string pattern)
        {
            try { return Directory.GetFiles(dir, pattern, SearchOption.TopDirectoryOnly); }
            catch { return new string[0]; }
        }

        private static void TryDeleteFile(string f)
        {
            try { if (File.Exists(f)) { File.SetAttributes(f, FileAttributes.Normal); File.Delete(f); } } catch { }
        }

        private static void TryDelete(string dir)
        {
            for (int attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    if (!Directory.Exists(dir)) return;
                    foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
                        try { File.SetAttributes(f, FileAttributes.Normal); } catch { }
                    Directory.Delete(dir, true);
                    return;
                }
                catch { Thread.Sleep(200); }
            }
        }

        private static void TryHide(string dir)
        {
            try { new DirectoryInfo(dir).Attributes |= FileAttributes.Hidden; } catch { }
        }
    }

    // ------------------------------------------------------------------ stan przed instalacją

    /// <summary>Poprzednia instalacja Watted (z rejestru) i to, co jest w jej folderze.</summary>
    public sealed class ExistingInstall
    {
        public string Dir { get; set; } = "";
        public string? Version { get; set; }
        /// <summary>Części zapisane przy poprzedniej instalacji (null, gdy nieznane - np. Watted 3.4).</summary>
        public HashSet<string>? Components { get; set; }

        public bool HasExe => File.Exists(Path.Combine(Dir, Installer.ExeName));

        /// <summary>
        /// Moduły, które są teraz w folderze (bez zaplanowanych do usunięcia w Watted).
        /// null - brak folderu modules (Watted 3.4 i starsze).
        /// </summary>
        public static HashSet<string>? ModulesIn(string dir)
        {
            string folder = Path.Combine(dir, "modules");
            if (!Directory.Exists(folder)) return null;
            var pending = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                string list = Path.Combine(folder, "remove.txt");
                if (File.Exists(list))
                    foreach (var l in File.ReadAllLines(list)) if (l.Trim().Length > 0) pending.Add(l.Trim());
            }
            catch { }
            var set = new HashSet<string>();
            foreach (var id in Catalog.Modules)
            {
                string file = Catalog.ModuleFile(id);
                if (File.Exists(Path.Combine(folder, file)) && !pending.Contains(file)) set.Add(id);
            }
            return set;
        }

        /// <summary>
        /// Domyślny wybór. Nowa instalacja: wszystko. Aktualizacja: moduły jak teraz w folderze
        /// (pobrane w Watted też), sterownik jak poprzednio. Tryb cichy nie dobiera zależności -
        /// nie instaluje sterownika, którego ktoś wcześniej nie chciał.
        /// </summary>
        public static HashSet<string> DefaultSelection(ExistingInstall? existing, Func<string, bool> present, bool silent, List<AutoChange>? changes = null)
        {
            var sel = new HashSet<string> { Catalog.Core };
            if (existing == null || !existing.HasExe)
            {
                foreach (var id in Catalog.Modules) sel.Add(id);
                sel.Add(Catalog.PawnIo);
                return Catalog.Normalize(sel, present, changes);
            }
            // moduły: jak teraz w folderze; bez folderu modules - według zapisanego wyboru (instalacja bez modułów),
            // a gdy nic nie wiadomo (Watted 3.4 i starsze) - wszystkie, jak przy nowej instalacji
            var modules = ModulesIn(existing.Dir)
                ?? (existing.Components != null ? new HashSet<string>(existing.Components.Where(c => Catalog.Modules.Contains(c))) : new HashSet<string>(Catalog.Modules));
            foreach (var id in modules) sel.Add(id);
            if (existing.Components == null || existing.Components.Contains(Catalog.PawnIo)) sel.Add(Catalog.PawnIo);
            if (silent)
            {
                foreach (var c in Catalog.All)
                    if (Catalog.IsSystemPart(c.Id) && present(c.Id)) sel.Remove(c.Id);
                return sel;
            }
            return Catalog.Normalize(sel, present, changes);
        }
    }

    // ------------------------------------------------------------------ dziennik

    public sealed class SetupLog
    {
        private readonly object _gate = new object();
        public string? FilePath { get; }

        public SetupLog(string? path)
        {
            FilePath = path;
            if (path == null) return;
            try { File.WriteAllText(path, $"Watted Setup {DateTime.Now:yyyy-MM-dd HH:mm:ss}{Environment.NewLine}"); } catch { }
        }

        public void Write(string line)
        {
            if (FilePath == null) return;
            lock (_gate)
            {
                try { File.AppendAllText(FilePath, $"{DateTime.Now:HH:mm:ss.fff}  {line}{Environment.NewLine}"); } catch { }
            }
        }
    }
}
