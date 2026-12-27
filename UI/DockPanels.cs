using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using Watted.Core;

namespace Watted.UI
{
    /// <summary>
    /// Panel otwierany z zasobnika Watted (zegar, ikony systemu), tuż nad nim. Wygląda jak pasek głośności: te same kolory,
    /// suwaki i wejście. Zamyka się po kliknięciu poza nim albo ponownym kliknięciem w zasobnik.
    /// Panel nie zabiera fokusu - aktywny zostaje pasek zadań, więc automatycznie chowany pasek nie znika,
    /// dopóki panel jest otwarty (tak samo jak przy panelach Windows).
    /// </summary>
    public abstract class DockFlyout : Window
    {
        /// <summary>Zapas wokół karty na odbicie animacji i jej odstęp od paska.</summary>
        private const double Room = 16, Gap = 10;
        /// <summary>Wysokość okna: stała, bo rośnie i maleje sama karta. Puste miejsce nad nią jest przezroczyste także dla myszy.</summary>
        private const double Tall = 780;
        protected const int EnterAfter = 110;
        protected readonly bool Light;
        protected readonly SolidColorBrush Fg, Fg2, Subtle, Hover, Accent, OnAccent;
        private readonly MorphCard _card;
        private double _from;
        private bool _closing, _armed;
        private readonly DispatcherTimer _watch;
        private IntPtr _prevForeground, _hook;
        private long _settle;       // do kiedy zmiana okna na pierwszym planie to jeszcze znikające menu Start
        private TaskbarNative.WinEventDelegate? _hookProc;

        /// <summary>Zasobnik, nad którym staje panel (px ekranu); null - przy prawej krawędzi paska.</summary>
        public Func<(int L, int T, int R, int B)?>? Anchor { get; set; }

        protected DockFlyout(double width)
        {
            Light = ThemeManager.Style.Light;
            SolidColorBrush Of(string key) => (SolidColorBrush)Application.Current.FindResource(key);
            Fg = Of("TextBrush");
            Fg2 = Of("MutedBrush");
            Subtle = Of("ChipBrush");
            Hover = Of("NavSelectedBrush");
            Accent = Of("AccentBrush");
            OnAccent = Of("OnAccentBrush");

            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            Width = width + 2 * Room;
            Height = Tall;
            Left = -30000;
            Top = -30000;
            Title = "Watted";

            _card = new MorphCard(Of("PopupBrush"), Of("CardBorderBrush"), new Thickness(18, 16, 18, 14))
            {
                Width = width, Margin = new Thickness(Room), Gap = Gap, VerticalAlignment = VerticalAlignment.Bottom,
            };
            TextElement.SetForeground(_card, Fg);
            TextElement.SetFontFamily(_card, new FontFamily("Segoe UI Variable Text, Segoe UI"));
            Content = new Grid { Children = { _card } };

            SourceInitialized += (_, _) =>
            {
                var h = new WindowInteropHelper(this).Handle;
                long ex = GetWindowLongPtr(h, -20).ToInt64();
                ex = (ex | 0x80 /*TOOLWINDOW*/ | 0x08000000 /*NOACTIVATE*/) & ~0x40000L /*APPWINDOW*/;
                SetWindowLongPtr(h, -20, new IntPtr(ex));
            };
            Loaded += (_, _) =>
            {
                Place();
                _card.Open(_from);
                Enter();
                // aktywny zostaje pasek zadań: automatycznie chowany pasek nie schowa się pod otwartym panelem
                _prevForeground = Environment.TickCount64 < _settle ? IntPtr.Zero : GetForegroundWindow();
                var tray = TaskbarNative.TaskbarHandle();
                if (tray != IntPtr.Zero && _prevForeground != tray) SetForegroundWindow(tray);
                // inne okno na pierwszym planie (klik w aplikację, pulpit, menu Start) = zamknięcie
                // (sam panel też bywa na pierwszym planie - przy wpisywaniu hasła sieci)
                var own = new WindowInteropHelper(this).Handle;
                _hookProc = (_, _, hwnd, _, _, _, _) =>
                {
                    if (hwnd == TaskbarNative.TaskbarHandle() || hwnd == own) return;
                    if (Environment.TickCount64 >= _settle) { Dispatcher.BeginInvoke(new Action(SafeClose)); return; }
                    // menu Start oddało miejsce oknu, które było pod nim: tam wróci fokus po zamknięciu panelu
                    _prevForeground = hwnd;
                    Dispatcher.BeginInvoke(new Action(() => { if (!_closing) SetForegroundWindow(TaskbarNative.TaskbarHandle()); }));
                };
                _hook = TaskbarNative.HookForeground(_hookProc);
            };
            // klik myszą poza panelem (także w pasek) zamyka go
            _watch = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(30) };
            _watch.Tick += (_, _) =>
            {
                if (!IsLoaded) return;
                bool down = (GetAsyncKeyState(0x01) & 0x8000) != 0 || (GetAsyncKeyState(0x02) & 0x8000) != 0;
                if (!_armed) { _armed = !down; return; } // klik, który otworzył panel, jeszcze trwa
                if (!down) return;
                var p = TaskbarNative.CursorPos();
                if (!_card.Shape.Contains(_card.PointFromScreen(new Point(p.X, p.Y)))) SafeClose();
            };
            _watch.Start();
            Closed += (_, _) =>
            {
                _watch.Stop();
                TaskbarNative.Unhook(_hook);
                _hook = IntPtr.Zero;
            };
        }

        protected void SetBody(UIElement body) => _card.Body = body;

        /// <summary>
        /// Panel w miejsce otwartego menu Start, jak w Windows. Samo by nie zniknęło, bo klik w pasek zadań go nie zamyka.
        /// </summary>
        public void ReplaceStart()
        {
            _settle = Environment.TickCount64 + 700;
            _prevForeground = IntPtr.Zero;
            SystemControls.CloseStart();
            // gdyby Windows zamykał je akurat sam, klawisz otworzyłby je z powrotem
            var check = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
            check.Tick += (_, _) => { check.Stop(); if (!_closing && SystemControls.IsStartOpen()) SystemControls.CloseStart(); };
            check.Start();
        }

        // ------------------------------------------------------------------ klawiatura (hasło sieci)

        /// <summary>
        /// Panel normalnie nie zabiera fokusu (pasek zostaje aktywny). Do wpisania hasła musi go dostać na chwilę.
        /// </summary>
        protected void TakeKeyboard(IInputElement target)
        {
            try
            {
                var h = new WindowInteropHelper(this).Handle;
                long ex = GetWindowLongPtr(h, -20).ToInt64();
                if ((ex & 0x08000000) != 0) SetWindowLongPtr(h, -20, new IntPtr(ex & ~0x08000000L));
                SetForegroundWindow(h);
                Activate();
                Keyboard.Focus(target);
            }
            catch (Exception ex) { Log.Write("Dock panel keyboard", ex); }
        }

        /// <summary>Po wpisaniu hasła: fokus z powrotem na pasek (automatycznie chowany pasek zostaje widoczny).</summary>
        protected void ReturnKeyboard()
        {
            try
            {
                var h = new WindowInteropHelper(this).Handle;
                long ex = GetWindowLongPtr(h, -20).ToInt64();
                if ((ex & 0x08000000) == 0) SetWindowLongPtr(h, -20, new IntPtr(ex | 0x08000000));
                var tray = TaskbarNative.TaskbarHandle();
                if (tray != IntPtr.Zero && GetForegroundWindow() == h) SetForegroundWindow(tray);
            }
            catch { }
        }

        /// <summary>Kiedy panel zamknął się sam (klik poza nim) - żeby ten sam klik w zasobnik nie otworzył go od razu znowu.</summary>
        public DateTime ClosedAt { get; private set; }

        /// <summary>Otwarty i nie zwija się właśnie.</summary>
        public bool IsOpen => IsVisible && !_closing;

        public void SafeClose()
        {
            if (_closing) return;
            _closing = true;
            ClosedAt = DateTime.UtcNow;
            // zamknięty drugim kliknięciem w zasobnik: fokus wraca tam, gdzie był (klik w inne okno ustawia go sam)
            try
            {
                var tray = TaskbarNative.TaskbarHandle();
                if (GetForegroundWindow() == tray)
                {
                    // po menu Start nie wiadomo, co było przed nim
                    var back = _prevForeground != IntPtr.Zero && IsWindow(_prevForeground) ? _prevForeground : TaskbarNative.TopWindow();
                    if (back != IntPtr.Zero && back != tray) SetForegroundWindow(back);
                }
            }
            catch { }
            _watch.Stop();
            TaskbarNative.Unhook(_hook);
            _hook = IntPtr.Zero;
            _card.Close(_from, () => { try { Close(); } catch (InvalidOperationException) { } });
        }

        /// <summary>Nad zasobnikiem (wyrównany do jego prawej krawędzi), przy pasku u góry - pod nim.</summary>
        private void Place()
        {
            try
            {
                var h = new WindowInteropHelper(this).Handle;
                if (h == IntPtr.Zero || _closing) return;
                double scale = TaskbarNative.DpiScale(h);
                int w = (int)Math.Ceiling(Width * scale), ht = (int)Math.Ceiling(Tall * scale);
                int pad = (int)Math.Round(Room * scale), gap = (int)Math.Round(Gap * scale);
                var tb = TaskbarNative.Get();
                var island = Anchor?.Invoke();
                var mon = TaskbarNative.BarScreen(TaskbarNative.TaskbarHandle());
                bool top = tb?.Edge == TaskbarNative.Edge.Top;
                var (left, over, right, under) = island ?? (tb is { Bounds: var b } ? (b.Right - gap - w / 2, b.Top, b.Right - gap, b.Bottom) : (mon.Right - gap - w / 2, mon.Bottom, mon.Right - gap, mon.Bottom));
                // przy niskim ekranie okno kończy się na jego krawędzi, a karta mieści się w oknie
                ht = Math.Min(ht, (top ? mon.Bottom - under : over - mon.Top) - gap + pad);
                int x = Math.Clamp(right - w + pad, mon.Left - pad + gap, Math.Max(mon.Left, mon.Right - w + pad - gap));
                _card.FromTop = top;
                _card.VerticalAlignment = top ? VerticalAlignment.Top : VerticalAlignment.Bottom;
                SetWindowPos(h, new IntPtr(-1), x, top ? under + gap - pad : over - gap - ht + pad, w, ht, 0x0010 /*NOACTIVATE*/);
                // karta wyrasta z miejsca kliknięcia w pasek
                var p = TaskbarNative.CursorPos();
                bool onBar = p.X >= left && p.X <= right && p.Y >= over && p.Y <= under;
                _from = ((onBar ? p.X : (left + right) / 2) - x - pad) / scale;
            }
            catch (Exception ex) { Log.Write("Dock panel position", ex); }
        }

        /// <summary>Treść wchodzi za rosnącą kartą.</summary>
        protected virtual void Enter() { }

        // ------------------------------------------------------------------ elementy wspólne

        protected static SolidColorBrush Frozen(Color c)
        {
            var b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }

        protected static readonly FontFamily IconFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");

        protected TextBlock Text(string s, double size, Brush? brush = null, FontWeight? weight = null) => new()
        {
            Text = s, FontSize = size, Foreground = brush ?? Fg, FontWeight = weight ?? FontWeights.Normal,
            VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
        };

        protected TextBlock Glyph(string g, double size = 16, Brush? brush = null) => new()
        {
            Text = g, FontFamily = IconFont, FontSize = size, Foreground = brush ?? Fg,
            VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center,
        };

        /// <summary>Płaski przycisk z podświetleniem pod kursorem.</summary>
        protected Border Clickable(UIElement child, Action onClick, Thickness padding, double radius = 6, Brush? normal = null)
        {
            var bg = normal ?? Brushes.Transparent;
            var b = new Border { Child = child, Padding = padding, CornerRadius = new CornerRadius(radius), Background = bg, Cursor = Cursors.Hand };
            b.MouseEnter += (_, _) => b.Background = normal != null ? Hover : Subtle;
            b.MouseLeave += (_, _) => b.Background = bg;
            b.MouseLeftButtonUp += (_, e) => { e.Handled = true; onClick(); };
            return b;
        }

        protected Border FooterButton(string glyph, string text, Action onClick)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            var g = Glyph(glyph, 13, Fg2);
            g.Margin = new Thickness(0, 0, 8, 0);
            row.Children.Add(g);
            row.Children.Add(Text(text, 12.5, Fg2));
            return Clickable(row, onClick, new Thickness(10, 7, 10, 7));
        }

        /// <summary>Przycisk z tekstem: główny (kolor akcentu) albo zwykły.</summary>
        protected Border ActionButton(string text, bool primary, Action onClick)
        {
            var t = Text(text, 13, primary ? OnAccent : Fg, primary ? FontWeights.SemiBold : FontWeights.Normal);
            var b = new Border
            {
                Child = t, Padding = new Thickness(14, 6, 14, 6), CornerRadius = new CornerRadius(6), Cursor = Cursors.Hand,
                Background = primary ? Accent : Subtle, Margin = new Thickness(6, 0, 0, 0), MinWidth = 72,
            };
            t.HorizontalAlignment = HorizontalAlignment.Center;
            b.MouseEnter += (_, _) => b.Opacity = 0.88;
            b.MouseLeave += (_, _) => b.Opacity = 1;
            b.MouseLeftButtonDown += (_, e) => e.Handled = true;
            b.MouseLeftButtonUp += (_, e) => { e.Handled = true; if (b.IsEnabled) onClick(); };
            b.IsEnabledChanged += (_, _) => b.Opacity = b.IsEnabled ? 1 : 0.45;
            return b;
        }

        /// <summary>Pole z zaznaczeniem i opisem.</summary>
        protected FrameworkElement CheckRow(string text, bool initial, Action<bool> changed)
        {
            bool on = initial;
            var tick = Glyph("\uE73E", 10, OnAccent);
            var box = new Border { Width = 18, Height = 18, CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1), Child = tick, Margin = new Thickness(0, 0, 8, 0) };
            void Paint()
            {
                box.Background = on ? Accent : Brushes.Transparent;
                box.BorderBrush = on ? Accent : Fg2;
                tick.Visibility = on ? Visibility.Visible : Visibility.Hidden;
            }
            Paint();
            var row = new StackPanel { Orientation = Orientation.Horizontal, Background = Brushes.Transparent, Cursor = Cursors.Hand, Margin = new Thickness(0, 8, 0, 0) };
            row.Children.Add(box);
            row.Children.Add(Text(text, 13));
            row.MouseLeftButtonDown += (_, e) => e.Handled = true;
            row.MouseLeftButtonUp += (_, e) => { e.Handled = true; on = !on; Paint(); changed(on); };
            return row;
        }

        /// <summary>
        /// Lista z przewijaniem (długie listy sieci / urządzeń). Sięga w margines karty, więc podświetlenie pozycji
        /// ma odstęp od tekstu, a pasek przewijania stoi przy krawędzi karty.
        /// </summary>
        protected static ScrollViewer Scroll(UIElement content, double maxHeight = 330) => new()
        {
            Content = content, MaxHeight = maxHeight, Focusable = false, Margin = new Thickness(-10, 0, -10, 0),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };

        protected static string Cap(string s) => string.IsNullOrEmpty(s) ? s : char.ToUpper(s[0], CultureInfo.CurrentCulture) + s[1..];

        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vk);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr h);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr h, int i);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern IntPtr SetWindowLongPtr(IntPtr h, int i, IntPtr v);
    }

    // ====================================================================== kalendarz

    /// <summary>
    /// Zegar: godzina, data i miesiąc, a z podłączonymi kalendarzami także wydarzenia - kropki pod dniami i lista wybranego dnia.
    /// </summary>
    public sealed class DockCalendarPanel : DockFlyout
    {
        private readonly CultureInfo _c = Loc.Dates;
        private readonly TextBlock _time, _date, _month;
        private readonly UniformGrid _days;
        private readonly DispatcherTimer _tick;
        private readonly StackPanel _root = new(), _list = new();
        private readonly Border _agenda;
        private readonly TextBlock _dayTitle;
        private DateTime _shown, _picked = DateTime.Today;

        /// <param name="settings">Otwiera stronę z kalendarzami w Watted.</param>
        public DockCalendarPanel(Action settings) : base(334)
        {
            var root = _root;

            _time = Text("", 34, weight: FontWeight.FromOpenTypeWeight(350));
            _date = Text("", 13, Fg2);
            _date.Margin = new Thickness(0, 0, 0, 12);
            root.Children.Add(_time);
            root.Children.Add(_date);
            root.Children.Add(new Border { Height = 1, Background = Subtle, Margin = new Thickness(-18, 0, -18, 10) });

            // nagłówek miesiąca ze strzałkami (jak w kalendarzu Windows)
            var head = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            var nav = new StackPanel { Orientation = Orientation.Horizontal };
            var up = Clickable(Glyph("", 12), () => Move(-1), new Thickness(9, 7, 9, 7));
            var down = Clickable(Glyph("", 12), () => Move(1), new Thickness(9, 7, 9, 7));
            nav.Children.Add(up);
            nav.Children.Add(down);
            DockPanel.SetDock(nav, Dock.Right);
            head.Children.Add(nav);
            _month = Text("", 14, weight: FontWeights.SemiBold);
            var monthBtn = Clickable(_month, () => { _shown = Today(); Fill(); }, new Thickness(6, 5, 6, 5));
            monthBtn.HorizontalAlignment = HorizontalAlignment.Left;
            monthBtn.ToolTip = Loc.T("DpToday");
            head.Children.Add(monthBtn);
            root.Children.Add(head);

            var names = new UniformGrid { Columns = 7, Margin = new Thickness(0, 0, 0, 2) };
            int first = (int)_c.DateTimeFormat.FirstDayOfWeek;
            for (int i = 0; i < 7; i++)
            {
                var t = Text(Cap(_c.DateTimeFormat.ShortestDayNames[(first + i) % 7]), 12, Fg2);
                t.HorizontalAlignment = HorizontalAlignment.Center;
                t.Margin = new Thickness(0, 4, 0, 4);
                names.Children.Add(t);
            }
            root.Children.Add(names);

            _days = new UniformGrid { Columns = 7, Rows = 6 };
            _days.MouseWheel += (_, e) => Move(e.Delta > 0 ? -1 : 1);
            root.Children.Add(_days);

            // --- wydarzenia wybranego dnia
            _dayTitle = Text("", 13, weight: FontWeights.SemiBold);
            _agenda = new Border
            {
                Visibility = Agenda.Any ? Visibility.Visible : Visibility.Collapsed,
                Child = new StackPanel
                {
                    Children =
                    {
                        new Border { Height = 1, Background = Subtle, Margin = new Thickness(-18, 10, -18, 12) },
                        _dayTitle, Scroll(_list, 190),
                    },
                },
            };
            root.Children.Add(_agenda);

            var foot = new DockPanel { Margin = new Thickness(-8, 10, -8, 0), LastChildFill = false };
            var gear = FooterButton("\uE713", "", () => { SafeClose(); settings(); });
            gear.ToolTip = Loc.T("WMenuSettings");
            DockPanel.SetDock(gear, Dock.Right);
            foot.Children.Add(gear);
            foot.Children.Add(FooterButton("\uEA8F", Loc.T("DpNotifications"), () => { SafeClose(); SystemControls.OpenCalendar(); }));
            root.Children.Add(new Border { Height = 1, Background = Subtle, Margin = new Thickness(-18, 10, -18, 0) });
            root.Children.Add(foot);
            SetBody(root);

            _shown = Today();
            Fill();
            UpdateTime();
            _tick = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(250) };
            _tick.Tick += (_, _) => UpdateTime();
            _tick.Start();
            Agenda.Changed += OnEvents;
            Agenda.Refresh();
            Closed += (_, _) => { _tick.Stop(); Agenda.Changed -= OnEvents; };
        }

        private void OnEvents() => Dispatcher.BeginInvoke(new Action(() => { if (IsVisible) Fill(); }));

        private static DateTime Today() => new(DateTime.Today.Year, DateTime.Today.Month, 1);

        private void Move(int months)
        {
            _shown = _shown.AddMonths(months);
            Fill();
            MorphCard.Enter(_days, 0, Math.Sign(months) * 24);
            MorphCard.Enter(_month, 0, Math.Sign(months) * 8);
        }

        /// <summary>Wiersze po kolei, a dni miesiąca falą od lewego górnego rogu.</summary>
        protected override void Enter()
        {
            MorphCard.Reveal(_root, delay: EnterAfter, step: 20);
            for (int i = 0; i < _days.Children.Count; i++) MorphCard.Pop((FrameworkElement)_days.Children[i], EnterAfter + 40 + (i / 7 + i % 7) * 16);
        }

        private void UpdateTime()
        {
            var now = DateTime.Now;
            _time.Text = now.ToString(_c.DateTimeFormat.LongTimePattern, _c);
            _date.Text = Cap(now.ToString(_c.DateTimeFormat.LongDatePattern, _c));
        }

        private void Fill()
        {
            _month.Text = Cap(_shown.ToString(_c.DateTimeFormat.YearMonthPattern, _c));
            _days.Children.Clear();
            int first = (int)_c.DateTimeFormat.FirstDayOfWeek;
            int offset = ((int)_shown.DayOfWeek - first + 7) % 7;
            var start = _shown.AddDays(-offset);
            var today = DateTime.Today;
            bool any = Agenda.Any;
            var events = any ? Agenda.Between(start, start.AddDays(42)) : Array.Empty<CalEvent>();
            for (int i = 0; i < 42; i++)
            {
                var d = start.AddDays(i);
                bool isToday = d == today, inMonth = d.Month == _shown.Month;
                var t = Text(d.Day.ToString(_c), 13, isToday ? OnAccent : inMonth ? Fg : Fg2, isToday ? FontWeights.SemiBold : FontWeights.Normal);
                t.HorizontalAlignment = HorizontalAlignment.Center;
                if (!inMonth) t.Opacity = 0.55;
                var cell = new Border
                {
                    Width = 36, Height = 36, CornerRadius = new CornerRadius(18), Margin = new Thickness(1),
                    Background = isToday ? Accent : Brushes.Transparent, Child = t,
                };
                if (any)
                {
                    // najwyżej trzy kropki, po jednej na kalendarz
                    var dots = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 3) };
                    foreach (int c in events.Where(e => e.On(d)).Select(e => e.Source).Distinct().Take(3))
                        dots.Children.Add(new Ellipse { Width = 4, Height = 4, Margin = new Thickness(1, 0, 1, 0), Fill = isToday ? OnAccent : Frozen(CalendarVM.Color(c)), Opacity = inMonth ? 1 : 0.55 });
                    if (dots.Children.Count > 0) t.Margin = new Thickness(0, 0, 0, 3);
                    cell.Child = null;
                    cell.Child = new Grid { Children = { t, dots } };
                    cell.BorderThickness = new Thickness(1.5);
                    cell.BorderBrush = d == _picked && !isToday ? Accent : Brushes.Transparent;
                    cell.Cursor = Cursors.Hand;
                    cell.MouseLeftButtonUp += (_, e) =>
                    {
                        e.Handled = true;
                        _picked = d;
                        if (!inMonth) _shown = new DateTime(d.Year, d.Month, 1);
                        Fill();
                        MorphCard.Reveal(_list, dy: 8, step: 18);
                    };
                }
                if (!isToday)
                {
                    cell.MouseEnter += (_, _) => cell.Background = Subtle;
                    cell.MouseLeave += (_, _) => cell.Background = Brushes.Transparent;
                }
                _days.Children.Add(cell);
            }
            if (any) FillDay();
        }

        private void FillDay()
        {
            var today = DateTime.Today;
            _dayTitle.Text = _picked == today ? Loc.T("CalToday") : _picked == today.AddDays(1) ? Loc.T("CalTomorrow") : Cap(_picked.ToString("dddd, d MMMM", _c));
            _list.Children.Clear();
            var events = Agenda.Between(_picked, _picked.AddDays(1));
            if (events.Count == 0)
            {
                var (fault, loaded) = Agenda.Overall();
                var none = Text(loaded ? Loc.T("CalNone") : fault == CalendarFault.None ? Loc.T("CalLoading") : CalendarsVM.Text(fault), 13, Fg2);
                none.TextWrapping = TextWrapping.Wrap;
                none.Margin = new Thickness(10, 6, 10, 2);
                _list.Children.Add(none);
                return;
            }
            foreach (var e in events) _list.Children.Add(Row(e));
        }

        private FrameworkElement Row(CalEvent e)
        {
            string Hour(DateTime t) => t.ToString(_c.DateTimeFormat.ShortTimePattern, _c);
            // wydarzenie przez północ: w danym dniu liczy się tylko ta godzina, która do niego należy
            bool from = e.Start.Date == _picked, to = e.End.Date == _picked || e.End == _picked.AddDays(1);
            string when = e.AllDay || !from && !to ? Loc.T("CalAllDay") : e.Start == e.End ? Hour(e.Start)
                : from && to ? Hour(e.Start) + " – " + Hour(e.End) : from ? Loc.F("CalFrom", Hour(e.Start)) : Loc.F("CalUntil", Hour(e.End));
            bool past = e.End < DateTime.Now && !e.AllDay;
            var title = Text(e.Title.Length > 0 ? e.Title.Replace('\n', ' ') : Loc.T("CalUntitled"), 13.5);
            var sub = Text(e.Place.Length > 0 && !e.Place.Contains("://") ? when + "  ·  " + e.Place.Replace('\n', ' ') : when, 12, Fg2);
            var bar = new Border { Width = 3, CornerRadius = new CornerRadius(1.5), Background = Frozen(CalendarVM.Color(e.Source)), Margin = new Thickness(0, 2, 10, 2) };
            DockPanel.SetDock(bar, Dock.Left);
            return new DockPanel { Margin = new Thickness(10, 8, 10, 0), Opacity = past ? 0.55 : 1, Children = { bar, new StackPanel { Children = { title, sub } } } };
        }
    }

    // ====================================================================== szybkie ustawienia

    /// <summary>Mały przełącznik w kolorach paska (Wi-Fi, Bluetooth).</summary>
    public sealed class PanelSwitch : Border
    {
        private readonly Ellipse _knob = new() { Width = 12, Height = 12, VerticalAlignment = VerticalAlignment.Center };
        private readonly TranslateTransform _slide = new();
        private readonly Brush _accent, _onAccent, _off;
        private bool _on;

        public event Action<bool>? Toggled;

        public PanelSwitch(Brush accent, Brush onAccent, Brush off)
        {
            _accent = accent;
            _onAccent = onAccent;
            _off = off;
            Width = 38;
            Height = 20;
            CornerRadius = new CornerRadius(10);
            BorderThickness = new Thickness(1);
            _knob.HorizontalAlignment = HorizontalAlignment.Left;
            _knob.Margin = new Thickness(3, 0, 0, 0);
            _knob.RenderTransform = _slide;
            Child = _knob;
            Cursor = Cursors.Hand;
            VerticalAlignment = VerticalAlignment.Center;
            MouseLeftButtonDown += (_, e) => e.Handled = true;
            MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                if (!IsEnabled) return;
                State = !_on;
                Toggled?.Invoke(_on);
            };
            IsEnabledChanged += (_, _) => Opacity = IsEnabled ? 1 : 0.45;
            Paint();
        }

        public bool State
        {
            get => _on;
            set { _on = value; Paint(); }
        }

        private void Paint()
        {
            Background = _on ? _accent : Brushes.Transparent;
            BorderBrush = _on ? _accent : _off;
            _knob.Fill = _on ? _onAccent : _off;
            double to = _on ? Width - 2 - 6 - _knob.Width : 0;
            if (IsLoaded) Motion.To(_slide, TranslateTransform.XProperty, to, 260, Motion.Spring); else Motion.Set(_slide, TranslateTransform.XProperty, to);
        }
    }

    /// <summary>
    /// Szybkie ustawienia: sieć (z listą sieci Wi-Fi), Bluetooth (urządzenia), głośność (z wyborem wyjścia), jasność,
    /// bateria + przejście do pełnych ustawień Windows. Strony (Wi-Fi, Bluetooth, dźwięk) w tym samym panelu.
    /// Odczyty sieci i Bluetooth idą w tle - panel otwiera się od razu.
    /// </summary>
    public sealed class DockQuickPanel : DockFlyout
    {
        private readonly ContentControl _host = new() { Focusable = false };
        private readonly Snapshot? _snap;
        private readonly TaskScheduler _ui;
        private bool _closed;
        private string _page = "main";
        private DispatcherTimer? _pageTimer;

        // główna strona
        private LevelBar? _volume;
        private TextBlock? _volGlyph, _volValue;
        private readonly DispatcherTimer _brightApply;
        private int _brightWanted = -1;
        private TextBlock? _netTitle, _netSub, _btSub;
        private Border? _btTile;
        private PanelSwitch? _wifiTileSwitch, _btTileSwitch;

        /// <summary>Ostatni odczyt sieci i Bluetooth - kolejne otwarcie panelu pokazuje go od razu.</summary>
        private sealed record Conn(bool HasWifi, bool? WifiOn, bool WifiToggle, bool BtPresent, bool? BtOn, bool BtToggle, List<BtDevice> Bt, (string Name, bool Wifi, bool Online) Net);
        /// <summary>Połączenie z poprzedniego otwarcia panelu - świeże dochodzi po chwili.</summary>
        private static (string Name, bool Wifi, bool Online)? _net;
        private static Conn? _conn;

        public DockQuickPanel(Snapshot? snap) : base(344)
        {
            _snap = snap;
            _ui = TaskScheduler.FromCurrentSynchronizationContext();
            _brightApply = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
            _brightApply.Tick += (_, _) =>
            {
                _brightApply.Stop();
                int v = _brightWanted;
                Task.Run(() => SystemControls.SetBrightness(v));
            };
            SetBody(_host);
            ShowMain();
            LoadConnectivity();
            Closed += (_, _) =>
            {
                _closed = true;
                _brightApply.Stop();
                _pageTimer?.Stop();
            };
        }

        protected override void Enter() => MorphCard.Reveal((Panel)_host.Content, delay: EnterAfter);

        private void SetPage(string page, UIElement content)
        {
            _page = page;
            _pageTimer?.Stop();
            _pageTimer = null;
            _host.Content = content;
            if (IsLoaded && content is Panel rows) MorphCard.Reveal(rows, page == "main" ? -28 : 28, 0, 0, 18);
        }

        /// <summary>Odświeżanie strony co jakiś czas, dopóki jest otwarta.</summary>
        private void Every(int ms, Action tick)
        {
            string page = _page;
            _pageTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(ms) };
            _pageTimer.Tick += (_, _) => { if (!_closed && _page == page) tick(); };
            _pageTimer.Start();
        }

        private void Later(int ms, Action a)
        {
            var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
            t.Tick += (_, _) => { t.Stop(); if (!_closed) a(); };
            t.Start();
        }

        private FrameworkElement Header(string title, FrameworkElement? right)
        {
            var dp = new DockPanel { Margin = new Thickness(-8, -4, 0, 10) };
            var back = Clickable(Glyph("", 13), ShowMain, new Thickness(9, 7, 9, 7));
            back.ToolTip = Loc.T("DpBack");
            DockPanel.SetDock(back, Dock.Left);
            dp.Children.Add(back);
            if (right != null)
            {
                DockPanel.SetDock(right, Dock.Right);
                dp.Children.Add(right);
            }
            var t = Text(title, 15, weight: FontWeights.SemiBold);
            t.Margin = new Thickness(6, 0, 0, 0);
            dp.Children.Add(t);
            return dp;
        }

        private Border Divider(double top = 12) => new() { Height = 1, Background = Subtle, Margin = new Thickness(-18, top, -18, 0) };

        private TextBlock Note(string text)
        {
            var t = Text(text, 12, Fg2);
            t.TextWrapping = TextWrapping.Wrap;
            t.TextTrimming = TextTrimming.None;
            t.Margin = new Thickness(0, 0, 0, 8);
            return t;
        }

        private PanelSwitch NewSwitch() => new(Accent, OnAccent, Fg2) { IsEnabled = false, Margin = new Thickness(8, 0, 2, 0) };

        // ================================================================== strona główna

        private void ShowMain()
        {
            var root = new StackPanel();

            // --- sieć (Wi-Fi: lista sieci i przełącznik)
            var (name, wifi, online) = _net ??= SystemControls.Connection();
            var (netGlyph, _) = SystemControls.Network();
            _wifiTileSwitch = NewSwitch();
            _wifiTileSwitch.Visibility = Visibility.Collapsed;
            _wifiTileSwitch.Toggled += on => ToggleRadio(Radios.WiFi, on);
            var (netTile, netTitle, netSub) = Tile(netGlyph, online ? name : Loc.T("DpOffline"),
                online ? Link(wifi) : Loc.T("DpOfflineHint"), _wifiTileSwitch,
                () =>
                {
                    if (_conn?.HasWifi == true) ShowWifi();
                    else { SafeClose(); SystemControls.OpenSettings("ms-settings:network"); }
                });
            _netTitle = netTitle;
            _netSub = netSub;
            root.Children.Add(netTile);

            // --- Bluetooth (pokazywany, gdy komputer go ma)
            _btTileSwitch = NewSwitch();
            _btTileSwitch.Visibility = Visibility.Collapsed;
            _btTileSwitch.Toggled += on => ToggleRadio(Radios.Bluetooth, on);
            var (btTile, _, btSub) = Tile("", Loc.T("DpBluetooth"), "", _btTileSwitch, ShowBluetooth);
            _btTile = btTile;
            _btSub = btSub;
            btTile.Margin = new Thickness(0, 6, 0, 0);
            btTile.Visibility = Visibility.Collapsed;
            root.Children.Add(btTile);

            // --- szybkie przełączniki: tryb ciemny Windows i tryb zasilania
            var quick = new System.Windows.Controls.Primitives.UniformGrid { Rows = 1, Margin = new Thickness(-3, 6, -3, 0) };
            quick.Children.Add(DarkTile());
            if (PowerPlans.ModeSupported) quick.Children.Add(PowerTile());
            root.Children.Add(quick);

            // --- głośność (strzałka: wybór wyjścia dźwięku)
            var vol = SystemControls.Volume();
            _volGlyph = Glyph(SystemControls.VolumeGlyph(vol), 17);
            _volValue = Text("", 12.5, Fg2);
            _volume = new LevelBar(Accent) { IsEnabled = vol != null };
            _volume.Changed += v =>
            {
                SystemControls.SetVolume(v);
                ShowVolume();
            };
            var mute = Clickable(_volGlyph, () => { SystemControls.ToggleMute(); ShowVolume(); }, new Thickness(6), 6);
            var outputs = Clickable(Glyph("", 11, Fg2), ShowAudio, new Thickness(8, 7, 8, 7), 6);
            outputs.ToolTip = Loc.T("DpSoundOutput");
            var volRow = SliderRow(mute, _volume, _volValue, outputs);
            volRow.Margin = new Thickness(0, 14, 0, 2);
            root.Children.Add(volRow);
            ShowVolume();

            // --- jasność (tylko wbudowany ekran)
            var brightHost = new ContentControl { Focusable = false };
            root.Children.Add(brightHost);
            Task.Run(SystemControls.Brightness).ContinueWith(t =>
            {
                if (_closed || t.IsFaulted || t.Result is not { } b) return;
                var value = Text(b + "%", 12.5, Fg2);
                var sl = new LevelBar(Accent) { Level = b };
                sl.Changed += v =>
                {
                    _brightWanted = v;
                    value.Text = _brightWanted + "%";
                    _brightApply.Stop();
                    _brightApply.Start();
                };
                var g = new Border { Child = Glyph("", 17), Padding = new Thickness(6) };
                brightHost.Content = SliderRow(g, sl, value, null);
            }, _ui);

            // --- bateria: podświetlenie dokładnie na wierszu (odstęp nad nim jest poza przyciskiem)
            if (_snap?.Battery is { ChargePercent: { } pct } bat)
            {
                var row = new DockPanel();
                var bg = Glyph(SystemControls.BatteryGlyph(pct, bat.IsCharging), 17);
                bg.Width = 30;
                bg.Margin = new Thickness(0, 0, 10, 0);
                DockPanel.SetDock(bg, Dock.Left);
                row.Children.Add(bg);
                var txt = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                txt.Children.Add(Text(pct.ToString("0", CultureInfo.CurrentCulture) + "%", 14, weight: FontWeights.SemiBold));
                txt.Children.Add(Text("  ·  " + (bat.IsCharging ? Loc.T("DpCharging") : bat.OnAcPower ? Loc.T("DpPluggedIn") : Loc.T("DpOnBattery")), 12.5, Fg2));
                row.Children.Add(txt);
                var b = Clickable(row, () => { SafeClose(); SystemControls.OpenSettings("ms-settings:batterysaver"); }, new Thickness(10, 7, 10, 7), 8);
                b.Margin = new Thickness(-10, 8, -10, 0);
                root.Children.Add(b);
            }

            // --- stopka: pełne szybkie ustawienia Windows i Ustawienia
            root.Children.Add(Divider(14));
            var foot = new DockPanel { Margin = new Thickness(-8, 10, -8, 0) };
            var gear = FooterButton("", "", () => { SafeClose(); SystemControls.OpenSettings("ms-settings:"); });
            gear.ToolTip = Loc.T("DpSettings");
            DockPanel.SetDock(gear, Dock.Right);
            foot.Children.Add(gear);
            var more = FooterButton("", Loc.T("DpMore"), () => { SafeClose(); SystemControls.OpenQuickSettings(); });
            more.HorizontalAlignment = HorizontalAlignment.Left;
            foot.Children.Add(more);
            root.Children.Add(foot);

            bool back = _host.Content != null;
            SetPage("main", root);
            if (_conn != null) ApplyConn(_conn);
            if (back) LoadConnectivity(); // powrót ze strony Wi-Fi / Bluetooth - świeży stan
        }

        /// <summary>"Wi-Fi · połączono", a z pingiem na pasku także czas odpowiedzi.</summary>
        private static string Link(bool wifi) => Loc.T(wifi ? "DpWifiConnected" : "DpConnected") + (TrayFeed.Design.Has(TrayItem.Ping) && NetMeter.Ping is { } ms ? "  ·  " + ms.ToString("0", CultureInfo.CurrentCulture) + " ms" : "");

        /// <summary>Tryb ciemny przełączony z panelu (okno Watted odświeża swoje ustawienia).</summary>
        public static event Action? WindowsThemeChanged;

        /// <summary>Mały kafelek-przełącznik (jak w szybkich ustawieniach Windows): włączony = kolor akcentu.</summary>
        private Border QuickTile(string glyph, string title, Func<(bool Active, string Sub)> read, Action click)
        {
            var icon = Glyph(glyph, 16);
            icon.HorizontalAlignment = HorizontalAlignment.Left;
            var t = Text(title, 13, weight: FontWeights.SemiBold);
            var s = Text("", 11.5);
            var texts = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
            texts.Children.Add(t);
            texts.Children.Add(s);
            var panel = new StackPanel();
            panel.Children.Add(icon);
            panel.Children.Add(texts);
            var tile = new Border
            {
                Child = panel, CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 10, 12, 10), Margin = new Thickness(3, 0, 3, 0),
                Cursor = Cursors.Hand, BorderThickness = new Thickness(1),
            };
            void Paint()
            {
                var (active, sub) = read();
                tile.Background = active ? Accent : Subtle;
                tile.BorderBrush = active ? Accent : Brushes.Transparent;
                var fg = active ? OnAccent : Fg;
                icon.Foreground = fg;
                t.Foreground = fg;
                s.Foreground = active ? OnAccent : Fg2;
                s.Opacity = active ? 0.8 : 1;
                s.Text = sub;
            }
            Paint();
            tile.MouseEnter += (_, _) => tile.Opacity = 0.88;
            tile.MouseLeave += (_, _) => tile.Opacity = 1;
            tile.MouseLeftButtonDown += (_, e) => e.Handled = true;
            tile.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                try { click(); }
                catch (Exception ex) { Log.Write("Quick tile " + title, ex); }
                Paint();
            };
            return tile;
        }

        private static bool WindowsDark() => (WinTweaks.GetDword(WinTweaks.Personalize, "AppsUseLightTheme") ?? 1) == 0;

        private Border DarkTile() => QuickTile("\uE708", Loc.T("DpDarkMode"),
            () => (WindowsDark(), Loc.T(WindowsDark() ? "DpOn" : "DpOff")),
            () =>
            {
                int v = WindowsDark() ? 1 : 0; // ciemny → jasny i odwrotnie (aplikacje i system razem)
                WinTweaks.SetDword(WinTweaks.Personalize, "AppsUseLightTheme", v);
                WinTweaks.SetDword(WinTweaks.Personalize, "SystemUsesLightTheme", v);
                WinTweaks.NotifyColors();
                WindowsThemeChanged?.Invoke();
            });

        private Border PowerTile()
        {
            bool hasBattery = _snap?.Battery != null;
            bool onAc = _snap?.Battery?.OnAcPower ?? true;
            string Mode() => PowerPlans.GetMode(onAc) ?? "balanced";
            string Label(string m) => Loc.T(m switch { "efficiency" => "PwModeEff", "performance" => "PwModePerf", _ => "PwModeBal" });
            return QuickTile("\uE945", Loc.T("DpPowerMode"),
                () => { var m = Mode(); return (m != "balanced", Label(m)); },
                () =>
                {
                    // kolejno: najlepsza efektywność → zrównoważony → najlepsza wydajność
                    string next = Mode() switch { "efficiency" => "balanced", "balanced" => "performance", _ => "efficiency" };
                    if (!PowerPlans.SetMode(next, ac: onAc || !hasBattery, dc: !onAc || !hasBattery)) Log.Write("Power mode tile: change refused");
                });
        }

        /// <summary>Kafelek: ikona, tytuł, opis, przełącznik i strzałka; klik (poza przełącznikiem) otwiera stronę.</summary>
        private (Border Tile, TextBlock Title, TextBlock Sub) Tile(string glyph, string title, string sub, PanelSwitch sw, Action open)
        {
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var icon = Glyph(glyph, 18);
            icon.Width = 30;
            icon.Margin = new Thickness(0, 0, 10, 0);
            grid.Children.Add(icon);
            var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var t = Text(title, 14, weight: FontWeights.SemiBold);
            var s = Text(sub, 12, Fg2);
            texts.Children.Add(t);
            texts.Children.Add(s);
            Grid.SetColumn(texts, 1);
            grid.Children.Add(texts);
            Grid.SetColumn(sw, 2);
            grid.Children.Add(sw);
            var arrow = Glyph("", 11, Fg2);
            arrow.Margin = new Thickness(10, 0, 0, 0);
            Grid.SetColumn(arrow, 3);
            grid.Children.Add(arrow);
            var tile = Clickable(grid, open, new Thickness(10, 9, 12, 9), 8, Subtle);
            return (tile, t, s);
        }

        private static FrameworkElement SliderRow(FrameworkElement icon, LevelBar slider, TextBlock value, FrameworkElement? extra)
        {
            var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
            icon.Width = 32;
            icon.Margin = new Thickness(-2, 0, 8, 0);
            DockPanel.SetDock(icon, Dock.Left);
            row.Children.Add(icon);
            if (extra != null)
            {
                extra.Margin = new Thickness(2, 0, -8, 0);
                DockPanel.SetDock(extra, Dock.Right);
                row.Children.Add(extra);
            }
            value.Width = 38;
            value.TextAlignment = TextAlignment.Right;
            DockPanel.SetDock(value, Dock.Right);
            row.Children.Add(value);
            slider.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(slider);
            return row;
        }

        private void ShowVolume()
        {
            if (_volume == null || _volGlyph == null || _volValue == null) return;
            var v = SystemControls.Volume();
            _volGlyph.Text = SystemControls.VolumeGlyph(v);
            _volume.IsEnabled = v != null;
            if (v is { } x)
            {
                if (_volume.Level != x.Level) _volume.Level = x.Level;
                _volValue.Text = x.Muted ? "—" : x.Level + "%";
            }
            else _volValue.Text = "";
        }

        // ------------------------------------------------------------------ odczyt sieci i Bluetooth (w tle)

        private bool _connLoading;

        private void LoadConnectivity()
        {
            if (_connLoading) return;
            _connLoading = true;
            Task.Run(() =>
            {
                var radios = Radios.States();
                bool hasWifi = WifiControl.HasAdapter();
                bool? wifiOn = radios.TryGetValue(Radios.WiFi, out bool w) ? w : WifiControl.RadioOn();
                var bt = BluetoothDevices.List();
                bool btRadioApi = radios.TryGetValue(Radios.Bluetooth, out bool b);
                bool btFound = BluetoothDevices.RadioPresent();
                bool btPresent = btRadioApi || btFound || bt.Count > 0;
                bool? btOn = btRadioApi ? b : btFound ? true : null;
                return new Conn(hasWifi, wifiOn, radios.ContainsKey(Radios.WiFi) || hasWifi, btPresent, btOn, btRadioApi, bt, SystemControls.Connection());
            }).ContinueWith(t =>
            {
                _connLoading = false;
                if (_closed || t.IsFaulted) return;
                _conn = t.Result;
                _net = _conn.Net;
                ApplyConn(t.Result);
            }, _ui);
        }

        private void ApplyConn(Conn c)
        {
            if (_page == "main")
            {
                if (_wifiTileSwitch != null)
                {
                    _wifiTileSwitch.Visibility = c.HasWifi && c.WifiToggle ? Visibility.Visible : Visibility.Collapsed;
                    _wifiTileSwitch.State = c.WifiOn == true;
                    _wifiTileSwitch.IsEnabled = c.WifiOn != null;
                }
                var (name, wifi, online) = c.Net;
                if (_netTitle != null && _netSub != null)
                {
                    if (online) { _netTitle.Text = name; _netSub.Text = Link(wifi); }
                    else if (c.HasWifi) { _netTitle.Text = Loc.T("DpWifi"); _netSub.Text = c.WifiOn == false ? Loc.T("DpOff") : Loc.T("DpNotConnected"); }
                    else { _netTitle.Text = Loc.T("DpOffline"); _netSub.Text = Loc.T("DpOfflineHint"); }
                }
                if (_btTile != null && _btSub != null && _btTileSwitch != null)
                {
                    _btTile.Visibility = c.BtPresent ? Visibility.Visible : Visibility.Collapsed;
                    _btTileSwitch.Visibility = c.BtToggle ? Visibility.Visible : Visibility.Collapsed;
                    _btTileSwitch.State = c.BtOn == true;
                    _btTileSwitch.IsEnabled = c.BtOn != null;
                    var on = c.Bt.Where(d => d.Connected).Select(d => d.Name).ToList();
                    _btSub.Text = c.BtOn == false ? Loc.T("DpOff")
                                  : on.Count > 0 ? string.Format(Loc.T("DpBtConnectedTo"), string.Join(", ", on.Take(2)) + (on.Count > 2 ? "…" : ""))
                                  : c.BtOn == true ? Loc.T("DpOn") : "";
                }
                // nieudane przełączenie: komunikat zostaje kilka sekund (odczyt stanu go nie zasłania)
                if (FailedRecently(Radios.WiFi) && _netSub != null) _netSub.Text = Loc.T("DpToggleFailed");
                if (FailedRecently(Radios.Bluetooth) && _btSub != null) _btSub.Text = Loc.T("DpToggleFailed");
            }
            else if (_page == "wifi" && _wifiSwitch != null)
            {
                _wifiSwitch.Visibility = c.WifiToggle ? Visibility.Visible : Visibility.Collapsed;
                _wifiSwitch.State = c.WifiOn == true;
                _wifiSwitch.IsEnabled = c.WifiOn != null;
            }
            else if (_page == "bt" && _btSwitch != null)
            {
                _btSwitch.Visibility = c.BtToggle ? Visibility.Visible : Visibility.Collapsed;
                _btSwitch.State = c.BtOn == true;
                _btSwitch.IsEnabled = c.BtOn != null;
            }
        }

        private int _failKind;
        private DateTime _failAt;

        private bool FailedRecently(int kind) => _failKind == kind && DateTime.UtcNow - _failAt < TimeSpan.FromSeconds(5);

        /// <summary>Przełącznik Wi-Fi / Bluetooth - ten sam co w szybkich ustawieniach Windows.</summary>
        private void ToggleRadio(int kind, bool on)
        {
            foreach (var sw in new[] { _wifiTileSwitch, _btTileSwitch, _wifiSwitch, _btSwitch })
                if (sw != null) sw.IsEnabled = false;
            Task.Run(() =>
            {
                bool ok = Radios.Set(kind, on);
                if (!ok && kind == Radios.WiFi) ok = WifiControl.SetRadio(on);
                if (ok) Thread.Sleep(700); // stan i lista sieci / urządzeń zmieniają się chwilę po przełączeniu
                return ok;
            }).ContinueWith(t =>
            {
                if (_closed) return;
                bool ok = !t.IsFaulted && t.Result;
                if (!ok)
                {
                    Log.Write($"Radio switch failed (kind {kind}, on {on})");
                    _failKind = kind;
                    _failAt = DateTime.UtcNow;
                    if (_page == "main" && (kind == Radios.WiFi ? _netSub : _btSub) is { } sub) sub.Text = Loc.T("DpToggleFailed");
                    if (_page == "wifi" && _wifiNote != null) ShowNote(_wifiNote, Loc.T("DpToggleFailed"));
                    if (_page == "bt" && _btNote != null) ShowNote(_btNote, Loc.T("DpToggleFailed"));
                }
                _connLoading = false;
                LoadConnectivity();
                if (_page == "wifi") Later(1500, () => RefreshWifi(true));
                if (_page == "bt") Later(1200, RefreshBt);
            }, _ui);
        }

        private static void ShowNote(TextBlock note, string text)
        {
            note.Text = text;
            note.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        // ================================================================== Wi-Fi

        private PanelSwitch? _wifiSwitch;
        private TextBlock? _wifiNote;
        private Border? _locationBtn;
        private StackPanel? _wifiList;
        private List<WifiNetwork> _wifiNets = new();
        private bool _wifiLoaded, _wifiLoading, _wifiBusy, _wifiAuto = true;
        private string? _wifiExpanded, _wifiAskPassword, _wifiError;
        private PasswordBox? _pw;

        private void ShowWifi()
        {
            _wifiExpanded = null;
            _wifiError = null;
            _wifiAskPassword = null;
            _wifiLoaded = false;
            var root = new StackPanel();
            _wifiSwitch = NewSwitch();
            _wifiSwitch.Toggled += on => ToggleRadio(Radios.WiFi, on);
            root.Children.Add(Header(Loc.T("DpWifi"), _wifiSwitch));
            _wifiNote = Note(Loc.T("DpWifiSearching"));
            root.Children.Add(_wifiNote);
            _locationBtn = ActionButton(Loc.T("DpLocationSettings"), false, () => { SafeClose(); SystemControls.OpenSettings("ms-settings:privacy-location"); });
            _locationBtn.HorizontalAlignment = HorizontalAlignment.Left;
            _locationBtn.Margin = new Thickness(0, 0, 0, 8);
            _locationBtn.Visibility = Visibility.Collapsed;
            root.Children.Add(_locationBtn);
            _wifiList = new StackPanel();
            root.Children.Add(Scroll(_wifiList));
            root.Children.Add(Divider());
            var foot = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(-8, 10, 0, 0) };
            foot.Children.Add(FooterButton("", Loc.T("DpWifiSettings"), () => { SafeClose(); SystemControls.OpenSettings("ms-settings:network-wifi"); }));
            root.Children.Add(foot);
            SetPage("wifi", root);
            if (_conn != null) ApplyConn(_conn);
            RefreshWifi(true);
            // sama lista sieci w pobliżu to dla Windows użycie lokalizacji - im rzadziej, tym rzadziej widać jej ikonę
            Every(30000, () => RefreshWifi(true));
        }

        private void RefreshWifi(bool scan)
        {
            if (_wifiLoading || _page != "wifi") return;
            _wifiLoading = true;
            Task.Run(() =>
            {
                if (scan) WifiControl.Scan();
                return WifiControl.Networks();
            }).ContinueWith(t =>
            {
                _wifiLoading = false;
                if (_closed || _page != "wifi" || t.IsFaulted) return;
                var (status, nets) = t.Result;
                _wifiNets = nets;
                if (_wifiNote != null)
                {
                    string note = status switch
                    {
                        WifiStatus.NoAdapter => Loc.T("DpWifiNoAdapter"),
                        WifiStatus.Off => Loc.T("DpWifiOff"),
                        WifiStatus.AccessDenied => Loc.T("DpWifiDenied"),
                        WifiStatus.Error => Loc.T("DpWifiErrList"),
                        _ when nets.Count == 0 => _wifiLoaded ? Loc.T("DpWifiNone") : Loc.T("DpWifiSearching"),
                        _ => "",
                    };
                    ShowNote(_wifiNote, FailedRecently(Radios.WiFi) ? Loc.T("DpToggleFailed") : note);
                }
                if (_locationBtn != null) _locationBtn.Visibility = status == WifiStatus.AccessDenied ? Visibility.Visible : Visibility.Collapsed;
                // rozwinięta sieć (wpisywanie hasła, łączenie) - listy nie przebudowujemy, żeby nic nie zginęło
                if (_wifiExpanded == null) BuildWifiList();
                if (scan) Later(2500, () => { _wifiLoaded = true; RefreshWifi(false); });
            }, _ui);
        }

        private static string NetKey(WifiNetwork n) => Convert.ToHexString(n.SsidBytes);

        private static string SignalGlyph(int signal) => signal < 25 ? "" : signal < 50 ? "" : signal < 75 ? "" : "";

        private void BuildWifiList()
        {
            if (_wifiList == null) return;
            bool first = _wifiList.Children.Count == 0;
            _wifiList.Children.Clear();
            _pw = null;
            foreach (var n in _wifiNets.Take(40)) _wifiList.Children.Add(WifiItem(n));
            if (first) MorphCard.Reveal(_wifiList);
        }

        private FrameworkElement WifiItem(WifiNetwork n)
        {
            string key = NetKey(n);
            bool open = key == _wifiExpanded;
            var head = new DockPanel { Background = Brushes.Transparent, Cursor = Cursors.Hand };
            var icon = Glyph(SignalGlyph(n.Signal), 17);
            icon.Width = 30;
            icon.Margin = new Thickness(0, 0, 10, 0);
            DockPanel.SetDock(icon, Dock.Left);
            head.Children.Add(icon);
            if (n.Secured)
            {
                var lk = Glyph("", 12, Fg2);
                lk.Margin = new Thickness(8, 0, 0, 0);
                DockPanel.SetDock(lk, Dock.Right);
                head.Children.Add(lk);
            }
            var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            texts.Children.Add(Text(n.Ssid, 14, weight: n.Connected ? FontWeights.SemiBold : FontWeights.Normal));
            string sub = n.Connected ? Loc.T("DpConnected")
                         : n.Profile != null ? Loc.T("DpWifiSaved")
                         : n.Secured ? Loc.T("DpWifiSecured") : Loc.T("DpWifiOpen");
            texts.Children.Add(Text(sub, 12, Fg2));
            head.Children.Add(texts);

            var body = new StackPanel();
            body.Children.Add(head);
            if (open) body.Children.Add(WifiActions(n, key));
            var item = new Border
            {
                Child = body, Padding = new Thickness(10, 8, 10, 8), CornerRadius = new CornerRadius(8), Margin = new Thickness(0, 0, 0, 2),
                Background = open ? Subtle : Brushes.Transparent,
            };
            if (!open)
            {
                item.MouseEnter += (_, _) => item.Background = Subtle;
                item.MouseLeave += (_, _) => item.Background = Brushes.Transparent;
            }
            head.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                if (_wifiBusy) return;
                _wifiExpanded = open ? null : key;
                _wifiError = null;
                if (open) ReturnKeyboard();
                BuildWifiList();
            };
            return item;
        }

        private FrameworkElement WifiActions(WifiNetwork n, string key)
        {
            var p = new StackPanel { Margin = new Thickness(40, 8, 0, 2) };
            if (_wifiError != null)
            {
                var err = Note(_wifiError);
                err.Foreground = Frozen(Light ? Color.FromRgb(0xC4, 0x2B, 0x1C) : Color.FromRgb(0xFF, 0x99, 0xA4));
                p.Children.Add(err);
            }
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
            if (_wifiBusy)
            {
                var t = Text(Loc.T("DpConnecting"), 13, Fg2);
                t.HorizontalAlignment = HorizontalAlignment.Right;
                t.Margin = new Thickness(0, 6, 0, 2);
                p.Children.Add(t);
                return p;
            }
            if (n.Connected)
            {
                buttons.Children.Add(ActionButton(Loc.T("DpDisconnect"), false, () => DisconnectWifi()));
                buttons.Margin = new Thickness(0, 2, 0, 0);
                p.Children.Add(buttons);
                return p;
            }
            if (n.Security == "unsupported")
            {
                p.Children.Add(Note(Loc.T("DpWifiErrUnsupported")));
                buttons.Children.Add(ActionButton(Loc.T("DpOpenWindowsList"), false, () => { SafeClose(); SystemControls.OpenSettings("ms-availablenetworks:"); }));
                p.Children.Add(buttons);
                return p;
            }
            bool needPw = n.NeedsPassword || _wifiAskPassword == key;
            if (needPw)
            {
                var pw = new PasswordBox
                {
                    Background = Brushes.Transparent, Foreground = Fg, CaretBrush = Fg, BorderThickness = new Thickness(0),
                    FontSize = 13, Padding = new Thickness(2, 0, 2, 0), VerticalContentAlignment = VerticalAlignment.Center,
                    FocusVisualStyle = null, SelectionBrush = Accent,
                };
                var hint = Text(Loc.T("DpPassword"), 13, Fg2);
                hint.IsHitTestVisible = false;
                hint.Margin = new Thickness(4, 0, 0, 0);
                pw.PasswordChanged += (_, _) => hint.Visibility = pw.Password.Length > 0 ? Visibility.Hidden : Visibility.Visible;
                pw.KeyDown += (_, e) =>
                {
                    if (e.Key == Key.Enter) { e.Handled = true; ConnectWifi(n); }
                    else if (e.Key == Key.Escape) { e.Handled = true; _wifiExpanded = null; ReturnKeyboard(); BuildWifiList(); }
                };
                var field = new Grid();
                field.Children.Add(hint);
                field.Children.Add(pw);
                var box = new Border
                {
                    Child = field, CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1), BorderBrush = Accent,
                    Background = Frozen(Light ? Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x30, 0, 0, 0)),
                    Padding = new Thickness(8, 6, 8, 6),
                };
                // klik w pole: panel bierze klawiaturę, zanim pole obsłuży klik (inaczej litery szłyby do paska)
                box.PreviewMouseLeftButtonDown += (_, _) => TakeKeyboard(pw);
                box.MouseLeftButtonUp += (_, e) => e.Handled = true;
                p.Children.Add(box);
                _pw = pw;
                // od razu można pisać (panel bierze na chwilę klawiaturę)
                Dispatcher.BeginInvoke(new Action(() => { if (_pw == pw && !_closed) TakeKeyboard(pw); }), DispatcherPriority.Loaded);
            }
            if (n.Profile == null) p.Children.Add(CheckRow(Loc.T("DpAutoConnect"), _wifiAuto, v => _wifiAuto = v));
            if (needPw)
                buttons.Children.Add(ActionButton(Loc.T("DpCancel"), false, () => { _wifiExpanded = null; _wifiError = null; ReturnKeyboard(); BuildWifiList(); }));
            buttons.Children.Add(ActionButton(Loc.T("DpConnect"), true, () => ConnectWifi(n)));
            p.Children.Add(buttons);
            return p;
        }

        private void ConnectWifi(WifiNetwork n)
        {
            if (_wifiBusy) return;
            string key = NetKey(n);
            bool needPw = n.NeedsPassword || _wifiAskPassword == key;
            string? pw = needPw ? _pw?.Password : null;
            if (needPw && string.IsNullOrEmpty(pw))
            {
                _wifiError = Loc.T("DpWifiErrPasswordLen");
                BuildWifiList();
                return;
            }
            _wifiBusy = true;
            _wifiError = null;
            bool auto = _wifiAuto;
            ReturnKeyboard();
            BuildWifiList();
            Task.Run(() => WifiControl.Connect(n, pw, auto)).ContinueWith(t =>
            {
                _wifiBusy = false;
                if (_closed) return;
                string? err = t.IsFaulted ? "DpWifiErrConnect" : t.Result;
                if (err == null)
                {
                    _wifiExpanded = null;
                    _wifiAskPassword = null;
                }
                else
                {
                    _wifiError = Loc.T(err);
                    if (n.Security == "psk") _wifiAskPassword = key; // zapisane hasło nie pasuje - można wpisać nowe
                }
                if (_page != "wifi") return;
                BuildWifiList();
                RefreshWifi(false);
                _connLoading = false;
                LoadConnectivity();
            }, _ui);
        }

        private void DisconnectWifi()
        {
            _wifiExpanded = null;
            BuildWifiList();
            Task.Run(WifiControl.Disconnect).ContinueWith(_ =>
            {
                if (_closed) return;
                Later(1200, () => RefreshWifi(false));
            }, _ui);
        }

        // ================================================================== Bluetooth

        private PanelSwitch? _btSwitch;
        private TextBlock? _btNote;
        private StackPanel? _btList;
        private bool _btLoading;
        /// <summary>Łączenie / rozłączanie w toku: adres → (cel, od kiedy).</summary>
        private readonly Dictionary<string, (bool Connect, DateTime Since)> _btPending = new();
        private readonly Dictionary<string, DateTime> _btFailed = new();
        private List<BtDevice> _btLast = new();
        private bool? _btLastOn;

        private static string BtKey(BtDevice d) => d.Address.Length > 0 ? d.Address : d.Container.ToString();

        private void ShowBluetooth()
        {
            var root = new StackPanel();
            _btSwitch = NewSwitch();
            _btSwitch.Toggled += on => ToggleRadio(Radios.Bluetooth, on);
            root.Children.Add(Header(Loc.T("DpBluetooth"), _btSwitch));
            _btNote = Note("");
            _btNote.Visibility = Visibility.Collapsed;
            root.Children.Add(_btNote);
            _btList = new StackPanel();
            root.Children.Add(Scroll(_btList));
            root.Children.Add(Divider());
            var foot = new DockPanel { Margin = new Thickness(-8, 10, -8, 0) };
            var settings = FooterButton("", "", () => { SafeClose(); SystemControls.OpenSettings("ms-settings:bluetooth"); });
            settings.ToolTip = Loc.T("DpBtSettings");
            DockPanel.SetDock(settings, Dock.Right);
            foot.Children.Add(settings);
            var add = FooterButton("", Loc.T("DpBtAdd"), () => { SafeClose(); SystemControls.OpenSettings("ms-settings:bluetooth"); });
            add.HorizontalAlignment = HorizontalAlignment.Left;
            foot.Children.Add(add);
            root.Children.Add(foot);
            SetPage("bt", root);
            if (_conn != null)
            {
                ApplyConn(_conn);
                BuildBtList(_conn.Bt, _conn.BtOn);
            }
            RefreshBt();
            Every(2500, RefreshBt);
        }

        private void RefreshBt()
        {
            if (_btLoading || _page != "bt") return;
            _btLoading = true;
            Task.Run(() =>
            {
                var radios = Radios.States();
                var list = BluetoothDevices.List();
                bool? on = radios.TryGetValue(Radios.Bluetooth, out bool b) ? b : BluetoothDevices.RadioPresent() ? true : null;
                return (list, on);
            }).ContinueWith(t =>
            {
                _btLoading = false;
                if (_closed || _page != "bt" || t.IsFaulted) return;
                var (list, on) = t.Result;
                foreach (var d in list)
                    if (_btPending.TryGetValue(BtKey(d), out var p) && p.Connect == d.Connected) _btPending.Remove(BtKey(d));
                foreach (var (addr, p) in _btPending.ToList())
                    if (DateTime.UtcNow - p.Since > TimeSpan.FromSeconds(15))
                    {
                        _btPending.Remove(addr);
                        _btFailed[addr] = DateTime.UtcNow;
                    }
                BuildBtList(list, on);
            }, _ui);
        }

        private void BuildBtList(List<BtDevice> list, bool? on)
        {
            _btLast = list;
            _btLastOn = on;
            if (_btList == null || _btNote == null) return;
            bool first = _btList.Children.Count == 0;
            _btList.Children.Clear();
            ShowNote(_btNote, FailedRecently(Radios.Bluetooth) ? Loc.T("DpToggleFailed")
                              : on == false ? Loc.T("DpBtOff") : list.Count == 0 ? Loc.T("DpBtNone") : "");
            if (on == false) return;
            foreach (var d in list.Take(30)) _btList.Children.Add(BtItem(d));
            if (first) MorphCard.Reveal(_btList);
        }

        private static string DeviceGlyph(string kind) => kind switch
        {
            "headset" => "",
            "speaker" => "",
            "mouse" => "",
            "keyboard" => "",
            "gamepad" => "",
            "phone" => "",
            "computer" => "",
            _ => "",
        };

        private FrameworkElement BtItem(BtDevice d)
        {
            var row = new DockPanel();
            var icon = Glyph(DeviceGlyph(d.Kind), 17, d.Connected ? Fg : Fg2);
            icon.Width = 30;
            icon.Margin = new Thickness(0, 0, 10, 0);
            DockPanel.SetDock(icon, Dock.Left);
            row.Children.Add(icon);

            string key = BtKey(d);
            bool pending = _btPending.TryGetValue(key, out var p);
            bool failed = _btFailed.TryGetValue(key, out var when) && DateTime.UtcNow - when < TimeSpan.FromSeconds(6);
            if (d.Audio && !pending)
            {
                var act = ActionButton(Loc.T(d.Connected ? "DpDisconnect" : "DpConnect"), !d.Connected, () => BtAction(d, !d.Connected));
                act.VerticalAlignment = VerticalAlignment.Center;
                DockPanel.SetDock(act, Dock.Right);
                row.Children.Add(act);
            }
            string sub = pending ? Loc.T(p.Connect ? "DpConnecting" : "DpDisconnecting")
                         : failed ? Loc.T("DpBtFailed")
                         : d.Connected ? Loc.T("DpConnected")
                         : d.Audio ? Loc.T("DpBtPaired") : Loc.T("DpBtAuto");
            var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            texts.Children.Add(Text(d.Name, 14, weight: d.Connected ? FontWeights.SemiBold : FontWeights.Normal));
            texts.Children.Add(Text(sub, 12, Fg2));
            row.Children.Add(texts);
            return new Border { Child = row, Padding = new Thickness(10, 7, 10, 7) };
        }

        private void BtAction(BtDevice d, bool connect)
        {
            string key = BtKey(d);
            _btPending[key] = (connect, DateTime.UtcNow);
            _btFailed.Remove(key);
            BuildBtList(_btLast, _btLastOn);
            Task.Run(() => BluetoothDevices.SetConnected(d, connect)).ContinueWith(t =>
            {
                if (_closed) return;
                if (t.IsFaulted || !t.Result)
                {
                    _btPending.Remove(key);
                    _btFailed[key] = DateTime.UtcNow;
                }
                if (_page == "bt") Later(1200, RefreshBt);
            }, _ui);
        }

        // ================================================================== wyjście dźwięku

        private StackPanel? _audioList;

        private void ShowAudio()
        {
            var root = new StackPanel();
            root.Children.Add(Header(Loc.T("DpSoundOutput"), null));
            _audioList = new StackPanel();
            root.Children.Add(Scroll(_audioList));
            root.Children.Add(Divider());
            var foot = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(-8, 10, 0, 0) };
            foot.Children.Add(FooterButton("", Loc.T("DpSoundSettings"), () => { SafeClose(); SystemControls.OpenSettings("ms-settings:sound"); }));
            root.Children.Add(foot);
            SetPage("audio", root);
            BuildAudioList();
        }

        private void BuildAudioList()
        {
            if (_audioList == null) return;
            _audioList.Children.Clear();
            var outs = AudioDevices.Outputs();
            if (outs.Count == 0)
            {
                var none = Note(Loc.T("DpNoOutputs"));
                none.Margin = new Thickness(10, 0, 10, 8);
                _audioList.Children.Add(none);
                return;
            }
            foreach (var o in outs)
            {
                var row = new DockPanel();
                string n = o.Name.ToLowerInvariant();
                bool phones = n.Contains("headphone") || n.Contains("headset") || n.Contains("słuchawk") || n.Contains("buds");
                var icon = Glyph(phones ? "" : "", 16, o.IsDefault ? Fg : Fg2);
                icon.Width = 30;
                icon.Margin = new Thickness(0, 0, 10, 0);
                DockPanel.SetDock(icon, Dock.Left);
                row.Children.Add(icon);
                if (o.IsDefault)
                {
                    var check = Glyph("", 13, Accent);
                    check.Margin = new Thickness(8, 0, 0, 0);
                    DockPanel.SetDock(check, Dock.Right);
                    row.Children.Add(check);
                }
                var t = Text(o.Name, 13.5, weight: o.IsDefault ? FontWeights.SemiBold : FontWeights.Normal);
                row.Children.Add(t);
                string id = o.Id;
                var item = Clickable(row, () =>
                {
                    if (!o.IsDefault && !AudioDevices.SetDefault(id)) Log.Write("Audio output change failed");
                    BuildAudioList();
                }, new Thickness(10, 9, 10, 9), 8);
                item.Margin = new Thickness(0, 0, 0, 2);
                _audioList.Children.Add(item);
            }
        }
    }
}
