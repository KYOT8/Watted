using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Watted.Core;

namespace Watted.UI
{
    /// <summary>
    /// Scena pierwszego ekranu: model komputera, etykiety po bokach i linie do części. Obracanie myszą, kliknięcie otwiera szczegóły.
    /// Klatki liczą się tylko podczas ruchu; w spoczynku kręcą się same wentylatory i tylko w aktywnym oknie.
    /// </summary>
    public sealed class HardwareStage : Panel
    {
        public static readonly DependencyProperty ModelProperty = DependencyProperty.Register(nameof(Model), typeof(HardwareVM), typeof(HardwareStage),
            new PropertyMetadata(null, (d, e) => ((HardwareStage)d).Attach((HardwareVM?)e.OldValue, (HardwareVM?)e.NewValue)));
        /// <summary>Szerokość otwartego panelu szczegółów (model ustępuje mu miejsca).</summary>
        public static readonly DependencyProperty PanelWidthProperty = DependencyProperty.Register(nameof(PanelWidth), typeof(double), typeof(HardwareStage),
            new PropertyMetadata(340.0, (d, _) => ((HardwareStage)d).Wake()));
        public static readonly DependencyProperty LabelStyleProperty = DependencyProperty.Register(nameof(LabelStyle), typeof(Style), typeof(HardwareStage));

        public HardwareVM? Model { get => (HardwareVM?)GetValue(ModelProperty); set => SetValue(ModelProperty, value); }
        public double PanelWidth { get => (double)GetValue(PanelWidthProperty); set => SetValue(PanelWidthProperty, value); }
        public Style? LabelStyle { get => (Style?)GetValue(LabelStyleProperty); set => SetValue(LabelStyleProperty, value); }

        /// <summary>Miejsce zajęte w lewym dolnym rogu przez łączny pobór mocy.</summary>
        public double ReservedLeft { get; set; } = 118;

        private readonly HardwareView _view = new() { IsHitTestVisible = false };
        private sealed class Label { public required Button Button; public required HwPartVM Part; public readonly TranslateTransform Move = new(); public double Y = double.NaN, Goal; }
        private readonly Dictionary<string, Label> _labels = new();

        // ruch: wartości bieżące dążą do docelowych
        private double _yaw, _pitch, _zoom = 1, _yawGoal, _pitchGoal, _zoomGoal = 1, _spinYaw;
        private double _open = 1, _focus, _shown;
        private string _focusPart = "", _hover = "";
        private Rect _frame;
        private bool _running, _placed, _intro;
        private TimeSpan _last;
        private readonly DispatcherTimer _fans;
        private double _fanCase, _fanCpu;
        private DateTime _fanAt, _moved = DateTime.UtcNow;
        private Window? _window;

        public HardwareStage()
        {
            Background = Brushes.Transparent;
            ClipToBounds = true;
            Children.Add(_view);
            _view.InFocus = k => _focusPart.Length > 0 && HardwareVM.PartOf(k) == _focusPart;
            _view.InHover = k => _hover.Length > 0 && HardwareVM.PartOf(k) == _hover;
            _fans = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(42) };
            _fans.Tick += (_, _) => TurnFans();
            _hold = new DispatcherTimer(DispatcherPriority.Input);
            _hold.Tick += (_, _) => { _hold.Stop(); SetLift(WantInside); if (_liftGoal < 0.5 && _lift <= 0) _view.Prepare(false); };
            _bootTimer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(40) };
            _bootTimer.Tick += (_, _) => Boot();
            Loaded += (_, _) =>
            {
                _window = Window.GetWindow(this);
                if (_window == null) return;
                _window.Activated -= OnWindow;
                _window.Deactivated -= OnWindow;
                _window.PreviewMouseMove -= OnMouse;
                _window.Activated += OnWindow;
                _window.Deactivated += OnWindow;
                _window.PreviewMouseMove += OnMouse;
                CheckFans();
            };
            IsVisibleChanged += (_, _) =>
            {
                CheckFans();
                if (IsVisible) Wake();
            };
            SizeChanged += (_, _) => { _placed = false; Wake(); };
            ThemeManager.Changed += () => { _view.Touch(HardwareView.Part.All); if (IsVisible) Wake(); };
        }

        private void OnWindow(object? sender, EventArgs e) { _moved = DateTime.UtcNow; CheckFans(); }

        private void OnMouse(object sender, MouseEventArgs e)
        {
            _moved = DateTime.UtcNow;
            if (!_fans.IsEnabled) CheckFans();
        }

        // ------------------------------------------------------------------ dane

        private void Attach(HardwareVM? old, HardwareVM? now)
        {
            if (old != null) { old.SceneChanged -= OnScene; old.Updated -= OnUpdated; old.PropertyChanged -= OnModel; }
            if (now == null) return;
            now.SceneChanged += OnScene;
            now.Updated += OnUpdated;
            now.PropertyChanged += OnModel;
            if (now.Scene != null) OnScene(true);
        }

        private void OnModel(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(HardwareVM.Selected) or nameof(HardwareVM.IsOpen) or nameof(HardwareVM.Inside))
            {
                CheckLift(now: true);
                SetScreen();
                Wake();
            }
        }

        private void OnScene(bool fresh)
        {
            var scene = Model?.Scene;
            if (scene == null) return;
            _view.Scene = scene;
            _view.CaptionOf = Model!.Caption;
            SetScreen();
            _over = false;
            _liftSpeed = 0;
            _lift = _liftGoal = WantInside && !(fresh && Anim.Enabled) ? 1 : 0;
            CheckLift(now: true);
            _yawGoal = scene.Yaw;
            _pitchGoal = scene.Pitch;
            _zoomGoal = 1;
            if (fresh && Anim.Enabled)
            {
                _open = 0;
                _shown = 0;
                _intro = true;
                _yaw = _yawGoal - 0.55;
                _pitch = _pitchGoal;
            }
            else if (!Anim.Enabled || !IsVisible) { _yaw = _yawGoal; _pitch = _pitchGoal; }
            SyncLabels();
            _placed = false;
            CheckFans();
            Wake();
        }

        private string _drawn = "";

        private void OnUpdated()
        {
            if (Model == null) return;
            _view.SetReadings(Model.Readings);
            SetScreen();
            SyncLabels();
            if (!IsVisible) return;
            // odmalowanie tylko, gdy zmieni się coś widocznego: stopień temperatury, wypełnienie albo wykres na ekranie laptopa
            string now = string.Join("|", Model.Readings.Select(r => $"{r.Key}{r.Value.Temp:0}{r.Value.Level * 50:0}")) + (_view.Scene?.HasLid == true && _view.Screen is { } sc ? sc.Title + sc.Value + sc.Points.Count + ":" + sc.Points.Sum().ToString("0.0") : "");
            if (now == _drawn && !_running) return;
            _drawn = now;
            if (!_running) Render(0);
        }

        // ------------------------------------------------------------------ laptop: klawiatura, ekran i ukryty żart

        private double _lift, _liftGoal;
        private bool _over;
        private readonly DispatcherTimer _hold, _bootTimer;
        private readonly System.Diagnostics.Stopwatch _boot = new();

        private static bool IsInner(string part) => part.Length > 0 && part is not ("screen" or "ext" or "logo" or "deck" or "base" or "gpu1" or "gpu2");

        /// <summary>Czy klawiatura ma być teraz uniesiona: kursor nad nią, wskazana albo otwarta część spod niej, albo wybór na stałe.</summary>
        private bool WantInside => _view.Scene is { HasLid: true } && Model != null && Model.Inside switch
        {
            "always" => true,
            "never" => false,
            _ => _over || IsInner(_hover) || (Model.IsOpen && Model.Panel == "part" && IsInner(Model.Selected)),
        };

        /// <summary>Mała zwłoka: przejazd kursorem przez laptopa nie podnosi klawiatury, a chwilowe zjechanie jej nie zamyka.</summary>
        private void CheckLift(bool now = false)
        {
            bool want = WantInside;
            if (want == (_liftGoal > 0.5)) { _hold.Stop(); return; }
            if (now) { _hold.Stop(); SetLift(want); return; }
            if (_hold.IsEnabled) return;
            // podzespoły rysują się teraz, pod klawiaturą - sam ruch nie musi już niczego liczyć
            if (want) _view.Prepare(true);
            _hold.Interval = TimeSpan.FromMilliseconds(want ? 80 : 350);
            _hold.Start();
        }

        private double _liftSpeed, _gone;

        /// <summary>
        /// Klawiatura znika wolniej, niż się unosi: najpierw odrywa się od obudowy, a dopiero potem przez sekundę odsłania wnętrze.
        /// Wraca szybciej, żeby była już widoczna, gdy dotyka obudowy. Zwraca, czy jeszcze się zmienia.
        /// </summary>
        public static bool FadeDeck(ref double gone, bool up, double lift, double dt)
        {
            double goal = up ? 1 : 0;
            if (dt <= 0) { gone = goal; return false; }
            if (up && lift > 0.4) gone = Math.Min(1, gone + dt / 1.05);
            else if (!up) gone = lift <= 0 ? 0 : Math.Max(0, gone - dt / 0.4);
            return gone != goal;
        }

        /// <summary>
        /// Rusza łagodnie, zwalnia łagodnie i nie przeskakuje celu; zawrócona w połowie nie szarpie, bo zachowuje prędkość.
        /// Zwraca, czy jeszcze się porusza (dt = 0: od razu na miejsce).
        /// </summary>
        public static bool Spring(ref double v, ref double speed, double goal, double rate, double dt)
        {
            double d = v - goal;
            if (dt <= 0 || (Math.Abs(d) < 0.0015 && Math.Abs(speed) < 0.01)) { v = goal; speed = 0; return false; }
            double c = speed + rate * d, e = Math.Exp(-rate * dt);
            v = goal + (d + c * dt) * e;
            speed = (speed - rate * c * dt) * e;
            return true;
        }

        private void SetLift(bool up)
        {
            if (_liftGoal > 0.5 == up) return;
            _liftGoal = up ? 1 : 0;
            Wake();
        }

        /// <summary>Ekran laptopa pokazuje pobór mocy, a przy wskazanej części - jej odczyt.</summary>
        private void SetScreen()
        {
            if (Model == null || _view.Scene is not { HasLid: true }) return;
            var screen = Model.ScreenFor(_hover.Length > 0 ? _hover : Model.IsOpen && Model.Panel == "part" ? Model.Selected : "");
            _view.Screen = screen;
            _view.Touch(HardwareView.Part.Lid);
        }

        private void StartBoot()
        {
            if (_boot.IsRunning || Model == null) return;
            _view.BootLines = Model.BootLines();
            _view.BootTime = 0;
            _boot.Restart();
            _bootTimer.Start();
        }

        private void Boot()
        {
            _view.BootTime = _boot.Elapsed.TotalSeconds;
            if (_view.BootTime > _view.BootLength || !IsVisible)
            {
                _bootTimer.Stop();
                _boot.Reset();
                _view.BootTime = -1;
            }
            _view.Touch(HardwareView.Part.Lid);
            if (!_running) _view.Step(settled: true);
        }

        private void SyncLabels()
        {
            if (Model == null) return;
            foreach (var id in _labels.Keys.Where(k => Model.Parts.All(p => p.Id != k)).ToList())
            {
                Children.Remove(_labels[id].Button);
                _labels.Remove(id);
                _placed = false;
            }
            foreach (var p in Model.Parts)
            {
                if (_labels.ContainsKey(p.Id)) continue;
                var label = new Label { Part = p, Button = new Button { DataContext = p, Content = p, Style = LabelStyle, Opacity = 0 } };
                label.Button.RenderTransform = label.Move;
                string id = p.Id;
                label.Button.Click += (_, _) => Model?.Pick(id);
                label.Button.MouseEnter += (_, _) => SetHover(id);
                label.Button.MouseLeave += (_, _) => SetHover("");
                label.Button.GotKeyboardFocus += (_, _) => SetHover(id);
                label.Button.LostKeyboardFocus += (_, _) => SetHover("");
                _labels[id] = label;
                Children.Add(label.Button);
                _placed = false;
                Wake();
            }
        }

        // ------------------------------------------------------------------ układ

        protected override Size MeasureOverride(Size available)
        {
            var inf = new Size(double.PositiveInfinity, double.PositiveInfinity);
            foreach (UIElement c in InternalChildren) c.Measure(ReferenceEquals(c, _view) ? new Size(0, 0) : inf);
            return new Size(double.IsInfinity(available.Width) ? 600 : available.Width, double.IsInfinity(available.Height) ? 400 : available.Height);
        }

        protected override Size ArrangeOverride(Size final)
        {
            _view.Arrange(new Rect(final));
            foreach (var l in _labels.Values)
            {
                var s = l.Button.DesiredSize;
                l.Button.Arrange(new Rect(l.Part.IsRight ? final.Width - s.Width : 0, 0, s.Width, s.Height));
            }
            if (!_running) Wake();
            return final;
        }

        private double ColumnWidth => Math.Clamp(_labels.Count == 0 ? 130 : _labels.Values.Max(l => l.Button.DesiredSize.Width), 90, 200);
        private bool PanelOpen => Model is { IsOpen: true };

        private Rect Goal()
        {
            double w = ActualWidth, h = ActualHeight;
            // przy otwartym panelu model stoi nad liczbą w lewym dolnym rogu; bez panelu zaczyna się obok niej
            if (PanelOpen) return new Rect(12, 24, Math.Max(160, w - PanelWidth - 44), Math.Max(80, h - 30 - ReservedLeft));
            double col = ColumnWidth + 8, side = Math.Max(120, w - 2 * col);
            return new Rect(col, 10, side, Math.Max(80, h - 14 - (side < 620 ? ReservedLeft * 0.8 : 42)));
        }

        /// <summary>Po której stronie stoi etykieta: części z lewej połowy modelu na lewo, reszta na prawo, po równo.</summary>
        private void ChooseSides()
        {
            if (_view.Scene is not { } scene) return;
            (double y, double p, double z, double o, var f) = (_view.Yaw, _view.Pitch, _view.Zoom, _view.Open, _view.Frame);
            _view.Yaw = scene.Yaw; _view.Pitch = scene.Pitch; _view.Zoom = 1; _view.Open = 1; _view.Frame = Goal();
            var list = _labels.Values.Select(l => (L: l, X: _view.AnchorOf(HardwareVM.AnchorKey(l.Part.Id))?.X ?? 0)).OrderBy(x => x.X).ToList();
            for (int i = 0; i < list.Count; i++) list[i].L.Part.IsRight = i >= (list.Count + 1) / 2;
            (_view.Yaw, _view.Pitch, _view.Zoom, _view.Open, _view.Frame) = (y, p, z, o, f);
            InvalidateArrange();
        }

        /// <summary>Etykiety na wysokości swoich części, z odstępem; gdy brakuje miejsca - ciaśniej.</summary>
        private void PlaceLabels(double dt)
        {
            _view.Leaders.Clear();
            double h = ActualHeight;
            foreach (bool right in new[] { false, true })
            {
                var col = _labels.Values.Where(l => l.Part.IsRight == right)
                    .Select(l => (L: l, A: _view.AnchorOf(HardwareVM.AnchorKey(l.Part.Id)))).Where(x => x.A != null).OrderBy(x => x.A!.Value.Y).ToList();
                if (col.Count == 0) continue;
                double lh = col.Max(x => x.L.Button.DesiredSize.Height), top = 6, bottom = Math.Max(top, h - (right ? 14 : ReservedLeft) - lh);
                double gap = col.Count > 1 ? Math.Min(lh + 14, (bottom - top) / (col.Count - 1)) : 0;
                var ys = col.Select(x => Math.Clamp(x.A!.Value.Y - lh / 2, top, bottom)).ToArray();
                for (int i = 1; i < ys.Length; i++) ys[i] = Math.Max(ys[i], ys[i - 1] + gap);
                for (int i = ys.Length - 1; i >= 0; i--) ys[i] = Math.Min(ys[i], bottom - (ys.Length - 1 - i) * gap);
                for (int i = 0; i < col.Count; i++)
                {
                    var l = col[i].L;
                    l.Goal = ys[i];
                    l.Y = double.IsNaN(l.Y) || dt == 0 || _shown < 0.05 ? l.Goal : l.Y + (l.Goal - l.Y) * Math.Min(1, dt * 10);
                    if (Math.Abs(l.Y - l.Goal) < 0.4) l.Y = l.Goal;
                    l.Move.Y = Math.Round(l.Y);
                    l.Button.Opacity = _shown;
                    l.Button.IsHitTestVisible = _shown > 0.6;
                    l.Button.IsEnabled = _shown > 0.3;
                    double x = right ? ActualWidth - l.Button.DesiredSize.Width - 2 : l.Button.DesiredSize.Width + 2, y = l.Move.Y + lh / 2;
                    _view.Leaders.Add((new Point(x, y), new Point(x + (right ? -14 : 14), y), col[i].A!.Value));
                }
            }
            // przy zamkniętej klawiaturze linie prowadziłyby donikąd - zostają same odczyty
            _view.LeadersOpacity = _shown * (_view.Scene is { HasLid: true } ? Math.Clamp(_gone * 1.5 - 0.4, 0, 1) : 1);
        }

        // ------------------------------------------------------------------ klatki

        /// <summary>
        /// Model się porusza. Co sekundę przychodzi nowy odczyt i odświeża całe okno - okno czeka z tym, aż ruch się skończy
        /// (najwyżej sekundę), żeby animacja nie gubiła klatek.
        /// </summary>
        public static bool IsMoving => _active is { _running: true, IsVisible: true };
        private static HardwareStage? _active;
        private bool _primed;

        private void Wake()
        {
            _active = this;
            if (_running || !IsVisible || _view.Scene == null) return;
            _running = true;
            _last = TimeSpan.Zero;
            CompositionTarget.Rendering += OnFrame;
        }

        private void Sleep()
        {
            _running = false;
            CompositionTarget.Rendering -= OnFrame;
            CheckFans();   // po uniesieniu klawiatury są już wentylatory do kręcenia
            if (_primed || _open < 1 || _view.Scene is not { HasLid: true } || Model?.Inside != "hover") return;
            // pierwsze uniesienie ma być tak samo płynne jak następne: podzespoły rysują się raz na próbę, w wolnej chwili
            _primed = true;
            Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
            {
                if (_running || _hold.IsEnabled || _lift > 0 || !IsVisible) return;
                _view.Prepare(true);
                _view.Prepare(false);
            });
        }

        private void OnFrame(object? sender, EventArgs e)
        {
            if (!IsVisible) { Sleep(); return; }
            var now = ((RenderingEventArgs)e).RenderingTime;
            if (now == _last) return;
            // na szybkim ekranie (120 Hz i więcej) rysowanie wszystkiego od nowa w każdej klatce tylko grzałoby procesor
            if (_view.RedrawsAll && _last != TimeSpan.Zero && (now - _last).TotalMilliseconds < HardwareView.RedrawMs) return;
            double dt = _last == TimeSpan.Zero ? 1 / 60.0 : Math.Clamp((now - _last).TotalSeconds, 0.001, 0.05);
            _last = now;
            if (!Render(dt)) Sleep();
        }

        /// <summary>Jedna klatka; zwraca, czy coś jeszcze się rusza.</summary>
        private bool Render(double dt)
        {
            if (_view.Scene is not { } scene || ActualWidth < 60 || ActualHeight < 60) return false;
            bool first = !_placed, anim = Anim.Enabled && dt > 0;
            if (first)
            {
                ChooseSides();
                if (_frame.Width == 0 || !anim) _frame = Goal();
                _placed = true;
            }
            bool moving = false;
            double Toward(double v, double goal, double speed, double eps)
            {
                if (!anim || Math.Abs(goal - v) < eps) return goal;
                moving = true;
                return v + (goal - v) * Math.Min(1, dt * speed);
            }

            string want = PanelOpen && Model!.Panel == "part" ? Model.Selected : "";
            if (want.Length > 0 && want != _focusPart) { _focusPart = want; _view.Touch(HardwareView.Part.Focus); }
            _focus = Toward(_focus, want.Length > 0 ? 1 : 0, 11, 0.01);
            if (!_drag && Math.Abs(_spinYaw) > 0.0006)
            {
                _yawGoal = ClampYaw(_yawGoal + _spinYaw * dt * 60);
                _spinYaw *= Math.Pow(0.93, dt * 60);
                moving = true;
            }
            if (_intro || _open < 1)
            {
                _open = anim ? Math.Min(1, _open + Math.Max(0.002, Math.Min(0.02, (1 - _open) * 0.05)) * dt * 60) : 1;
                if (_open >= 1) _intro = false; else moving = true;
            }
            if (Spring(ref _lift, ref _liftSpeed, _open > 0.75 ? _liftGoal : 0, _liftGoal > 0.5 ? 7.6 : 7, anim ? dt : 0)) moving = true;
            if (FadeDeck(ref _gone, _liftGoal > 0.5 && _open > 0.75, _lift, anim ? dt : 0)) moving = true;
            _yaw = Toward(_yaw, _yawGoal, _intro ? 2.6 : 11, 0.0006);
            _pitch = Toward(_pitch, _pitchGoal, 11, 0.0006);
            _zoom = Toward(_zoom, _zoomGoal * (want.Length > 0 ? 1.05 : 1), 9, 0.001);
            // przy dużym zbliżeniu etykiety zasłaniałyby model
            _shown = Toward(_shown, _open > 0.9 && !PanelOpen && _zoomGoal < 1.3 ? 1 : 0, 9, 0.01);
            var g = Goal();
            _frame = new Rect(Toward(_frame.X, g.X, 9, 0.4), Toward(_frame.Y, g.Y, 9, 0.4), Toward(_frame.Width, g.Width, 9, 0.4), Toward(_frame.Height, g.Height, 9, 0.4));

            _view.Yaw = _yaw;
            _view.Pitch = _pitch;
            _view.Zoom = _zoom;
            _view.Open = _open;
            _view.Lift = _lift;
            _view.Gone = _gone;
            _view.Highlight = _focus;
            _view.Frame = _frame;
            PlaceLabels(dt);
            if (_labels.Values.Any(l => l.Y != l.Goal)) moving = true;
            if (_lift <= 0 && _liftGoal < 0.5 && !_hold.IsEnabled) _view.Prepare(false);
            _view.Step(settled: !moving && !_drag);
            return moving || _drag;
        }

        // ------------------------------------------------------------------ mysz

        private bool _drag;
        private Point _from;
        private double _travel;

        private double ClampYaw(double v) => Math.Clamp(v, -0.95, 0.95);

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonDown(e);
            if (_view.Scene == null) return;
            if (e.ClickCount == 2) { ResetView(); e.Handled = true; return; }
            _from = e.GetPosition(this);
            _travel = 0;
            _spinYaw = 0;
            _drag = CaptureMouse();
            e.Handled = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            var at = e.GetPosition(this);
            if (!_drag)
            {
                if (_view.Scene != null && _open >= 1 && !_labels.Values.Any(l => l.Button.IsMouseOver))
                {
                    if (_lift == _liftGoal) SetHover(HardwareVM.PartOf(Selectable(_view.HitPart(at))));   // w trakcie ruchu nie ma czego wskazać
                    bool over = _view.OverBase(at) && _hover != "logo" && _hover != "screen";
                    if (over != _over) { _over = over; }
                    CheckLift();
                }
                return;
            }
            double dx = at.X - _from.X, dy = at.Y - _from.Y;
            _travel += Math.Abs(dx) + Math.Abs(dy);
            _from = at;
            if (_travel < 4) return;
            Cursor = Cursors.SizeAll;
            _spinYaw = dx * 0.0042;
            _yawGoal = ClampYaw(_yawGoal + dx * 0.0065);
            var (min, max) = _view.Scene!.PitchRange;
            _pitchGoal = Math.Clamp(_pitchGoal + dy * 0.005, min, max);
            Wake();
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonUp(e);
            if (!_drag) return;
            _drag = false;
            ReleaseMouseCapture();
            Cursor = null;
            if (_travel >= 4) return;
            _spinYaw = 0;
            if (_view.HitPart(e.GetPosition(this)) == "logo") { StartBoot(); return; }
            Model?.Pick(Selectable(_view.HitPart(e.GetPosition(this))));
        }

        protected override void OnLostMouseCapture(MouseEventArgs e)
        {
            base.OnLostMouseCapture(e);
            _drag = false;
            Cursor = null;
        }

        protected override void OnMouseLeave(MouseEventArgs e)
        {
            base.OnMouseLeave(e);
            if (_drag) return;
            _over = false;
            SetHover("");
            CheckLift();
        }

        protected override void OnMouseWheel(MouseWheelEventArgs e)
        {
            base.OnMouseWheel(e);
            _zoomGoal = Math.Clamp(_zoomGoal * (e.Delta > 0 ? 1.12 : 1 / 1.12), 0.7, 2.2);
            Wake();
            e.Handled = true;
        }

        /// <summary>Kąt i powiększenie jak na początku.</summary>
        public void ResetView()
        {
            if (_view.Scene is not { } s) return;
            _spinYaw = 0;
            _yawGoal = s.Yaw;
            _pitchGoal = s.Pitch;
            _zoomGoal = 1;
            Wake();
        }

        /// <summary>Część, dla której jest co pokazać.</summary>
        private string Selectable(string key)
        {
            string part = HardwareVM.PartOf(key);
            return part is "screen" or "fan" or "logo" || Model?.Parts.Any(p => p.Id == part) == true ? key : "";
        }

        private void SetHover(string part)
        {
            if (_hover == part) return;
            _hover = part;
            if (!_drag) Cursor = part.Length > 0 && part != "logo" ? Cursors.Hand : null;
            CheckLift();
            SetScreen();
            _view.Touch(HardwareView.Part.Body | HardwareView.Part.Focus);
            if (!_running && IsVisible) _view.Step(settled: true);
        }

        // ------------------------------------------------------------------ wentylatory

        /// <summary>
        /// Kręcą się w aktywnym oknie i najwyżej 40 s od ostatniego ruchu myszą - potem hamują, żeby zostawiony program niczego nie liczył.
        /// Bez karty graficznej (pulpit zdalny, maszyna wirtualna) stoją: tam każda klatka obciążałaby procesor.
        /// </summary>
        private bool MaySpin => IsVisible && Anim.Enabled && _window is { IsActive: true } && _view.HasBlades &&
                                (RenderCapability.Tier >> 16 > 0 || SpinInSoftware) && DateTime.UtcNow - _moved < TimeSpan.FromSeconds(40);

        /// <summary>Do sprawdzania animacji w środowisku bez karty graficznej.</summary>
        internal static bool SpinInSoftware { get; set; }

        private void CheckFans()
        {
            if (!MaySpin || _fans.IsEnabled) return;
            _fanAt = DateTime.UtcNow;
            _fans.Start();
        }

        private void TurnFans()
        {
            var now = DateTime.UtcNow;
            double dt = Math.Min(0.1, (now - _fanAt).TotalSeconds);
            _fanAt = now;
            bool on = MaySpin;
            // laptop, który nie podaje obrotów: tempo z temperatury procesora
            double guess = Model?.CpuTemp is { } t ? 900 + Math.Clamp((t - 45) / 45, 0, 1) * 3600 : 900;
            double Rate(double? rpm) => !on ? 0 : (rpm ?? guess) is var r && r < 1 ? 0 : 1.2 + Math.Min(r, 6000) / 6000 * 12;
            double caseRpm = Rate(Model?.CaseRpm), cpu = Rate(Model?.CpuRpm ?? Model?.CaseRpm);
            _fanCase += (caseRpm - _fanCase) * Math.Min(1, dt * 3);
            _fanCpu += (cpu - _fanCpu) * Math.Min(1, dt * 3);
            if (!IsVisible || (_fanCase < 0.05 && _fanCpu < 0.05 && (!on || (caseRpm == 0 && cpu == 0))))
            {
                _fanCase = _fanCpu = 0;
                _fans.Stop();
                return;
            }
            _view.Spin(k => (k == "fan" ? _fanCase : _fanCpu) * dt);
        }
    }

    /// <summary>Podgląd modelu w małym kafelku (wybór obudowy): bez obracania i animacji.</summary>
    public sealed class HardwareThumb : Decorator
    {
        public static readonly DependencyProperty SceneProperty = DependencyProperty.Register(nameof(Scene), typeof(RigScene), typeof(HardwareThumb),
            new PropertyMetadata(null, (d, _) => ((HardwareThumb)d).Refresh()));
        public RigScene? Scene { get => (RigScene?)GetValue(SceneProperty); set => SetValue(SceneProperty, value); }

        private readonly HardwareView _view = new() { IsHitTestVisible = false };

        public HardwareThumb()
        {
            Child = _view;
            SizeChanged += (_, _) => Refresh();
            IsVisibleChanged += (_, _) => Refresh();
        }

        private void Refresh()
        {
            if (Scene is not { } s || ActualWidth < 40) return;
            _view.Scene = s;
            _view.Yaw = s.Yaw;
            _view.Pitch = s.Pitch;
            _view.Frame = new Rect(4, 4, ActualWidth - 8, ActualHeight - 8);
            _view.Draw();
        }
    }

    /// <summary>Panel, który wjeżdża z prawej i odjeżdża, zamiast nagle się pojawiać.</summary>
    public sealed class SlidePanel : ContentControl
    {
        public static readonly DependencyProperty IsOpenProperty = DependencyProperty.Register(nameof(IsOpen), typeof(bool), typeof(SlidePanel),
            new PropertyMetadata(false, (d, e) => ((SlidePanel)d).Move(e.NewValue is true)));
        public bool IsOpen { get => (bool)GetValue(IsOpenProperty); set => SetValue(IsOpenProperty, value); }

        private readonly TranslateTransform _shift = new();

        public SlidePanel()
        {
            RenderTransform = _shift;
            Visibility = Visibility.Collapsed;
            Focusable = false;
            KeyboardNavigation.SetTabNavigation(this, KeyboardNavigationMode.Local);
        }

        private void Move(bool open)
        {
            if (!Anim.Enabled || !IsLoaded)
            {
                _shift.BeginAnimation(TranslateTransform.XProperty, null);
                BeginAnimation(OpacityProperty, null);
                Visibility = open ? Visibility.Visible : Visibility.Collapsed;
                return;
            }
            Visibility = Visibility.Visible;
            var d = new Duration(TimeSpan.FromMilliseconds(open ? 320 : 200));
            var ease = open ? Motion.Out : Motion.InOut;
            var x = new DoubleAnimation(open ? 0 : 36, d) { EasingFunction = ease };
            if (open && Opacity >= 1) { x.From = 36; }
            var o = new DoubleAnimation(open ? 1 : 0, d) { EasingFunction = ease };
            if (open && !HasAnimatedProperties) o.From = 0;
            if (!open) o.Completed += (_, _) => { if (!IsOpen) Visibility = Visibility.Collapsed; };
            _shift.BeginAnimation(TranslateTransform.XProperty, x);
            BeginAnimation(OpacityProperty, o);
        }
    }

    /// <summary>Mały wykres ostatnich minut: sama linia, bez osi i ramek.</summary>
    public sealed class Sparkline : FrameworkElement
    {
        public static readonly DependencyProperty PointsProperty = DependencyProperty.Register(nameof(Points), typeof(IReadOnlyList<double>), typeof(Sparkline),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, null, (_, v) => v is null ? null : ((IReadOnlyList<double>)v).ToArray()));
        public static readonly DependencyProperty StrokeProperty = DependencyProperty.Register(nameof(Stroke), typeof(Brush), typeof(Sparkline),
            new FrameworkPropertyMetadata(Brushes.Gray, FrameworkPropertyMetadataOptions.AffectsRender));
        public IReadOnlyList<double>? Points { get => (IReadOnlyList<double>?)GetValue(PointsProperty); set => SetValue(PointsProperty, value); }
        public Brush Stroke { get => (Brush)GetValue(StrokeProperty); set => SetValue(StrokeProperty, value); }

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth, h = ActualHeight;
            if (Points is not { Count: > 1 } p || w < 20 || h < 10) return;
            double min = p.Min(), max = p.Max(), pad = Math.Max((max - min) * 0.12, Math.Max(1, max * 0.04));
            min = Math.Max(0, min - pad);
            max += pad;
            // brakująca historia zostaje pusta z lewej strony - linia nie rozciąga kilku próbek na całą szerokość
            int cap = Math.Max(60, p.Count);
            Point At(int i) => new(w - (p.Count - 1 - i) * w / (cap - 1), h - 1 - (p[i] - min) / (max - min) * (h - 2));
            StreamGeometry Make(bool fill)
            {
                var g = new StreamGeometry();
                using (var c = g.Open())
                {
                    c.BeginFigure(fill ? new Point(At(0).X, h) : At(0), fill, fill);
                    for (int i = fill ? 0 : 1; i < p.Count; i++) c.LineTo(At(i), true, true);
                    if (fill) c.LineTo(new Point(w, h), true, false);
                }
                g.Freeze();
                return g;
            }
            dc.PushOpacity(0.1);
            dc.DrawGeometry(Stroke, null, Make(true));
            dc.Pop();
            var pen = new Pen(Stroke, 1.6) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            pen.Freeze();
            dc.DrawGeometry(null, pen, Make(false));
        }
    }
}
