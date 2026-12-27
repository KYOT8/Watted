using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Watted.Core;
using Watted.UI;

namespace Watted.Module.Tools
{
    /// <summary>Folder w drzewie analizy (pliki trzymamy tylko jako sumy - lista największych osobno).</summary>
    internal sealed class SpaceNode
    {
        public SpaceNode(string name, string path, SpaceNode? parent) { Name = name; Path = path; Parent = parent; }
        public string Name { get; }
        public string Path { get; }
        public SpaceNode? Parent { get; }
        public long Size;
        public long FilesSize;
        public int Files;
        public List<SpaceNode> Children { get; } = new();
        public bool Denied;
    }

    /// <summary>Wiersz listy: folder albo "pliki w tym folderze".</summary>
    public sealed class SpaceRowVM
    {
        internal SpaceRowVM(SpaceNode? node, string name, long size, double fraction, string sub)
        {
            Node = node;
            Name = name;
            Size = size;
            Fraction = fraction;
            Sub = sub;
        }
        internal SpaceNode? Node { get; }
        public string Name { get; }
        public long Size { get; }
        public string SizeText => ToolFmt.Size(Size);
        public double Fraction { get; }
        public string Sub { get; }
        public string Icon => Node != null ? "IcoFolder" : "IcoFile";
    }

    /// <summary>
    /// Analiza miejsca na dysku: które foldery zajmują najwięcej (klik = wejście głębiej) i największe pliki.
    /// Tylko odczyt - nic nie usuwa; "Pokaż w Eksploratorze" otwiera wskazane miejsce.
    /// </summary>
    public sealed class SpaceVM : ObservableObject
    {
        private readonly ToolsVM _owner;
        private CancellationTokenSource? _cts;
        private SpaceNode? _current;
        private readonly List<CleanFile> _largest = new();

        public SpaceVM(ToolsVM owner)
        {
            _owner = owner;
            ScanCommand = new RelayCommand(() => _ = Scan(), () => !IsBusy && SelectedDrive != null);
            CancelCommand = new RelayCommand(() => _cts?.Cancel(), () => IsBusy);
            UpCommand = new RelayCommand(Up, () => _current?.Parent != null);
            OpenCommand = new RelayCommand(() => Reveal(_current?.Path), () => _current != null);
        }

        public ObservableCollection<ChoiceVM> Drives { get; } = new();
        public ObservableCollection<SpaceRowVM> Rows { get; } = new();
        public ObservableCollection<CleanFile> LargestFiles { get; } = new();
        public RelayCommand ScanCommand { get; }
        public RelayCommand CancelCommand { get; }
        public RelayCommand UpCommand { get; }
        public RelayCommand OpenCommand { get; }

        public ChoiceVM? SelectedDrive => Drives.FirstOrDefault(d => d.IsSelected);

        private bool _busy, _hasResult;
        private string _status = "", _path = "", _summary = "";
        public bool IsBusy
        {
            get => _busy;
            private set
            {
                if (!Set(ref _busy, value)) return;
                Raise(nameof(IsIdle));
                Raise(nameof(HideCard));
                ScanCommand.Refresh();
                CancelCommand.Refresh();
                _owner.RunningChanged();
                Raise(nameof(HeadText));
                Raise(nameof(ShowSub));
            }
        }
        public bool IsIdle => !_busy;
        public bool HasResult { get => _hasResult; private set { if (Set(ref _hasResult, value)) { Raise(nameof(HeadText)); Raise(nameof(HideCard)); } } }
        public string Status { get => _status; private set { if (Set(ref _status, value)) { Raise(nameof(HasStatus)); Raise(nameof(HeadText)); Raise(nameof(ShowSub)); Raise(nameof(HideCard)); } } }
        public bool HasStatus => _status.Length > 0;
        /// <summary>Duży napis: zachęta, postęp skanowania albo rozmiar oglądanego folderu.</summary>
        public string HeadText => IsBusy ? Status : HasResult ? Summary : Loc.T("SpHeadIdle");
        public bool ShowSub => !IsBusy && HasStatus;
        public bool ManyDrives => Drives.Count > 1;
        /// <summary>Jeden dysk i jeszcze bez analizy: pod nagłówkiem nie ma czego pokazać.</summary>
        public bool HideCard => !ManyDrives && !HasResult && !IsBusy && !HasStatus;
        public string CurrentPath { get => _path; private set => Set(ref _path, value); }
        public string Summary { get => _summary; private set { if (Set(ref _summary, value)) Raise(nameof(HeadText)); } }

        private bool _drivesBusy;

        /// <summary>Lista dysków w tle (uśpiony dysk albo czytnik kart potrafi odpowiadać kilka sekund).</summary>
        public async void RefreshDrives()
        {
            if (_drivesBusy) return;
            _drivesBusy = true;
            List<(string Name, string Label, long Free, long Total)> found;
            try
            {
                found = await Task.Run(() =>
                {
                    var list = new List<(string, string, long, long)>();
                    foreach (var d in DriveInfo.GetDrives())
                    {
                        try
                        {
                            if (d.DriveType is not (DriveType.Fixed or DriveType.Removable) || !d.IsReady) continue;
                            list.Add((d.Name, d.VolumeLabel, d.AvailableFreeSpace, d.TotalSize));
                        }
                        catch { }
                    }
                    return list;
                });
            }
            finally { _drivesBusy = false; }
            string? sel = SelectedDrive?.Id;
            Drives.Clear();
            foreach (var (name, volume, free, total) in found)
            {
                string root = name.TrimEnd('\\');
                string label = volume.Length > 0 ? $"{volume} ({root})" : root;
                Drives.Add(new ChoiceVM(name, label, Loc.F("SpFreeOf", ToolFmt.Size(free), ToolFmt.Size(total)), OnDrive)
                {
                    Icon = "IcoDisk",
                });
            }
            Raise(nameof(ManyDrives)); Raise(nameof(HideCard));
            (Drives.FirstOrDefault(d => d.Id == sel) ?? Drives.FirstOrDefault(d => d.Id.StartsWith(Path.GetPathRoot(Environment.SystemDirectory) ?? "C:", StringComparison.OrdinalIgnoreCase)) ?? Drives.FirstOrDefault())?.Select(true);
            ScanCommand.Refresh();
        }

        private void OnDrive(ChoiceVM c)
        {
            foreach (var d in Drives) if (!ReferenceEquals(d, c)) d.Select(false);
            ScanCommand.Refresh();
        }

        // ------------------------------------------------------------------ skanowanie

        private static readonly EnumerationOptions Options = new()
        {
            RecurseSubdirectories = false,
            IgnoreInaccessible = true,
            // dowiązania pomijamy niżej sami: foldery-dowiązania (np. "Dane aplikacji") liczyłyby to samo dwa razy,
            // ale pliki OneDrive i pliki skompresowane przez system też są punktami ponownej analizy i mają się liczyć
            AttributesToSkip = 0,
            ReturnSpecialDirectories = false,
        };

        public async Task Scan()
        {
            if (IsBusy || SelectedDrive is not { } drive) return;
            _cts = new CancellationTokenSource();
            var ct = _cts.Token;
            IsBusy = true;
            Status = Loc.T("SpScanning");
            long files = 0;
            var sw = Stopwatch.StartNew();
            var progress = new Progress<long>(n => Status = Loc.F("SpScanningN", n.ToString("N0", Loc.Culture)));
            try
            {
                var root = new SpaceNode(drive.Title, drive.Id, null);
                _largest.Clear();
                await Task.Run(() => Walk(root, ref files, progress, ct), ct);
                ShowNode(root);
                LargestFiles.Clear();
                foreach (var f in _largest.OrderByDescending(f => f.Size)) LargestFiles.Add(f);
                HasResult = true;
                Status = Loc.F("SpDone", files.ToString("N0", Loc.Culture), sw.Elapsed.TotalSeconds.ToString("0", Loc.Culture));
                _owner.AddEvent(Loc.F("EvSpace", drive.Title));
            }
            catch (OperationCanceledException) { Status = Loc.T("SpCancelled"); }
            catch (Exception ex)
            {
                Log.Write("Space scan", ex);
                Status = Loc.F("SpError", ex.Message);
            }
            finally { IsBusy = false; }
        }

        private void Walk(SpaceNode root, ref long files, IProgress<long> progress, CancellationToken ct)
        {
            // iteracyjnie (bez rekurencji - głębokie drzewa folderów)
            var stack = new Stack<SpaceNode>();
            stack.Push(root);
            var order = new List<SpaceNode>();
            long lastReport = 0;
            while (stack.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                var node = stack.Pop();
                order.Add(node);
                DirectoryInfo dir;
                try { dir = new DirectoryInfo(node.Path); }
                catch { node.Denied = true; continue; }
                try
                {
                    foreach (var fsi in dir.EnumerateFileSystemInfos("*", Options))
                    {
                        if (IsLink(fsi)) continue;
                        if (fsi is DirectoryInfo d)
                        {
                            var child = new SpaceNode(d.Name, d.FullName, node);
                            node.Children.Add(child);
                            stack.Push(child);
                        }
                        else if (fsi is FileInfo f)
                        {
                            long len;
                            try { len = f.Length; } catch { continue; }
                            // plik tylko w chmurze (OneDrive "dostępny online") nie zajmuje miejsca na dysku
                            if ((f.Attributes & (FileAttributes.Offline | RecallOnDataAccess | RecallOnOpen)) != 0) len = 0;
                            node.FilesSize += len;
                            node.Files++;
                            files++;
                            KeepLargest(f.FullName, len);
                        }
                    }
                }
                catch (UnauthorizedAccessException) { node.Denied = true; }
                catch (IOException) { node.Denied = true; }
                if (files - lastReport >= 5000)
                {
                    lastReport = files;
                    progress.Report(files);
                }
            }
            // sumy od liści w górę
            for (int i = order.Count - 1; i >= 0; i--)
            {
                var n = order[i];
                n.Size = n.FilesSize + n.Children.Sum(c => c.Size);
                n.Children.Sort((a, b) => b.Size.CompareTo(a.Size));
            }
        }

        private const FileAttributes RecallOnOpen = (FileAttributes)0x00040000, RecallOnDataAccess = (FileAttributes)0x00400000;

        /// <summary>Dowiązanie symboliczne albo punkt połączenia (nie plik w chmurze ani plik skompresowany przez Windows).</summary>
        internal static bool IsLink(FileSystemInfo fsi)
        {
            if ((fsi.Attributes & FileAttributes.ReparsePoint) == 0) return false;
            try { return fsi.LinkTarget != null; }
            catch { return true; }
        }

        private void KeepLargest(string path, long size)
        {
            if (size <= 0) return;
            const int Max = 40;
            if (_largest.Count >= Max && size <= _largest[^1].Size) return;
            int i = _largest.FindIndex(x => x.Size < size);
            if (i < 0) i = _largest.Count;
            _largest.Insert(i, new CleanFile(path, size));
            if (_largest.Count > Max) _largest.RemoveAt(_largest.Count - 1);
        }

        // ------------------------------------------------------------------ przeglądanie

        public void Open(SpaceRowVM row)
        {
            if (row.Node is { Children.Count: > 0 } n) ShowNode(n);
            else if (row.Node != null) Reveal(row.Node.Path);
        }

        private void Up()
        {
            if (_current?.Parent is { } p) ShowNode(p);
        }

        private void ShowNode(SpaceNode n)
        {
            _current = n;
            CurrentPath = n.Path;
            Rows.Clear();
            long max = Math.Max(1, n.Children.Count > 0 ? Math.Max(n.Children[0].Size, n.FilesSize) : n.FilesSize);
            foreach (var c in n.Children.Take(60))
            {
                if (c.Size <= 0) continue;
                string sub = c.Denied ? Loc.T("SpDenied") : Loc.F("SpShare", ToolFmt.Percent(c.Size, n.Size));
                Rows.Add(new SpaceRowVM(c, c.Name, c.Size, c.Size / (double)max, sub));
            }
            if (n.FilesSize > 0)
                Rows.Add(new SpaceRowVM(null, Loc.F("SpFilesHere", n.Files.ToString("N0", Loc.Culture)), n.FilesSize, n.FilesSize / (double)max, Loc.F("SpShare", ToolFmt.Percent(n.FilesSize, n.Size))));
            var sorted = Rows.OrderByDescending(r => r.Size).ToList();
            Rows.Clear();
            foreach (var r in sorted) Rows.Add(r);
            Summary = Loc.F("SpSummary", ToolFmt.Size(n.Size));
            UpCommand.Refresh();
            OpenCommand.Refresh();
        }

        public static void Reveal(string? path)
        {
            if (string.IsNullOrEmpty(path)) return;
            try
            {
                if (File.Exists(path))
                    Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
                else if (Directory.Exists(path))
                    Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
            }
            catch (Exception ex) { Log.Write("Reveal", ex); }
        }

        public void Cancel() => _cts?.Cancel();

        public void Relocalize()
        {
            RefreshDrives();
            if (_current != null) ShowNode(_current);
            Raise(nameof(HeadText));
        }
    }

    internal static class ToolFmt
    {
        public static string Size(long bytes)
        {
            var c = Loc.Culture;
            if (bytes < 0) bytes = 0;
            if (bytes >= 1L << 40) return (bytes / (double)(1L << 40)).ToString("0.00", c) + " TB";
            if (bytes >= 1L << 30) return (bytes / (double)(1L << 30)).ToString(bytes >= 100L << 30 ? "0" : "0.0", c) + " GB";
            if (bytes >= 1L << 20) return (bytes / (double)(1L << 20)).ToString("0", c) + " MB";
            if (bytes >= 1L << 10) return (bytes / 1024.0).ToString("0", c) + " KB";
            return bytes.ToString(c) + " B";
        }

        public static string Percent(long part, long whole) =>
            whole <= 0 ? "0 %" : (part * 100.0 / whole).ToString(part * 100.0 / whole < 10 ? "0.0" : "0", Loc.Culture) + " %";
    }
}
