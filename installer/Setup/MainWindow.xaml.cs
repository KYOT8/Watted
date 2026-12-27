using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using Watted.Setup.Engine;
using Watted.Setup.UI;
using IOPath = System.IO.Path;
using ShapePath = System.Windows.Shapes.Path;

namespace Watted.Setup
{
    /// <summary>Kafelek części do zainstalowania.</summary>
    public sealed class TileVM : INotifyPropertyChanged
    {
        public TileVM(string id) => Id = id;

        public string Id { get; }
        public event PropertyChangedEventHandler? PropertyChanged;
        /// <summary>Użytkownik kliknął kafelek.</summary>
        public event Action<TileVM, bool>? Toggled;

        private bool _selected, _canToggle = true;
        private string _title = "", _desc = "", _chip = "", _size = "", _info = "";
        private Brush? _chipBg, _chipFg;

        public bool IsSelected
        {
            get => _selected;
            set
            {
                if (_selected == value) return;
                _selected = value;
                Raise();
                Toggled?.Invoke(this, value);
            }
        }

        public bool CanToggle { get => _canToggle; set { _canToggle = value; Raise(); } }
        public string Title { get => _title; set { _title = value; Raise(); } }
        public string Description { get => _desc; set { _desc = value; Raise(); } }
        /// <summary>Dłuższe wyjaśnienie w dymku (i).</summary>
        public string Info { get => _info; set { _info = value; Raise(); } }
        public string Chip { get => _chip; set { _chip = value; Raise(); Raise(nameof(HasChip)); } }
        public bool HasChip => _chip.Length > 0;
        public Brush? ChipBackground { get => _chipBg; set { _chipBg = value; Raise(); } }
        public Brush? ChipForeground { get => _chipFg; set { _chipFg = value; Raise(); } }
        public string SizeText { get => _size; set { _size = value; Raise(); } }
        public Geometry? Icon { get; set; }
        public bool ShowLogo => Icon == null;
        public bool ShowIcon => Icon != null;

        /// <summary>Zmiana z kodu (zależności) - bez zdarzenia Toggled.</summary>
        public void Set(bool selected, bool canToggle)
        {
            if (_selected != selected) { _selected = selected; Raise(nameof(IsSelected)); }
            if (_canToggle != canToggle) { _canToggle = canToggle; Raise(nameof(CanToggle)); }
        }

        private void Raise([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    public partial class MainWindow : Window
    {
        private enum Mode { Fresh, Upgrade, Same, Downgrade }
        private enum Page { Welcome, Modules, Options, Install, Done }

        private readonly SetupContext _ctx;
        private readonly Mode _mode;
        private readonly ObservableCollection<TileVM> _tiles = new ObservableCollection<TileVM>();
        private HashSet<string> _sel;
        private string _dir;
        private bool _autostartInitial;
        private FrameworkElement? _page;
        private CancellationTokenSource? _cts;
        private bool _installing, _canCancel, _launching;
        private InstallPlan? _plan;
        private InstallResult? _result;
        private Action? _overlayYes;
        private readonly Dictionary<InstallStep, StepRow> _steps = new Dictionary<InstallStep, StepRow>();
        private InstallStep _currentStep = InstallStep.Close;
        private readonly System.Windows.Threading.DispatcherTimer _noticeTimer;
        private readonly List<Page> _flow;
        private readonly List<StepDot> _dots = new List<StepDot>();
        private int _stepIndex = -1;

        public int ExitCode { get; private set; } = 2;   // zamknięte przed instalacją = przerwane

        public MainWindow(SetupContext ctx)
        {
            _ctx = ctx;
            InitializeComponent();

            var ex = ctx.Existing != null && ctx.Existing.HasExe ? ctx.Existing : null;
            _mode = ex == null ? Mode.Fresh : Compare(ex.Version, ctx.Payload.Version) switch
            {
                < 0 => Mode.Upgrade,
                0 => Mode.Same,
                _ => Mode.Downgrade,
            };
            // nowa instalacja: Start → Moduły → Ustawienia → Instalacja → Gotowe; aktualizacja bez ustawień (zostają jak były)
            _flow = _mode == Mode.Fresh
                ? new List<Page> { Page.Welcome, Page.Modules, Page.Options, Page.Install, Page.Done }
                : new List<Page> { Page.Welcome, Page.Modules, Page.Install, Page.Done };
            _dir = ctx.Args.Dir != null ? Normalize(ctx.Args.Dir) : ex?.Dir ?? SetupContext.DefaultDir;
            var changes = new List<AutoChange>();
            _sel = ctx.Args.Components != null
                ? Catalog.Normalize(ctx.Args.Components.Concat(new[] { Catalog.Core }), ctx.PawnPresent, changes)
                : ExistingInstall.DefaultSelection(ex, ctx.PawnPresent, silent: false, changes);

            BuildTiles();
            Tiles.ItemsSource = _tiles;
            DesktopSwitch.IsChecked = ctx.Args.DesktopIcon ?? (ex == null || WindowsOps.DesktopShortcutExists());
            AutostartSwitch.IsChecked = ctx.Args.Autostart ?? false;
            if (ex != null) LoadAutostartState();
            DesktopSwitch.Checked += (_, __) => UpdateSummary();
            BuildStepBar();

            _noticeTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(7) };
            _noticeTimer.Tick += (_, __) => { _noticeTimer.Stop(); Anim.Out(Notice, 0, -6, 220); };

            Localize();
            Root.Opacity = 0;
            SourceInitialized += (_, __) => Native.RoundCorners(this, !Theme.IsLight);
            Loaded += (_, __) => Intro();
            Closing += OnClosing;
        }

        // ------------------------------------------------------------------ teksty

        private void Localize()
        {
            TitleText.Text = S.T("Title");
            LangBtn.Content = S.Lang == "pl" ? "EN" : "PL";
            LangBtn.ToolTip = S.Lang == "pl" ? "English" : "Polski";
            MinBtn.ToolTip = S.T("Minimize");
            CloseBtn.ToolTip = S.T("Close");
            string ver = _ctx.Payload.Version, old = _ctx.Existing?.Version ?? "?";

            WSecondary.Visibility = Visibility.Collapsed;
            WUninstall.Visibility = Visibility.Collapsed;
            switch (_mode)
            {
                case Mode.Fresh:
                    WTitle.Text = "Watted";
                    WVersionText.Text = S.F("Version", ver);
                    WLead.Text = S.T("Lead");
                    WPrimary.Content = S.T("Start");
                    break;
                case Mode.Upgrade:
                    WTitle.Text = S.T("UpgradeTitle");
                    WVersionText.Text = S.F("UpgradeFromTo", old, ver);
                    WLead.Text = S.T("UpgradeLead");
                    WPrimary.Content = S.T("Start");
                    break;
                case Mode.Same:
                    WTitle.Text = S.F("SameTitle", ver);
                    WVersionText.Text = S.F("Version", ver);
                    WLead.Text = S.T("SameLead");
                    WPrimary.Content = S.T("ChangeModules");
                    WSecondary.Content = S.T("Repair");
                    WSecondary.Visibility = Visibility.Visible;
                    WUninstall.Content = S.T("Uninstall");
                    WUninstall.Visibility = Visibility.Visible;
                    break;
                case Mode.Downgrade:
                    WTitle.Text = "Watted";
                    WVersionText.Text = S.F("UpgradeFromTo", old, ver);
                    WLead.Text = S.F("DowngradeLead", old, ver);
                    WPrimary.Content = S.T("Start");
                    break;
            }
            LicenseBtn.Content = S.T("License");

            PTitle.Text = S.T("PickTitle");
            POffline.Text = S.T("Offline");
            PBack.Content = "‹  " + S.T("Back");
            PNext.Content = _mode == Mode.Fresh ? S.T("Next")
                          : _mode == Mode.Same ? S.T("SaveChanges")
                          : _mode == Mode.Upgrade ? S.T("Update")
                          : S.T("Install");
            RunningText.Text = S.T("Running");
            CancelledText.Text = S.T("Cancelled");
            NoticeText.Text = "";
            Notice.Visibility = Visibility.Collapsed;

            OTitle.Text = S.T("OptionsTitle");
            OSub.Text = S.T("OptionsSub");
            FolderLabel.Text = S.T("Folder");
            FolderInfo.Text = S.T("FolderInfo");
            ChangeDirBtn.Content = S.T("Change");
            DesktopSwitch.Content = S.T("DesktopIcon");
            DesktopInfo.Text = S.T("DesktopInfo");
            AutostartSwitch.Content = S.T("Autostart");
            AutostartInfo.Text = S.T("AutostartInfo");
            OBack.Content = "‹  " + S.T("Back");
            InstallBtn.Content = S.T("Install");

            ProgressTitle.Text = S.T(_mode == Mode.Upgrade ? "Updating" : "Installing");
            CancelBtn.Content = S.T("Cancel");
            foreach (var kv in _steps) kv.Value.Text.Text = StepName(kv.Key);

            LaunchBtn.Content = S.T("Launch");
            FinishBtn.Content = S.T("Finish");
            ETitle.Text = S.T("ErrTitle");
            RetryBtn.Content = S.T("Retry");
            ErrCloseBtn.Content = S.T("Finish");
            LogBtn.Content = S.T("OpenLog");
            if (_result != null) ShowResultTexts();

            for (int i = 0; i < _dots.Count; i++) _dots[i].Label.Text = S.T(StepKey(_flow[i]));
            LocalizeTiles();
            UpdateSummary();
        }

        private static string StepKey(Page p) => p switch
        {
            Page.Welcome => "StepStart",
            Page.Modules => "StepModules",
            Page.Options => "StepOptions",
            Page.Install => "StepInstall",
            _ => "StepDone",
        };

        private static string StepName(InstallStep s) => s switch
        {
            InstallStep.Close => S.T("StepClose"),
            InstallStep.Files => S.T("StepFiles"),
            InstallStep.Driver => S.T("StepDriver"),
            _ => S.T("StepRegister"),
        };

        private void Lang_Click(object sender, RoutedEventArgs e)
        {
            S.Lang = S.Lang == "pl" ? "en" : "pl";
            Localize();
        }

        // ------------------------------------------------------------------ pasek kroków

        private sealed class StepDot
        {
            public Grid Circle = null!;
            public Ellipse Ring = null!;
            public Ellipse Fill = null!;
            public TextBlock Num = null!;
            public ShapePath Tick = null!;
            public TextBlock Label = null!;
            public ScaleTransform? Line;   // łącznik do następnego kroku
            public int State = -1;          // 0 przed, 1 bieżący, 2 zrobiony
        }

        private void BuildStepBar()
        {
            StepBar.Children.Clear();
            _dots.Clear();
            for (int i = 0; i < _flow.Count; i++)
            {
                var d = new StepDot();
                d.Ring = new Ellipse { StrokeThickness = 1.6 };
                d.Ring.SetResourceReference(Shape.StrokeProperty, "CardBorderBrush");
                d.Fill = new Ellipse { Opacity = 0 };
                d.Fill.SetResourceReference(Shape.FillProperty, "AccentBrush");
                d.Num = new TextBlock { Text = (i + 1).ToString(), FontSize = 12, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                d.Num.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
                d.Tick = new ShapePath
                {
                    Data = Geometry.Parse("M7,13 L10.5,16.4 L17.2,9.2"),
                    StrokeThickness = 2.2,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round,
                    StrokeLineJoin = PenLineJoin.Round,
                    Width = 24,
                    Height = 24,
                    Opacity = 0,
                };
                d.Tick.SetResourceReference(Shape.StrokeProperty, "OnAccentBrush");
                d.Circle = new Grid { Width = 24, Height = 24, HorizontalAlignment = HorizontalAlignment.Center };
                d.Circle.Children.Add(d.Fill);
                d.Circle.Children.Add(d.Ring);
                d.Circle.Children.Add(d.Num);
                d.Circle.Children.Add(d.Tick);
                d.Label = new TextBlock { FontSize = 11.5, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 5, 0, 0) };
                d.Label.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
                var col = new StackPanel { Width = 84 };
                col.Children.Add(d.Circle);
                col.Children.Add(d.Label);
                StepBar.Children.Add(col);
                if (i < _flow.Count - 1)
                {
                    var track = new Border { Height = 2, CornerRadius = new CornerRadius(1) };
                    track.SetResourceReference(Border.BackgroundProperty, "CardBorderBrush");
                    var fill = new Border { Height = 2, CornerRadius = new CornerRadius(1), RenderTransformOrigin = new Point(0, 0.5) };
                    fill.SetResourceReference(Border.BackgroundProperty, "AccentBrush");
                    d.Line = new ScaleTransform(0, 1);
                    fill.RenderTransform = d.Line;
                    // szerokość = suma ujemnych marginesów: kolumny stoją obok siebie, a kreska leży między kółkami
                    var line = new Grid { Width = 44, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(-22, 11, -22, 0) };
                    line.Children.Add(track);
                    line.Children.Add(fill);
                    StepBar.Children.Add(line);
                }
                _dots.Add(d);
            }
        }

        /// <summary>Krok w pasku: zrobione - pełne kółko z ptaszkiem, bieżący - podświetlony, dalsze - szare.</summary>
        private void SetStep(Page page)
        {
            int index = _flow.IndexOf(page);
            if (index < 0 || index == _stepIndex) return;
            _stepIndex = index;
            for (int i = 0; i < _dots.Count; i++)
            {
                var d = _dots[i];
                int state = page == Page.Done || i < index ? 2 : i == index ? 1 : 0;
                if (d.Line != null) Anim.To(d.Line, ScaleTransform.ScaleXProperty, i < index || page == Page.Done ? 1 : 0, 420);
                if (state == d.State) continue;
                d.State = state;
                Anim.To(d.Fill, OpacityProperty, state == 2 ? 1 : state == 1 ? 0.18 : 0, 260);
                d.Ring.SetResourceReference(Shape.StrokeProperty, state == 0 ? "CardBorderBrush" : "AccentBrush");
                d.Num.SetResourceReference(TextBlock.ForegroundProperty, state == 1 ? "AccentBrush" : "MutedBrush");
                d.Num.Visibility = state == 2 ? Visibility.Collapsed : Visibility.Visible;
                d.Label.SetResourceReference(TextBlock.ForegroundProperty, state == 0 ? "MutedBrush" : "TextBrush");
                d.Label.FontWeight = state == 1 ? FontWeights.SemiBold : FontWeights.Normal;
                if (state == 2) { Anim.Pop(d.Tick); }
                else { d.Tick.BeginAnimation(OpacityProperty, null); d.Tick.Opacity = 0; }
            }
        }

        // ------------------------------------------------------------------ kafelki

        private void BuildTiles()
        {
            foreach (var c in Catalog.All)
            {
                var t = new TileVM(c.Id)
                {
                    Icon = c.Id == Catalog.Tests ? (Geometry)FindResource("IcoShield")
                         : c.Id == Catalog.Tools ? (Geometry)FindResource("IcoTools")
                         : c.Id == Catalog.PawnIo ? (Geometry)FindResource("IcoChip")
                         : null,
                };
                t.Toggled += OnTileToggled;
                _tiles.Add(t);
            }
            SyncTiles();
        }

        private void LocalizeTiles()
        {
            // etykiety neutralne - kolor akcentu oznacza tylko to, co wybrane
            var chipBg = (Brush)FindResource("ChipBrush");
            var muted = (Brush)FindResource("MutedBrush");
            var okFg = (Brush)FindResource("OkBrush");
            bool pawnPresent = _ctx.Ops.IsPawnIoInstalled();
            foreach (var t in _tiles)
            {
                switch (t.Id)
                {
                    case Catalog.Core:
                        t.Title = S.T("CoreTitle"); t.Description = S.T("CoreDesc"); t.Info = S.T("CoreInfo");
                        t.Chip = S.T("ChipAlways"); t.ChipBackground = chipBg; t.ChipForeground = muted;
                        break;
                    case Catalog.Tests:
                        t.Title = S.T("TestsTitle"); t.Description = S.T("TestsDesc"); t.Info = S.T("TestsInfo");
                        t.Chip = pawnPresent ? S.T("ChipModule") : S.T("ChipNeedsPawn");
                        t.ChipBackground = chipBg; t.ChipForeground = muted;
                        break;
                    case Catalog.Tools:
                        t.Title = S.T("ToolsTitle"); t.Description = S.T("ToolsDesc"); t.Info = S.T("ToolsInfo");
                        t.Chip = S.T("ChipModule"); t.ChipBackground = chipBg; t.ChipForeground = muted;
                        break;
                    case Catalog.PawnIo:
                        t.Title = S.T("PawnTitle"); t.Description = S.T("PawnDesc"); t.Info = S.T("PawnInfo");
                        t.Chip = pawnPresent ? S.T("ChipInstalled") : S.T("ChipRecommended");
                        t.ChipBackground = chipBg; t.ChipForeground = pawnPresent ? okFg : muted;
                        break;
                }
                long size = t.Id == Catalog.PawnIo && pawnPresent ? 0 : _ctx.Payload.SizeOf(t.Id);
                t.SizeText = size > 0 ? S.Size(size) : "";
            }
        }

        /// <summary>Stan kafelków z wyboru: rdzeń i obecny sterownik są zablokowane jako "włączone".</summary>
        private void SyncTiles()
        {
            foreach (var t in _tiles)
            {
                bool locked = t.Id == Catalog.Core || (Catalog.IsSystemPart(t.Id) && _ctx.PawnPresent(t.Id));
                t.Set(locked || _sel.Contains(t.Id), !locked && !_installing);
            }
        }

        private void OnTileToggled(TileVM tile, bool on)
        {
            var changes = new List<AutoChange>();
            _sel = Catalog.Toggle(_sel, tile.Id, on, _ctx.PawnPresent, changes);
            SyncTiles();
            UpdateSummary();
            if (changes.Count > 0) ShowNotice(changes[changes.Count - 1]);
        }

        private void ShowNotice(AutoChange c)
        {
            string who = S.T(c.Selected ? TitleKey(c.Because) : TitleKey(c.Id));
            NoticeText.Text = S.F("DepPawn", who);
            Anim.In(Notice, 0, -8, 320);
            _noticeTimer.Stop();
            _noticeTimer.Start();
        }

        private static string TitleKey(string id) => id == Catalog.Tests ? "TestsTitle" : id == Catalog.Tools ? "ToolsTitle" : id == Catalog.PawnIo ? "PawnTitle" : "CoreTitle";

        // ------------------------------------------------------------------ folder, miejsce

        private InstallPlan BuildPlan()
        {
            var ex = _ctx.Existing != null && _ctx.Existing.HasExe ? _ctx.Existing : null;
            bool autostart = AutostartSwitch.IsChecked == true;
            return new InstallPlan
            {
                TargetDir = _dir,
                Components = new HashSet<string>(_sel),
                DesktopIcon = DesktopSwitch.IsChecked == true,
                // aktualizacja: autostart zmieniany tylko, gdy ktoś przestawił przełącznik
                Autostart = ex == null ? (autostart ? true : (bool?)null) : (autostart != _autostartInitial ? autostart : (bool?)null),
                IsUpgrade = ex != null,
                PreviousVersion = ex?.Version,
                PreviousDir = ex?.Dir,
            };
        }

        private bool _enoughSpace = true;

        private void UpdateSummary()
        {
            var plan = BuildPlan();
            long need = new Installer(_ctx.Payload, plan, _ctx.Ops, _ctx.Log).RequiredBytes();
            long free = _ctx.Ops.FreeSpace(_dir);
            _enoughSpace = free < 0 || free > need + (32 << 20);
            DirText.Text = _dir;
            DirText.ToolTip = _dir;
            string space = _enoughSpace ? S.F("Space", S.Size(need), free >= 0 ? S.Size(free) : "?") : S.T("NoSpace");
            var brush = (Brush)FindResource(_enoughSpace ? "MutedBrush" : "ErrTextBrush");
            PSpace.Text = space;
            PSpace.Foreground = brush;
            OSpace.Text = space;
            OSpace.Foreground = brush;
            InstallBtn.IsEnabled = _enoughSpace && !_installing;
            // bez strony ustawień (aktualizacja) przycisk na stronie modułów od razu instaluje
            PNext.IsEnabled = !_installing && (_flow.Contains(Page.Options) || _enoughSpace);
        }

        private void ChangeDir_Click(object sender, RoutedEventArgs e)
        {
            string? picked = Native.PickFolder(this, S.T("PickFolder"), _dir);
            if (picked == null) return;
            _dir = Normalize(picked);
            UpdateSummary();
        }

        /// <summary>Watted zawsze w swoim folderze (np. D:\Programy → D:\Programy\Watted), nigdy w katalogu głównym dysku.</summary>
        private static string Normalize(string dir)
        {
            string full = IOPath.GetFullPath(dir).TrimEnd('\\');
            if (full.Length <= 2 || !string.Equals(IOPath.GetFileName(full), "Watted", StringComparison.OrdinalIgnoreCase))
                full = IOPath.Combine(full.Length <= 2 ? full + "\\" : full, "Watted");
            return full;
        }

        private async void LoadAutostartState()
        {
            bool on = await Task.Run(() => WindowsOps.IsAutostartEnabled());
            _autostartInitial = on;
            if (_ctx.Args.Autostart == null) AutostartSwitch.IsChecked = on;
        }

        // ------------------------------------------------------------------ strony (zawsze do przodu)

        private void Intro()
        {
            _page = PageWelcome;
            SetStep(Page.Welcome);
            if (!Anim.Enabled)
            {
                Root.Opacity = 1;
                return;
            }
            Root.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220)));
            Anim.In(StepBar, 0, -10, 520, 120);
            Anim.Pop(LogoBox, 60);
            Anim.In(WTitle, 0, 16, 480, 200);
            Anim.In(WVersion, 0, 16, 480, 260);
            Anim.In(WLead, 0, 16, 480, 320);
            Anim.In(WButtons, 0, 16, 480, 390);
            if (WUninstall.Visibility == Visibility.Visible) Anim.In(WUninstall, 0, 10, 420, 450);
            Anim.In(LicenseBtn, 0, 8, 420, 480);
        }

        private void Go(FrameworkElement page, bool forward, params UIElement[] stagger)
        {
            if (_page == page) return;
            var from = _page;
            _page = page;
            Anim.Page(from, page, forward, stagger);
            SetStep(page == PageWelcome ? Page.Welcome : page == PagePick ? Page.Modules : page == PageOptions ? Page.Options
                  : page == PageDone ? Page.Done : Page.Install);
        }

        private void ShowModules(bool forward = true)
        {
            SyncTiles();
            UpdateSummary();
            RunningText.Visibility = WindowsOps.IsRunning(_dir) ? Visibility.Visible : Visibility.Collapsed;
            Go(PagePick, forward, PHeader, Tiles, PBottom);
            PNext.Focus();
        }

        private void ShowOptions(bool forward = true)
        {
            UpdateSummary();
            Go(PageOptions, forward, OHeader, OCards, OBottom);
            InstallBtn.Focus();
        }

        private void WPrimary_Click(object sender, RoutedEventArgs e) => ShowModules();

        // naprawa: to samo jeszcze raz
        private void WSecondary_Click(object sender, RoutedEventArgs e) => StartInstall();

        private void PickNext_Click(object sender, RoutedEventArgs e)
        {
            if (_flow.Contains(Page.Options)) ShowOptions();
            else StartInstall();
        }

        private void Back_Click(object sender, RoutedEventArgs e)
        {
            CancelledText.Visibility = Visibility.Collapsed;
            if (_page == PageOptions) ShowModules(false);
            else Go(PageWelcome, false, WTitle, WVersion, WLead, WButtons);
        }

        private void Install_Click(object sender, RoutedEventArgs e) => StartInstall();

        // ------------------------------------------------------------------ instalacja

        private void StartInstall()
        {
            if (_installing) return;
            UpdateSummary();
            if (!_enoughSpace) { ShowModules(false); return; }   // za mało miejsca - widać to na stronie
            var missing = Catalog.Missing(_sel, _ctx.PawnPresent);
            if (missing.Count > 0) _sel = Catalog.Normalize(_sel, _ctx.PawnPresent);   // nie powinno się zdarzyć - kafelki pilnują
            _plan = BuildPlan();
            _installing = true;
            _canCancel = true;
            _result = null;
            SyncTiles();
            CancelledText.Visibility = Visibility.Collapsed;
            BuildSteps(_plan);
            Ring.BeginAnimation(ProgressRing.ValueProperty, null);
            Ring.Value = 0;
            PercentText.Text = "0%";
            DetailText.Text = "";
            CancelBtn.IsEnabled = true;
            Go(PageProgress, true, RingBox, StepsPanel);

            _cts = new CancellationTokenSource();
            var progress = new Progress<InstallProgress>(OnProgress);
            _ctx.RunAsync(_plan, progress, _cts.Token, OnFinished);
        }

        private sealed class StepRow
        {
            public Grid Row = null!;
            public Ellipse Dot = null!;
            public Spinner Spin = null!;
            public Border Tick = null!;
            public TextBlock Text = null!;
        }

        private void BuildSteps(InstallPlan plan)
        {
            StepsPanel.Children.Clear();
            _steps.Clear();
            var list = new List<InstallStep> { InstallStep.Close, InstallStep.Files };
            if (plan.Has(Catalog.PawnIo) && !_ctx.Ops.IsPawnIoInstalled()) list.Add(InstallStep.Driver);
            list.Add(InstallStep.Register);
            foreach (var s in list)
            {
                var row = new StepRow
                {
                    Row = new Grid { Margin = new Thickness(0, 9, 0, 9) },
                    Dot = new Ellipse { Width = 8, Height = 8, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
                    Spin = new Spinner { Width = 20, Height = 20, Visibility = Visibility.Collapsed },
                    Tick = new Border { Width = 22, Height = 22, CornerRadius = new CornerRadius(11), Visibility = Visibility.Collapsed },
                    Text = new TextBlock { Text = StepName(s), FontSize = 15, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(40, 0, 0, 0) },
                };
                row.Dot.SetResourceReference(Shape.FillProperty, "MutedBrush");
                row.Spin.SetResourceReference(Spinner.FillProperty, "AccentBrush");
                row.Tick.SetResourceReference(Border.BackgroundProperty, "AccentBrush");
                var tickPath = new ShapePath
                {
                    Data = Geometry.Parse("M6.5,11.5 L9.8,14.6 L15.6,8.2"),
                    StrokeThickness = 2,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round,
                    StrokeLineJoin = PenLineJoin.Round,
                    Width = 22,
                    Height = 22,
                };
                tickPath.SetResourceReference(Shape.StrokeProperty, "OnAccentBrush");
                row.Tick.Child = tickPath;
                row.Text.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
                var icon = new Grid { Width = 24, Height = 24, HorizontalAlignment = HorizontalAlignment.Left };
                icon.Children.Add(row.Dot);
                icon.Children.Add(row.Spin);
                icon.Children.Add(row.Tick);
                row.Row.Children.Add(icon);
                row.Row.Children.Add(row.Text);
                StepsPanel.Children.Add(row.Row);
                _steps[s] = row;
            }
            _currentStep = InstallStep.Close;
            SetStepState(InstallStep.Close);
        }

        /// <summary>Kroki przed bieżącym - odhaczone, bieżący - kręci się, dalsze - kropka.</summary>
        private void SetStepState(InstallStep current)
        {
            foreach (var kv in _steps)
            {
                var r = kv.Value;
                bool done = kv.Key < current || current == InstallStep.Done;
                bool active = kv.Key == current;
                if (done && r.Tick.Visibility != Visibility.Visible)
                {
                    r.Spin.Visibility = Visibility.Collapsed;
                    r.Dot.Visibility = Visibility.Collapsed;
                    Anim.Pop(r.Tick);
                    r.Text.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
                }
                else if (active)
                {
                    r.Dot.Visibility = Visibility.Collapsed;
                    r.Tick.Visibility = Visibility.Collapsed;
                    r.Spin.Visibility = Visibility.Visible;
                    r.Text.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
                    r.Text.FontWeight = FontWeights.SemiBold;
                }
                else if (!done)
                {
                    r.Spin.Visibility = Visibility.Collapsed;
                    r.Tick.Visibility = Visibility.Collapsed;
                    r.Dot.Visibility = Visibility.Visible;
                    r.Text.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
                    r.Text.FontWeight = FontWeights.Normal;
                }
                if (done) r.Text.FontWeight = FontWeights.Normal;
            }
        }

        private void OnProgress(InstallProgress p)
        {
            Anim.To(Ring, ProgressRing.ValueProperty, p.Fraction, 320);
            PercentText.Text = ((int)Math.Floor(p.Fraction * 100)).ToString(S.Culture) + "%";
            if (p.Detail.Length > 0) DetailText.Text = p.Detail;
            if (p.Step != _currentStep && _steps.ContainsKey(p.Step) || p.Step == InstallStep.Done)
            {
                _currentStep = p.Step;
                SetStepState(p.Step);
            }
            if (_canCancel && !p.CanCancel)
            {
                _canCancel = false;
                CancelBtn.IsEnabled = false;
                CloseBtn.IsEnabled = false;
            }
        }

        private void OnFinished(InstallResult r)
        {
            _installing = false;
            _result = r;
            CloseBtn.IsEnabled = true;
            HideOverlay();
            if (r.Cancelled)
            {
                ExitCode = 2;
                CancelledText.Visibility = Visibility.Visible;
                SyncTiles();
                ShowModules(false);
                return;
            }
            ShowResultTexts();
            if (r.Ok)
            {
                ExitCode = 0;
                _currentStep = InstallStep.Done;
                SetStepState(InstallStep.Done);
                Anim.To(Ring, ProgressRing.ValueProperty, 1, 250);
                PercentText.Text = "100%";
                // chwila na zobaczenie pełnego pierścienia, potem ekran końcowy
                var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(Anim.Enabled ? 550 : 0) };
                t.Tick += (_, __) =>
                {
                    t.Stop();
                    Go(PageDone, true, DTitle, DLead, DChips, DWarn, DButtons);
                    Anim.Pop(DoneMark, 120);
                    DrawTick();
                    LaunchBtn.Focus();
                };
                t.Start();
            }
            else
            {
                ExitCode = 1;
                Go(PageError, true, ETitle, ELead, EDetail, EButtons, LogBtn);
                Anim.Pop(ErrMark, 80);
            }
        }

        private void ShowResultTexts()
        {
            var r = _result!;
            if (r.Ok)
            {
                DTitle.Text = S.T("DoneTitle");
                DLead.Text = _mode == Mode.Upgrade ? S.F("DoneUpdated", _ctx.Payload.Version) : S.F("DoneLead", _ctx.Payload.Version);
                DChips.Children.Clear();
                var names = new List<string> { "Watted" };
                if (_plan != null)
                {
                    if (_plan.Has(Catalog.Tests)) names.Add(S.T("TestsTitle"));
                    if (_plan.Has(Catalog.Tools)) names.Add(S.T("ToolsTitle"));
                }
                if (_ctx.Ops.IsPawnIoInstalled()) names.Add("PawnIO");
                foreach (var n in names)
                {
                    var tb = new TextBlock { Text = "✓  " + n, FontSize = 12.5, FontWeight = FontWeights.SemiBold };
                    tb.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
                    var chip = new Border { Child = tb, Margin = new Thickness(4) };
                    chip.Style = (Style)FindResource("Chip");
                    chip.SetResourceReference(Border.BackgroundProperty, "AccentSoftBrush");
                    DChips.Children.Add(chip);
                }
                if (r.DriverFailed is int code)
                {
                    DWarnText.Text = S.F("DriverFailed", code);
                    DWarn.Visibility = Visibility.Visible;
                }
                else if (r.DriverNeedsRestart)
                {
                    DWarnText.Text = S.T("DriverRestart");
                    DWarn.Visibility = Visibility.Visible;
                }
                else DWarn.Visibility = Visibility.Collapsed;
            }
            else if (!r.Cancelled)
            {
                ELead.Text = S.T(r.ErrorKey ?? "ErrGeneric");
                EDetail.Text = r.ErrorDetail != null ? S.F("ErrDetail", r.ErrorDetail) : "";
            }
        }

        private void DrawTick()
        {
            DoneTick.StrokeDashArray = new DoubleCollection { 10, 10 };
            if (!Anim.Enabled) { DoneTick.StrokeDashOffset = 0; return; }
            DoneTick.StrokeDashOffset = 10;
            DoneTick.BeginAnimation(Shape.StrokeDashOffsetProperty, new DoubleAnimation(10, 0, TimeSpan.FromMilliseconds(520))
            {
                BeginTime = TimeSpan.FromMilliseconds(300),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut },
            });
        }

        // ------------------------------------------------------------------ przyciski końcowe

        /// <summary>
        /// Uruchomienie Watted: okno instalatora od razu znika, a program startuje w tle.
        /// Przy pierwszym starcie Windows skanuje nowy plik (kilka sekund) - w wątku okna instalator by "nie odpowiadał".
        /// </summary>
        private async void Launch_Click(object sender, RoutedEventArgs e)
        {
            if (_launching) return;
            _launching = true;
            LaunchBtn.IsEnabled = false;
            FinishBtn.IsEnabled = false;
            string dir = _plan?.TargetDir ?? _dir;

            // zamiast przycisków pasek ładowania - widać, że coś się dzieje, zanim Watted pokaże swoje okno
            DLaunchText.Text = S.T("Launching");
            DLaunchSlow.Text = S.T("LaunchingSlow");
            DButtons.Visibility = Visibility.Collapsed;
            Anim.In(DLaunch, 0, 8, 320);
            var slow = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
            slow.Tick += (_, __) => { slow.Stop(); if (!_closed) Anim.In(DLaunchSlow, 0, 6, 320); };
            slow.Start();

            // praca w tle - okno instalatora odpowiada przez cały czas (najwyżej minuta czekania)
            await Task.Run(() => SetupContext.LaunchAndWait(dir, TimeSpan.FromSeconds(60)));
            slow.Stop();

            if (!Anim.Enabled) { SafeClose(); return; }
            var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(220));
            fade.Completed += (_, __) => SafeClose();
            Root.BeginAnimation(OpacityProperty, fade);
        }

        private bool _closed;

        private void SafeClose()
        {
            if (_closed) return;
            _closed = true;
            Close();
        }

        private void Finish_Click(object sender, RoutedEventArgs e) => Close();

        private void Retry_Click(object sender, RoutedEventArgs e)
        {
            _result = null;
            SyncTiles();
            Go(PageWelcome, false, WTitle, WVersion, WLead, WButtons);
        }

        private void Log_Click(object sender, RoutedEventArgs e)
        {
            try { if (_ctx.Log.FilePath != null) Process.Start(new ProcessStartInfo(_ctx.Log.FilePath) { UseShellExecute = true }); } catch { }
        }

        private void Uninstall_Click(object sender, RoutedEventArgs e)
        {
            var ex = _ctx.Existing;
            if (ex == null) return;
            try
            {
                Process.Start(new ProcessStartInfo(IOPath.Combine(ex.Dir, Installer.ExeName), "--uninstall") { UseShellExecute = true, WorkingDirectory = ex.Dir });
                ExitCode = 0;
                Close();
            }
            catch { }
        }

        private void License_Click(object sender, RoutedEventArgs e)
        {
            string text = "MIT License";
            var entry = _ctx.Payload.Entries.FirstOrDefault(x => x.Path.Equals("LICENSE.txt", StringComparison.OrdinalIgnoreCase));
            if (entry != null)
            {
                try
                {
                    using (var ms = new MemoryStream())
                    {
                        _ctx.Payload.Extract(entry, ms, null, CancellationToken.None);
                        text = Encoding.UTF8.GetString(ms.ToArray());
                    }
                }
                catch { }
            }
            ShowOverlay(S.T("License"), text, null, S.T("Close"), null);
        }

        // ------------------------------------------------------------------ nakładka, zamykanie

        private void ShowOverlay(string title, string text, string? yes, string no, Action? onYes)
        {
            OverlayTitle.Text = title;
            OverlayText.Text = text;
            OverlayYes.Content = yes ?? "";
            OverlayYes.Visibility = yes != null ? Visibility.Visible : Visibility.Collapsed;
            OverlayNo.Content = no;
            _overlayYes = onYes;
            Overlay.Visibility = Visibility.Visible;
            if (Anim.Enabled)
            {
                Overlay.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)));
                Anim.In(OverlayCard, 0, 18, 360, 40);
            }
            OverlayNo.Focus();
        }

        private void HideOverlay()
        {
            if (Overlay.Visibility != Visibility.Visible) return;
            Anim.Out(Overlay, 0, 0, 160);
        }

        private void OverlayYes_Click(object sender, RoutedEventArgs e)
        {
            var a = _overlayYes;
            HideOverlay();
            a?.Invoke();
        }

        private void OverlayNo_Click(object sender, RoutedEventArgs e) => HideOverlay();

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            if (!_installing || !_canCancel) return;
            ShowOverlay(S.T("Cancel"), S.T("CancelAsk"), S.T("Yes"), S.T("No"), () =>
            {
                if (_canCancel) { CancelBtn.IsEnabled = false; _cts?.Cancel(); }
            });
        }

        private void Min_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

        private void Close_Click(object sender, RoutedEventArgs e) => Close();

        private void OnClosing(object? sender, CancelEventArgs e)
        {
            if (!_installing) return;
            e.Cancel = true;   // w trakcie instalacji okno zostaje; przed podmianą plików można przerwać
            if (_canCancel) Cancel_Click(this, new RoutedEventArgs());
        }

        protected override void OnKeyDown(System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == System.Windows.Input.Key.Escape && Overlay.Visibility == Visibility.Visible) { HideOverlay(); e.Handled = true; }
            base.OnKeyDown(e);
        }

        // ------------------------------------------------------------------ wersje

        /// <summary>Porównanie wersji "3.5.0" / "3.5.0.1" (brak = starsza).</summary>
        private static int Compare(string? a, string b)
        {
            if (a == null || !Version.TryParse(a, out var va)) return -1;
            if (!Version.TryParse(b, out var vb)) return -1;
            return Norm(va).CompareTo(Norm(vb));
        }

        private static Version Norm(Version v) => new Version(v.Major, v.Minor, Math.Max(0, v.Build), Math.Max(0, v.Revision));
    }
}
