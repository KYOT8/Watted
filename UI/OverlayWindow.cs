using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Watted.Core;

namespace Watted.UI
{
    /// <summary>
    /// Nakładka na ekranie (OSD): małe, półprzezroczyste okienko zawsze na wierzchu z poborem, temperaturą
    /// i obciążeniem - np. w grze w trybie okna bez ramki. Przeciąga się je myszą; zablokowane przepuszcza kliknięcia.
    /// </summary>
    public sealed class OverlayWindow : Window
    {
        private readonly AppSettings _s;
        private readonly Border _root;
        private readonly Grid _grid;
        private readonly SeenTimer _topmost;
        private IntPtr _hwnd;
        private Snapshot? _last;

        private static Color CpuColor => ThemeManager.CpuColor;
        // nakładka jest zawsze ciemna (leży na grze), więc w jasnym stylu bierze kolory ciemnego
        private static Color GpuColor => ThemeManager.IsLight ? Color.FromRgb(0xD6, 0xD6, 0xDB) : ThemeManager.GpuColor;
        private static readonly Color BatteryColor = Color.FromRgb(0x4C, 0xC9, 0x7F);
        private static readonly Color FpsColor = Colors.White;

        /// <summary>Klatki na sekundę programu na pierwszym planie (null = nie wyświetla klatek przez DirectX).</summary>
        public Func<(double? Fps, string Process)>? FpsSource { get; set; }
        private TextBlock? _fpsText;
        private bool _fpsShown;
        private SeenTimer? _fpsTimer;

        public event Action? OpenRequested;
        public event Action? HideRequested;
        /// <summary>Użytkownik zmienił blokadę z menu nakładki.</summary>
        public event Action? LockChanged;

        public OverlayWindow(AppSettings settings)
        {
            _s = settings;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            ResizeMode = ResizeMode.NoResize;
            SizeToContent = SizeToContent.WidthAndHeight;
            Title = "Watted overlay";
            WindowStartupLocation = WindowStartupLocation.Manual;

            _grid = new Grid();
            _grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _root = new Border
            {
                Child = _grid,
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(12, 8, 14, 8),
            };
            Content = _root;

            PlaceInitially();

            SourceInitialized += (_, _) =>
            {
                _hwnd = new WindowInteropHelper(this).Handle;
                TaskbarNative.MakeToolWindow(_hwnd);
                TaskbarNative.SetClickThrough(_hwnd, _s.OverlayLocked);
            };

            MouseLeftButtonDown += (_, e) =>
            {
                if (_s.OverlayLocked || e.ButtonState != MouseButtonState.Pressed) return;
                try { DragMove(); } catch { }
                SavePosition();
            };
            MouseRightButtonUp += (_, _) => ShowMenu();

            // gry i inne okna "zawsze na wierzchu" potrafią przykryć nakładkę - przywracamy ją co 2 s
            _topmost = new SeenTimer(TimeSpan.FromSeconds(2), () =>
            {
                if (_hwnd == IntPtr.Zero || !IsVisible) return;
                try
                {
                    var r = TaskbarNative.WindowRect(_hwnd);
                    TaskbarNative.PlaceTopmost(_hwnd, r.Left, r.Top);
                }
                catch { }
            });
            _topmost.Start();

            Loc.Changed += Rebuild;
            Closed += (_, _) =>
            {
                _topmost.Stop();
                Loc.Changed -= Rebuild;
            };

            ApplyStyle();
            Rebuild();
        }

        /// <summary>Zapamiętana pozycja (jeśli nadal jest na którymś ekranie) albo lewy górny róg ekranu głównego.</summary>
        private void PlaceInitially()
        {
            double left = SystemParameters.VirtualScreenLeft, top = SystemParameters.VirtualScreenTop;
            double right = left + SystemParameters.VirtualScreenWidth, bottom = top + SystemParameters.VirtualScreenHeight;
            if (_s.OverlayX is { } x && _s.OverlayY is { } y && x >= left - 50 && x < right - 40 && y >= top - 20 && y < bottom - 30)
            {
                Left = x;
                Top = y;
            }
            else
            {
                Left = SystemParameters.WorkArea.Left + 24;
                Top = SystemParameters.WorkArea.Top + 24;
            }
        }

        private (int X, int Y) _drift;

        /// <summary>Ochrona OLED: nakładka o parę punktów dalej; zapisane miejsce się nie zmienia.</summary>
        public void Shift((int X, int Y) by)
        {
            if (by == _drift || double.IsNaN(Left) || double.IsNaN(Top)) return;
            Left += by.X - _drift.X;
            Top += by.Y - _drift.Y;
            _drift = by;
        }

        private void SavePosition()
        {
            if (double.IsNaN(Left) || double.IsNaN(Top)) return;
            _s.OverlayX = Math.Round(Left - _drift.X);
            _s.OverlayY = Math.Round(Top - _drift.Y);
            _s.Save();
        }

        /// <summary>Przezroczystość, rozmiar czcionki i blokada - po zmianie w ustawieniach.</summary>
        public void ApplyStyle()
        {
            byte a = (byte)Math.Clamp(_s.OverlayOpacity * 255 / 100, 30, 255);
            _root.Background = new SolidColorBrush(Color.FromArgb(a, 0x0B, 0x0B, 0x0C));
            _root.BorderBrush = new SolidColorBrush(Color.FromArgb((byte)(a / 4), 0xFF, 0xFF, 0xFF));
            _root.BorderThickness = new Thickness(1);
            Cursor = _s.OverlayLocked ? Cursors.Arrow : Cursors.SizeAll;
            TaskbarNative.SetClickThrough(_hwnd, _s.OverlayLocked);
            Rebuild();
        }

        public void Update(Snapshot snap)
        {
            if (snap.Initializing) return;
            _last = snap;
            Rebuild();
        }

        public void Rebuild()
        {
            _grid.Children.Clear();
            _grid.RowDefinitions.Clear();
            var snap = _last;
            if (snap == null)
            {
                AddRow(0, "Watted", Loc.T("Detecting"), Colors.White);
                return;
            }

            var c = Loc.Culture;
            int row = 0;
            _fpsText = null;
            if (_s.OverlayFps && FpsSource?.Invoke() is { Fps: { } fps })
            {
                _fpsText = AddRow(row++, "FPS", FpsText(fps), FpsColor);
                _fpsShown = true;
            }
            else _fpsShown = false;
            if (snap.TotalWatts is { } total)
                AddRow(row++, Loc.T("OvTotal"), Watts(total), Colors.White);

            foreach (var cpu in snap.Components.Where(x => x.Kind == ComponentKind.Cpu))
                AddRow(row++, "CPU", Line(cpu), CpuColor);

            var gpus = snap.Components.Where(x => x.Kind == ComponentKind.Gpu && !x.IsIntegratedGpu).ToList();
            if (gpus.Count == 0) gpus = snap.Components.Where(x => x.Kind == ComponentKind.Gpu).ToList();
            for (int i = 0; i < gpus.Count; i++)
                AddRow(row++, gpus.Count > 1 ? "GPU " + (i + 1).ToString(c) : "GPU", Line(gpus[i]), GpuColor);

            if (_s.OverlayBattery && snap.Battery?.ChargePercent is { } pct)
            {
                string text = pct.ToString("0", c) + " %" + (snap.Battery.IsCharging ? " ⚡" : "");
                if (snap.Battery.IsDischarging && snap.Battery.TimeEstimate is { } t)
                    text += " · " + (t.TotalHours >= 1 ? $"{(int)t.TotalHours} h {t.Minutes:00} min" : $"{t.Minutes} min");
                AddRow(row++, Loc.T("OvBattery"), text, BatteryColor);
            }
            if (row == 0) AddRow(0, "Watted", Loc.T("NoData"), Colors.White);
        }

        private string Line(ComponentReading r)
        {
            var c = Loc.Culture;
            var parts = new System.Collections.Generic.List<string> { r.Watts is { } w ? Watts(w) : "—" };
            if (_s.OverlayTemps && r.TemperatureC is { } t) parts.Add(t.ToString("0", c) + " °C");
            if (_s.OverlayLoads && r.LoadPercent is { } l) parts.Add(l.ToString("0", c) + " %");
            return string.Join("  ·  ", parts);
        }

        private static string Watts(double w) => w.ToString(w < 100 ? "0.0" : "0", Loc.Culture) + " W";

        private static string FpsText(double fps) => fps.ToString("0", Loc.Culture);

        /// <summary>Licznik klatek co pół sekundy (reszta nakładki odświeża się z odczytem czujników).</summary>
        public void StartFps()
        {
            if (_fpsTimer != null) return;
            _fpsTimer = new SeenTimer(TimeSpan.FromMilliseconds(500), () =>
            {
                var r = _s.OverlayFps ? FpsSource?.Invoke() : null;
                bool has = r is { Fps: not null };
                if (has != _fpsShown) { Rebuild(); return; }
                if (has && _fpsText != null) _fpsText.Text = FpsText(r!.Value.Fps!.Value);
            });
            _fpsTimer.Start();
        }

        public void StopFps()
        {
            _fpsTimer?.Stop();
            _fpsTimer = null;
            if (_fpsShown) Rebuild();
        }

        private TextBlock AddRow(int row, string label, string value, Color color)
        {
            _grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            double fs = _s.OverlayFontSize;
            var lab = new TextBlock
            {
                Text = label,
                FontSize = Math.Max(8, fs - 2),
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromArgb(0xB0, color.R, color.G, color.B)),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 1, 12, 1),
            };
            var val = new TextBlock
            {
                Text = value,
                FontSize = fs,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(color),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 1, 0, 1),
            };
            TextOptions.SetTextFormattingMode(val, TextFormattingMode.Display);
            Grid.SetRow(lab, row);
            Grid.SetRow(val, row);
            Grid.SetColumn(val, 1);
            _grid.Children.Add(lab);
            _grid.Children.Add(val);
            return val;
        }

        private void ShowMenu()
        {
            if (_s.OverlayLocked) return;
            var menu = new ContextMenu();
            var open = new MenuItem { Header = Loc.T("OvMenuOpen") };
            open.Click += (_, _) => OpenRequested?.Invoke();
            var lockItem = new MenuItem { Header = Loc.T("OvMenuLock") };
            lockItem.Click += (_, _) =>
            {
                _s.OverlayLocked = true;
                _s.Save();
                ApplyStyle();
                LockChanged?.Invoke();
            };
            var hide = new MenuItem { Header = Loc.T("OvMenuHide") };
            hide.Click += (_, _) => HideRequested?.Invoke();
            menu.Items.Add(open);
            menu.Items.Add(lockItem);
            menu.Items.Add(new Separator());
            menu.Items.Add(hide);
            menu.PlacementTarget = this;
            menu.IsOpen = true;
        }
    }
}
