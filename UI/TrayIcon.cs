using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using Watted.Core;
using WinForms = System.Windows.Forms;

namespace Watted.UI
{
    /// <summary>
    /// Ikona w zasobniku systemowym (obok zegara i baterii). Może pokazywać logo albo
    /// bieżącą liczbę watów narysowaną na ikonie; pełne dane są w podpowiedzi po najechaniu.
    /// </summary>
    public sealed class TrayIcon : IDisposable
    {
        private readonly WinForms.NotifyIcon _icon;
        private readonly Icon _logo;
        private IntPtr _numberHandle;   // HICON narysowanej ikony - trzeba go zwolnić
        private Icon? _numberIcon;
        private bool _lightTaskbar;

        public event Action? ShowRequested;
        /// <summary>Wybór trybu mocy z menu ("eco", "quiet", "balanced", "performance").</summary>
        public event Action<string>? ProfileRequested;
        public event Action? WidgetToggleRequested;
        public event Action? OverlayToggleRequested;
        /// <summary>Szybka akcja: "screenoff", "lock", "sleep", "hibernate".</summary>
        public event Action<string>? ActionRequested;

        /// <summary>Stan do zaznaczeń w menu: bieżący tryb, widżet włączony, nakładka włączona.</summary>
        public Func<(string Profile, bool Widget, bool Overlay)>? StateProvider;
        /// <summary>Powiadomienie zniknęło (kliknięte, zamknięte lub minął czas).</summary>
        public event Action? BalloonDone;
        public event Action? ExitRequested;

        public TrayIcon()
        {
            _logo = LoadLogo();
            _lightTaskbar = ThemeManager.TaskbarIsLight();
            _icon = new WinForms.NotifyIcon
            {
                Text = "Watted",
                Visible = false,
                Icon = _logo,
            };

            BuildMenu();
            Loc.Changed += OnLanguageChanged;

            _icon.BalloonTipClicked += (_, _) => { ShowRequested?.Invoke(); BalloonDone?.Invoke(); };
            _icon.BalloonTipClosed += (_, _) => BalloonDone?.Invoke();

            _icon.MouseClick += (_, e) =>
            {
                if (e.Button == WinForms.MouseButtons.Left) ShowRequested?.Invoke();
            };

            ThemeManager.SystemColorsChanged += OnSystemColorsChanged;
        }

        public bool Visible
        {
            get => _icon.Visible;
            set => _icon.Visible = value;
        }

        /// <summary>
        /// Powiadomienie Windows (w Windows 10/11 wyświetlane jako zwykłe powiadomienie systemowe).
        /// Ikona musi być widoczna w czasie jego trwania.
        /// </summary>
        public void Notify(string title, string text)
        {
            try
            {
                _icon.Visible = true;
                _icon.ShowBalloonTip(10_000, title, text, WinForms.ToolTipIcon.None);
            }
            catch (Exception ex) { Log.Write("Notify", ex); }
        }

        public void SetText(string text)
        {
            try
            {
                if (text.Length > 127) text = text[..127];
                if (_icon.Text != text) _icon.Text = text;
            }
            catch (Exception ex) { Log.Write("Tray text", ex); }
        }

        private string? _shownKey;
        private double? _lastWatts, _lastLoad;
        private string _lastStyle = "level";

        /// <summary>
        /// Pokazuje liczbę watów na ikonie albo logo (watts = null lub showNumber = false).
        /// style: "level" - kafelek w kolorze obciążenia, "accent" - kafelek w kolorze akcentu,
        /// "plain" - same cyfry. Ikona jest przerysowywana tylko, gdy zmieni się tekst lub kolor.
        /// </summary>
        public void SetValue(double? watts, double? loadPercent, bool showNumber, string style)
        {
            try
            {
                _lastWatts = watts; _lastLoad = loadPercent; _lastStyle = style;

                if (!showNumber || watts == null)
                {
                    if (_shownKey != null || _icon.Icon != _logo)
                    {
                        _icon.Icon = _logo;
                        _shownKey = null;
                        FreeNumberIcon();
                    }
                    return;
                }

                string text = FormatWatts(watts.Value);
                Color? bg = style switch
                {
                    "plain" => null,
                    "accent" => AccentGdi(),
                    _ => LevelColor(loadPercent),
                };
                string key = $"{text}|{bg?.ToArgb()}|{_lightTaskbar}";
                if (key == _shownKey) return;

                var old = _numberIcon;
                var oldHandle = _numberHandle;

                (_numberIcon, _numberHandle) = DrawNumber(text, bg, _lightTaskbar);
                _icon.Icon = _numberIcon;
                _shownKey = key;

                old?.Dispose();
                if (oldHandle != IntPtr.Zero) DestroyIcon(oldHandle);
            }
            catch (Exception ex) { Log.Write("Tray value", ex); }
        }

        /// <summary>"6,2" poniżej 10 W, "45", "180", powyżej 999 W "1,2k".</summary>
        private static string FormatWatts(double w)
        {
            var pl = Loc.Culture;
            if (w < 9.95) return w.ToString("0.0", pl);
            if (w < 999.5) return Math.Round(w).ToString("0", pl);
            return (w / 1000).ToString("0.#", pl) + "k";
        }

        /// <summary>Zielony do 40% obciążenia, żółty do 75%, wyżej czerwony.</summary>
        private static Color LevelColor(double? load)
        {
            if (load == null) return Color.FromArgb(0xFB, 0xBF, 0x24);
            if (load < 40) return Color.FromArgb(0x4A, 0xDE, 0x80);
            if (load < 75) return Color.FromArgb(0xFB, 0xBF, 0x24);
            return Color.FromArgb(0xF8, 0x71, 0x71);
        }

        private WinForms.ToolStripMenuItem? _menuWidget, _menuOverlay;
        private readonly System.Collections.Generic.List<(string Key, WinForms.ToolStripMenuItem Item)> _menuProfiles = new();

        /// <summary>Menu prawego przycisku: okno, tryby mocy, widżet, nakładka, szybkie akcje, zamknięcie.</summary>
        private void BuildMenu()
        {
            var old = _icon.ContextMenuStrip;
            var menu = new WinForms.ContextMenuStrip();
            _menuProfiles.Clear();

            var show = new WinForms.ToolStripMenuItem(Loc.T("TrayShow"), null, (_, _) => ShowRequested?.Invoke());
            show.Font = new Font(show.Font, FontStyle.Bold);
            menu.Items.Add(show);
            menu.Items.Add(new WinForms.ToolStripSeparator());

            var modes = new WinForms.ToolStripMenuItem(Loc.T("TrayModes"));
            foreach (var key in new[] { "eco", "quiet", "balanced", "performance" })
            {
                var k = key;
                var item = new WinForms.ToolStripMenuItem(Loc.T("Pf_" + k), null, (_, _) => ProfileRequested?.Invoke(k));
                _menuProfiles.Add((k, item));
                modes.DropDownItems.Add(item);
            }
            menu.Items.Add(modes);
            _menuWidget = new WinForms.ToolStripMenuItem(Loc.T("TrayWidget"), null, (_, _) => WidgetToggleRequested?.Invoke());
            _menuOverlay = new WinForms.ToolStripMenuItem(Loc.T("TrayOverlay"), null, (_, _) => OverlayToggleRequested?.Invoke());
            menu.Items.Add(_menuWidget);
            menu.Items.Add(_menuOverlay);
            menu.Items.Add(new WinForms.ToolStripSeparator());

            menu.Items.Add(new WinForms.ToolStripMenuItem(Loc.T("QaScreenOff"), null, (_, _) => ActionRequested?.Invoke("screenoff")));
            menu.Items.Add(new WinForms.ToolStripMenuItem(Loc.T("QaLock"), null, (_, _) => ActionRequested?.Invoke("lock")));
            if (QuickActions.CanSleep)
                menu.Items.Add(new WinForms.ToolStripMenuItem(Loc.T("QaSleep"), null, (_, _) => ActionRequested?.Invoke("sleep")));
            if (QuickActions.CanHibernate)
                menu.Items.Add(new WinForms.ToolStripMenuItem(Loc.T("QaHibernate"), null, (_, _) => ActionRequested?.Invoke("hibernate")));
            menu.Items.Add(new WinForms.ToolStripSeparator());
            menu.Items.Add(new WinForms.ToolStripMenuItem(Loc.T("TrayExit"), null, (_, _) => ExitRequested?.Invoke()));

            menu.Opening += (_, _) => RefreshMenuState();
            _icon.ContextMenuStrip = menu;
            old?.Dispose();
        }

        /// <summary>To samo menu, otwarte prawym przyciskiem na zegarze albo widżecie Watted.</summary>
        public void OpenMenu()
        {
            // metoda NotifyIcon robi też to, bez czego menu nie zamyka się po kliknięciu obok (ustawia swoje okno na pierwszym planie)
            var open = typeof(WinForms.NotifyIcon).GetMethod("ShowContextMenu", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            if (open != null) open.Invoke(_icon, null);
            else _icon.ContextMenuStrip?.Show(WinForms.Cursor.Position);
        }

        private void RefreshMenuState()
        {
            try
            {
                if (StateProvider == null) return;
                var (profile, widget, overlay) = StateProvider();
                foreach (var (key, item) in _menuProfiles) item.Checked = key == profile;
                if (_menuWidget != null) _menuWidget.Checked = widget;
                if (_menuOverlay != null) _menuOverlay.Checked = overlay;
            }
            catch (Exception ex) { Log.Write("Tray menu", ex); }
        }

        private void OnLanguageChanged()
        {
            try { BuildMenu(); }
            catch (Exception ex) { Log.Write("Tray menu language", ex); }
        }

        private void OnSystemColorsChanged()
        {
            bool light = ThemeManager.TaskbarIsLight();
            if (light == _lightTaskbar) return;
            _lightTaskbar = light;
            if (_shownKey != null)
            {
                _shownKey = null; // wymuś przerysowanie w nowym kolorze
                SetValue(_lastWatts, _lastLoad, true, _lastStyle);
            }
        }

        private static FontFamily NumberFamily()
        {
            // Bahnschrift (Windows 10+) ma wąskie, czytelne cyfry - mieszczą się nawet 3 na ikonie 16 px
            foreach (var name in new[] { "Bahnschrift SemiCondensed", "Bahnschrift", "Segoe UI" })
            {
                try { return new FontFamily(name); } catch { }
            }
            return FontFamily.GenericSansSerif;
        }

        private static (Icon icon, IntPtr handle) DrawNumber(string text, Color? background, bool lightTaskbar)
        {
            var size = WinForms.SystemInformation.SmallIconSize; // 16 / 20 / 24 / 32 zależnie od skalowania
            int px = Math.Max(16, size.Width);

            using var bmp = new Bitmap(px, px, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.Transparent);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;

                Color textColor;
                float pad;
                if (background is { } bg)
                {
                    // zaokrąglony kafelek na całą ikonę
                    float r = px * 0.24f;
                    using var path = RoundedRect(new RectangleF(0, 0, px, px), r);
                    using var fill = new SolidBrush(bg);
                    g.FillPath(fill, path);
                    textColor = Color.FromArgb(0x0B, 0x0F, 0x14);
                    pad = px * 0.08f;
                }
                else
                {
                    textColor = lightTaskbar ? Color.FromArgb(17, 24, 39) : Color.White;
                    pad = 0;
                }

                float maxW = px - 2 * pad;
                float maxH = px - 2 * pad;
                float em = px * (text.Length <= 2 ? 0.9f : 0.8f);
                using var family = NumberFamily();
                Font font;
                SizeF measured;
                while (true)
                {
                    font = new Font(family, em, FontStyle.Bold, GraphicsUnit.Pixel);
                    measured = g.MeasureString(text, font, PointF.Empty, StringFormat.GenericTypographic);
                    if ((measured.Width <= maxW + 0.5f && measured.Height <= maxH + 2) || em <= 6) break;
                    font.Dispose();
                    em -= 0.5f;
                }

                using (font)
                using (var brush = new SolidBrush(textColor))
                {
                    float x = (px - measured.Width) / 2f;
                    float y = (px - measured.Height) / 2f;
                    g.DrawString(text, font, brush, x, y, StringFormat.GenericTypographic);
                }
            }

            IntPtr h = bmp.GetHicon();
            return (Icon.FromHandle(h), h);
        }

        private static GraphicsPath RoundedRect(RectangleF rc, float radius)
        {
            float d = radius * 2;
            var p = new GraphicsPath();
            p.AddArc(rc.X, rc.Y, d, d, 180, 90);
            p.AddArc(rc.Right - d, rc.Y, d, d, 270, 90);
            p.AddArc(rc.Right - d, rc.Bottom - d, d, d, 0, 90);
            p.AddArc(rc.X, rc.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        private static Color AccentGdi() { var c = ThemeManager.AccentColor; return Color.FromArgb(c.R, c.G, c.B); }

        private void FreeNumberIcon()
        {
            _numberIcon?.Dispose();
            _numberIcon = null;
            if (_numberHandle != IntPtr.Zero)
            {
                DestroyIcon(_numberHandle);
                _numberHandle = IntPtr.Zero;
            }
        }

        private static Icon LoadLogo()
        {
            try
            {
                var info = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/Assets/watted.ico"));
                if (info != null)
                {
                    using var s = info.Stream;
                    return new Icon(s, WinForms.SystemInformation.SmallIconSize);
                }
            }
            catch (Exception ex) { Log.Write("Tray icon", ex); }
            return SystemIcons.Application;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool DestroyIcon(IntPtr hIcon);

        public void Dispose()
        {
            ThemeManager.SystemColorsChanged -= OnSystemColorsChanged;
            Loc.Changed -= OnLanguageChanged;
            _icon.Visible = false;
            _icon.Dispose();
            FreeNumberIcon();
            _logo.Dispose();
        }
    }
}
