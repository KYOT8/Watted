using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Watted.Core;
using static Watted.UI.Motion;

namespace Watted.UI
{
    /// <summary>
    /// Własny pasek głośności i jasności zamiast tego z Windows, razem z tym, co teraz gra.
    /// Wchodzi i znika animacją z ustawień (domyślnie rozwija się z małej pigułki). Znika sam po chwili bez ruchu
    /// albo od razu po kliknięciu gdzie indziej; dopóki kursor jest nad nim, zostaje.
    /// Klawisze głośności przejmuje okno główne (RegisterHotKey), o klawiszach jasności mówi <see cref="OsdGuard"/>.
    /// Okno powstaje przy pierwszym użyciu, a gdy jest schowane, niczego nie sprawdza i nie rysuje.
    /// </summary>
    public sealed class VolumeFlyout : Window
    {
        private const double FullW = 352, PillW = 66, PillH = 42, RowH = 40, MediaH = 64, Pad = 12;


        private readonly AppSettings _s;
        private readonly DispatcherTimer _hide, _poll;
        private readonly Border _shell;
        private readonly StackPanel _body;
        private readonly TranslateTransform _move = new(), _bodyMove = new();
        private readonly ScaleTransform _zoom = new();
        private readonly IconView _pill;
        private readonly LevelBar _volume, _bright;
        private readonly IconView _volIcon, _sunIcon, _playIcon;
        private readonly TextBlock _volText, _brightText;
        private readonly FrameworkElement _volRow, _brightRow, _mediaRow;
        private readonly Grid _art, _titles;
        private readonly SolidColorBrush _ink = new(ThemeManager.AccentColor);

        private bool _showVol, _showBright, _closing, _mediaBusy, _preview;
        private bool? _hasBright;
        private MediaInfo? _media;
        private Color? _cover;
        private int _artTries, _skip = 1;

        public VolumeFlyout(AppSettings s)
        {
            _s = s;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowInTaskbar = false;
            ShowActivated = false;
            Focusable = false;
            Topmost = true;
            ResizeMode = ResizeMode.NoResize;
            Width = 440;    // zapas na odbicie animacji; przezroczysta część przepuszcza kliknięcia
            Height = 250;
            Title = "Watted volume";
            UseLayoutRounding = true;
            SetResourceReference(FontFamilyProperty, "UiFont");
            SetResourceReference(ForegroundProperty, "TextBrush");

            // --- głośność
            _volIcon = Glyph("IcoSpeaker", 22);
            _volume = new LevelBar(_ink);
            _volume.Changed += v => { SystemControls.SetVolume(v); ShowVolume(); Stay(); };
            _volText = Number();
            _volRow = Row(Press(_volIcon, "FlMute", () => { SystemControls.ToggleMute(); ShowVolume(); Stay(); }, 36), _volume, _volText);

            // --- jasność
            _sunIcon = Glyph("IcoSun", 21);
            _sunIcon.RenderTransformOrigin = new Point(0.5, 0.5);
            _sunIcon.RenderTransform = new RotateTransform();
            _bright = new LevelBar(_ink);
            _bright.Changed += v => { ShowBrightness(v); WriteBrightness(v); Stay(); };
            _brightText = Number();
            _brightRow = Row(new Border { Width = 36, Height = 36, Child = _sunIcon }, _bright, _brightText);

            // --- co gra
            _art = new Grid { Width = 52, Height = 52, Margin = new Thickness(0, 0, 12, 0), Clip = new RectangleGeometry(new Rect(0, 0, 52, 52), 10, 10) };
            _art.SetResourceReference(Panel.BackgroundProperty, "TileBrush");
            _art.Children.Add(Glyph("IcoMusic", 22, "MutedBrush"));
            _titles = new Grid { ClipToBounds = true, VerticalAlignment = VerticalAlignment.Center };
            _playIcon = Glyph("IcoPlay", 20);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
            buttons.Children.Add(Press(Glyph("IcoPrev", 18), "FlPrev", () => Media(MediaCommand.Previous), 34));
            buttons.Children.Add(Press(_playIcon, "FlPlay", () => Media(MediaCommand.Toggle), 34));
            buttons.Children.Add(Press(Glyph("IcoNext", 18), "FlNext", () => Media(MediaCommand.Next), 34));
            var media = new DockPanel { Height = MediaH, Visibility = Visibility.Collapsed };
            DockPanel.SetDock(_art, Dock.Left);
            DockPanel.SetDock(buttons, Dock.Right);
            foreach (FrameworkElement e in new FrameworkElement[] { _art, buttons, _titles }) { e.VerticalAlignment = VerticalAlignment.Bottom; media.Children.Add(e); }
            buttons.Margin = new Thickness(10, 0, 0, 9);
            _titles.Margin = new Thickness(0, 0, 0, 7);
            _titles.Height = 40;
            _mediaRow = media;

            _body = new StackPanel
            {
                Width = FullW - 30, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, Pad - 1, 0, 0), RenderTransform = _bodyMove, Children = { _volRow, _brightRow, _mediaRow },
            };
            _pill = Glyph("IcoSpeaker", 21);
            _shell = new Border
            {
                CornerRadius = new CornerRadius(20), BorderThickness = new Thickness(1), ClipToBounds = true, RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = new TransformGroup { Children = { _zoom, _move } },
                HorizontalAlignment = HorizontalAlignment.Center, Width = PillW, Height = PillH, Child = new Grid { Children = { _pill, _body } },
            };
            _shell.SetResourceReference(Border.BackgroundProperty, "PopupBrush");
            _shell.SetResourceReference(Border.BorderBrushProperty, "CardBorderBrush");
            Content = new Grid { Children = { _shell } };

            _hide = new DispatcherTimer();
            _hide.Tick += (_, _) => { if (Pointed() || _volume.Dragging || _bright.Dragging) return; _hide.Stop(); Retract(); };
            _poll = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _poll.Tick += (_, _) => _ = ReadMedia();
            _shell.MouseLeave += (_, _) => { if (!_closing) Stay(left: true); };
            MouseWheel += (_, e) =>
            {
                if (_showVol) Step(e.Delta > 0 ? 2 : -2);
                else { int v = Math.Clamp(_bright.Level + (e.Delta > 0 ? 5 : -5), 0, 100); ShowBrightness(v); WriteBrightness(v); Stay(); }
            };
            IsVisibleChanged += (_, _) => { Beat(); if (!IsVisible) Listen(false); };
            ThemeManager.Changed += () => { if (IsVisible) Ink(); };
            SourceInitialized += (_, _) =>
            {
                var h = new WindowInteropHelper(this).Handle;
                TaskbarNative.MakeToolWindow(h);
                HwndSource.FromHwnd(h)?.AddHook(OnMessage);
            };
        }

        // ------------------------------------------------------------------ elementy

        private static IconView Glyph(string key, double size, string brush = "TextBrush")
        {
            var i = new IconView { Width = size, Height = size, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            i.SetResourceReference(IconView.DataProperty, key);
            i.SetResourceReference(IconView.StrokeProperty, brush);
            return i;
        }

        private static TextBlock Number()
        {
            var t = new TextBlock { FontSize = 15, FontWeight = FontWeights.SemiBold, Width = 34, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            t.SetResourceReference(TextBlock.FontFamilyProperty, "NumberFont");
            t.Typography.NumeralAlignment = FontNumeralAlignment.Tabular;
            return t;
        }

        private static FrameworkElement Row(FrameworkElement left, LevelBar bar, TextBlock right)
        {
            var d = new DockPanel { Height = RowH, Visibility = Visibility.Collapsed };
            DockPanel.SetDock(left, Dock.Left);
            DockPanel.SetDock(right, Dock.Right);
            bar.Margin = new Thickness(10, 0, 8, 0);
            d.Children.Add(left);
            d.Children.Add(right);
            d.Children.Add(bar);
            return d;
        }

        /// <summary>Okrągły przycisk z ikoną (Border, nie Button: okno nie bierze fokusu).</summary>
        private static Border Press(IconView icon, string nameKey, Action run, double size)
        {
            var hover = new Border { CornerRadius = new CornerRadius(9), Opacity = 0 };
            hover.SetResourceReference(Border.BackgroundProperty, "ButtonHoverBrush");
            var b = new Border { Width = size, Height = size, Background = Brushes.Transparent, Cursor = Cursors.Hand, Child = new Grid { Children = { hover, icon } } };
            AutomationProperties.SetName(b, Loc.T(nameKey));
            b.MouseEnter += (_, _) => hover.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(120)));
            b.MouseLeave += (_, _) => hover.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(160)));
            b.MouseLeftButtonUp += (_, _) => { Pop(icon); run(); };
            return b;
        }

        /// <summary>Krótkie "puknięcie" ikony.</summary>
        private static void Pop(IconView icon)
        {
            if (!Anim.Enabled) return;
            icon.RenderTransformOrigin = new Point(0.5, 0.5);
            if (icon.RenderTransform is not ScaleTransform st || st.IsFrozen) icon.RenderTransform = st = new ScaleTransform();
            var a = new DoubleAnimation(0.8, 1, TimeSpan.FromMilliseconds(260)) { EasingFunction = Spring };
            st.BeginAnimation(ScaleTransform.ScaleXProperty, a);
            st.BeginAnimation(ScaleTransform.ScaleYProperty, a);
        }

        // ------------------------------------------------------------------ pokazywanie

        /// <summary>Klawisz głośności: zmiana o krok i pasek na wierzch. Zero to wyciszenie.</summary>
        public void Step(int delta)
        {
            var before = SystemControls.Volume();
            if (delta == 0) SystemControls.ToggleMute();
            else SystemControls.ChangeVolume(delta);
            Popup();
            if (delta != 0 && before is { Muted: false } b && (delta > 0 ? b.Level >= 100 : b.Level <= 0)) Nudge(delta);
        }

        /// <summary>Głośność (z muzyką, jeśli coś gra).</summary>
        public void Popup()
        {
            ShowVolume();
            Open(volume: true, brightness: false);
        }

        /// <summary>Klawisz jasności: sama jasność.</summary>
        public void PopupBrightness(int level)
        {
            if (level < 0) { _ = ReadBrightness(open: true); return; }
            int was = _bright.Level;
            _hasBright = true;
            ShowBrightness(level);
            Open(volume: false, brightness: true);
            if (was == level && level is 0 or 100 && IsVisible) Nudge(level == 0 ? -1 : 1);
        }

        /// <summary>Podgląd z ustawień: głośność, jasność (laptop) i muzyka naraz.</summary>
        public void Preview()
        {
            _preview = true;
            ShowVolume();
            Open(volume: true, brightness: _hasBright == true);
            if (_hasBright == null) _ = ReadBrightness(open: false);
        }

        /// <summary>Podgląd od początku, z animacją wejścia.</summary>
        public void Replay()
        {
            if (IsVisible) { _moving = _closing = false; Hide(); }
            Preview();
            _preview = false;   // czas na ekranie taki, jak naprawdę
            Stay();
        }

        private double FullHeight() =>
            2 * Pad + (_showVol ? RowH : 0) + (_showBright ? RowH : 0) + (_mediaRow.Visibility == Visibility.Visible ? MediaH : 0);

        private bool _atTop, _moving;

        private void Open(bool volume, bool brightness)
        {
            bool top = _s.FlyoutPosition == "top";
            if (_moving) return;
            if (IsVisible && _atTop != top)
            {
                // zmiana miejsca przy otwartym pasku: gaśnie tu i wychodzi od nowa po drugiej stronie
                _moving = true;
                _hide.Stop();
                volume |= _showVol;
                brightness |= _showBright;
                To(_shell, OpacityProperty, 0, 130, null, 0, () => { _moving = _closing = false; Hide(); Open(volume, brightness); });
                return;
            }
            bool fresh = !IsVisible;
            _atTop = top;
            double from = top ? -1 : 1;
            if (fresh)
            {
                _showVol = _showBright = false;
                _mediaRow.Visibility = Visibility.Collapsed;
            }
            Reveal(_volRow, ref _showVol, volume || _showVol, fresh);
            Reveal(_brightRow, ref _showBright, brightness || _showBright, fresh);
            if (_media != null && _showVol && _s.FlyoutMusic && fresh) { Set(_mediaRow, OpacityProperty, 1); _mediaRow.Visibility = Visibility.Visible; }
            else if (!_s.FlyoutMusic) _mediaRow.Visibility = Visibility.Collapsed;
            Ink(jump: fresh);
            if (fresh)
            {
                _pill.SetResourceReference(IconView.DataProperty, volume ? VolumeIcon() : "IcoSun");
                _shell.VerticalAlignment = top ? VerticalAlignment.Top : VerticalAlignment.Bottom;
                _shell.Margin = new Thickness(0, 22, 0, 32);
                Start(from);
                Show();
                Place();
                Listen(true);
                _rest = GetCursorPos(out var c) ? (c.X, c.Y) : null;
            }
            if (fresh || _closing)
            {
                _closing = false;
                Enter(fresh);
            }
            else To(_shell, HeightProperty, FullHeight(), 260, Motion.Out);
            if (_showVol && _s.FlyoutMusic)
            {
                _ = ReadMedia();
                _poll.Start();
            }
            Beat();
            Stay();
        }

        /// <summary>Wiersz dochodzący do otwartego paska pojawia się łagodnie.</summary>
        private static void Reveal(FrameworkElement row, ref bool shown, bool show, bool fresh)
        {
            row.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (show && !shown && !fresh) { Set(row, OpacityProperty, 0); To(row, OpacityProperty, 1, 220, null, 80); }
            else if (show && fresh) Set(row, OpacityProperty, 1);
            shown = show;
        }

        /// <summary>Odliczanie do schowania od nowa. Po zjechaniu kursorem z paska jest krótsze - wtedy już nic nie trzeba zdążyć.</summary>
        private void Stay(bool left = false)
        {
            double s = _s.FlyoutStay / 10.0;
            if (_mediaRow.Visibility == Visibility.Visible) s += 0.5;
            if (_preview) s = Math.Max(s, 2.5);
            if (left) s = Math.Min(s, 0.8);
            _hide.Stop();
            _hide.Interval = TimeSpan.FromSeconds(s);
            _hide.Start();
        }

        private (int X, int Y)? _rest;

        /// <summary>Kursor jest na pasku. Gdy tylko leżał w miejscu, w którym pasek się pokazał, nie trzyma go na ekranie.</summary>
        private bool Pointed()
        {
            if (!_shell.IsMouseOver) return false;
            if (_rest is { } r && GetCursorPos(out var c) && c.X == r.X && c.Y == r.Y) return false;
            _rest = null;
            return true;
        }

        // ------------------------------------------------------------------ animacja wejścia i wyjścia

        private string Motif => Anim.Enabled ? _s.FlyoutAnim : "none";

        /// <summary>Stan paska tuż przed wejściem; <paramref name="from"/>: -1 od góry, 1 od dołu.</summary>
        private void Start(double from)
        {
            string m = Motif;
            bool pill = m == "expand";
            Set(_shell, WidthProperty, pill ? PillW : FullW);
            Set(_shell, HeightProperty, pill ? PillH : FullHeight());
            Set(_shell, OpacityProperty, m == "none" ? 1 : 0);
            Set(_move, TranslateTransform.YProperty, m switch { "expand" => from * 46, "slide" => from * (FullHeight() + 44), "pop" => from * 10, _ => 0 });
            Set(_zoom, ScaleTransform.ScaleXProperty, m == "pop" ? 0.72 : 1);
            Set(_zoom, ScaleTransform.ScaleYProperty, m == "pop" ? 0.72 : 1);
            Set(_pill, OpacityProperty, pill ? 1 : 0);
            Set(_body, OpacityProperty, pill ? 0 : 1);
            Set(_bodyMove, TranslateTransform.YProperty, pill ? from * 8 : 0);
        }

        /// <summary>Wejście. Przerwane chowanie wraca tą samą drogą, od miejsca, w którym pasek jest.</summary>
        private void Enter(bool fresh)
        {
            string m = Motif;
            int d = fresh && m == "expand" ? 1 : 0;
            To(_shell, OpacityProperty, 1, m switch { "fade" => 220, "pop" => 140, "slide" => 90, _ => 110 });
            To(_move, TranslateTransform.YProperty, 0, m == "slide" ? 380 : 340, m == "slide" ? Motion.Out : Spring);
            To(_zoom, ScaleTransform.ScaleXProperty, 1, 380, Spring);
            To(_zoom, ScaleTransform.ScaleYProperty, 1, 380, Spring);
            To(_shell, WidthProperty, FullW, 430, Spring, 120 * d);
            To(_shell, HeightProperty, FullHeight(), 340, Motion.Out, 120 * d);
            To(_pill, OpacityProperty, 0, 110, null, 150 * d);
            To(_body, OpacityProperty, 1, 200, null, 190 * d);
            To(_bodyMove, TranslateTransform.YProperty, 0, 320, Motion.Out, 190 * d);
        }

        /// <param name="quick">Kliknięcie obok: ta sama animacja, krócej.</param>
        private void Retract(bool quick = false)
        {
            _hide.Stop();
            _poll.Stop();
            _preview = false;
            string m = Motif;
            if (m == "none") { _closing = false; Hide(); return; }
            _closing = true;
            double to = _atTop ? -1 : 1, k = quick ? 0.7 : 1;
            int T(int ms) => (int)(ms * k);
            Action done = () => { if (_closing) { _closing = false; Hide(); } };
            switch (m)
            {
                case "slide":
                    To(_shell, OpacityProperty, 0, T(90), null, T(150));
                    To(_move, TranslateTransform.YProperty, to * (FullHeight() + 44), T(240), In, 0, done);
                    break;
                case "pop":
                    To(_zoom, ScaleTransform.ScaleXProperty, 0.86, T(170), In);
                    To(_zoom, ScaleTransform.ScaleYProperty, 0.86, T(170), In);
                    To(_shell, OpacityProperty, 0, T(170), null, 0, done);
                    break;
                case "fade":
                    To(_shell, OpacityProperty, 0, T(220), null, 0, done);
                    break;
                default:
                    To(_body, OpacityProperty, 0, T(100));
                    To(_pill, OpacityProperty, 1, T(110), null, T(80));
                    To(_shell, WidthProperty, PillW, T(220), Motion.InOut);
                    To(_shell, HeightProperty, PillH, T(220), Motion.InOut);
                    To(_shell, OpacityProperty, 0, T(110), null, T(220));
                    To(_move, TranslateTransform.YProperty, to * 40, T(160), In, T(170), done);
                    break;
            }
        }

        // ------------------------------------------------------------------ kliknięcie gdzie indziej

        /// <summary>
        /// Przyciski myszy z całego systemu, tylko gdy pasek jest na ekranie. Windows podaje je przez Raw Input -
        /// bez haka, który opóźniałby mysz w grach.
        /// </summary>
        private void Listen(bool on)
        {
            var h = new WindowInteropHelper(this).Handle;
            if (h == IntPtr.Zero) return;
            var d = new[] { new RawDevice { Page = 1, Usage = 2 /*mysz*/, Flags = on ? 0x100 /*RIDEV_INPUTSINK*/ : 0x1 /*RIDEV_REMOVE*/, Target = on ? h : IntPtr.Zero } };
            if (!RegisterRawInputDevices(d, 1, Marshal.SizeOf<RawDevice>()) && on) Log.Write("Raw input " + Marshal.GetLastWin32Error());
        }

        private IntPtr OnMessage(IntPtr hwnd, int msg, IntPtr w, IntPtr l, ref bool handled)
        {
            if (msg != 0x00FF /*WM_INPUT*/) return IntPtr.Zero;
            var raw = new RawMouse();
            int size = Marshal.SizeOf<RawMouse>();
            if (GetRawInputData(l, 0x10000003 /*RID_INPUT*/, ref raw, ref size, 8 + 2 * IntPtr.Size) > 0 && raw.Type == 0
                && (raw.Buttons & (0x1 | 0x4 | 0x10)) != 0 && GetCursorPos(out var p)) OnClick(p.X, p.Y);
            return IntPtr.Zero;
        }

        /// <summary>Wciśnięcie przycisku myszy w dowolnym miejscu ekranu (piksele).</summary>
        internal void OnClick(double x, double y)
        {
            if (!IsVisible || _closing || _volume.Dragging || _bright.Dragging) return;
            var r = new Rect(_shell.PointToScreen(new Point(0, 0)), _shell.PointToScreen(new Point(_shell.ActualWidth, _shell.ActualHeight)));
            if (!r.Contains(x, y)) Retract(quick: true);
        }

        [StructLayout(LayoutKind.Sequential)] private struct RawDevice { public ushort Page, Usage; public int Flags; public IntPtr Target; }
        [StructLayout(LayoutKind.Sequential)] private struct CursorPoint { public int X, Y; }
        /// <summary>RAWINPUT dla myszy: nagłówek i stan przycisków.</summary>
        [StructLayout(LayoutKind.Sequential)]
        private struct RawMouse { public int Type, Size; public IntPtr Device, Param; public ushort Flags, Pad, Buttons, Wheel; public uint RawButtons; public int X, Y; public uint Extra; }

        [DllImport("user32.dll", SetLastError = true)] private static extern bool RegisterRawInputDevices([In] RawDevice[] devices, int count, int size);
        [DllImport("user32.dll")] private static extern int GetRawInputData(IntPtr input, int command, ref RawMouse data, ref int size, int header);
        [DllImport("user32.dll")] private static extern bool GetCursorPos(out CursorPoint p);

        /// <summary>Naciśnięcie na końcu skali: pasek lekko się odbija.</summary>
        private void Nudge(int dir)
        {
            if (!Anim.Enabled) return;
            var a = new DoubleAnimationUsingKeyFrames();
            a.KeyFrames.Add(new EasingDoubleKeyFrame(Math.Sign(dir) * 7, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(70)), Motion.Out));
            a.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(320)), Spring));
            _move.BeginAnimation(TranslateTransform.XProperty, a);
        }

        /// <summary>
        /// Automatycznie ukrywany pasek zadań nie zmniejsza obszaru roboczego, a po wysunięciu przykryłby nasz pasek.
        /// Zostawiamy mu miejsce przy tej krawędzi, przy której się wysuwa.
        /// </summary>
        private (double Up, double Down) HiddenTaskbar()
        {
            try
            {
                if (!TaskbarNative.IsAutoHide() || TaskbarNative.Get() is not { Horizontal: true } t) return (0, 0);
                double h = Math.Clamp(t.Bounds.Height / VisualTreeHelper.GetDpi(this).DpiScaleY, 0, 120);
                return t.Edge == TaskbarNative.Edge.Top ? (h, 0) : (0, h);
            }
            catch (Exception ex) { Log.Write("Taskbar", ex); return (0, 0); }
        }

        private void Place()
        {
            var w = SystemParameters.WorkArea;
            var (up, down) = HiddenTaskbar();
            Left = Math.Round(w.Left + (w.Width - Width) / 2);
            Top = Math.Round(_atTop ? w.Top + up : w.Bottom - down - Height);
        }

        // ------------------------------------------------------------------ kolor

        /// <summary>Kolor paska: z okładki (gdy włączone i coś gra), wybrany albo taki jak w całym Watted.</summary>
        private void Ink(bool jump = false)
        {
            var c = _s.FlyoutCover && _s.FlyoutMusic && _media != null && _cover is { } k ? k
                : _s.FlyoutColor == "style" ? ThemeManager.AccentColor : ThemeManager.AccentSample(_s.FlyoutColor);
            if (jump || !Anim.Enabled) { _ink.BeginAnimation(SolidColorBrush.ColorProperty, null); _ink.Color = c; }
            else _ink.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(c, TimeSpan.FromMilliseconds(320)));
        }

        /// <summary>Główny kolor okładki. W tle, na zmniejszonym obrazku.</summary>
        private static Color? ColorOf(ImageSource? art, bool light)
        {
            if (art is not BitmapSource src || src.PixelWidth < 1 || src.PixelHeight < 1) return null;
            double k = Math.Min(1, 40.0 / Math.Max(src.PixelWidth, src.PixelHeight));
            var small = new FormatConvertedBitmap(new TransformedBitmap(src, new ScaleTransform(k, k)), PixelFormats.Bgra32, null, 0);
            var px = new byte[small.PixelWidth * small.PixelHeight * 4];
            small.CopyPixels(px, small.PixelWidth * 4, 0);
            return CoverColor.Pick(px, light) is { } c ? Color.FromRgb(c.R, c.G, c.B) : null;
        }

        // ------------------------------------------------------------------ głośność

        private string VolumeIcon() => _volume.Level == 0 || _muted ? "IcoMute" : _volume.Level < 50 ? "IcoSpeakerLow" : "IcoSpeaker";
        private bool _muted;

        private void ShowVolume()
        {
            var v = SystemControls.Volume();
            int level = v?.Level ?? 0;
            _muted = v == null || v.Value.Muted;
            _volume.Level = level;
            _volume.Opacity = v is { Muted: true } ? 0.4 : 1;
            _volText.Text = v == null ? "—" : level.ToString(Loc.Culture);
            _volIcon.SetResourceReference(IconView.DataProperty, VolumeIcon());
        }

        // ------------------------------------------------------------------ jasność (WMI jest wolne - w tle)

        private int _brightTarget;
        private bool _brightWriting;

        private void ShowBrightness(int v)
        {
            _bright.Level = v;
            _brightText.Text = v.ToString(Loc.Culture);
            // słońce obraca się razem z jasnością
            To(_sunIcon.RenderTransform, RotateTransform.AngleProperty, v * 1.35, 220, Motion.Out);
        }

        private async void WriteBrightness(int v)
        {
            _brightTarget = v;
            if (_brightWriting) return;
            _brightWriting = true;
            try
            {
                int done = -1;
                while (done != _brightTarget)
                {
                    int t = done = _brightTarget;
                    await Task.Run(() => SystemControls.SetBrightness(t));
                }
            }
            catch (Exception ex) { Log.Write("Brightness", ex); }
            finally { _brightWriting = false; }
        }

        private async Task ReadBrightness(bool open)
        {
            var b = await Task.Run(SystemControls.Brightness);
            _hasBright = b != null;
            if (b is not { } v || _bright.Dragging) return;
            ShowBrightness(v);
            if (open) Open(volume: false, brightness: true);
            else if (_preview && IsVisible && !_closing) Open(volume: true, brightness: true);
        }

        // ------------------------------------------------------------------ muzyka

        private async Task ReadMedia()
        {
            if (!_s.FlyoutMusic || _mediaBusy) return;
            _mediaBusy = true;
            try
            {
                // okładka bywa gotowa chwilę po zmianie utworu - trzy próby, potem bez niej
                string known = _media != null && (_media.Art != null || ++_artTries > 3) ? _media.Key : "";
                bool light = ThemeManager.IsLight;
                var (m, color) = await Task.Run(() =>
                {
                    var i = MediaSession.Current(known);
                    return (i, i?.Art == null ? null : ColorOf(i.Art, light));
                });
                ShowMedia(m, color);
            }
            catch (Exception ex) { Log.Write("Media", ex); }
            finally { _mediaBusy = false; }
        }

        internal void ShowMedia(MediaInfo? m, Color? color = null)
        {
            bool had = _mediaRow.Visibility == Visibility.Visible;
            bool show = m != null && _showVol && _s.FlyoutMusic;
            if (m == null) { _media = null; _cover = null; }
            else
            {
                bool other = _media == null || m.Key != _media.Key;
                if (other)
                {
                    _artTries = 0;
                    ShowTitles(m, animate: had);
                }
                var art = m.Art ?? (other ? null : _media!.Art);
                if (other || (m.Art != null && _media!.Art == null)) ShowArt(art, animate: had);
                if (m.Art != null) _cover = color;
                else if (other) _cover = null;
                bool toggled = _media != null && !other && _media.Playing != m.Playing;
                _media = m with { Art = art };
                _playIcon.SetResourceReference(IconView.DataProperty, m.Playing ? "IcoPause" : "IcoPlay");
                if (toggled) Pop(_playIcon);
                _skip = 1;
            }
            _mediaRow.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            Ink();
            Beat();
            if (show == had || !IsVisible || _closing) return;
            if (show) { Set(_mediaRow, OpacityProperty, 0); To(_mediaRow, OpacityProperty, 1, 240, null, 110); }
            To(_shell, HeightProperty, FullHeight(), 320, Motion.Out);
            Stay();
        }

        /// <summary>Tytuł i wykonawca; przy zmianie utworu stary wyjeżdża, nowy wjeżdża (następny z prawej, poprzedni z lewej).</summary>
        private void ShowTitles(MediaInfo m, bool animate)
        {
            var title = new TextBlock { Text = m.Title, FontSize = 14, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
            var p = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { title }, RenderTransform = new TranslateTransform() };
            if (m.Artist.Length > 0)
            {
                var artist = new TextBlock { Text = m.Artist, FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 1, 0, 0) };
                artist.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
                p.Children.Add(artist);
            }
            if (!animate || !Anim.Enabled) { _titles.Children.Clear(); _titles.Children.Add(p); return; }
            foreach (FrameworkElement old in _titles.Children)
            {
                To(old, OpacityProperty, 0, 130);
                To(old.RenderTransform, TranslateTransform.XProperty, -26 * _skip, 170, In, 0, () => _titles.Children.Remove(old));
            }
            p.Opacity = 0;
            _titles.Children.Add(p);
            Set(p.RenderTransform, TranslateTransform.XProperty, 34 * _skip);
            To(p, OpacityProperty, 1, 200, null, 100);
            To(p.RenderTransform, TranslateTransform.XProperty, 0, 340, Motion.Out, 100);
        }

        private void ShowArt(ImageSource? art, bool animate)
        {
            while (_art.Children.Count > 2) _art.Children.RemoveAt(1);
            var old = _art.Children.Count > 1 ? (FrameworkElement)_art.Children[1] : null;
            if (art == null) { if (old != null) _art.Children.Remove(old); return; }
            var img = new Image { Source = art, Stretch = Stretch.UniformToFill };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            _art.Children.Add(img);
            if (!animate || !Anim.Enabled) { if (old != null) _art.Children.Remove(old); return; }
            img.RenderTransformOrigin = new Point(0.5, 0.5);
            var st = new ScaleTransform();
            img.RenderTransform = st;
            Set(img, OpacityProperty, 0);
            Set(st, ScaleTransform.ScaleXProperty, 1.25);
            Set(st, ScaleTransform.ScaleYProperty, 1.25);
            To(img, OpacityProperty, 1, 220);
            To(st, ScaleTransform.ScaleXProperty, 1, 380, Motion.Out);
            To(st, ScaleTransform.ScaleYProperty, 1, 380, Motion.Out, 0, () => { if (old != null) _art.Children.Remove(old); });
        }

        private async void Media(MediaCommand cmd)
        {
            Stay();
            _skip = cmd == MediaCommand.Previous ? -1 : 1;
            int skip = _skip;
            try
            {
                await Task.Run(() => MediaSession.Send(cmd));
                await Task.Delay(250);
                _skip = skip;
                await ReadMedia();
            }
            catch (Exception ex) { Log.Write("Media", ex); }
        }

        // ------------------------------------------------------------------ fala na pasku, gdy coś gra

        private SystemControls.PeakMeter? _meter;
        private bool _beating;
        private TimeSpan _last;

        /// <summary>Włącza falę tylko wtedy, gdy pasek jest na ekranie i muzyka gra; w każdym innym przypadku nic się nie odrysowuje.</summary>
        private void Beat()
        {
            bool play = IsVisible && _showVol && _s.FlyoutMusic && _media is { Playing: true } && Anim.Enabled;
            _volume.Playing = play;
            bool run = IsVisible && (play || _volume.Wave > 0.01);
            if (run == _beating) return;
            _beating = run;
            if (run)
            {
                _meter = new SystemControls.PeakMeter();
                _last = TimeSpan.Zero;
                CompositionTarget.Rendering += OnFrame;
            }
            else
            {
                CompositionTarget.Rendering -= OnFrame;
                _meter?.Dispose();
                _meter = null;
                _volume.Rest();
            }
        }

        private void OnFrame(object? sender, EventArgs e)
        {
            var t = ((RenderingEventArgs)e).RenderingTime;
            double dt = (t - _last).TotalSeconds;
            if (dt < 0.013) return;   // najwyżej ok. 60 klatek, także na szybszym ekranie
            _last = t;
            _volume.Frame(Math.Min(dt, 0.05), _meter?.Peak() ?? -1);
            if (!_volume.Playing && _volume.Wave <= 0.01) Beat();
        }
    }

    /// <summary>
    /// Pasek poziomu 0-100: kliknięcie i przeciągnięcie ustawia wartość. Gdy gra muzyka, wypełniona część faluje
    /// w rytm dźwięku (<see cref="Frame"/>), a po zatrzymaniu wraca do prostej.
    /// </summary>
    internal sealed class LevelBar : FrameworkElement
    {
        private static readonly DependencyProperty ShownProperty = DependencyProperty.Register("Shown", typeof(double), typeof(LevelBar), new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));
        private static readonly DependencyProperty TrackProperty = DependencyProperty.Register("Track", typeof(Brush), typeof(LevelBar), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
        private readonly Brush _fill;
        private int _level;
        private double _phase, _loud;

        public event Action<int>? Changed;
        public bool Dragging { get; private set; }

        /// <summary>Muzyka gra - fala rośnie; inaczej opada do prostej.</summary>
        public bool Playing { get; set; }
        /// <summary>0 - prosty pasek, 1 - pełna fala.</summary>
        public double Wave { get; private set; }

        public LevelBar(Brush fill)
        {
            _fill = fill;
            Height = 30;
            VerticalAlignment = VerticalAlignment.Center;
            Cursor = Cursors.Hand;
            SetResourceReference(TrackProperty, "TrackOffBrush");
            MouseLeftButtonDown += (_, e) => { Dragging = CaptureMouse(); Pick(e.GetPosition(this).X); };
            MouseMove += (_, e) => { if (Dragging) Pick(e.GetPosition(this).X); };
            MouseLeftButtonUp += (_, _) => ReleaseMouseCapture();
            LostMouseCapture += (_, _) => Dragging = false;
        }

        public int Level
        {
            get => _level;
            set
            {
                _level = Math.Clamp(value, 0, 100);
                if (Dragging || !Anim.Enabled || !IsVisible) { BeginAnimation(ShownProperty, null); SetValue(ShownProperty, (double)_level); }
                else BeginAnimation(ShownProperty, new DoubleAnimation(_level, TimeSpan.FromMilliseconds(160)) { EasingFunction = Motion.Out });
            }
        }

        private void Pick(double x)
        {
            int v = (int)Math.Round(Math.Clamp(x / Math.Max(1, ActualWidth), 0, 1) * 100);
            if (v == _level) return;
            Level = v;
            Changed?.Invoke(v);
        }

        /// <summary>Kolejna klatka fali. <paramref name="peak"/>: siła dźwięku 0-1 albo -1, gdy nieznana.</summary>
        public void Frame(double dt, double peak)
        {
            Wave = Playing ? Math.Min(1, Wave + dt / 0.45) : Math.Max(0, Wave - dt / 0.3);
            double loud = peak < 0 ? 0.55 + 0.25 * Math.Sin(_phase * 0.37) : Math.Sqrt(Math.Clamp(peak, 0, 1));
            _loud += (loud - _loud) * Math.Min(1, dt * (loud > _loud ? 22 : 7));   // szybko w górę, wolniej w dół
            _phase += dt * (5 + 4 * _loud);
            InvalidateVisual();
        }

        public void Rest()
        {
            Wave = _loud = 0;
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth, mid = ActualHeight / 2;
            if (w <= 0) return;
            double wave = Wave * Wave * (3 - 2 * Wave);      // łagodne przejście między prostą a falą
            double h = 8 - 3 * wave;                          // fala jest cieńsza od prostego paska
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, ActualHeight));   // cała wysokość łapie mysz
            var track = (Brush?)GetValue(TrackProperty);
            double f = (double)GetValue(ShownProperty) / 100 * w;
            if (wave < 0.001)
            {
                dc.DrawRoundedRectangle(track, null, new Rect(0, mid - h / 2, w, h), h / 2, h / 2);
                if (f > 0.5) dc.DrawRoundedRectangle(_fill, null, new Rect(0, mid - h / 2, Math.Max(h, f), h), h / 2, h / 2);
                return;
            }
            // reszta skali za małą przerwą, potem falująca część z uchwytem na końcu
            double rest = f + 8 * wave;
            if (rest < w - h) dc.DrawRoundedRectangle(track, null, new Rect(rest, mid - h / 2, w - rest, h), h / 2, h / 2);
            if (f > h)
            {
                double amp = wave * (1.1 + 5.2 * _loud), end = f - h / 2;
                var g = new StreamGeometry();
                using (var c = g.Open())
                {
                    bool first = true;
                    for (double x = h / 2; ; x += 2)
                    {
                        bool last = x >= end;
                        if (last) x = end;
                        double edge = Math.Min(1, Math.Min((x - h / 2) / 14, (end - x) / 14));   // końce trzymają się środka
                        var p = new Point(x, mid + Math.Sin(x / 4.6 - _phase) * amp * edge);
                        if (first) c.BeginFigure(p, false, false); else c.LineTo(p, true, true);
                        first = false;
                        if (last) break;
                    }
                }
                g.Freeze();
                dc.DrawGeometry(null, new Pen(_fill, h) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round }, g);
            }
            double th = 8 + 10 * wave;
            dc.DrawRoundedRectangle(_fill, null, new Rect(Math.Clamp(f - 2, 0, w - 4), mid - th / 2, 4, th), 2, 2);
        }
    }
}
