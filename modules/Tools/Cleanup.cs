using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Watted.Core;
using Watted.UI;

namespace Watted.Module.Tools
{
    /// <summary>Plik do usunięcia (podgląd).</summary>
    public sealed record CleanFile(string Path, long Size)
    {
        public string SizeText => ToolFmt.Size(Size);
        public string Name => System.IO.Path.GetFileName(Path);
        public string Folder => System.IO.Path.GetDirectoryName(Path) ?? "";
    }

    /// <summary>Kategoria sprzątania: co to jest, ile zajmuje, podgląd największych plików.</summary>
    public sealed class CleanCategoryVM : ObservableObject
    {
        internal CleanCategoryVM(string id, string icon, Func<IEnumerable<CleanRoot>> roots, bool recommended, string? processes = null)
        {
            Id = id;
            Icon = icon;
            Roots = roots;
            IsOn = recommended;
            BlockingProcesses = processes?.Split(',', StringSplitOptions.RemoveEmptyEntries) ?? Array.Empty<string>();
        }

        public string Id { get; }
        public string Icon { get; }
        internal Func<IEnumerable<CleanRoot>> Roots { get; }
        /// <summary>Procesy, które trzymają te pliki (np. przeglądarka) - przy działającym procesie kategoria jest pomijana.</summary>
        internal string[] BlockingProcesses { get; }
        internal List<CleanFile> Files { get; } = new();
        public bool IsRecycleBin => Id == "recycle";

        private string _title = "", _desc = "", _sizeText = "", _status = "";
        private bool _on, _scanned, _showFiles;
        private long _size;
        private int _count;
        public string Title { get => _title; set => Set(ref _title, value); }
        public string Description { get => _desc; set => Set(ref _desc, value); }
        public bool IsOn { get => _on; set => Set(ref _on, value); }
        public long Size { get => _size; internal set { if (Set(ref _size, value)) Raise(nameof(HasSize)); } }
        public bool HasSize => _size > 0;
        public int Count { get => _count; internal set => Set(ref _count, value); }
        public string SizeText { get => _sizeText; internal set => Set(ref _sizeText, value); }
        public bool Scanned { get => _scanned; internal set => Set(ref _scanned, value); }
        /// <summary>Uwaga, np. "zamknij przeglądarkę".</summary>
        public string Status { get => _status; internal set { if (Set(ref _status, value)) Raise(nameof(HasStatus)); } }
        public bool HasStatus => _status.Length > 0;
        public bool ShowFiles { get => _showFiles; set => Set(ref _showFiles, value); }
        public bool CanPreview => Files.Count > 0;
        public ObservableCollection<CleanFile> Preview { get; } = new();

        internal void RaisePreview() => Raise(nameof(CanPreview));
    }

    /// <summary>Folder do sprzątania i warunek wieku plików (pliki świeższe mogą być w użyciu).</summary>
    internal sealed record CleanRoot(string Path, string Pattern = "*", bool Recurse = true, double MinAgeHours = 0);

    /// <summary>
    /// Sprzątanie z podglądem: najpierw analiza (ile miejsca i jakie pliki), potem usuwanie zaznaczonych kategorii.
    /// Tylko znane foldery z plikami tymczasowymi; pliki w użyciu są pomijane; skróty folderów (dowiązania)
    /// nigdy nie są przechodzone - nic spoza tych folderów nie zostanie usunięte.
    /// </summary>
    public sealed class CleanupVM : ObservableObject
    {
        private readonly ToolsVM _owner;
        private CancellationTokenSource? _cts;
        // pliki zmienione po skanowaniu (np. okno otwarte od godzin) nie są usuwane - mogą być w użyciu
        private DateTime _scanStartUtc = DateTime.MinValue;

        public CleanupVM(ToolsVM owner)
        {
            _owner = owner;
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            string progData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            string temp = Path.GetTempPath();

            IEnumerable<CleanRoot> Profiles(string userData, params string[] subs)
            {
                if (!Directory.Exists(userData)) yield break;
                IEnumerable<string> dirs;
                try { dirs = Directory.EnumerateDirectories(userData).ToList(); }
                catch { yield break; }
                foreach (var d in dirs)
                {
                    string name = Path.GetFileName(d);
                    if (name != "Default" && !name.StartsWith("Profile ", StringComparison.OrdinalIgnoreCase)) continue;
                    foreach (var s in subs) yield return new CleanRoot(Path.Combine(d, s));
                }
            }

            Categories = new ObservableCollection<CleanCategoryVM>
            {
                new("temp", "IcoArchive", () => new[] { new CleanRoot(temp, MinAgeHours: 24) }, true),
                new("wintemp", "IcoArchive", () => new[] { new CleanRoot(Path.Combine(win, "Temp"), MinAgeHours: 24) }, true),
                new("thumbs", "IcoLayers", () => new[]
                {
                    new CleanRoot(Path.Combine(local, @"Microsoft\Windows\Explorer"), "thumbcache_*.db", false),
                    new CleanRoot(Path.Combine(local, @"Microsoft\Windows\Explorer"), "iconcache_*.db", false),
                }, false),
                new("updates", "IcoDownload", () => new[] { new CleanRoot(Path.Combine(win, @"SoftwareDistribution\Download"), MinAgeHours: 24) }, true),
                new("delivery", "IcoDownload", () => new[]
                {
                    new CleanRoot(Path.Combine(win, @"ServiceProfiles\NetworkService\AppData\Local\Microsoft\Windows\DeliveryOptimization\Cache")),
                }, true),
                new("errors", "IcoAlert", () => new[]
                {
                    new CleanRoot(Path.Combine(progData, @"Microsoft\Windows\WER\ReportArchive")),
                    new CleanRoot(Path.Combine(progData, @"Microsoft\Windows\WER\ReportQueue")),
                    new CleanRoot(Path.Combine(local, @"Microsoft\Windows\WER")),
                    new CleanRoot(Path.Combine(local, "CrashDumps")),
                }, true),
                new("dumps", "IcoAlert", () => new[]
                {
                    new CleanRoot(Path.Combine(win, "Minidump"), "*.dmp"),
                    new CleanRoot(win, "MEMORY.DMP", false),
                    new CleanRoot(Path.Combine(win, "LiveKernelReports"), "*.dmp"),
                }, true),
                new("shaders", "IcoGpu", () => new[]
                {
                    new CleanRoot(Path.Combine(local, "D3DSCache")),
                    new CleanRoot(Path.Combine(local, @"NVIDIA\DXCache")),
                    new CleanRoot(Path.Combine(local, @"NVIDIA\GLCache")),
                    new CleanRoot(Path.Combine(local, @"AMD\DxCache")),
                    new CleanRoot(Path.Combine(local, @"AMD\DxcCache")),
                    new CleanRoot(Path.Combine(local, @"AMD\VkCache")),
                    new CleanRoot(Path.Combine(local, @"Intel\ShaderCache")),
                }, false),
                new("chrome", "IcoGlobe", () => Profiles(Path.Combine(local, @"Google\Chrome\User Data"), @"Cache\Cache_Data", "Code Cache", "GPUCache"), true, "chrome"),
                new("edge", "IcoGlobe", () => Profiles(Path.Combine(local, @"Microsoft\Edge\User Data"), @"Cache\Cache_Data", "Code Cache", "GPUCache"), true, "msedge"),
                new("firefox", "IcoGlobe", () => FirefoxCaches(local), true, "firefox"),
                new("recycle", "IcoTrash", () => Array.Empty<CleanRoot>(), false),
            };
            ScanCommand = new RelayCommand(() => _ = Scan(), () => !IsBusy);
            CleanCommand = new RelayCommand(() => _ = Clean(), () => !IsBusy && Categories.Any(c => c.IsOn && c.HasSize));
            CancelCommand = new RelayCommand(() => _cts?.Cancel(), () => IsBusy);
            PrimaryCommand = new RelayCommand(() => { if (Scanned) _ = Clean(); else _ = Scan(); }, () => !IsBusy && (!Scanned || CleanCommand.CanExecute(null)));
            foreach (var c in Categories) c.PropertyChanged += (_, e) => { if (e.PropertyName is nameof(CleanCategoryVM.IsOn)) RaiseTotals(); };
            Relocalize();
        }

        private static IEnumerable<CleanRoot> FirefoxCaches(string local)
        {
            string profiles = Path.Combine(local, @"Mozilla\Firefox\Profiles");
            if (!Directory.Exists(profiles)) yield break;
            List<string> dirs;
            try { dirs = Directory.EnumerateDirectories(profiles).ToList(); }
            catch { yield break; }
            foreach (var d in dirs) yield return new CleanRoot(Path.Combine(d, "cache2"));
        }

        public ObservableCollection<CleanCategoryVM> Categories { get; }
        public RelayCommand ScanCommand { get; }
        public RelayCommand CleanCommand { get; }
        public RelayCommand CancelCommand { get; }
        /// <summary>Jeden główny przycisk: przed analizą "Analizuj", po niej "Wyczyść".</summary>
        public RelayCommand PrimaryCommand { get; }
        public string PrimaryText => Loc.T(Scanned ? "ClClean" : "ClScan");
        public string PrimaryIcon => Scanned ? "IcoTrash" : "IcoGauge";
        public bool ShowRescan => Scanned && !IsBusy;
        /// <summary>Duży napis: zachęta, postęp albo ile można usunąć.</summary>
        public string HeadText => IsBusy ? Status
            : Scanned ? Loc.F("ClHeadFound", ToolFmt.Size(Categories.Where(c => c.IsOn).Sum(c => c.Size)))
            : Loc.T("ClHeadIdle");
        public bool ShowSub => !IsBusy && HasStatus;

        private void RaiseHead()
        {
            Raise(nameof(HeadText));
            Raise(nameof(ShowSub));
            Raise(nameof(ShowRescan));
            Raise(nameof(PrimaryText));
            Raise(nameof(PrimaryIcon));
            PrimaryCommand.Refresh();
        }

        private bool _busy, _scanned;
        private string _status = "", _totalText = "";
        public bool IsBusy
        {
            get => _busy;
            private set
            {
                if (!Set(ref _busy, value)) return;
                Raise(nameof(IsIdle));
                ScanCommand.Refresh();
                CleanCommand.Refresh();
                CancelCommand.Refresh();
                _owner.RunningChanged();
                RaiseHead();
            }
        }
        public bool IsIdle => !_busy;
        public bool Scanned { get => _scanned; private set { if (Set(ref _scanned, value)) RaiseHead(); } }
        public string Status { get => _status; private set { if (Set(ref _status, value)) { Raise(nameof(HasStatus)); RaiseHead(); } } }
        public bool HasStatus => _status.Length > 0;
        public string TotalText { get => _totalText; private set => Set(ref _totalText, value); }

        private void RaiseTotals()
        {
            long sel = Categories.Where(c => c.IsOn).Sum(c => c.Size);
            TotalText = Scanned ? Loc.F("ClSelected", ToolFmt.Size(sel)) : "";
            CleanCommand.Refresh();
            RaiseHead();
        }

        // ------------------------------------------------------------------ analiza

        public async Task Scan()
        {
            if (IsBusy) return;
            _scanStartUtc = DateTime.UtcNow;
            _cts = new CancellationTokenSource();
            var ct = _cts.Token;
            IsBusy = true;
            Status = Loc.T("ClScanning");
            try
            {
                foreach (var c in Categories)
                {
                    ct.ThrowIfCancellationRequested();
                    c.Status = "";
                    if (c.IsRecycleBin)
                    {
                        var (size, count) = await Task.Run(RecycleBin.Query, ct);
                        c.Files.Clear();
                        c.Size = size;
                        c.Count = (int)Math.Min(count, int.MaxValue);
                    }
                    else
                    {
                        var running = c.BlockingProcesses.Where(IsRunning).ToList();
                        var files = await Task.Run(() => Collect(c.Roots(), ct), ct);
                        c.Files.Clear();
                        c.Files.AddRange(files);
                        c.Size = files.Sum(f => f.Size);
                        c.Count = files.Count;
                        if (running.Count > 0) c.Status = Loc.T("ClCloseBrowser");
                    }
                    c.SizeText = c.Size > 0 ? ToolFmt.Size(c.Size) : Loc.T("ClEmpty");
                    c.Scanned = true;
                    c.Preview.Clear();
                    foreach (var f in c.Files.OrderByDescending(f => f.Size).Take(60)) c.Preview.Add(f);
                    c.RaisePreview();
                }
                Scanned = true;
                long total = Categories.Sum(c => c.Size);
                Status = Loc.F("ClFound", ToolFmt.Size(total));
            }
            catch (OperationCanceledException) { Status = Loc.T("ClCancelled"); }
            catch (Exception ex)
            {
                Log.Write("Cleanup scan", ex);
                Status = Loc.F("ClError", ex.Message);
            }
            finally
            {
                IsBusy = false;
                RaiseTotals();
            }
        }

        private static readonly EnumerationOptions Recursive = new()
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Device,
            ReturnSpecialDirectories = false,
        };

        private static readonly EnumerationOptions Flat = new()
        {
            RecurseSubdirectories = false,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Device,
        };

        private static List<CleanFile> Collect(IEnumerable<CleanRoot> roots, CancellationToken ct)
        {
            var list = new List<CleanFile>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var r in roots)
            {
                if (!SafeRoot(r.Path)) continue;
                DateTime limit = DateTime.UtcNow.AddHours(-r.MinAgeHours);
                try
                {
                    var dir = new DirectoryInfo(r.Path);
                    // folder będący dowiązaniem (junction) pomijamy w całości
                    if (!dir.Exists || (dir.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                    foreach (var f in dir.EnumerateFiles(r.Pattern, r.Recurse ? Recursive : Flat))
                    {
                        ct.ThrowIfCancellationRequested();
                        if (r.MinAgeHours > 0 && f.LastWriteTimeUtc > limit) continue;
                        if (seen.Add(f.FullName)) list.Add(new CleanFile(f.FullName, f.Length));
                    }
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { Log.Write($"Cleanup {r.Path}: {ex.Message}"); }
            }
            return list;
        }

        /// <summary>Ochrona: nigdy katalog główny dysku, Windows, Program Files ani folder profilu w całości.</summary>
        private static bool SafeRoot(string path)
        {
            try
            {
                string full = Path.GetFullPath(path).TrimEnd('\\');
                if (full.Length <= 3) return false;
                var forbidden = new[]
                {
                    Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                    Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                    Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                };
                // sam folder Windows jest dozwolony tylko dla pojedynczych plików (MEMORY.DMP, bez podfolderów)
                return forbidden.All(f => !string.Equals(f.TrimEnd('\\'), full, StringComparison.OrdinalIgnoreCase))
                       || string.Equals(full, Environment.GetFolderPath(Environment.SpecialFolder.Windows), StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        private static bool IsRunning(string name)
        {
            try
            {
                var p = Process.GetProcessesByName(name);
                bool any = p.Length > 0;
                foreach (var x in p) x.Dispose();
                return any;
            }
            catch { return false; }
        }

        // ------------------------------------------------------------------ usuwanie

        public async Task Clean()
        {
            if (IsBusy) return;
            var chosen = Categories.Where(c => c.IsOn && c.HasSize).ToList();
            if (chosen.Count == 0) return;
            _cts = new CancellationTokenSource();
            var ct = _cts.Token;
            IsBusy = true;
            long freed = 0;
            int skipped = 0;
            try
            {
                foreach (var c in chosen)
                {
                    ct.ThrowIfCancellationRequested();
                    Status = Loc.F("ClCleaning", c.Title);
                    if (c.IsRecycleBin)
                    {
                        long before = c.Size;
                        if (RecycleBin.Empty()) freed += before;
                    }
                    else
                    {
                        if (c.BlockingProcesses.Any(IsRunning))
                        {
                            c.Status = Loc.T("ClSkippedBrowser");
                            continue;
                        }
                        var files = c.Files.ToList();
                        // puste podfoldery sprzątamy tylko w folderach przeszukiwanych w całości (nie np. w C:\Windows dla MEMORY.DMP)
                        var roots = c.Roots().Where(r => r.Recurse && r.Pattern == "*" && SafeForFolders(r.Path)).ToList();
                        var since = _scanStartUtc;
                        var (f, s) = await Task.Run(() => DeleteFiles(files, roots, since, ct), ct);
                        freed += f;
                        skipped += s;
                    }
                }
                _owner.AddEvent(Loc.F("EvCleanup", ToolFmt.Size(freed)));
                Status = skipped > 0 ? Loc.F("ClDoneSkipped", ToolFmt.Size(freed), skipped) : Loc.F("ClDone", ToolFmt.Size(freed));
            }
            catch (OperationCanceledException) { Status = Loc.F("ClCancelledFreed", ToolFmt.Size(freed)); }
            catch (Exception ex)
            {
                Log.Write("Cleanup", ex);
                Status = Loc.F("ClError", ex.Message);
            }
            finally
            {
                IsBusy = false;
            }
            // nowy stan po sprzątaniu
            string msg = Status;
            await Scan();
            Status = msg;
        }

        private static bool SafeForFolders(string path)
        {
            try
            {
                string full = Path.GetFullPath(path).TrimEnd('\\');
                if (full.Length <= 3) return false;
                var forbidden = new[]
                {
                    Environment.SpecialFolder.Windows, Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86,
                    Environment.SpecialFolder.UserProfile, Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolder.ApplicationData,
                    Environment.SpecialFolder.CommonApplicationData, Environment.SpecialFolder.System, Environment.SpecialFolder.SystemX86,
                };
                return forbidden.All(f => !string.Equals(Environment.GetFolderPath(f).TrimEnd('\\'), full, StringComparison.OrdinalIgnoreCase));
            }
            catch { return false; }
        }

        private static (long Freed, int Skipped) DeleteFiles(List<CleanFile> files, List<CleanRoot> roots, DateTime scannedUtc, CancellationToken ct)
        {
            long freed = 0;
            int skipped = 0;
            // foldery, z których coś usunęliśmy: ich data zmiany jest teraz świeża, ale opróżniliśmy je sami
            var emptied = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var f in files)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var fi = new FileInfo(f.Path);
                    if (!fi.Exists) continue;
                    if (fi.LastWriteTimeUtc > scannedUtc) { skipped++; continue; }
                    if ((fi.Attributes & FileAttributes.ReadOnly) != 0) fi.Attributes &= ~FileAttributes.ReadOnly;
                    long len = fi.Length;
                    fi.Delete();
                    freed += len;
                    if (fi.DirectoryName is { } dn) emptied.Add(dn.TrimEnd(Path.DirectorySeparatorChar));
                }
                catch { skipped++; }   // w użyciu albo bez dostępu - zostaje
            }
            // puste podfoldery (nie same foldery główne)
            foreach (var root in roots)
            {
                try
                {
                    var dir = new DirectoryInfo(root.Path);
                    if (!dir.Exists || (dir.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                    DateTime limit = DateTime.UtcNow.AddHours(-root.MinAgeHours);
                    foreach (var sub in dir.EnumerateDirectories("*", Recursive).OrderByDescending(d => d.FullName.Length).ToList())
                    {
                        try
                        {
                            if ((sub.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                            // świeży folder może być w użyciu (chyba że to my go opróżniliśmy)
                            string full = sub.FullName.TrimEnd(Path.DirectorySeparatorChar);
                            if (root.MinAgeHours > 0 && sub.LastWriteTimeUtc > limit && !emptied.Contains(full)) continue;
                            if (!sub.EnumerateFileSystemInfos().Any())
                            {
                                sub.Delete();
                                if (sub.Parent is { } parent) emptied.Add(parent.FullName.TrimEnd(Path.DirectorySeparatorChar));
                            }
                        }
                        catch { }
                    }
                }
                catch { }
            }
            return (freed, skipped);
        }

        public void Cancel() => _cts?.Cancel();

        public void Relocalize()
        {
            foreach (var c in Categories)
            {
                string k = char.ToUpperInvariant(c.Id[0]) + c.Id[1..];
                c.Title = Loc.T("Cl" + k);
                c.Description = Loc.T("Cl" + k + "Desc");
                if (c.Scanned) c.SizeText = c.Size > 0 ? ToolFmt.Size(c.Size) : Loc.T("ClEmpty");
            }
            RaiseTotals();
        }
    }

    /// <summary>Kosz: rozmiar i opróżnianie (Shell API).</summary>
    internal static class RecycleBin
    {
        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        private struct ShQueryRbInfo
        {
            public int Size;
            public long SizeBytes;
            public long NumItems;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern int SHQueryRecycleBin(string? root, ref ShQueryRbInfo info);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern int SHEmptyRecycleBin(IntPtr hwnd, string? root, uint flags);

        public static (long Size, long Count) Query()
        {
            var i = new ShQueryRbInfo { Size = Marshal.SizeOf<ShQueryRbInfo>() };
            return SHQueryRecycleBin(null, ref i) == 0 ? (i.SizeBytes, i.NumItems) : (0, 0);
        }

        /// <summary>Bez pytania, bez okna postępu i bez dźwięku (zgodę użytkownik dał zaznaczając kategorię).</summary>
        public static bool Empty() => SHEmptyRecycleBin(IntPtr.Zero, null, 0x1 | 0x2 | 0x4) is 0 or unchecked((int)0x8000FFFF);
    }
}
