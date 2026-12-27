using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Input;
using System.Windows.Media;
using Watted.Core;

namespace Watted.UI
{
    /// <summary>
    /// Edytor menu Start: podgląd pulpitu, na którym wszystko się przeciąga.
    ///  - część menu: inna kolejność; wyrzucona poza okienko znika i czeka pod podglądem,
    ///  - uchwyt u góry: wysokość, z boku: szerokość w kolumnach, prawy róg: zaokrąglenie, lewy róg: miejsce na ekranie.
    /// Podczas przeciągania reszta od razu robi miejsce, a w puste miejsce wskazuje ramka - puszczenie nigdy nie zaskakuje.
    /// Klawiatura: strzałki wybierają część, Ctrl + strzałki przestawiają, Delete ukrywa, Ctrl + Z cofa.
    /// </summary>
    public sealed class StartEditor : FrameworkElement
    {
        public static readonly DependencyProperty DesignProperty = DependencyProperty.Register(
            nameof(Design), typeof(string), typeof(StartEditor),
            new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (d, e) => ((StartEditor)d).OnDesign((string)e.OldValue ?? "")));
        public static readonly DependencyProperty WallpaperProperty = DependencyProperty.Register(
            nameof(Wallpaper), typeof(ImageSource), typeof(StartEditor), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
        public static readonly DependencyProperty IconsLeftProperty = DependencyProperty.Register(
            nameof(IconsLeft), typeof(bool), typeof(StartEditor), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));
        private static readonly DependencyPropertyKey CanUndoKey = DependencyProperty.RegisterReadOnly(
            nameof(CanUndo), typeof(bool), typeof(StartEditor), new FrameworkPropertyMetadata(false));
        public static readonly DependencyProperty CanUndoProperty = CanUndoKey.DependencyProperty;

        /// <summary>Układ zapisany tekstem (<see cref="StartDesign"/>).</summary>
        public string Design { get => (string)GetValue(DesignProperty); set => SetValue(DesignProperty, value); }
        public ImageSource? Wallpaper { get => (ImageSource?)GetValue(WallpaperProperty); set => SetValue(WallpaperProperty, value); }
        public bool IconsLeft { get => (bool)GetValue(IconsLeftProperty); set => SetValue(IconsLeftProperty, value); }
        public bool CanUndo => (bool)GetValue(CanUndoProperty);

        private double _maxDesk = 640;
        /// <summary>Największa wysokość pulpitu na podglądzie.</summary>
        public double MaxDesk
        {
            get => _maxDesk;
            set { if (Math.Abs(_maxDesk - value) > 0.5) { _maxDesk = value; InvalidateMeasure(); } }
        }

        private enum Grab { None, Block, Hide, Chip, Move, Height, Width, Corner }

        private const double ChipRow = 46;
        private readonly StartPainter _p;
        private readonly Dictionary<string, Spring> _springs = new();
        private readonly Stack<string> _undo = new();
        private StartDesign _d = StartDesign.Windows;
        private bool _undoing, _running;
        private TimeSpan _last;
        private double _sw, _sh;
        private Rect _desk;

        // wskaźnik
        private Grab _hover, _grab;
        private StartBlock? _hoverBlock, _selected, _grabBlock;
        private bool _moved, _away;
        private Point _down, _mouse, _offset;
        private StartDesign? _next;                 // układ, który powstanie po puszczeniu
        private readonly Dictionary<StartBlock, Rect> _chips = new();

        public StartEditor()
        {
            _p = new StartPainter(this) { At = Value };
            Focusable = true;
            FocusVisualStyle = null;
            ClipToBounds = false;
            RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
            void Redraw() => Dispatcher.BeginInvoke(new Action(() => { _p.Refresh(); InvalidateVisual(); }));
            Loaded += (_, _) =>
            {
                ThemeManager.Changed -= Redraw; ThemeManager.Changed += Redraw;
                Loc.Changed -= Redraw; Loc.Changed += Redraw;
                StartApps.Changed -= Redraw; StartApps.Changed += Redraw;
                StartApps.Load();
                _p.View = StartMenuHost.AppsView;
            };
            Unloaded += (_, _) => { ThemeManager.Changed -= Redraw; Loc.Changed -= Redraw; StartApps.Changed -= Redraw; Stop(); };
            IsVisibleChanged += (_, _) => { if (IsVisible) { StartApps.Load(); _p.View = StartMenuHost.AppsView; _p.Refresh(); InvalidateVisual(); } else { Cancel(); Stop(); } };
        }

        // ------------------------------------------------------------------ układ

        private void OnDesign(string old)
        {
            var d = StartDesign.Parse(Design);
            if (d.Equals(_d)) return;
            if (!_undoing && old != Design)
            {
                _undo.Push(_d.ToString());
                SetValue(CanUndoKey, true);
            }
            _d = d;
            if (_selected is { } s && d.Hidden(s)) _selected = null;
            InvalidateVisual();
        }

        private void Commit(StartDesign d)
        {
            if (!d.Equals(_d)) SetCurrentValue(DesignProperty, d.ToString());
            InvalidateVisual();
        }

        public void Undo()
        {
            if (_undo.Count == 0) return;
            _undoing = true;
            try { SetCurrentValue(DesignProperty, _undo.Pop()); }
            finally { _undoing = false; }
            SetValue(CanUndoKey, _undo.Count > 0);
        }

        // ------------------------------------------------------------------ rozmiar

        private void Screen()
        {
            _sw = Math.Clamp(SystemParameters.PrimaryScreenWidth, 800, 3840);
            _sh = Math.Clamp(SystemParameters.PrimaryScreenHeight, 600, 2400);
        }

        protected override Size MeasureOverride(Size available)
        {
            Screen();
            double w = double.IsInfinity(available.Width) ? 760 : available.Width;
            return new Size(w, Math.Min(MaxDesk, w * _sh / _sw) + ChipRow);
        }

        protected override HitTestResult HitTestCore(PointHitTestParameters p) => new PointHitTestResult(this, p.HitPoint);

        // ------------------------------------------------------------------ sprężyny

        private sealed class Spring
        {
            public double X, V, T;
            public bool Still => Math.Abs(X - T) < 0.05 && Math.Abs(V) < 0.5;

            /// <summary>Tłumienie krytyczne: dochodzi do celu bez odbicia, a zmiana celu w trakcie nie szarpie.</summary>
            public void Step(double dt)
            {
                const double w = 19;
                double e = Math.Exp(-w * dt), d = X - T, c = V + w * d;
                X = T + (d + c * dt) * e;
                V = (c - w * (d + c * dt)) * e;
                if (Still) { X = T; V = 0; }
            }
        }

        private double Value(string key, double target)
        {
            if (!_springs.TryGetValue(key, out var s)) _springs[key] = s = new Spring { X = target, T = target };
            if (s.T != target)
            {
                s.T = target;
                if (!Anim.Enabled) { s.X = target; s.V = 0; }
            }
            if (!s.Still) Run();
            return s.X;
        }

        private void Put(string key, double value)
        {
            if (_springs.TryGetValue(key, out var s)) { s.X = value; s.V = 0; }
        }

        private void Run()
        {
            if (_running) return;
            _running = true;
            _last = TimeSpan.Zero;
            CompositionTarget.Rendering += Tick;
        }

        private void Stop()
        {
            if (!_running) return;
            _running = false;
            CompositionTarget.Rendering -= Tick;
            foreach (var s in _springs.Values) { s.X = s.T; s.V = 0; }
        }

        private void Tick(object? sender, EventArgs e)
        {
            var now = ((RenderingEventArgs)e).RenderingTime;
            if (now == _last) return;
            double dt = _last == TimeSpan.Zero ? 1 / 60.0 : Math.Clamp((now - _last).TotalSeconds, 0, 0.05);
            _last = now;
            bool still = true;
            foreach (var s in _springs.Values)
            {
                if (s.Still && s.X == s.T) continue;
                s.Step(dt);
                still &= s.Still;
            }
            if (still) { _running = false; CompositionTarget.Rendering -= Tick; }
            InvalidateVisual();
        }

        // ------------------------------------------------------------------ rysowanie

        protected override void OnRender(DrawingContext dc)
        {
            if (ActualWidth < 100) return;
            Screen();
            double h = Math.Max(100, ActualHeight - ChipRow);
            _p.Scale = Math.Min(ActualWidth / _sw, h / _sh);
            _desk = new Rect((ActualWidth - _sw * _p.Scale) / 2, 0, _sw * _p.Scale, _sh * _p.Scale);
            _p.Origin = _desk.TopLeft;
            _p.Wallpaper = Wallpaper;

            var d = Fitted(_next ?? _d);
            var l = Layout(d);
            var accent = StartPainter.Solid(ThemeManager.AccentColor);
            bool lifting = _grab is Grab.Block or Grab.Chip && _moved;

            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, ActualWidth, ActualHeight));
            dc.PushClip(new RectangleGeometry(_desk, 12, 12));
            _p.Desktop(dc, _sw, _sh, IconsLeft);
            if (_grab == Grab.Move && _moved) Places(dc, d);
            _p.DrawMenu(dc, d, l, lifting ? _grabBlock : null, _desk);
            if (lifting && _grabBlock is { } hole && d.Shown(hole) && !_away)
            {
                // miejsce, w które trafi niesiona część
                var slot = _p.R(_p.Blocks[hole]);
                slot.Inflate(-6, -3);
                if (slot.Width > 0 && slot.Height > 0) dc.DrawRoundedRectangle(StartPainter.Solid(Fade(ThemeManager.AccentColor, 34)), Dashed(accent), slot, 8, 8);
            }
            if (!lifting) Outline(dc);
            Handles(dc, d);
            dc.Pop();

            Chips(dc);
            if (lifting && _grabBlock is { } b) _p.DrawLifted(dc, b, Lifted(b, d), d, _away ? 0.62 : 0.96);
            Hint(dc, d);
        }

        private static Color Fade(Color c, byte a) => Color.FromArgb(a, c.R, c.G, c.B);
        private static Pen Dashed(Brush b) { var p = new Pen(b, 1.5) { DashStyle = new DashStyle(new double[] { 3, 3 }, 0) }; p.Freeze(); return p; }
        private static Pen Line(Brush b, double w) { var p = new Pen(b, w) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }; p.Freeze(); return p; }

        private StartDesign Fitted(StartDesign d) => StartLayout.Fit(d, _sw, _sh);
        private StartLayout Layout(StartDesign d) => StartLayout.Of(d, _sw, _sh, StartPainter.Pins, IconsLeft);

        /// <summary>Ramka z nazwą na części pod kursorem albo wybranej klawiaturą.</summary>
        private void Outline(DrawingContext dc)
        {
            if (_grab is Grab.Move or Grab.Height or Grab.Width or Grab.Corner) return;
            var b = _hoverBlock ?? (IsKeyboardFocused ? _selected : null);
            if (b is not { } block || _d.Hidden(block)) return;
            var r = Frame(block);
            if (r.Width < 20 || r.Height < 12) return;
            var accent = StartPainter.Solid(ThemeManager.AccentColor);
            dc.DrawRoundedRectangle(StartPainter.Solid(Fade(ThemeManager.AccentColor, 18)), Line(accent, 2), r, 8, 8);
            Caption(dc, Loc.T("St" + block), new Point(r.X + 10, r.Y), accent, StartPainter.Solid(ThemeManager.TextOn(ThemeManager.AccentColor)));
            if (!_d.CanHide(block)) return;
            var c = HideButton(r);
            bool hot = _hover == Grab.Hide;
            dc.DrawEllipse(hot ? accent : StartPainter.Solid(Color.FromRgb(32, 32, 34)), Line(accent, 1.5), c, 10, 10);
            var pen = Line(hot ? StartPainter.Solid(ThemeManager.TextOn(ThemeManager.AccentColor)) : Brushes.White, 1.6);
            dc.DrawLine(pen, new Point(c.X - 3.2, c.Y - 3.2), new Point(c.X + 3.2, c.Y + 3.2));
            dc.DrawLine(pen, new Point(c.X + 3.2, c.Y - 3.2), new Point(c.X - 3.2, c.Y + 3.2));
        }

        private Rect Frame(StartBlock b)
        {
            var r = _p.R(_p.Blocks.GetValueOrDefault(b));
            r.Inflate(-Math.Min(5, r.Width / 3), -Math.Min(2, r.Height / 3));
            return r;
        }

        private static Point HideButton(Rect frame) => new(frame.Right - 28, frame.Y + Math.Min(16, frame.Height / 2));

        /// <summary>Podpis na własnym tle; punkt to środek lewej krawędzi.</summary>
        private void Caption(DrawingContext dc, string text, Point at, Brush back, Brush fore, bool center = false)
        {
            var ft = Words(text, 12, fore, FontWeights.SemiBold);
            var r = new Rect(center ? at.X - ft.Width / 2 - 8 : at.X, at.Y - 10, ft.Width + 16, 20);
            r.X = Math.Clamp(r.X, 2, Math.Max(2, ActualWidth - r.Width - 2));
            r.Y = Math.Max(2, r.Y);
            dc.DrawRoundedRectangle(back, null, r, 6, 6);
            dc.DrawText(ft, new Point(r.X + 8, r.Y + (20 - ft.Height) / 2));
        }

        private FormattedText Words(string text, double size, Brush brush, FontWeight weight) => new(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(System.Windows.Documents.TextElement.GetFontFamily(this), FontStyles.Normal, weight, FontStretches.Normal), size, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip);

        // ------------------------------------------------------------------ uchwyty

        private Point HandleAt(Grab g)
        {
            var m = _p.R(_p.Menu);
            double k = _p.Corner * _p.Scale * 0.3;
            return g switch
            {
                Grab.Height => new Point(m.X + m.Width / 2, m.Y),
                Grab.Width => new Point(_d.Place == StartPlace.Right ? m.X : m.Right, m.Y + m.Height / 2),
                Grab.Corner => new Point(m.Right - k, m.Y + k),
                _ => new Point(Math.Max(_desk.X + 15, m.X + 2), m.Y + 2),
            };
        }

        /// <summary>Menu stoi przy lewej krawędzi.</summary>
        private bool Left => _d.Place == StartPlace.Left || (_d.Place == StartPlace.Windows && IconsLeft);

        private void Handles(DrawingContext dc, StartDesign d)
        {
            if (_grab is Grab.Block or Grab.Chip && _moved) return;
            var accent = StartPainter.Solid(ThemeManager.AccentColor);
            var dark = StartPainter.Solid(Color.FromRgb(24, 24, 26));
            bool Hot(Grab g) => _grab == g || (_grab == Grab.None && _hover == g);
            void Bar(Grab g, double w, double h)
            {
                var c = HandleAt(g);
                var r = new Rect(c.X - w / 2, c.Y - h / 2, w, h);
                dc.DrawRoundedRectangle(Hot(g) ? accent : Brushes.White, Line(dark, 1), r, Math.Min(w, h) / 2, Math.Min(w, h) / 2);
            }
            Bar(Grab.Height, 46, 8);
            Bar(Grab.Width, 8, 46);
            var p = HandleAt(Grab.Corner);
            dc.DrawEllipse(Hot(Grab.Corner) ? accent : Brushes.White, Line(dark, 1), p, 7, 7);
            p = HandleAt(Grab.Move);
            dc.DrawEllipse(Hot(Grab.Move) ? accent : Brushes.White, Line(dark, 1), p, 12, 12);
            var ink = Line(Hot(Grab.Move) ? StartPainter.Solid(ThemeManager.TextOn(ThemeManager.AccentColor)) : dark, 1.4);
            dc.PushTransform(new TranslateTransform(p.X, p.Y));
            dc.DrawGeometry(null, ink, Arrows);
            dc.Pop();
        }

        private static readonly Geometry Arrows = Frozen("M-6,0 H6 M0,-6 V6 M-4.2,-1.8 L-6,0 L-4.2,1.8 M4.2,-1.8 L6,0 L4.2,1.8 M-1.8,-4.2 L0,-6 L1.8,-4.2 M-1.8,4.2 L0,6 L1.8,4.2");
        private static Geometry Frozen(string data) { var g = Geometry.Parse(data); g.Freeze(); return g; }

        /// <summary>Miejsca na ekranie, do których można przenieść menu.</summary>
        private void Places(DrawingContext dc, StartDesign d)
        {
            foreach (var (_, l) in Slots(d))
            {
                var r = _p.R(l.Menu);
                dc.DrawRoundedRectangle(StartPainter.Solid(Color.FromArgb(40, 255, 255, 255)), Dashed(Brushes.White), r, d.Radius * _p.Scale, d.Radius * _p.Scale);
            }
        }

        private List<(StartDesign Design, StartLayout Layout)> Slots(StartDesign d)
        {
            var natural = IconsLeft ? StartPlace.Left : StartPlace.Center;
            return new[] { StartPlace.Left, StartPlace.Center, StartPlace.Right, StartPlace.Middle }
                .Select(p => { var x = d with { Place = p == natural ? StartPlace.Windows : p }; return (x, Layout(x)); }).ToList();
        }

        /// <summary>Wartość przy kursorze: co się zmienia i na ile.</summary>
        private void Hint(DrawingContext dc, StartDesign d)
        {
            var g = _grab != Grab.None ? _grab : _hover;
            string text;
            Point at;
            if (_grab is Grab.Block or Grab.Chip)
            {
                if (!_moved || !_away || _grabBlock is not { } b) return;
                text = Loc.T(_grab == Grab.Chip ? "StStaysHidden" : _d.CanHide(b) ? "StDropHide" : "StKeepOne");
                at = new Point(_mouse.X, _mouse.Y - 26);
            }
            else
            {
                if (g is not (Grab.Move or Grab.Height or Grab.Width or Grab.Corner)) return;
                text = g switch
                {
                    Grab.Height => Loc.T("StHeight") + " " + (int)Math.Round(Layout(d).Menu.Height),
                    Grab.Width => Loc.F("StColumns", d.Columns),
                    Grab.Corner => Loc.T("StCorner") + " " + d.Radius,
                    _ => Loc.T("StPlace"),
                };
                at = HandleAt(g);
                at.Offset(g == Grab.Move ? 30 : 0, g == Grab.Width ? -38 : g == Grab.Move ? -14 : -20);
            }
            Caption(dc, text, at, StartPainter.Solid(Color.FromRgb(24, 24, 26)), Brushes.White, center: true);
        }

        // ------------------------------------------------------------------ ukryte części

        private void Chips(DrawingContext dc)
        {
            _chips.Clear();
            var muted = (Brush)(TryFindResource("MutedBrush") ?? Brushes.Gray);
            var text = (Brush)(TryFindResource("TextBrush") ?? Brushes.White);
            double y = _desk.Bottom + 12, x = _desk.X;
            var hidden = Enum.GetValues<StartBlock>().Where(b => _d.Hidden(b) && !(_grab == Grab.Chip && _moved && _grabBlock == b)).ToList();
            if (hidden.Count == 0)
            {
                var tip = Words(Loc.T("StTip"), 13, muted, FontWeights.Normal);
                tip.MaxTextWidth = Math.Max(50, _desk.Width);
                tip.MaxLineCount = 1;
                tip.Trimming = TextTrimming.CharacterEllipsis;
                dc.DrawText(tip, new Point(x, y + (30 - tip.Height) / 2));
                return;
            }
            var head = Words(Loc.T("StHidden"), 13, muted, FontWeights.Normal);
            dc.DrawText(head, new Point(x, y + (30 - head.Height) / 2));
            x += head.Width + 12;
            foreach (var b in hidden)
            {
                var ft = Words(Loc.T("St" + b), 13, text, FontWeights.Normal);
                var r = new Rect(x, y, ft.Width + 42, 30);
                bool hot = _hoverBlock == b && _hover == Grab.Chip;
                dc.DrawRoundedRectangle((Brush)(TryFindResource(hot ? "ButtonHoverBrush" : "TileBrush") ?? Brushes.DimGray), Line((Brush)(TryFindResource("CardBorderBrush") ?? Brushes.Gray), 1), r, 8, 8);
                var pen = Line(hot ? StartPainter.Solid(ThemeManager.AccentColor) : muted, 1.6);
                dc.DrawLine(pen, new Point(x + 12, y + 15), new Point(x + 20, y + 15));
                dc.DrawLine(pen, new Point(x + 16, y + 11), new Point(x + 16, y + 19));
                dc.DrawText(ft, new Point(x + 29, y + (30 - ft.Height) / 2));
                _chips[b] = r;
                x += r.Width + 8;
            }
        }

        // ------------------------------------------------------------------ mysz

        private (Grab, StartBlock?) HitAt(Point p)
        {
            foreach (var (b, r) in _chips) if (r.Contains(p)) return (Grab.Chip, b);
            if (!_desk.Contains(p)) return (Grab.None, null);
            bool Near(Grab g, double w, double h) { var c = HandleAt(g); return Math.Abs(p.X - c.X) <= w && Math.Abs(p.Y - c.Y) <= h; }
            if (Near(Grab.Move, 14, 14)) return (Grab.Move, null);
            if (Near(Grab.Corner, 12, 12)) return (Grab.Corner, null);
            if (Near(Grab.Height, 30, 9)) return (Grab.Height, null);
            if (Near(Grab.Width, 9, 30)) return (Grab.Width, null);
            var m = _p.R(_p.Menu);
            if (!m.Contains(p)) return Math.Abs(p.Y - m.Y) < 6 && p.X > m.X && p.X < m.Right ? (Grab.Height, null) : (Grab.None, null);
            foreach (var b in _d.Order.Where(_d.Shown))
                if (_p.R(_p.Blocks.GetValueOrDefault(b)).Contains(p))
                    return (_d.CanHide(b) && (HideButton(Frame(b)) - p).Length <= 12 ? Grab.Hide : Grab.Block, b);
            return (Grab.None, null);
        }

        private void Hover(Point p)
        {
            var (g, b) = HitAt(p);
            Cursor = g switch
            {
                Grab.Height => Cursors.SizeNS,
                Grab.Width => Cursors.SizeWE,
                Grab.Corner => Cursors.SizeNESW,
                Grab.Move or Grab.Block => Cursors.SizeAll,
                Grab.Hide or Grab.Chip => Cursors.Hand,
                _ => Cursors.Arrow,
            };
            if (g == _hover && b == _hoverBlock) return;
            _hover = g;
            _hoverBlock = b;
            InvalidateVisual();
        }

        protected override void OnMouseLeave(MouseEventArgs e)
        {
            base.OnMouseLeave(e);
            if (_grab != Grab.None) return;
            _hover = Grab.None;
            _hoverBlock = null;
            InvalidateVisual();
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonDown(e);
            Focus();
            if (!Down(e.GetPosition(this))) return;
            CaptureMouse();
            e.Handled = true;
        }

        private bool Down(Point p)
        {
            Hover(p);
            if (_hover == Grab.None) return false;
            (_grab, _grabBlock, _down, _mouse, _moved, _away) = (_hover, _hoverBlock, p, p, false, false);
            if (_grabBlock is { } b)
            {
                if (_grab == Grab.Chip) _offset = new Point(_p.Menu.Width / 2, 30);
                else
                {
                    _selected = b;
                    var at = _p.Back(p);
                    var r = _p.Blocks.GetValueOrDefault(b);
                    _offset = new Point(at.X - r.X, Math.Min(at.Y - r.Y, LiftedHeight(b, r.Height) - 8));
                }
            }
            InvalidateVisual();
            return true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            Move(e.GetPosition(this));
        }

        private void Move(Point p)
        {
            if (_grab == Grab.None) { Hover(p); return; }
            _mouse = p;
            if (!_moved)
            {
                if ((p - _down).Length < 4 || _grab == Grab.Hide) return;
                _moved = true;
            }
            Drag(p);
            InvalidateVisual();
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonUp(e);
            if (_grab == Grab.None) return;
            Up(e.GetPosition(this));
            e.Handled = true;
        }

        private void Up(Point at)
        {
            var (grab, block, moved, away, next) = (_grab, _grabBlock, _moved, _away, _next);
            var from = block is { } lifted && moved ? Lifted(lifted, _next ?? _d) : default;
            LetGo();
            if (!moved)
            {
                if (grab == Grab.Hide && block is { } h && HitAt(_mouse) == (Grab.Hide, block)) Commit(_d.Hide(h));
                else if (grab == Grab.Chip && block is { } c) Commit(_d.Show(c));
            }
            else if (block is { } b)
            {
                if (!away)
                {
                    // część ląduje stamtąd, gdzie ją puszczono
                    Put(b + ".y", from.Y - _p.Menu.Y);
                    Put(b + ".h", from.Height);
                    Put(b + ".a", 1);
                }
                if (away)
                {
                    if (grab == Grab.Block) Commit(_d.Hide(b));
                    if (_d.Hidden(b)) Put(b + ".a", 0);
                    else Put(b + ".y", from.Y - _p.Menu.Y);
                }
                else if (next != null) Commit(next);
            }
            else if (next != null) Commit(next);
            Hover(at);
        }

        protected override void OnLostMouseCapture(MouseEventArgs e)
        {
            base.OnLostMouseCapture(e);
            if (_grab != Grab.None) Cancel();
        }

        private void LetGo()
        {
            _grab = Grab.None;
            _grabBlock = null;
            _next = null;
            _moved = _away = false;
            if (IsMouseCaptured) ReleaseMouseCapture();
            InvalidateVisual();
        }

        /// <summary>Przerwane przeciąganie (Esc, inne okno): układ zostaje taki, jaki był.</summary>
        private void Cancel()
        {
            if (_grab != Grab.None) LetGo();
        }

        private void Drag(Point px)
        {
            var p = _p.Back(px);
            var m = Layout(Fitted(_d)).Menu;
            switch (_grab)
            {
                case Grab.Block or Grab.Chip when _grabBlock is { } b:
                    var frame = _p.R(_p.Menu);
                    frame.Inflate(26, 26);
                    _away = !frame.Contains(px);
                    _next = _away ? _d.Hide(b) : Nearest(b, p.Y - _offset.Y + LiftedHeight(b, _p.Blocks.GetValueOrDefault(b).Height) / 2);
                    break;
                case Grab.Height:
                {
                    var bottom = _d.Place == StartPlace.Middle ? 2 * Math.Abs(m.Y + m.Height / 2 - p.Y) : m.Bottom - p.Y;
                    int max = StartLayout.MaxHeight(_sh), h = (int)Math.Round(Math.Clamp(bottom, StartDesign.MinHeight, max) / 10) * 10;
                    // przy wysokości Windows uchwyt lekko się zatrzymuje
                    _next = _d with { Height = Math.Abs(h - Math.Min(max, StartDesign.WindowsHeight)) <= 14 ? 0 : Math.Min(h, max) };
                    break;
                }
                case Grab.Width:
                {
                    double w = Left ? p.X - m.X : _d.Place == StartPlace.Right ? m.Right - p.X : 2 * Math.Abs(p.X - (m.X + m.Width / 2));
                    _next = _d with { Columns = Math.Clamp((int)Math.Round((w - StartDesign.WidthOf(0)) / StartLayout.Cell), StartDesign.MinColumns, StartLayout.MaxColumns(_sw)) };
                    break;
                }
                case Grab.Corner:
                {
                    // w stronę środka okienka - bardziej okrągło
                    double way = (_down.X - px.X + (px.Y - _down.Y)) / 2;
                    _next = _d with { Radius = Math.Clamp(_d.Radius + (int)Math.Round(way / 2.2), 0, StartDesign.MaxRadius) };
                    break;
                }
                case Grab.Move:
                {
                    var c = new Point(m.X + m.Width / 2 + (px.X - _down.X) / _p.Scale, m.Y + m.Height / 2 + (px.Y - _down.Y) / _p.Scale);
                    _next = Slots(_d).MinBy(s => (new Point(s.Layout.Menu.X + s.Layout.Menu.Width / 2, s.Layout.Menu.Y + s.Layout.Menu.Height / 2) - c).Length).Design;
                    break;
                }
            }
        }

        /// <summary>Dozwolone miejsce najbliżej środka niesionej części.</summary>
        private StartDesign Nearest(StartBlock b, double centre)
        {
            var d = _d.Show(b);
            StartDesign best = d;
            double least = double.MaxValue;
            foreach (var x in d.Moves(b))
            {
                var l = Layout(Fitted(x));
                var r = l.Blocks[b];
                double lift = LiftedHeight(b, r.Height), top = l.Menu.Y + r.Y;
                // duże części porównywane są krawędzią, którą do nich bliżej, a nie środkiem
                double away = Math.Abs(centre - Math.Clamp(centre, top + Math.Min(lift, r.Height) / 2, top + r.Height - Math.Min(lift, r.Height) / 2));
                if (away < least - 0.5) { least = away; best = x; }
            }
            return best;
        }

        private static double LiftedHeight(StartBlock b, double height) => StartDesign.Scrolls(b) ? Math.Clamp(height, 90, 170) : StartLayout.Strip;

        private Rect Lifted(StartBlock b, StartDesign d)
        {
            var p = _p.Back(_mouse);
            return new Rect(p.X - _offset.X, p.Y - _offset.Y, d.Width, LiftedHeight(b, _p.Blocks.GetValueOrDefault(b).Height));
        }

        // ------------------------------------------------------------------ klawiatura

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.Handled) return;
            bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
            var shown = _d.Order.Where(_d.Shown).ToList();
            switch (e.Key)
            {
                case Key.Escape when _grab != Grab.None: Cancel(); break;
                case Key.Z when ctrl: Undo(); break;
                case Key.Up or Key.Down:
                {
                    int by = e.Key == Key.Up ? -1 : 1;
                    if (_selected is { } b && ctrl) Commit(_d.Step(b, by));
                    else _selected = _selected is { } s ? shown[Math.Clamp(shown.IndexOf(s) + by, 0, shown.Count - 1)] : shown[0];
                    break;
                }
                case Key.Delete or Key.Back when _selected is { } b: Commit(_d.Hide(b)); break;
                default: return;
            }
            e.Handled = true;
            InvalidateVisual();
        }

        protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e) { base.OnGotKeyboardFocus(e); InvalidateVisual(); }
        protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e) { base.OnLostKeyboardFocus(e); InvalidateVisual(); }

        protected override AutomationPeer OnCreateAutomationPeer() => new FrameworkElementAutomationPeer(this);
    }
}
