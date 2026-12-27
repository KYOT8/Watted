using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Watted.Core;

namespace Watted.UI
{
    /// <summary>
    /// Widżety na pulpicie: zegar, kalendarz, pogoda, podzespoły, bateria, a z pliku DeskExtras.cs notatka, odliczanie i zdjęcie.
    /// Leżą pod wszystkimi oknami. Półka, foldery i przypięte pliki są w <see cref="FileBoards"/>.
    /// Nie mierzą niczego same - dostają odczyty, które Watted i tak robi. Zegar odświeża się raz na minutę, pogoda co 45 minut,
    /// a odczyty tylko wtedy, gdy widżet naprawdę widać (nie zasłania go okno ani gra, ekran nie jest zablokowany,
    /// nie działa oszczędzanie baterii).
    /// </summary>
    public sealed class DesktopWidgets : IDisposable
    {
        public static readonly string[] Kinds = { "clock", "calendar", "weather", "hardware", "battery", "shelf", "folders", "pins", "note", "countdown", "photo" };
        /// <summary>Widżety, które rysuje program półki.</summary>
        public static readonly string[] WithFiles = { "shelf", "folders", "pins" };

        private readonly AppSettings _s;
        private readonly Dictionary<string, DeskWindow> _windows = new();
        private readonly SeenTimer _minute;
        private Snapshot? _snap;
        private DateTime _snapAt, _weatherAt = DateTime.MinValue, _weatherTry = DateTime.MinValue;
        private WeatherNow? _weather;
        private bool _weatherBusy;

        /// <summary>Otwórz ustawienia widżetów (np. wybór miasta).</summary>
        public event Action? SettingsRequested;
        /// <summary>Użytkownik ukrył widżet z jego menu.</summary>
        public event Action<string>? HideRequested;
        public event Action? LockToggled;
        /// <summary>Zdjęcie zmienione na samym widżecie.</summary>
        public event Action? ContentChanged;
        public bool HasBattery { get; set; }
        internal FileBoards Files { get; }

        public DesktopWidgets(AppSettings s)
        {
            _s = s;
            Files = new FileBoards(s, this);
            _minute = new SeenTimer(TimeSpan.FromMinutes(1), () => { Minute(); Arm(); });
            Loc.Changed += Rebuild;
            Agenda.Changed += OnEvents;
        }

        private readonly Dispatcher _ui = Dispatcher.CurrentDispatcher;
        private void OnEvents() => _ui.BeginInvoke(new Action(() => { if (_windows.TryGetValue("calendar", out var w)) { w.Build(); Fill(w); } }));

        private bool Wanted(string kind) => _s.DeskEnabled && _s.DeskItems.Contains(kind) && (kind != "battery" || HasBattery);

        /// <summary>Otwiera i zamyka okna według ustawień.</summary>
        public void Sync()
        {
            foreach (var kind in _windows.Keys.Where(k => !Wanted(k)).ToList()) Close(kind);
            foreach (var kind in Kinds.Where(k => !WithFiles.Contains(k) && Wanted(k) && !_windows.ContainsKey(k)))
            {
                try { Open(kind); }
                catch (Exception ex) { Log.Write("Desktop widget " + kind, ex); }
            }
            if (_windows.Count > 0) { if (!_minute.IsEnabled) Arm(); }
            else _minute.Stop();
            Agenda.Keep(this, _windows.ContainsKey("calendar"));
        }

        private void Open(string kind)
        {
            var w = new DeskWindow(kind, _s, this);
            _windows[kind] = w;
            w.Closed += (_, _) =>
            {
                if (!_windows.TryGetValue(kind, out var cur) || cur != w) return;
                // zamknięte nie przez nas: Eksplorator się uruchomił ponownie i zabrał pulpit razem z widżetami
                _windows.Remove(kind);
                var again = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
                again.Tick += (_, _) => { again.Stop(); if (!_disposed) Sync(); };
                again.Start();
            };
            Fill(w);
            w.ShowPlaced();
            Arrange();
        }

        private bool _arranging;

        /// <summary>
        /// Układa widżety, których użytkownik sam nie przesunął: w kolumnie od prawej, z ominięciem tych przesuniętych.
        /// Także wtedy, gdy któryś zmieni wysokość (przyszła pogoda, doszła karta graficzna).
        /// </summary>
        internal void Arrange()
        {
            if (_arranging || _disposed) return;
            _arranging = true;
            try
            {
                var all = Kinds.SelectMany(k => WithFiles.Contains(k) ? Files.Of(k) : _windows.TryGetValue(k, out var w) ? new IDeskItem[] { w } : Enumerable.Empty<IDeskItem>()).Where(w => w.IsPlaced).ToList();
                var taken = all.Where(w => w.HasOwnPlace).Select(w => w.Bounds).ToList();
                foreach (var w in all.Where(w => !w.HasOwnPlace))
                {
                    w.PlaceFree(taken);
                    taken.Add(w.Bounds);
                }
            }
            finally { _arranging = false; }
        }

        internal IEnumerable<DeskRect> Others(IDeskItem w) => _windows.Values.Concat<IDeskItem>(Files.All).Where(o => o != w && o.IsPlaced).Select(o => o.Bounds);

        private void Close(string kind)
        {
            if (!_windows.Remove(kind, out var w)) return;
            w.Close();
            Arrange();
        }

        private void Rebuild()
        {
            foreach (var w in _windows.Values) { w.Build(); Fill(w); }
        }

        /// <summary>Jeden widżet od nowa - po zmianie jego zawartości w ustawieniach.</summary>
        public void Rebuild(string kind)
        {
            if (!_windows.TryGetValue(kind, out var w)) return;
            w.Build();
            Fill(w);
        }

        internal void Changed() => ContentChanged?.Invoke();

        private ContextMenu? _menu;
        internal void Show(ContextMenu menu) { CloseMenu(); _menu = menu; menu.IsOpen = true; }
        /// <summary>Kliknięcie w widżet z plikami nie przechodzi przez Watted, więc otwarte menu samo by go nie zauważyło.</summary>
        internal void CloseMenu() { if (_menu != null) _menu.IsOpen = false; _menu = null; }

        internal (int X, int Y) Drift { get; private set; }

        /// <summary>Ochrona OLED: wszystkie widżety o parę punktów dalej. Ich zapisane miejsca się nie zmieniają.</summary>
        public void Shift((int X, int Y) by)
        {
            if (Drift == by) return;
            Drift = by;
            foreach (var w in _windows.Values.Concat<IDeskItem>(Files.All)) w.Follow();
        }

        /// <summary>Wielkość, przezroczystość tła, blokada.</summary>
        public void ApplyLook()
        {
            foreach (var w in _windows.Values) w.ApplyLook();
        }

        /// <summary>Układa widżety od nowa w kolumnie z prawej strony ekranu głównego.</summary>
        public void ResetPositions()
        {
            _s.DeskPos.Clear();
            Arrange();
            _s.Save();
        }

        // ------------------------------------------------------------------ odświeżanie

        private void Arm()
        {
            // równo z pełną minutą
            var now = DateTime.Now;
            _minute.Interval = TimeSpan.FromMilliseconds(Math.Max(200, 60000 - now.Second * 1000 - now.Millisecond + 40));
            _minute.Start();
        }

        private void Minute()
        {
            foreach (var w in _windows.Values) w.Sink();
            foreach (var k in new[] { "clock", "calendar", "countdown" }) if (_windows.TryGetValue(k, out var w)) w.UpdateTime(DateTime.Now);
            _ = RefreshWeather(false);
        }

        private void Fill(DeskWindow w)
        {
            w.UpdateTime(DateTime.Now);
            if (w.Kind == "weather") { w.UpdateWeather(_weather, _s.WeatherCity); _ = RefreshWeather(false); }
            if (_snap != null) w.UpdateSnapshot(_snap);
        }

        /// <summary>Nowe odczyty czujników (te same co w oknie).</summary>
        public void Update(Snapshot snap)
        {
            bool battery = snap.Battery != null;
            if (battery != HasBattery && battery) { HasBattery = true; if (_s.DeskEnabled) Sync(); }
            _snap = snap;
            if (!ScreenState.On || _windows.Count == 0) return;
            if ((DateTime.UtcNow - _snapAt).TotalSeconds < (SavingBattery() ? 15 : 1.8)) return;
            _snapAt = DateTime.UtcNow;
            foreach (var k in new[] { "hardware", "battery" })
                if (_windows.TryGetValue(k, out var w) && !w.IsCovered()) w.UpdateSnapshot(snap);
        }

        /// <summary>Nowe miasto w ustawieniach.</summary>
        public void WeatherPlaceChanged()
        {
            _weather = null;
            _weatherAt = _weatherTry = DateTime.MinValue;
            if (_windows.TryGetValue("weather", out var w)) w.UpdateWeather(null, _s.WeatherCity);
            _ = RefreshWeather(true);
        }

        private async Task RefreshWeather(bool force)
        {
            if (_weatherBusy || _s.WeatherLat is not { } lat || _s.WeatherLon is not { } lon || !_windows.TryGetValue("weather", out var w)) return;
            var now = DateTime.UtcNow;
            // co 45 minut; po błędzie następna próba za 5 minut; zasłonięty widżet poczeka, aż będzie go widać
            if (!force && ((now - _weatherAt).TotalMinutes < 45 || (now - _weatherTry).TotalMinutes < 5 || (_weather != null && w.IsCovered()))) return;
            _weatherBusy = true;
            _weatherTry = now;
            try
            {
                var r = await Weather.Get(lat, lon, Metric);
                if (r != null && _s.WeatherLat == lat && _s.WeatherLon == lon)
                {
                    _weather = r;
                    _weatherAt = now;
                    if (_windows.TryGetValue("weather", out var cur)) cur.UpdateWeather(r, _s.WeatherCity);
                }
            }
            catch (Exception ex)
            {
                Log.Write("Weather: " + ex.Message);
                // stara pogoda po kilku godzinach bez internetu tylko myli
                if (_weather != null && (now - _weatherAt).TotalHours > 6)
                {
                    _weather = null;
                    if (_windows.TryGetValue("weather", out var cur)) cur.UpdateWeather(null, _s.WeatherCity);
                }
            }
            finally { _weatherBusy = false; }
        }

        private static bool Metric
        {
            get { try { return RegionInfo.CurrentRegion.IsMetric; } catch { return true; } }
        }

        private static bool SavingBattery()
        {
            try { return GetSystemPowerStatus(out var p) && p.SystemStatusFlag == 1; }
            catch { return false; }
        }

        internal void OpenSettings() => SettingsRequested?.Invoke();
        internal void Hide(string kind) => HideRequested?.Invoke(kind);
        internal void ToggleLock() => LockToggled?.Invoke();

        private bool _disposed;
        public void Dispose()
        {
            _disposed = true;
            _minute.Stop();
            Loc.Changed -= Rebuild;
            Agenda.Changed -= OnEvents;
            Agenda.Keep(this, false);
            foreach (var w in _windows.Values.ToList()) w.Close();
            _windows.Clear();
            Files.Dispose();
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PowerStatus { public byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag; public int BatteryLifeTime, BatteryFullLifeTime; }
        [DllImport("kernel32.dll")] private static extern bool GetSystemPowerStatus(out PowerStatus status);
    }

    /// <summary>Cienki pasek 0..1; rysuje się od nowa tylko po zmianie wartości.</summary>
    internal sealed class BarView : FrameworkElement
    {
        public static readonly DependencyProperty FillProperty = DependencyProperty.Register(nameof(Fill), typeof(Brush), typeof(BarView), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
        public static readonly DependencyProperty TrackProperty = DependencyProperty.Register(nameof(Track), typeof(Brush), typeof(BarView), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
        public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(nameof(Value), typeof(double), typeof(BarView), new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));
        public Brush? Fill { get => (Brush?)GetValue(FillProperty); set => SetValue(FillProperty, value); }
        public Brush? Track { get => (Brush?)GetValue(TrackProperty); set => SetValue(TrackProperty, value); }
        public double Value { get => (double)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }

        public BarView(string fill)
        {
            Height = 5;
            SetResourceReference(FillProperty, fill);
            SetResourceReference(TrackProperty, "TrackOffBrush");
        }

        protected override void OnRender(DrawingContext dc)
        {
            double r = ActualHeight / 2, w = ActualWidth;
            if (w <= 0) return;
            dc.DrawRoundedRectangle(Track, null, new Rect(0, 0, w, ActualHeight), r, r);
            double f = Math.Clamp(Value, 0, 1) * w;
            if (f > 0.5) dc.DrawRoundedRectangle(Fill, null, new Rect(0, 0, Math.Max(f, ActualHeight), ActualHeight), r, r);
        }
    }

    /// <summary>Okno jednego widżetu: bez ramki, pod wszystkimi oknami, nie zabiera fokusu.</summary>
    internal sealed class DeskWindow : Window, IDeskItem
    {
        private const double CardWidth = 268;
        private static readonly Thickness Room = new(18, 15, 18, 16);
        private readonly AppSettings _s;
        private readonly DesktopWidgets _owner;
        private readonly Border _bg, _root;
        private IntPtr _hwnd;
        private bool _drag, _placed;
        private Point _grab;
        private double _x, _y;      // miejsce widżetu; okno może stać o parę punktów dalej (ochrona OLED)

        public string Kind { get; }

        // części zależne od rodzaju
        private TextBlock? _big, _sub, _title, _feels;
        private StackPanel? _rows;
        private IconView? _icon;
        private BarView? _bar;
        private readonly Dictionary<string, (TextBlock Value, BarView Bar)> _parts = new();
        private DateTime _calendarDay;
        private WeatherNow? _weather;
        private CountdownView? _count;
        private PhotoView? _photo;

        public DeskWindow(string kind, AppSettings s, DesktopWidgets owner)
        {
            Kind = kind;
            _s = s;
            _owner = owner;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowInTaskbar = false;
            ShowActivated = false;
            Focusable = false;
            ResizeMode = ResizeMode.NoResize;
            SizeToContent = SizeToContent.WidthAndHeight;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Title = "Watted " + kind;
            UseLayoutRounding = true;
            SetResourceReference(FontFamilyProperty, "UiFont");
            SetResourceReference(ForegroundProperty, "TextBrush");

            _bg = new Border { CornerRadius = new CornerRadius(16), BorderThickness = new Thickness(1) };
            _bg.SetResourceReference(Border.BackgroundProperty, "BgBrush");
            _bg.SetResourceReference(Border.BorderBrushProperty, "CardBorderBrush");
            _root = new Border { Width = CardWidth, Padding = Room };
            Content = new Grid { Children = { _bg, _root } };
            Build();
            ApplyLook();

            SourceInitialized += (_, _) =>
            {
                _hwnd = new WindowInteropHelper(this).Handle;
                TaskbarNative.MakeToolWindow(_hwnd, topmost: false);
                // właścicielem jest pulpit: widżet zostaje na miejscu także po "Pokaż pulpit" (Win+D)
                // (bez pulpitu - żadnego: ukryty właściciel z WPF nie pozwoliłby zejść pod inne okna)
                SetWindowLongPtr(_hwnd, -8 /*GWLP_HWNDPARENT*/, FindWindow("Progman", null));
                HwndSource.FromHwnd(_hwnd)?.AddHook(Hook);
                if (Kind == "photo") Drops.Accept(_hwnd);
                Sink();
            };
            MouseLeftButtonDown += OnDown;
            MouseMove += OnMove;
            MouseLeftButtonUp += OnUp;
            LostMouseCapture += (_, _) => EndDrag();
            MouseRightButtonUp += (_, e) => { if (!e.Handled) Menu(); };
            SizeChanged += (_, _) =>
            {
                if (!_placed || _drag) return;
                if (HasOwnPlace) KeepInside();
                _owner.Arrange();
            };
        }

        // ------------------------------------------------------------------ położenie

        public DeskRect Bounds => new(_x, _y, ActualWidth, ActualHeight);
        public bool IsPlaced => IsLoaded;

        private void Go(double x, double y)
        {
            (_x, _y) = (x, y);
            Follow();
        }

        public void Follow()
        {
            double x = _x + _owner.Drift.X, y = _y + _owner.Drift.Y;
            if (Math.Abs(x - Left) > 0.1) Left = x;
            if (Math.Abs(y - Top) > 0.1) Top = y;
        }

        /// <summary>Użytkownik przesunął ten widżet - Watted go już nie układa.</summary>
        public bool HasOwnPlace => DeskSpot.Saved(_s, Kind) != null;

        public void ShowPlaced()
        {
            (Left, Top) = (_x, _y) = (DeskSpot.Work.Right + 4000, DeskSpot.Work.Y);   // najpierw poza ekranem: rozmiar jest znany dopiero po ułożeniu
            Opacity = 0;
            Show();
            UpdateLayout();
            if (DeskSpot.Saved(_s, Kind) is { } p) { Go(p.X, p.Y); KeepInside(); }
            _placed = true;
            // pokazane okno trafia na wierzch - od razu pod wszystkie, i jeszcze raz po pierwszym narysowaniu
            Sink();
            var later = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
            later.Tick += (_, _) => { later.Stop(); Sink(); };
            later.Start();
            if (Anim.Enabled) BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(260)) { FillBehavior = System.Windows.Media.Animation.FillBehavior.Stop });
            Opacity = 1;
        }

        public void PlaceFree(List<DeskRect> taken)
        {
            var (x, y) = DeskLayout.Place(ActualWidth, ActualHeight, taken, DeskSpot.Work);
            Go(x, y);
        }

        private void KeepInside()
        {
            var (x, y) = DeskSpot.Inside(Bounds);
            Go(x, y);
        }

        private Point MousePos()
        {
            var (x, y) = TaskbarNative.CursorPos();
            double k = _hwnd != IntPtr.Zero ? TaskbarNative.DpiScale(_hwnd) : 1;
            return new Point(x / k, y / k);
        }

        private void OnDown(object sender, MouseButtonEventArgs e)
        {
            if (Kind == "weather" && _s.WeatherLat == null || Kind == "countdown" && _s.DeskCountDate.Length == 0) { _owner.OpenSettings(); return; }
            if (_s.DeskLocked) return;
            var c = MousePos();
            _grab = new Point(c.X - _x, c.Y - _y);
            _drag = CaptureMouse();
        }

        private void OnMove(object sender, MouseEventArgs e)
        {
            if (!_drag) return;
            var c = MousePos();
            var r = new DeskRect(c.X - _grab.X, c.Y - _grab.Y, ActualWidth, ActualHeight);
            // Alt = bez przyciągania
            var (x, y) = (Keyboard.Modifiers & ModifierKeys.Alt) != 0 ? (r.X, r.Y) : DeskLayout.Snap(r, _owner.Others(this), DeskSpot.AreaFor(r));
            Go(x, y);
        }

        private void OnUp(object sender, MouseButtonEventArgs e) { if (_drag) ReleaseMouseCapture(); }

        private void EndDrag()
        {
            if (!_drag) return;
            _drag = false;
            DeskSpot.Save(_s, Kind, _x, _y);
            Sink();
            _owner.Arrange();
        }

        private void Menu()
        {
            var m = new ContextMenu();
            void Add(string text, Action run, bool check = false)
            {
                var i = new MenuItem { Header = text, IsChecked = check };
                i.Click += (_, _) => run();
                m.Items.Add(i);
            }
            if (Kind == "photo")
            {
                Add(Loc.T("DkPhotoPick"), () => _photo?.Pick());
                m.Items.Add(new Separator());
            }
            Add(Loc.T("DkLock"), _owner.ToggleLock, _s.DeskLocked);
            Add(Loc.T("DkHide"), () => _owner.Hide(Kind));
            Add(Loc.T("DkSettings"), _owner.OpenSettings);
            m.PlacementTarget = this;
            _owner.Show(m);
        }

        public void ApplyLook()
        {
            double k = _s.DeskScale / 100.0;
            ((FrameworkElement)Content).LayoutTransform = Math.Abs(k - 1) < 0.001 ? Transform.Identity : new ScaleTransform(k, k);
            // całkiem przezroczyste tło przepuszczałoby kliknięcia i nie dałoby się go złapać
            _bg.Opacity = Math.Clamp(_s.DeskOpacity / 100.0, 0.02, 1);
            _root.Cursor = _s.DeskLocked ? Cursors.Arrow : Cursors.SizeAll;
        }

        // ------------------------------------------------------------------ zawsze pod oknami

        internal void Sink() => SetWindowPos(_hwnd, new IntPtr(1) /*BOTTOM*/, 0, 0, 0, 0, 0x1 | 0x2 | 0x10 /*NOSIZE NOMOVE NOACTIVATE*/);

        private IntPtr Hook(IntPtr hwnd, int msg, IntPtr w, IntPtr l, ref bool handled)
        {
            if (msg == 0x0021) { handled = true; return new IntPtr(3); }   // WM_MOUSEACTIVATE: MA_NOACTIVATE
            if (msg == Drops.Message)
            {
                handled = true;
                var files = Drops.Read(w);
                Dispatcher.BeginInvoke(() => { if (files.FirstOrDefault(System.IO.File.Exists) is { } file) _photo?.Use(file); });
                return IntPtr.Zero;
            }
            if (msg == 0x0046 && l != IntPtr.Zero)                          // WM_WINDOWPOSCHANGING
            {
                var p = Marshal.PtrToStructure<WindowPos>(l);
                if ((p.Flags & 0x4) == 0) { p.After = new IntPtr(1); Marshal.StructureToPtr(p, l, false); }
            }
            return IntPtr.Zero;
        }

        /// <summary>Czy widżet zasłania inne okno (sprawdzane w pięciu punktach) albo jest poza ekranem.</summary>
        public bool IsCovered()
        {
            if (_hwnd == IntPtr.Zero || !IsVisible) return true;
            var r = TaskbarNative.WindowRect(_hwnd);
            int dx = Math.Max(1, (r.Right - r.Left) / 6), dy = Math.Max(1, (r.Bottom - r.Top) / 6);
            foreach (var (x, y) in new[] { ((r.Left + r.Right) / 2, (r.Top + r.Bottom) / 2), (r.Left + dx, r.Top + dy), (r.Right - dx, r.Top + dy), (r.Left + dx, r.Bottom - dy), (r.Right - dx, r.Bottom - dy) })
                if (WindowFromPoint(new PointI { X = x, Y = y }) == _hwnd) return false;
            return true;
        }

        // ------------------------------------------------------------------ zawartość

        private static TextBlock Text(double size, string brush = "TextBrush", FontWeight? weight = null, bool number = false)
        {
            var t = new TextBlock { FontSize = size, FontWeight = weight ?? FontWeights.Normal, TextTrimming = TextTrimming.CharacterEllipsis };
            t.SetResourceReference(TextBlock.ForegroundProperty, brush);
            if (number)
            {
                t.SetResourceReference(TextBlock.FontFamilyProperty, "NumberFont");
                t.Typography.NumeralAlignment = FontNumeralAlignment.Tabular;
            }
            return t;
        }

        private static IconView Glyph(double size, string brush)
        {
            var i = new IconView { Width = size, Height = size };
            i.SetResourceReference(IconView.StrokeProperty, brush);
            return i;
        }

        public void Build()
        {
            _parts.Clear();
            _rows = null; _icon = null; _bar = null; _big = _sub = _title = _feels = null;
            _calendarDay = default;
            _count = null; _photo = null;
            _root.Padding = Room;
            var body = new StackPanel();
            switch (Kind)
            {
                case "clock":
                    _big = Text(54, weight: FontWeights.SemiBold, number: true);
                    _big.Margin = new Thickness(-2, -10, 0, -4);
                    _sub = Text(15, "MutedBrush");
                    body.Children.Add(_big);
                    body.Children.Add(_sub);
                    break;
                case "calendar":
                    _title = Text(15, weight: FontWeights.SemiBold);
                    _title.Margin = new Thickness(0, 0, 0, 10);
                    body.Children.Add(_title);
                    _rows = new StackPanel();
                    body.Children.Add(_rows);
                    break;
                case "weather":
                {
                    var top = new DockPanel();
                    _icon = Glyph(44, "AccentBrush");
                    _icon.VerticalAlignment = VerticalAlignment.Center;
                    DockPanel.SetDock(_icon, Dock.Right);
                    top.Children.Add(_icon);
                    var left = new StackPanel();
                    _title = Text(14, "MutedBrush");
                    _big = Text(38, weight: FontWeights.SemiBold, number: true);
                    _big.Margin = new Thickness(-1, -3, 0, -2);
                    _feels = Text(12.5, "MutedBrush");
                    _feels.VerticalAlignment = VerticalAlignment.Bottom;
                    _feels.Margin = new Thickness(9, 0, 0, 8);
                    left.Children.Add(_title);
                    left.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Children = { _big, _feels } });
                    top.Children.Add(left);
                    body.Children.Add(top);
                    _sub = Text(13.5);
                    _sub.TextWrapping = TextWrapping.Wrap;
                    body.Children.Add(_sub);
                    _rows = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
                    body.Children.Add(_rows);
                    break;
                }
                case "hardware":
                {
                    var top = new DockPanel();
                    _big = Text(24, weight: FontWeights.SemiBold, number: true);
                    DockPanel.SetDock(_big, Dock.Right);
                    top.Children.Add(_big);
                    _title = Text(15, weight: FontWeights.SemiBold);
                    _title.VerticalAlignment = VerticalAlignment.Center;
                    top.Children.Add(_title);
                    body.Children.Add(top);
                    _rows = new StackPanel();
                    body.Children.Add(_rows);
                    _title.Text = Loc.T("Total");
                    break;
                }
                case "battery":
                {
                    var top = new DockPanel();
                    _big = Text(24, weight: FontWeights.SemiBold, number: true);
                    DockPanel.SetDock(_big, Dock.Right);
                    top.Children.Add(_big);
                    _title = Text(15, weight: FontWeights.SemiBold);
                    _title.VerticalAlignment = VerticalAlignment.Center;
                    _title.Text = Loc.T("OvBattery");
                    top.Children.Add(_title);
                    body.Children.Add(top);
                    _bar = new BarView("HealthBrush") { Margin = new Thickness(0, 9, 0, 9) };
                    body.Children.Add(_bar);
                    _sub = Text(13, "MutedBrush");
                    body.Children.Add(_sub);
                    break;
                }
                case "note":
                    body.Children.Add(new NoteView(_s, () => Activate()));
                    break;
                case "countdown":
                    body.Children.Add(_count = new CountdownView(_s, (size, brush, number) => Text(size, brush, number: number)));
                    break;
                case "photo":
                    body.Children.Add(_photo = new PhotoView(_s, CardWidth - 2, full => _root.Padding = full ? new Thickness(1) : Room));
                    _photo.Picked += _owner.Changed;
                    break;
            }
            _root.Child = body;
        }

        public void UpdateTime(DateTime now)
        {
            var c = Loc.Culture;
            if (Kind == "clock" && _big != null && _sub != null)
            {
                _big.Text = now.ToString("t", CultureInfo.CurrentCulture);   // 12- albo 24-godzinny, jak w Windows
                _sub.Text = Cap(now.ToString(c.TwoLetterISOLanguageName == "pl" ? "dddd, d MMMM" : "dddd, MMMM d", c));
            }
            if (Kind == "calendar" && _calendarDay != now.Date) Calendar(now.Date, c);
            _count?.Update(now);
        }

        private static string Cap(string s) => s.Length == 0 ? s : char.ToUpper(s[0], Loc.Culture) + s[1..];

        private void Calendar(DateTime day, CultureInfo c)
        {
            if (_title == null || _rows == null) return;
            _calendarDay = day;
            _title.Text = Cap(day.ToString("MMMM yyyy", c));
            _rows.Children.Clear();
            var g = new Grid();
            for (int i = 0; i < 7; i++) g.ColumnDefinitions.Add(new ColumnDefinition());
            var start = c.DateTimeFormat.FirstDayOfWeek;
            var first = new DateTime(day.Year, day.Month, 1);
            int shift = ((int)first.DayOfWeek - (int)start + 7) % 7, days = DateTime.DaysInMonth(day.Year, day.Month);
            int rows = (shift + days + 6) / 7;
            for (int r = 0; r <= rows; r++) g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(r == 0 ? 24 : 28) });
            for (int i = 0; i < 7; i++)
            {
                var h = Text(12, "MutedBrush");
                h.Text = c.DateTimeFormat.ShortestDayNames[((int)start + i) % 7].TrimEnd('.');
                Put(g, h, 0, i);
            }
            var events = Agenda.Any ? Agenda.Between(first, first.AddDays(days)) : Array.Empty<CalEvent>();
            for (int d = 1; d <= days; d++)
            {
                int cell = shift + d - 1;
                bool today = d == day.Day;
                if (today)
                {
                    var dot = new Border { Width = 26, Height = 26, CornerRadius = new CornerRadius(8), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                    dot.SetResourceReference(Border.BackgroundProperty, "AccentBrush");
                    Put(g, dot, 1 + cell / 7, cell % 7);
                }
                var t = Text(13, today ? "OnAccentBrush" : "TextBrush", today ? FontWeights.SemiBold : null, number: true);
                t.Text = d.ToString(c);
                Put(g, t, 1 + cell / 7, cell % 7);
                // kropki podłączonych kalendarzy, jak w panelu zegara
                var marks = events.Where(e => e.On(first.AddDays(d - 1))).Select(e => e.Source).Distinct().Take(3).ToList();
                if (marks.Count == 0) continue;
                var dots = new StackPanel { Orientation = Orientation.Horizontal };
                foreach (int m in marks)
                {
                    var mark = new System.Windows.Shapes.Ellipse { Width = 4, Height = 4, Margin = new Thickness(1, 0, 1, today ? 3 : 0), Fill = new SolidColorBrush(CalendarVM.Color(m)) };
                    if (today) mark.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "OnAccentBrush");
                    dots.Children.Add(mark);
                }
                Put(g, dots, 1 + cell / 7, cell % 7);
                dots.VerticalAlignment = VerticalAlignment.Bottom;
            }
            _rows.Children.Add(g);

            static void Put(Grid g, FrameworkElement e, int row, int col)
            {
                e.HorizontalAlignment = HorizontalAlignment.Center;
                e.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetRow(e, row);
                Grid.SetColumn(e, col);
                g.Children.Add(e);
            }
        }

        public void UpdateWeather(WeatherNow? w, string city)
        {
            if (Kind != "weather" || _title == null || _big == null || _sub == null || _icon == null || _rows == null) return;
            if (w != null && ReferenceEquals(w, _weather) && _title.Text == city) return;
            _weather = w;
            _rows.Children.Clear();
            _rows.Visibility = w == null ? Visibility.Collapsed : Visibility.Visible;
            _icon.Visibility = w == null ? Visibility.Collapsed : Visibility.Visible;
            bool none = _s.WeatherLat == null;
            _title.Text = none ? Loc.T("DkWeather") : city;
            if (w == null)
            {
                _big.Text = none ? "" : "—";
                _big.Visibility = none ? Visibility.Collapsed : Visibility.Visible;
                _sub.Text = Loc.T(none ? "DkPickCity" : "DkWeatherWait");
                if (_feels != null) _feels.Text = "";
                return;
            }
            var c = Loc.Culture;
            string Deg(double v) => Math.Round(v).ToString("0", c).Replace("-0", "0") + "°";
            var (icon, text) = Weather.Describe(w.Code, w.Day);
            _icon.Data = TryFindResource(icon) as Geometry;
            _big.Visibility = Visibility.Visible;
            _big.Text = Deg(w.Temp);
            _sub.Text = Loc.T(text);
            if (_feels != null) _feels.Text = Math.Abs(w.Feels - w.Temp) >= 2 ? Loc.F("DkFeels", Deg(w.Feels)) : "";
            var next = w.Days.Where(d => d.Date.Date >= DateTime.Today).Take(4).ToList();
            if (next.Count == 0) return;
            var g = new Grid();
            for (int i = 0; i < next.Count; i++)
            {
                g.ColumnDefinitions.Add(new ColumnDefinition());
                var d = next[i];
                var col = new StackPanel();
                var name = Text(12, "MutedBrush");
                name.Text = d.Date.Date == DateTime.Today ? Loc.T("DkToday") : Cap(d.Date.ToString("ddd", c).TrimEnd('.'));
                name.HorizontalAlignment = HorizontalAlignment.Center;
                var ic = Glyph(20, "MutedBrush");
                ic.Data = TryFindResource(Weather.Describe(d.Code, true).Icon) as Geometry;
                ic.Margin = new Thickness(0, 5, 0, 4);
                var max = Text(13, weight: FontWeights.SemiBold, number: true);
                max.Text = Deg(d.Max);
                max.HorizontalAlignment = HorizontalAlignment.Center;
                var min = Text(12, "MutedBrush", number: true);
                min.Text = Deg(d.Min);
                min.HorizontalAlignment = HorizontalAlignment.Center;
                foreach (var e in new UIElement[] { name, ic, max, min }) col.Children.Add(e);
                Grid.SetColumn(col, i);
                g.Children.Add(col);
            }
            _rows.Children.Add(g);
        }

        public void UpdateSnapshot(Snapshot s)
        {
            var c = Loc.Culture;
            if (Kind == "battery" && s.Battery is { } b && _big != null && _bar != null && _sub != null)
            {
                double p = b.ChargePercent ?? 0;
                _big.Text = Math.Round(p).ToString("0", c) + " %";
                _bar.SetResourceReference(BarView.FillProperty, p <= 20 && !b.OnAcPower ? "ErrTextBrush" : "HealthBrush");
                _bar.Value = Math.Round(p) / 100;
                string state = b.IsCharging ? Loc.T("DkCharging") : b.OnAcPower ? Loc.T("DkPlugged") : Loc.T("DkOnBattery");
                if (b.TimeEstimate is { TotalMinutes: > 1 } t && !(b.OnAcPower && !b.IsCharging))
                {
                    // co 5 minut wystarczy - dokładniejszy szacunek i tak skacze
                    var r = TimeSpan.FromMinutes(Math.Round(t.TotalMinutes / 5) * 5);
                    state += " · " + ((int)r.TotalHours > 0 ? (int)r.TotalHours + " h " : "") + r.Minutes + " min";
                }
                _sub.Text = state;
            }
            if (Kind != "hardware" || _big == null || _rows == null) return;
            _big.Text = s.TotalWatts is { } w ? Math.Round(w).ToString("0", c) + " W" : "—";
            int cpu = 0, gpu = 0;
            int gpus = s.Components.Count(x => x.Kind == ComponentKind.Gpu);
            foreach (var x in s.Components)
            {
                if (x.Kind == ComponentKind.Rest) continue;
                bool isCpu = x.Kind == ComponentKind.Cpu;
                int n = isCpu ? cpu++ : gpu++;
                Part(x.Id, isCpu ? Loc.T("DkCpu") : gpus > 1 ? Loc.T("DkGpu") + " " + (n + 1).ToString(c) : Loc.T("DkGpu"),
                     isCpu ? "AccentBrush" : "GpuBrush", x.LoadPercent,
                     x.TemperatureC is { } t ? Math.Round(t).ToString("0", c) + "°" : "");
            }
            if (Ram() is { } ram) Part("ram", "RAM", "RestBrush", ram, "");
        }

        private void Part(string id, string name, string brush, double? load, string extra)
        {
            if (!_parts.TryGetValue(id, out var p))
            {
                var row = new DockPanel { Margin = new Thickness(0, 11, 0, 6) };
                var val = Text(13, weight: FontWeights.SemiBold, number: true);
                DockPanel.SetDock(val, Dock.Right);
                row.Children.Add(val);
                var lab = Text(13, "MutedBrush");
                lab.Text = name;
                row.Children.Add(lab);
                p = (val, new BarView(brush));
                _rows!.Children.Add(row);
                _rows.Children.Add(p.Bar);
                _parts[id] = p;
            }
            string l = load is { } v ? Math.Round(v).ToString("0", Loc.Culture) + " %" : "";
            p.Value.Text = extra.Length > 0 && l.Length > 0 ? extra + "   " + l : extra + l;
            p.Bar.Value = Math.Round(load ?? 0) / 100;
        }

        private static double? Ram()
        {
            var m = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
            return GlobalMemoryStatusEx(ref m) ? m.Load : null;
        }

        [StructLayout(LayoutKind.Sequential)] private struct WindowPos { public IntPtr Hwnd, After; public int X, Y, Cx, Cy; public uint Flags; }
        [StructLayout(LayoutKind.Sequential)] private struct PointI { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)]
        private struct MemoryStatus { public uint Length, Load; public ulong TotalPhys, AvailPhys, TotalPage, AvailPage, TotalVirtual, AvailVirtual, AvailExtended; }
        [DllImport("kernel32.dll")] private static extern bool GlobalMemoryStatusEx(ref MemoryStatus m);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindow(string cls, string? name);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr value);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(PointI p);
    }
}
