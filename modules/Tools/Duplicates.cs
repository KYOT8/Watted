using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using Watted.Core;
using Watted.UI;

namespace Watted.Module.Tools
{
    public readonly record struct DupFile(string Path, long Size, DateTime Modified);

    /// <summary>
    /// Szukanie takich samych plików w trzech krokach: rozmiar, początek i koniec pliku, dopiero na końcu cała zawartość.
    /// Dzięki temu w całości czytane są tylko pliki, które naprawdę mogą być kopiami.
    /// </summary>
    public static class DuplicateFinder
    {
        private const int Edge = 64 * 1024;
        // OFFLINE, RECALL_ON_OPEN, RECALL_ON_DATA_ACCESS: plik jest tylko w chmurze (OneDrive) - odczyt by go pobrał
        private const FileAttributes CloudOnly = (FileAttributes)(0x1000 | 0x40000 | 0x400000);

        /// <summary>Foldery, w których kopie są normalne albo ruszanie ich coś psuje.</summary>
        public static bool SkipFolder(DirectoryInfo d)
        {
            if ((d.Attributes & (FileAttributes.ReparsePoint | FileAttributes.System)) != 0) return true;
            string n = d.Name;
            if (n.StartsWith('.') || n.StartsWith('$')) return true;
            if (n.Equals("node_modules", StringComparison.OrdinalIgnoreCase) || n.Equals("AppData", StringComparison.OrdinalIgnoreCase)) return true;
            string f = d.FullName.TrimEnd('\\', '/');
            foreach (var s in new[] { Environment.SpecialFolder.Windows, Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.CommonApplicationData })
            {
                string p = Environment.GetFolderPath(s);
                if (p.Length > 0 && f.Equals(p.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        public static List<DupFile> Enumerate(IEnumerable<string> roots, long minSize, CancellationToken ct, Action<int>? progress = null)
        {
            var list = new List<DupFile>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var stack = new Stack<DirectoryInfo>();
            foreach (var r in roots) if (Directory.Exists(r)) stack.Push(new DirectoryInfo(r));
            while (stack.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                var dir = stack.Pop();
                if (!seen.Add(dir.FullName.TrimEnd('\\', '/'))) continue;   // foldery wskazane przez użytkownika mogą leżeć jeden w drugim
                try
                {
                    foreach (var e in dir.EnumerateFileSystemInfos())
                    {
                        if (e is DirectoryInfo d) { if (!SkipFolder(d)) stack.Push(d); continue; }
                        if (e is not FileInfo f || f.Length < Math.Max(1, minSize)) continue;
                        if ((f.Attributes & (CloudOnly | FileAttributes.ReparsePoint | FileAttributes.System)) != 0) continue;
                        list.Add(new DupFile(f.FullName, f.Length, f.LastWriteTime));
                        if (list.Count % 200 == 0) progress?.Invoke(list.Count);
                    }
                }
                catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException) { }
            }
            return list;
        }

        /// <summary>Grupy takich samych plików, od tych, które zajmują najwięcej. <paramref name="progress"/>: przeczytane i wszystkie bajty.</summary>
        public static List<List<DupFile>> Find(IReadOnlyList<DupFile> files, CancellationToken ct, Action<long, long>? progress = null)
        {
            var bySize = files.GroupBy(f => f.Size).Where(g => g.Count() > 1).Select(g => Distinct(g.ToList())).Where(g => g.Count > 1).ToList();

            // krok 2: początek i koniec
            var likely = new List<List<DupFile>>();
            foreach (var g in bySize)
            {
                foreach (var h in g.GroupBy(f => { ct.ThrowIfCancellationRequested(); return EdgeHash(f); }))
                    if (h.Key.Length > 0 && h.Count() > 1) likely.Add(h.ToList());
            }

            // krok 3: cała zawartość (małe pliki są już sprawdzone w całości)
            long total = likely.Sum(g => g[0].Size <= 2 * Edge ? 0 : g.Sum(f => f.Size)), done = 0;
            var result = new List<List<DupFile>>();
            foreach (var g in likely)
            {
                if (g[0].Size <= 2 * Edge) { result.Add(g); continue; }
                foreach (var h in g.GroupBy(f => FullHash(f, ct, n => { done += n; progress?.Invoke(done, total); })))
                    if (h.Key.Length > 0 && h.Count() > 1) result.Add(h.ToList());
            }
            return result.OrderByDescending(g => g[0].Size * (g.Count - 1)).ToList();
        }

        /// <summary>
        /// Egzemplarz do zostawienia: nie z Pobranych i nie "kopia (1)", potem najstarszy, na końcu z najkrótszą ścieżką.
        /// </summary>
        public static DupFile Keep(IReadOnlyList<DupFile> g) => g
            .OrderBy(f => InDownloads(f.Path) ? 1 : 0)
            .ThenBy(f => LooksLikeCopy(f.Path) ? 1 : 0)
            .ThenBy(f => f.Modified)
            .ThenBy(f => f.Path.Length)
            .ThenBy(f => f.Path, StringComparer.OrdinalIgnoreCase)
            .First();

        private static bool InDownloads(string p) =>
            p.Split('\\', '/').Any(s => s.Equals("Downloads", StringComparison.OrdinalIgnoreCase) || s.Equals("Pobrane", StringComparison.OrdinalIgnoreCase));

        public static bool LooksLikeCopy(string path)
        {
            string file = path.Split('\\', '/')[^1];
            int dot = file.LastIndexOf('.');
            string n = dot > 0 ? file[..dot] : file;
            return System.Text.RegularExpressions.Regex.IsMatch(n, @"( \(\d+\)|[ _-](copy|kopia)( \(?\d+\)?)?)$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        }

        /// <summary>Twarde dowiązania to jeden plik pod kilkoma nazwami - usunięcie nic by nie zwolniło.</summary>
        private static List<DupFile> Distinct(List<DupFile> g)
        {
            var ids = new HashSet<(uint, ulong)>();
            var list = new List<DupFile>();
            foreach (var f in g)
            {
                var id = FileId(f.Path);
                if (id == null || ids.Add(id.Value)) list.Add(f);
            }
            return list;
        }

        private static (uint, ulong)? FileId(string path)
        {
            if (!OperatingSystem.IsWindows()) return null;
            try
            {
                using var h = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                return GetFileInformationByHandle(h, out var i) ? (i.Volume, (ulong)i.IndexHigh << 32 | i.IndexLow) : null;
            }
            catch { return null; }
        }

        private static string EdgeHash(DupFile f)
        {
            try
            {
                using var s = new FileStream(f.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1);
                using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var buf = new byte[Edge];
                int n = s.ReadAtLeast(buf, (int)Math.Min(Edge, f.Size), false);
                sha.AppendData(buf, 0, n);
                if (f.Size > Edge)
                {
                    s.Seek(-Math.Min(Edge, f.Size - Edge), SeekOrigin.End);
                    n = s.ReadAtLeast(buf, (int)Math.Min(Edge, f.Size - Edge), false);
                    sha.AppendData(buf, 0, n);
                }
                return Convert.ToHexString(sha.GetHashAndReset());
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return ""; }
        }

        private static string FullHash(DupFile f, CancellationToken ct, Action<long> read)
        {
            try
            {
                using var s = new FileStream(f.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.SequentialScan);
                using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var buf = new byte[1 << 20];
                int n;
                while ((n = s.Read(buf, 0, buf.Length)) > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    sha.AppendData(buf, 0, n);
                    read(n);
                }
                return Convert.ToHexString(sha.GetHashAndReset());
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return ""; }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ByHandleInfo
        {
            public uint Attributes; public long Created, Accessed, Written; public uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
        }
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetFileInformationByHandle(SafeFileHandle h, out ByHandleInfo info);
    }

    /// <summary>Folder do przeszukania (przełączany kafelek).</summary>
    public sealed class DupFolderVM : ObservableObject
    {
        private bool _on;
        private string _title = "";
        public string Path { get; init; } = "";
        public string Key { get; init; } = "";
        public string Title { get => _title; set => Set(ref _title, value); }
        public bool IsOn { get => _on; set { if (Set(ref _on, value)) Changed?.Invoke(); } }
        internal Action? Changed;
    }

    public sealed class DupFileVM : ObservableObject
    {
        private bool _on;
        internal DupGroupVM Group = null!;
        public DupFile File { get; init; }
        public string Name => System.IO.Path.GetFileName(File.Path);
        public string Folder => System.IO.Path.GetDirectoryName(File.Path) ?? "";
        public string Path => File.Path;
        public string DateText => File.Modified.ToString("g", Loc.Culture);
        /// <summary>Do usunięcia. Ostatniego egzemplarza w grupie nie da się zaznaczyć.</summary>
        public bool IsOn
        {
            get => _on;
            set
            {
                if (value && Group.Files.All(f => f == this || f.IsOn)) { Raise(nameof(IsOn)); return; }
                if (Set(ref _on, value)) Group.Changed();
            }
        }
    }

    public sealed class DupGroupVM : ObservableObject
    {
        private readonly DuplicatesVM _owner;
        private bool _open;
        public DupGroupVM(DuplicatesVM owner, IReadOnlyList<DupFile> files)
        {
            _owner = owner;
            Keep = DuplicateFinder.Keep(files);
            foreach (var f in files.OrderBy(f => f.Path == Keep.Path ? 0 : 1).ThenBy(f => f.Path, StringComparer.CurrentCultureIgnoreCase))
                Files.Add(new DupFileVM { File = f, Group = this });
        }

        internal DupFile Keep { get; }
        public ObservableCollection<DupFileVM> Files { get; } = new();
        public string Title => Files.Count > 0 ? Files[0].Name : "";
        public long Size => Files.Count > 0 ? Files[0].File.Size : 0;
        public string Sub => Loc.F("DpGroup", Files.Count, ToolFmt.Size(Size));
        public string WasteText => ToolFmt.Size(Size * Math.Max(0, Files.Count - 1));
        public bool IsOpen { get => _open; set => Set(ref _open, value); }
        internal void Changed() => _owner.SelectionChanged();
        internal void Refresh() { Raise(nameof(Title)); Raise(nameof(Sub)); Raise(nameof(WasteText)); }
    }

    /// <summary>
    /// Duplikaty: użytkownik wybiera foldery, Watted porównuje zawartość w tle z niskim priorytetem. Pliki trafiają do Kosza,
    /// a w każdej grupie zawsze zostaje co najmniej jeden.
    /// </summary>
    public sealed class DuplicatesVM : ObservableObject
    {
        private readonly ToolsVM _owner;
        private CancellationTokenSource? _cts;
        private bool _busy, _done;
        private string _status = "", _min = "1";

        public DuplicatesVM(ToolsVM owner)
        {
            _owner = owner;
            foreach (var (key, path) in Known())
                if (path.Length > 0 && Directory.Exists(path) && Folders.All(f => !f.Path.Equals(path, StringComparison.OrdinalIgnoreCase)))
                    AddFolder(new DupFolderVM { Key = key, Path = path, Title = Loc.T(key), IsOn = true });
            ScanCommand = new RelayCommand(() => _ = Scan(), () => !IsBusy && Folders.Any(f => f.IsOn));
            CancelCommand = new RelayCommand(Cancel);
            AddFolderCommand = new RelayCommand(PickFolder, () => !IsBusy);
            SelectCommand = new RelayCommand(SelectCopies);
            ClearCommand = new RelayCommand(() => { foreach (var f in Groups.SelectMany(g => g.Files)) f.IsOn = false; });
            RemoveCommand = new RelayCommand(() => _ = Remove(), () => !IsBusy && Selected > 0);
        }

        private static IEnumerable<(string, string)> Known()
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            yield return ("DpDownloads", Path.Combine(home, "Downloads"));
            yield return ("DpDocuments", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
            yield return ("DpDesktop", Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
            yield return ("DpPictures", Environment.GetFolderPath(Environment.SpecialFolder.MyPictures));
            yield return ("DpVideos", Environment.GetFolderPath(Environment.SpecialFolder.MyVideos));
            yield return ("DpMusic", Environment.GetFolderPath(Environment.SpecialFolder.MyMusic));
        }

        public ObservableCollection<DupFolderVM> Folders { get; } = new();
        public ObservableCollection<DupGroupVM> Groups { get; } = new();
        public RelayCommand ScanCommand { get; }
        public RelayCommand CancelCommand { get; }
        public RelayCommand AddFolderCommand { get; }
        public RelayCommand SelectCommand { get; }
        public RelayCommand ClearCommand { get; }
        public RelayCommand RemoveCommand { get; }

        /// <summary>Najmniejszy plik w MB: "0", "1", "10" albo "100".</summary>
        public string MinSize { get => _min; set => Set(ref _min, value); }

        public bool IsBusy
        {
            get => _busy;
            private set
            {
                if (!Set(ref _busy, value)) return;
                Raise(nameof(IsIdle));
                foreach (var c in new[] { ScanCommand, AddFolderCommand, RemoveCommand }) c.Refresh();
                _owner.RunningChanged();
                RaiseHead();
            }
        }
        public bool IsIdle => !_busy;
        public bool HasGroups => Groups.Count > 0;

        public int Selected => Groups.Sum(g => g.Files.Count(f => f.IsOn));
        public bool HasSelected => Selected > 0;
        private long SelectedBytes => Groups.Sum(g => g.Files.Where(f => f.IsOn).Sum(f => f.File.Size));
        public string RemoveText => Loc.F("DpRemove", Selected, ToolFmt.Size(SelectedBytes));

        public string HeadText
        {
            get
            {
                if (_busy) return _status;
                if (_status.Length > 0 && !HasGroups) return _status;
                if (!_done) return Loc.T("DpHeadIdle");
                return Groups.Count == 0 ? Loc.T("DpNone") : Loc.F("DpHead", Groups.Count, ToolFmt.Size(Groups.Sum(g => g.Size * (g.Files.Count - 1))));
            }
        }

        private void RaiseHead() { Raise(nameof(HeadText)); Raise(nameof(HasGroups)); SelectionChanged(); }

        internal void SelectionChanged()
        {
            Raise(nameof(Selected)); Raise(nameof(HasSelected)); Raise(nameof(RemoveText));
            RemoveCommand.Refresh();
        }

        private void AddFolder(DupFolderVM f)
        {
            f.Changed = () => ScanCommand?.Refresh();
            Folders.Add(f);
        }

        private void PickFolder()
        {
            var d = new OpenFolderDialog { Multiselect = true };
            if (d.ShowDialog() != true) return;
            foreach (var p in d.FolderNames)
            {
                var old = Folders.FirstOrDefault(f => f.Path.Equals(p, StringComparison.OrdinalIgnoreCase));
                if (old != null) old.IsOn = true;
                else AddFolder(new DupFolderVM { Path = p, Title = Path.GetFileName(p.TrimEnd('\\')) is { Length: > 0 } n ? n : p, IsOn = true });
            }
            ScanCommand.Refresh();
        }

        public void Cancel() => _cts?.Cancel();

        public async Task Scan()
        {
            if (IsBusy) return;
            var roots = Folders.Where(f => f.IsOn).Select(f => f.Path).ToList();
            if (roots.Count == 0) return;
            long min = long.TryParse(MinSize, out var mb) ? mb * 1024 * 1024 : 1024 * 1024;
            var cts = _cts = new CancellationTokenSource();
            Groups.Clear();
            _done = false;
            _status = Loc.T("DpListing");
            IsBusy = true;
            try
            {
                var found = await Background(() =>
                {
                    var last = DateTime.UtcNow;
                    void Say(string text)
                    {
                        if ((DateTime.UtcNow - last).TotalMilliseconds < 200) return;
                        last = DateTime.UtcNow;
                        _owner.Ui.BeginInvoke(new Action(() => { if (IsBusy) { _status = text; Raise(nameof(HeadText)); } }));
                    }
                    var files = DuplicateFinder.Enumerate(roots, min, cts.Token, n => Say(Loc.F("DpListed", n)));
                    return DuplicateFinder.Find(files, cts.Token, (a, b) => Say(Loc.F("DpComparing", b > 0 ? a * 100 / b : 100)));
                });
                foreach (var g in found.Take(500)) Groups.Add(new DupGroupVM(this, g));
                if (Groups.Count > 0) Groups[0].IsOpen = true;
                _done = true;
                _status = "";
            }
            catch (OperationCanceledException) { _status = Loc.T("ClCancelled"); }
            catch (Exception ex) { Log.Write("Duplicates", ex); _status = Loc.F("ApError", ex.Message); }
            finally { IsBusy = false; RaiseHead(); }
        }

        /// <summary>Osobny wątek z niskim priorytetem procesora i dysku, żeby szukanie nie spowalniało komputera.</summary>
        private static Task<T> Background<T>(Func<T> work)
        {
            var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            var t = new Thread(() =>
            {
                bool low = SetThreadPriority(GetCurrentThread(), 0x10000 /*BACKGROUND_BEGIN*/);
                try { tcs.SetResult(work()); }
                catch (OperationCanceledException) { tcs.SetCanceled(); }
                catch (Exception ex) { tcs.SetException(ex); }
                finally { if (low) SetThreadPriority(GetCurrentThread(), 0x20000 /*BACKGROUND_END*/); }
            }) { IsBackground = true, Name = "Watted duplicates" };
            t.Start();
            return tcs.Task;
        }

        /// <summary>Zaznacza kopie we wszystkich grupach; zostaje egzemplarz wskazany przez <see cref="DuplicateFinder.Keep"/>.</summary>
        private void SelectCopies()
        {
            foreach (var g in Groups)
            {
                foreach (var f in g.Files) f.IsOn = false;
                foreach (var f in g.Files) if (f.Path != g.Keep.Path) f.IsOn = true;
            }
        }

        private async Task Remove()
        {
            var chosen = Groups.SelectMany(g => g.Files.Where(f => f.IsOn)).ToList();
            if (chosen.Count == 0) return;
            long bytes = SelectedBytes;
            var win = Application.Current?.MainWindow;
            string ask = Loc.F("DpAsk", chosen.Count, ToolFmt.Size(bytes));
            if ((win != null ? MessageBox.Show(win, ask, "Watted", MessageBoxButton.YesNo, MessageBoxImage.Question)
                             : MessageBox.Show(ask, "Watted", MessageBoxButton.YesNo, MessageBoxImage.Question)) != MessageBoxResult.Yes) return;

            IntPtr hwnd = win != null ? new WindowInteropHelper(win).Handle : IntPtr.Zero;
            var keep = Groups.ToDictionary(g => g, g => g.Files.Where(f => !f.IsOn).Select(f => f.File).ToList());
            _status = Loc.T("DpRemoving");
            IsBusy = true;
            try
            {
                var gone = await Task.Run(() =>
                {
                    // od porównania coś mogło się zmienić: usuwamy tylko plik bez zmian, którego drugi egzemplarz nadal istnieje
                    var ok = chosen.Where(f => Same(f.File) && keep[f.Group].Any(Same)).ToList();
                    if (ok.Count > 0) Recycle(hwnd, ok.Select(f => f.Path));
                    return ok.Where(f => !File.Exists(f.Path)).ToList();
                });
                foreach (var f in gone) f.Group.Files.Remove(f);
                foreach (var g in Groups.Where(g => g.Files.Count < 2).ToList()) Groups.Remove(g);
                foreach (var g in Groups) g.Refresh();
                if (gone.Count > 0) _owner.AddEvent(Loc.F("EvDuplicates", gone.Count, ToolFmt.Size(gone.Sum(f => f.File.Size))));
                _status = gone.Count < chosen.Count ? Loc.F("DpPartly", gone.Count, chosen.Count) : Loc.F("DpRemoved", gone.Count);
            }
            catch (Exception ex) { Log.Write("Duplicates remove", ex); _status = Loc.F("ApError", ex.Message); }
            finally { IsBusy = false; RaiseHead(); }
        }

        private static bool Same(DupFile f)
        {
            try { var i = new FileInfo(f.Path); return i.Exists && i.Length == f.Size && i.LastWriteTime == f.Modified; }
            catch { return false; }
        }

        internal void Relocalize()
        {
            foreach (var f in Folders) if (f.Key.Length > 0) f.Title = Loc.T(f.Key);
            foreach (var g in Groups) g.Refresh();
            RaiseHead();
        }

        // ------------------------------------------------------------------ Kosz

        /// <summary>Do Kosza; gdyby plik się w nim nie mieścił, Windows sam zapyta (WANTNUKEWARNING).</summary>
        private static void Recycle(IntPtr hwnd, IEnumerable<string> files)
        {
            foreach (var part in files.Chunk(200))
            {
                var op = new ShFileOp
                {
                    Hwnd = hwnd, Func = 3 /*DELETE*/, From = string.Join('\0', part) + "\0\0",
                    Flags = 0x40 /*ALLOWUNDO*/ | 0x10 /*NOCONFIRMATION*/ | 0x4 /*SILENT*/ | 0x400 /*NOERRORUI*/ | 0x4000 /*WANTNUKEWARNING*/,
                };
                int r = SHFileOperation(ref op);
                if (r != 0) Log.Write("Recycle: 0x" + r.ToString("X"));
            }
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct ShFileOp
        {
            public IntPtr Hwnd;
            public uint Func;
            [MarshalAs(UnmanagedType.LPWStr)] public string From;
            [MarshalAs(UnmanagedType.LPWStr)] public string? To;
            public ushort Flags;
            [MarshalAs(UnmanagedType.Bool)] public bool Aborted;
            public IntPtr Mappings;
            [MarshalAs(UnmanagedType.LPWStr)] public string? Title;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SHFileOperation(ref ShFileOp op);
        [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentThread();
        [DllImport("kernel32.dll")] private static extern bool SetThreadPriority(IntPtr thread, int priority);
    }
}
