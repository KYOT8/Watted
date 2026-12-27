using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using Watted.Core;

namespace Watted.UI
{
    /// <summary>Coś, co leży na pulpicie i bierze udział w układaniu: okno Watted albo widżet z plikami.</summary>
    internal interface IDeskItem
    {
        string Kind { get; }
        bool IsPlaced { get; }
        /// <summary>Użytkownik przesunął ten widżet - Watted go już nie układa.</summary>
        bool HasOwnPlace { get; }
        DeskRect Bounds { get; }
        void PlaceFree(List<DeskRect> taken);
        void Follow();
    }

    /// <summary>
    /// Widżety z plikami: półka, foldery i przypięte. Rysuje je i obsługuje program półki (native/shelf/boards.inl), bo przeciąganie plików
    /// w obie strony działa tylko w oknie ze zwykłymi uprawnieniami. Watted mówi mu, które mają być, wyznacza im miejsce razem z resztą
    /// widżetów i pokazuje ich menu.
    /// </summary>
    internal sealed class FileBoards : IDisposable
    {
        private const int Pressed = 0x8001;     // WM_APP + 1: przycisk myszy na widżecie

        private readonly AppSettings _s;
        private readonly DesktopWidgets _owner;
        private readonly HwndSource _ear;       // okno tylko na wiadomości
        private readonly Dictionary<string, FileBoard> _boards = new();

        /// <summary>Lista widżetów albo ich zawartość jest inna: program półki ma dostać nową wiadomość.</summary>
        public event Action? Changed;
        /// <summary>Polecenie dla programu półki.</summary>
        public event Action<string>? Command;

        public FileBoards(AppSettings s, DesktopWidgets owner)
        {
            (_s, _owner) = (s, owner);
            _ear = new HwndSource(new HwndSourceParameters("Watted files") { ParentWindow = new IntPtr(-3) /*HWND_MESSAGE*/, WindowStyle = 0, Width = 0, Height = 0 });
            foreach (uint m in new uint[] { 0x004A /*WM_COPYDATA*/, Pressed }) ChangeWindowMessageFilterEx(_ear.Handle, m, 1 /*MSGFLT_ALLOW*/, IntPtr.Zero);
            _ear.AddHook(Hook);
        }

        public IEnumerable<FileBoard> Of(string kind) => DeskBoards.Wanted(_s).Where(w => w.Kind == (kind == "folders" ? "folder" : kind)).Select(w => _boards.GetValueOrDefault(w.Id)).OfType<FileBoard>();
        public IEnumerable<FileBoard> All => _boards.Values;

        /// <summary>Wiersze dla programu półki.</summary>
        public IEnumerable<(string Key, string Value)> Lines()
        {
            var want = DeskBoards.Wanted(_s);
            foreach (var gone in _boards.Keys.Where(k => want.All(w => w.Id != k)).ToList()) _boards.Remove(gone);
            yield return ("owner", _ear.Handle.ToInt64().ToString(CultureInfo.InvariantCulture));
            foreach (var line in DeskBoards.Lines(_s)) yield return line;
        }

        private IntPtr Hook(IntPtr hwnd, int msg, IntPtr w, IntPtr l, ref bool handled)
        {
            if (msg == Pressed) _owner.CloseMenu();
            if (msg != 0x004A || l == IntPtr.Zero) return IntPtr.Zero;
            handled = true;
            var c = Marshal.PtrToStructure<ShelfLink.CopyData>(l);
            // słucha tylko programu, który sam uruchomił
            if (c.Kind.ToInt64() != ShelfLink.Magic || c.Size is < 2 or > 256 * 1024 || c.Data == IntPtr.Zero || !ShelfLink.IsOurs(w)) return IntPtr.Zero;
            Take(Marshal.PtrToStringUni(c.Data, c.Size / 2));
            return new IntPtr(1);
        }

        private void Take(string text)
        {
            var p = text.Split('\t');
            if (text.StartsWith("pins\n", StringComparison.Ordinal) || text == "pins")
            {
                _s.DeskPins = DeskPins.Add(Array.Empty<string>(), text.Split('\n').Skip(1));
                _s.Save();
                return;
            }
            if (p.Length < 2 || DeskBoards.Wanted(_s).FirstOrDefault(x => x.Id == p[1]) is not { Id: not null } want) return;
            _boards.TryGetValue(want.Id, out var b);
            int N(int i) => i < p.Length && int.TryParse(p[i], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int n) ? n : 0;
            switch (p[0])
            {
                case "size" when p.Length >= 5 && long.TryParse(p[2], NumberStyles.None, CultureInfo.InvariantCulture, out long window) && N(3) > 0 && N(4) > 0:
                    if (b == null || b.Window != new IntPtr(window)) _boards[want.Id] = b = new FileBoard(want.Id, new IntPtr(window), _s, _owner);
                    b.Resize(N(3), N(4));
                    _owner.Arrange();
                    break;
                case "move": b?.Move(N(2), N(3), free: N(4) == 1); break;
                case "moved":
                    b?.Moved();
                    _owner.Arrange();
                    break;
                case "menu": Later(() => Menu(want.Id, want.Kind, p.Length > 2 ? p[2] : "")); break;
                case "pick": Later(PickFiles); break;
            }
        }

        // program półki czeka na odpowiedź, więc menu i okna wyboru otwierają się dopiero po niej
        private void Later(Action run) => _ear.Dispatcher.BeginInvoke(run);

        private void Menu(string id, string kind, string path)
        {
            var m = new ContextMenu();
            void Add(string text, Action run, bool check = false)
            {
                var i = new MenuItem { Header = text, IsChecked = check };
                i.Click += (_, _) => run();
                m.Items.Add(i);
            }
            if (path.Length > 0)
            {
                Add(Loc.T("DkOpen"), () => AsUser.Open(path));
                Add(Loc.T("DkOpenFolder"), () => AsUser.ShowInFolder(path));
                if (kind == "shelf") Add(Loc.T("ShTake"), () => Command?.Invoke("remove\t" + path + "\n"));
                if (kind == "pins") Add(Loc.T("DkUnpin"), () => Pin(_s.DeskPins.Where(p => !p.Equals(path, StringComparison.OrdinalIgnoreCase))));
                m.Items.Add(new Separator());
            }
            else if (kind == "pins")
            {
                Add(Loc.T("DkAddFiles"), PickFiles);
                Add(Loc.T("DkAddFolder"), PickFolders);
                m.Items.Add(new Separator());
            }
            Add(Loc.T("DkLock"), _owner.ToggleLock, _s.DeskLocked);
            Add(Loc.T("DkHide"), () => _owner.Hide(id));
            Add(Loc.T("DkSettings"), _owner.OpenSettings);
            m.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint;
            // kliknięcie obok zamyka menu tylko w programie na pierwszym planie
            m.Opened += (_, _) => { if (PresentationSource.FromVisual(m) is HwndSource h) SetForegroundWindow(h.Handle); };
            _owner.Show(m);
        }

        private void Pin(IEnumerable<string> paths)
        {
            _s.DeskPins = DeskPins.Add(Array.Empty<string>(), paths);
            _s.Save();
            Changed?.Invoke();
        }

        private void PickFiles()
        {
            var dlg = new Microsoft.Win32.OpenFileDialog { Title = Loc.T("DkPinsPick"), Multiselect = true, DereferenceLinks = false };
            if (dlg.ShowDialog() == true) Pin(_s.DeskPins.Concat(dlg.FileNames));
        }

        private void PickFolders()
        {
            var dlg = new Microsoft.Win32.OpenFolderDialog { Title = Loc.T("DkPinsPickFolder"), Multiselect = true };
            if (dlg.ShowDialog() == true) Pin(_s.DeskPins.Concat(dlg.FolderNames));
        }

        public void Dispose() => _ear.Dispose();

        [DllImport("user32.dll")] private static extern bool ChangeWindowMessageFilterEx(IntPtr hwnd, uint message, uint action, IntPtr info);
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);
    }

    /// <summary>Miejsce jednego widżetu z plikami. Samo okno należy do programu półki.</summary>
    internal sealed class FileBoard : IDeskItem
    {
        private readonly AppSettings _s;
        private readonly DesktopWidgets _owner;
        private double _x, _y;
        private int _w, _h;

        public string Kind { get; }
        public IntPtr Window { get; }

        public FileBoard(string id, IntPtr window, AppSettings s, DesktopWidgets owner) => (Kind, Window, _s, _owner) = (id, window, s, owner);

        private double Scale => TaskbarNative.DpiScale(Window) is var k && k > 0 ? k : 1;
        public bool IsPlaced => _w > 0;
        public bool HasOwnPlace => DeskSpot.Saved(_s, Kind) != null;
        public DeskRect Bounds { get { double k = Scale; return new(_x, _y, _w / k, _h / k); } }

        public void Resize(int w, int h)
        {
            (_w, _h) = (w, h);
            if (DeskSpot.Saved(_s, Kind) is not { } p) return;
            var b = Bounds;
            var (x, y) = DeskSpot.Inside(new DeskRect(p.X, p.Y, b.W, b.H));
            Go(x, y);
        }

        public void PlaceFree(List<DeskRect> taken)
        {
            var b = Bounds;
            var (x, y) = DeskLayout.Place(b.W, b.H, taken, DeskSpot.Work);
            Go(x, y);
        }

        private void Go(double x, double y)
        {
            (_x, _y) = (x, y);
            Follow();
        }

        public void Follow()
        {
            double k = Scale;
            SetWindowPos(Window, new IntPtr(1) /*BOTTOM*/, (int)Math.Round((_x + _owner.Drift.X) * k), (int)Math.Round((_y + _owner.Drift.Y) * k), 0, 0, 0x1 | 0x10 | 0x40 | 0x4000 /*NOSIZE NOACTIVATE SHOWWINDOW ASYNC*/);
        }

        /// <param name="x">Lewy górny róg w pikselach, tam gdzie prowadzi mysz.</param>
        /// <param name="free">Bez przyciągania (Alt).</param>
        public void Move(int x, int y, bool free)
        {
            double k = Scale;
            var b = Bounds;
            var r = new DeskRect(x / k - _owner.Drift.X, y / k - _owner.Drift.Y, b.W, b.H);
            var to = free ? (r.X, r.Y) : DeskLayout.Snap(r, _owner.Others(this), DeskSpot.AreaFor(r));
            Go(to.Item1, to.Item2);
        }

        public void Moved() => DeskSpot.Save(_s, Kind, _x, _y);

        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    }

    /// <summary>Miejsca widżetów na pulpicie: zapisane, dozwolone i obszar roboczy.</summary>
    internal static class DeskSpot
    {
        public static DeskRect Work
        {
            get { var w = SystemParameters.WorkArea; return new DeskRect(w.X, w.Y, w.Width, w.Height); }
        }

        /// <summary>Obszar, po którym można przesuwać: ekran, na którym leży środek widżetu (inne ekrany - cały pulpit wirtualny).</summary>
        public static DeskRect AreaFor(DeskRect r)
        {
            var w = Work;
            double cx = r.X + r.W / 2, cy = r.Y + r.H / 2;
            if (cx >= w.X && cx <= w.Right && cy >= w.Y && cy <= w.Bottom + 60) return w;
            return new DeskRect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        }

        public static (double X, double Y) Inside(DeskRect r)
        {
            var a = AreaFor(r);
            return (Math.Clamp(r.X, a.X, Math.Max(a.X, a.Right - r.W)), Math.Clamp(r.Y, a.Y, Math.Max(a.Y, a.Bottom - r.H)));
        }

        public static Point? Saved(AppSettings s, string kind)
        {
            if (!s.DeskPos.TryGetValue(kind, out var t)) return null;
            var p = t.Split(';');
            if (p.Length != 2 || !double.TryParse(p[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var x)
                              || !double.TryParse(p[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var y)) return null;
            // odłączony monitor: miejsce, którego już nie ma, nie liczy się
            double l = SystemParameters.VirtualScreenLeft, r = l + SystemParameters.VirtualScreenWidth;
            double u = SystemParameters.VirtualScreenTop, d = u + SystemParameters.VirtualScreenHeight;
            return x > l - 60 && x < r - 60 && y > u - 30 && y < d - 40 ? new Point(x, y) : null;
        }

        public static void Save(AppSettings s, string kind, double x, double y)
        {
            s.DeskPos[kind] = x.ToString("0.#", CultureInfo.InvariantCulture) + ";" + y.ToString("0.#", CultureInfo.InvariantCulture);
            s.Save();
        }
    }
}
