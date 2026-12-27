using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using Watted.Core;
using Watted.Core.Modules;
using Watted.UI;

namespace Watted
{
    public partial class MainWindow : Window
    {
        private readonly MainViewModel _vm = new();
        private readonly AppSettings _settings = AppSettings.Load();
        private readonly SettingsVM _settingsVm;

        // Ikona w zasobniku tworzona dopiero, gdy jest potrzebna (nie ładujemy WinForms przy starcie)
        private TrayIcon? _tray;
        private Snapshot? _lastSnap;
        private SensorMonitor? _monitor;
        private bool _specsStarted;
        private bool _exiting;
        private bool _forceExit;
        private bool _sessionEnding;
        private readonly bool _startHidden;
        private readonly HistoryRecorder _history = new();
        private readonly Notifier _notifier = new();
        private DateTime _balloonUntil = DateTime.MinValue;
        // pasek zadań: na Windows 11 zmiany są w samym pasku, starszy dostaje zaokrąglenie i widżet w osobnym oknie
        private readonly TaskbarLink _bar = new(new StartMenuHost(StartWindow.Taskbar));
        private BarBoard? _board;
        private BarPictures? _pictures;
        private TaskbarRegion? _region;
        private TaskbarWidget? _widget;
        private WidgetRenderer? _previewRender;
        private OverlayWindow? _overlay;
        /// <summary>Licznik klatek do nakładki (sesja ETW tylko, gdy nakładka z FPS jest widoczna).</summary>
        private FpsMonitor? _fps;
        private readonly StartMenuStyler _startMenu = new(new StartMenuHost());
        private readonly StartMenuStyler _searchMenu = new(new StartMenuHost(StartWindow.Search), name: "Wyszukiwanie");
        private HwndSource? _hwndSource;
        private DateTime _lastHistoryRefresh = DateTime.MinValue;
        private readonly PowerVM _power;
        private readonly ModuleSlotVM _testsSlot;
        private readonly ModuleSlotVM _toolsSlot;
        /// <summary>Kto prosi o czujniki co sekundę (np. moduł Testy w trakcie testu stabilności).</summary>
        private readonly HashSet<string> _fastSensorOwners = new();
        private DateTime _lastPowerPoll = DateTime.MinValue;
        private readonly System.Windows.Threading.DispatcherTimer _rulesTimer;
        private bool _rulesBusy;
        private readonly System.Windows.Threading.DispatcherTimer _updateTimer;
        /// <summary>Dyski (SMART) i wolne miejsce: sprawdzanie w tle co minutę, odczyt co kilka minut.</summary>
        private readonly System.Windows.Threading.DispatcherTimer _drivesTimer;
        private DateTime _drivesAt = DateTime.MinValue, _drivesFullAt = DateTime.MinValue, _spaceAt = DateTime.MinValue;
        private bool _drivesBusy;
        private bool _updateNotified, _updateBusy;
        private DateTime _lastSummaryCheck = DateTime.MinValue;
        private bool? _lastAcEvent;

        public MainWindow(bool startHidden)
        {
            _startHidden = startHidden;
            _settingsVm = new SettingsVM(_settings);
            _oled = new OledCare(_settings);

            // Język i motyw przed zbudowaniem okna, żeby nic nie mignęło
            Loc.Apply(_settings.Language);
            ThemeManager.SetLook(_settings.Corners, _settings.Density, BackdropWanted);
            ThemeManager.Apply(_settings.Style, _settings.StyleAuto, _settings.Accent);
            WinTweaks.Settings = _settings;

            // Czujniki startują od razu, równolegle z budową okna (pierwszy odczyt trafia do okna, gdy będzie gotowe)
            StartSensors();

            InitializeComponent();
            StartupTrace.Mark("okno zbudowane");
            ApplyScale();

            _power = new PowerVM(_settings)
            {
                Confirm = q => MessageBox.Show(this, q, "Watted", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes,
                ShowError = m => MessageBox.Show(this, m, "Watted", MessageBoxButton.OK, MessageBoxImage.Warning),
            };
            _vm.Power = _power;
            if (_settings.PowerAuto) _power.Refresh();
            if (_monitor != null) _monitor.FastCpuEnabled = _power.LimitActive;
            _power.LimitActiveChanged += on => { if (_monitor != null) _monitor.FastCpuEnabled = on; };
            _power.Event += text => _vm.AddEvent(text);
            Anim.Enabled = _settings.UiAnimations;
            // moduły (Testy, Narzędzia): zakładki są zawsze, bez modułu pokazują kartę z propozycją pobrania
            var host = new ModuleHost(this);
            _testsSlot = new ModuleSlotVM(ModuleCatalog.Tests, host);
            _toolsSlot = new ModuleSlotVM(ModuleCatalog.Tools, host);
            _vm.TestsSlot = _testsSlot;
            _vm.ToolsSlot = _toolsSlot;
            _vm.Modules = new[] { _testsSlot, _toolsSlot };
            _rulesTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
            _rulesTimer.Tick += (_, _) => CheckRules();
            _rulesTimer.Start();

            _drivesTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
            _drivesTimer.Tick += (_, _) =>
            {
                _drivesTimer.Interval = TimeSpan.FromMinutes(1);
                RefreshDrives(force: false);
            };
            _drivesTimer.Start();

            // aktualizacje: pierwsze sprawdzenie 20 s po starcie, potem co 6 godzin
            _updateTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
            _updateTimer.Tick += (_, _) =>
            {
                _updateTimer.Interval = TimeSpan.FromHours(6);
                CheckForUpdates(manual: false);
            };
            _updateTimer.Start();

            Microsoft.Win32.SystemEvents.PowerModeChanged += OnPowerModeChanged;
            _vm.AddEvent(Loc.F("EvStart", UpdateChecker.Current.ToString(3)));
            _power.Start(_settings.ExpertMode);
            _vm.Settings = _settingsVm;
            _vm.Personalize = new PersonalizeVM(_settingsVm);
            _vm.Personalize.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName is nameof(PersonalizeVM.Alignment) or nameof(PersonalizeVM.SearchMode) or nameof(PersonalizeVM.TaskView) or "" && IsLoaded) UpdateShapePreview();
                if (e.PropertyName == nameof(PersonalizeVM.WallpaperPath) && _vm.LookTab == "sets") ShowSets();
            };
            _vm.ViewTab = _settings.StartPage;
            // specyfikacja (zapytania WMI) dopiero po pokazaniu okna - nie konkuruje ze startem, a przy starcie z Windows czeka na pierwsze otwarcie
            _bar.Changed += state => Dispatcher.BeginInvoke(new Action(() => OnBarState(state)));
            ThemeManager.SystemColorsChanged += SyncBarSoon;   // ramka i napisy w kolorze pasującym do paska
            _startMenu.Changed += state => Dispatcher.BeginInvoke(new Action(() => OnStartMenuState(state)));
            _searchMenu.Changed += state => Dispatcher.BeginInvoke(new Action(() => OnSearchState(state)));
            _vm.Chart = Chart;
            _vm.Hardware = new HardwareVM(_vm, _settings);
            _vm.Hardware.PropertyChanged += (_, e) => { if (e.PropertyName is nameof(HardwareVM.Panel) or nameof(HardwareVM.IsOpen)) SizeHomePanel(); };
            _vm.Specs.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(SpecsVM.ComputerName)) _vm.RaisePageTexts(); };
            // wykres statystyk powstaje dopiero z ich stroną (HistChart_Loaded)
            DataContext = _vm;

            _history.Enabled = _settings.HistoryEnabled;
            _history.KeepDays = _settings.HistoryDays;
            if (_history.Enabled) _history.Cleanup();
            Legend.ItemsSource = Chart.Series;

            _vm.ShowAdminBanner = !SystemChecks.IsAdministrator();
            _vm.PawnIoInstalled = SystemChecks.PawnIoInstalledCached;

            ApplyChartSettings();
            Topmost = _settings.AlwaysOnTop;

            _vm.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(MainViewModel.TrayText)) _tray?.SetText(_vm.TrayText);
                if (e.PropertyName == nameof(MainViewModel.LookTab))
                {
                    if (_vm.LookTab is "taskbar" or "buttons" or "bar") UpdateShapePreview();
                    if (_vm.LookTab == "sets") ShowSets();
                    return;
                }
                if (e.PropertyName != nameof(MainViewModel.ViewTab)) return;
                // wyjście ze strony z niezapisanymi zmianami: pytanie, czy je zapisać (zaraz po przejściu)
                string left = _lastView;
                _lastView = _vm.ViewTab;
                if (left == "personalize" && !_vm.IsPersonalizeView)
                    Dispatcher.BeginInvoke(new Action(LeavePage));
                if (_vm.IsHistoryView) _vm.History.Refresh();
                if (_vm.IsPowerView) _power.Refresh();
                _testsSlot.Active = _vm.IsTestsView;
                _toolsSlot.Active = _vm.IsToolsView;
                if (_vm.IsPersonalizeView)
                {
                    _vm.Personalize?.Refresh();
                    _settingsVm.LoadDraft();
                    if (WidgetPreviewShown) UpdateShapePreview();
                    if (_vm.LookTab == "sets") ShowSets();
                    _pzChanges?.Snapshot();
                    QueueChangeCheck();
                }
                if (_vm.IsSettingsView) PrepareSettingsPage();
                if (_vm.IsHomeView)
                {
                    if (_lastSnap != null) _vm.Hardware!.Update(_lastSnap);
                    RefreshDrives(force: false);
                }
                AnimatePage(left, _vm.ViewTab);
                Dispatcher.BeginInvoke(new Action(() => MoveNavIndicator(true)), System.Windows.Threading.DispatcherPriority.Loaded);
            };
            SetupChangeTracking();
            SetupAutoDark();
            Loc.Changed += () =>
            {
                ApplyChartSettings();
                RefreshIfVisible();
                if (_vm.IsHistoryView) _vm.History.Refresh();
                _power.Relocalize();
                _testsSlot.Relocalize();
                _vm.Drives.Relocalize();
                _toolsSlot.Relocalize();
                _settingsVm.Weather.Relocalize();
                if (_vm.IsPowerView) _power.Refresh();
                _vm.RaisePageTexts();
                _vm.Specs.Rebuild();
                _vm.Hardware!.Relocalize();
                _vm.Personalize?.Refresh();
                if (_vm.IsSettingsView) PrepareSettingsPage();
            };
            _settingsVm.Changed += OnSettingChanged;
            _settingsVm.DraftChanged += () => Dispatcher.BeginInvoke(new Action(UpdateShapePreview), System.Windows.Threading.DispatcherPriority.Background);
            _settingsVm.LoadDraft();
            if (_vm.IsPowerView) _power.Refresh();
            ThemeManager.Changed += () =>
            {
                ApplyTitleBarTheme();
                ApplyBackdrop();
                _vm.OnThemeChanged();
                Chart.InvalidateVisual();
                if (_vm.IsHistoryView) _vm.History.Refresh();
                SyncStartMenuSoon();
            };

            Home.SizeChanged += (_, _) => SizeHomePanel();
            PreviewKeyDown += OnPreviewKeyDown;
            PreviewKeyDown += (_, _) => _lastInput = Environment.TickCount64;
            PreviewMouseMove += (_, _) => _lastInput = Environment.TickCount64;
            PreviewMouseDown += (_, _) => _lastInput = Environment.TickCount64;
            SourceInitialized += (_, _) =>
            {
                ApplyTitleBarTheme();
                ApplyBackdrop();
            };
            StateChanged += OnStateChanged;
            Activated += (_, _) => ScreenState.Seen();
            Loaded += (_, _) => Dispatcher.BeginInvoke(new Action(() => MoveNavIndicator(false)), System.Windows.Threading.DispatcherPriority.Loaded);
            SidebarRoot.SizeChanged += (_, _) => MoveNavIndicator(false);
            NavPanel.SizeChanged += (_, _) => MoveNavIndicator(false);
            IsVisibleChanged += (_, _) => RefreshIfVisible();
            Closing += OnClosing;
            ContentRendered += (_, _) =>
            {
                StartupTrace.WindowReady("okno widoczne");
                AnimateWindowIn();
                if (!_specsStarted)
                {
                    _specsStarted = true;
                    _vm.Specs.Start(Dispatcher);
                }
                WarmModules();
            };
            // wylogowanie / zamykanie Windows: pełne zamknięcie bez pytań (bez chowania do zasobnika)
            if (Application.Current is { } app) app.SessionEnding += (_, _) => _forceExit = _sessionEnding = true;
            Closed += (_, _) => Application.Current.Shutdown();
        }

        private bool _warmed;

        /// <summary>Testy i Narzędzia przygotowane w wolnej chwili po starcie - pierwsze wejście nie zatrzymuje okna.</summary>
        private async void WarmModules()
        {
            if (_warmed) return;
            _warmed = true;
            try
            {
                await System.Threading.Tasks.Task.Delay(2500);
                await _testsSlot.Warm(TestsPage, WhenIdle);
                await _toolsSlot.Warm(ToolsPage, WhenIdle);
            }
            catch (Exception ex) { Log.Write("Warm modules", ex); }
        }

        /// <summary>Czeka na chwilę bez ruchu myszy i klawiatury (najwyżej minutę); false - okno schowane, nie ma po co.</summary>
        private async System.Threading.Tasks.Task<bool> WhenIdle()
        {
            for (int i = 0; i < 240 && IsShowing && Environment.TickCount64 - _lastInput < 700; i++)
                await System.Threading.Tasks.Task.Delay(250);
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            return IsShowing;
        }

        private long _lastInput;

        /// <summary>Napisy dla ekranu powitalnego (co się teraz dzieje).</summary>
        public Action<string>? StartupStatus { get; set; }

        public void Start()
        {
            StartupTrace.Mark("ustawienia okna");
            StartupStatus?.Invoke(Loc.T("SplashSensors"));

            if (_settings.TrayAlwaysVisible) Tray.Visible = true;
            Agenda.Use(_settings.Calendars);
            if (_settings.OverlayEnabled) ShowOverlay();
            SyncDesk();
            _oled.Moved += OnOledMoved;
            _oled.Idle += _clock.Open;
            _clock.Closed += _oled.Apply;
            _oled.Apply();
            SyncShelf();
            // region okna paska, który zostawiła wcześniejsza wersja (np. po awarii)
            try { TaskbarRegion.RestoreDefault(); } catch (Exception ex) { Log.Write("Taskbar repair", ex); }
            StartupStatus?.Invoke(Loc.T("SplashTaskbar"));
            SyncBar();
            ShowBarNotice();
            SyncStartMenu();
            if (!_settings.StartMenuStyle && StartMenuHost.HasLeftovers) { _startMenu.ClearLeftovers(); _searchMenu.ClearLeftovers(); }
            RegisterHotkeys();

            if (_startHidden)
            {
                StartupTrace.WindowReady("start schowany");
                ScheduleMemoryTrim();
                if (_settings.MinimizeToTray || _settings.TrayAlwaysVisible)
                {
                    Tray.Visible = true; // tylko ikona w zasobniku
                }
                else
                {
                    WindowState = WindowState.Minimized;
                    Show();
                }
            }
            else
            {
                Show();
            }
        }

        private Action? _waiting;
        private long _waitingSince;
        private System.Windows.Threading.DispatcherTimer? _still;

        /// <summary>Odświeżenie okna nie wpada w środek animacji modelu: czeka, aż ruch się skończy, najwyżej sekundę.</summary>
        private void WhenStill(Action work)
        {
            if (_waiting is { } earlier) { _waiting = null; earlier(); }
            if (!HardwareStage.IsMoving) { work(); return; }
            _waiting = work;
            _waitingSince = Environment.TickCount64;
            if (_still == null)
            {
                _still = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
                _still.Tick += (_, _) =>
                {
                    if (_waiting != null && HardwareStage.IsMoving && Environment.TickCount64 - _waitingSince < 1000) return;
                    _still.Stop();
                    var now = _waiting;
                    _waiting = null;
                    now?.Invoke();
                };
            }
            _still.Start();
        }

        // ------------------------------------------------------------- czujniki

        private void StartSensors()
        {
            var monitor = new SensorMonitor { Interval = TimeSpan.FromSeconds(_settings.RefreshSeconds) };
            monitor.Updated += snap =>
                Dispatcher.BeginInvoke(new Action(() => WhenStill(() =>
                {
                    // ignoruj odczyty ze starego wątku po restarcie czujników
                    if (!ReferenceEquals(monitor, _monitor)) return;
                    if (!snap.Initializing || _lastSnap == null) _lastSnap = snap;
                    ApplySensorInterval();   // np. test w tle właśnie się skończył
                    try
                    {
                        _vm.Apply(snap, render: IsSeen);
                        if (!snap.Initializing)
                        {
                            if (ScreenState.On)
                            {
                                UpdateTrayValue(snap);
                                _pictures?.Update(snap);
                                _widget?.Update(snap);
                                if (WidgetPreviewShown && IsShowing) UpdateShapePreview();
                                _overlay?.Update(snap);
                            }
                            _desk?.Update(snap);
                            if (snap.Battery != null) _settingsVm.HasLaptopBattery = true;
                            _history.Add(snap);
                            if (snap.Battery != null) _history.AddBattery(snap.Battery);
                            if (snap.Battery is { } bt)
                            {
                                if (_lastAcEvent != null && _lastAcEvent != bt.OnAcPower)
                                    _vm.AddEvent(Loc.T(bt.OnAcPower ? "EvAc" : "EvDc"));
                                _lastAcEvent = bt.OnAcPower;
                            }
                            if ((DateTime.Now - _lastSummaryCheck).TotalMinutes >= 5)
                            {
                                _lastSummaryCheck = DateTime.Now;
                                CheckDailySummary();
                            }
                            foreach (var n in _notifier.Check(snap, _settings, (int)Math.Clamp(Math.Round(snap.Elapsed), 1, 60)))
                                ShowNotification(n);
                            if (_balloonUntil != DateTime.MinValue && DateTime.Now > _balloonUntil)
                            {
                                _balloonUntil = DateTime.MinValue;
                                RefreshTrayVisibility();
                            }
                            // zasilacz/bateria (auto-przełączanie planu) i odświeżanie zakładki Zasilanie
                            if (!snap.Initializing || snap.Battery != null)
                                _power.OnPowerSource(snap.Battery != null, snap.Battery?.OnAcPower ?? true);
                            foreach (var mod in ModuleManager.LoadedModules())
                            {
                                try { mod.OnSnapshot(snap); }
                                catch (Exception ex) { Log.Write("Module snapshot " + mod.Id, ex); }
                            }
                            if (!snap.Initializing && !monitor.FastCpuEnabled)
                                _power.OnCpuPower(snap.Components.Where(c => c.Kind == ComponentKind.Cpu).Select(c => c.Watts).FirstOrDefault(w => w.HasValue));
                            if (_vm.IsPowerView && IsSeen && (DateTime.Now - _lastPowerPoll).TotalSeconds >= 3)
                            {
                                _lastPowerPoll = DateTime.Now;
                                _power.Poll();
                            }
                            // widok historii odświeżany co minutę (nowy wiersz w pliku)
                            if (_vm.IsHistoryView && IsSeen && (DateTime.Now - _lastHistoryRefresh).TotalSeconds >= 60)
                            {
                                _lastHistoryRefresh = DateTime.Now;
                                _vm.History.Refresh();
                            }
                        }
                    }
                    catch (Exception ex) { Log.Write("Apply", ex); }
                })));
            // limit mocy: pobór procesora co 250 ms (przy pierwszym starcie ustawiane, gdy powstanie model Zasilania)
            monitor.FastCpuEnabled = _power?.LimitActive == true;
            monitor.FastCpu += w => Dispatcher.BeginInvoke(new Action(() =>
            {
                if (ReferenceEquals(monitor, _monitor)) _power?.OnCpuPower(w);
            }));
            _monitor = monitor;
            monitor.Start();
        }

        private void InstallPawnIo_Click(object sender, RoutedEventArgs e) => InstallPawnIo();

        private async void InstallPawnIo()
        {
            if (_vm.PawnIoBusy) return;
            _vm.PawnIoBusy = true;
            var progress = new Progress<string>(msg => _vm.PawnIoStatus = msg);
            var (ok, message) = await PawnIoInstaller.InstallAsync(progress);
            _vm.PawnIoStatus = message;

            if (ok)
            {
                SystemChecks.RefreshPawnIo();
                _vm.PawnIoInstalled = true;
                // Ponowne otwarcie biblioteki czujników, żeby złapała sterownik bez restartu programu
                var old = _monitor;
                _monitor = null;
                await System.Threading.Tasks.Task.Run(() => old?.Dispose());
                StartSensors();
                if (message == Loc.T("PawnOkRestart")) await System.Threading.Tasks.Task.Delay(8000);   // baner znika razem z komunikatem
            }
            _vm.PawnIoBusy = false;
        }

        // ------------------------------------------------------------- ustawienia: reakcja na zmiany

        private System.Windows.Threading.DispatcherTimer? _windowsStyleTimer;

        /// <summary>
        /// Kolory Windows chwilę po zmianie stylu: Windows rozsyła wtedy powiadomienie do wszystkich okien, a to
        /// zatrzymałoby Watted w połowie przejścia. Przy przeglądaniu stylów liczy się ostatni.
        /// </summary>
        private void ApplyWindowsStyleSoon()
        {
            if (_windowsStyleTimer == null)
            {
                _windowsStyleTimer = new() { Interval = TimeSpan.FromSeconds(0.7) };
                _windowsStyleTimer.Tick += (_, _) => { _windowsStyleTimer.Stop(); ApplyWindowsStyle(); };
            }
            _windowsStyleTimer.Stop();
            _windowsStyleTimer.Start();
        }

        /// <summary>Kolory stylu na Windows, gdy użytkownik to włączył. Trybem jasny/ciemny rządzi harmonogram, jeśli jest włączony.</summary>
        private void ApplyWindowsStyle()
        {
            if (!_settings.StyleWindows || _settings.Accent == "system") return;
            var c = ThemeManager.AccentColor;
            bool light = ThemeManager.IsLight, mode = !_settings.AutoDark;
            string hex = $"#{c.R:X2}{c.G:X2}{c.B:X2}";
            System.Threading.Tasks.Task.Run(() => WindowsStyle.Apply(_settings, light, hex, mode));
        }

        /// <summary>Menu Start według układu z edytora albo takie jak w Windows.</summary>
        private void SyncStartMenu()
        {
            _startMenuTimer?.Stop();
            if (!StartMenuHost.Supported) return;
            string? rules = null, search = null;
            if (!_settings.StartMenuStyle) { _startView?.Dispose(); _startView = null; }
            else
            {
                // przełączenie widoku aplikacji w samym menu Start zmienia też zasady dla ich listy
                _startView ??= new KeyWatch(StartMenuHost.ViewKey, () => Dispatcher.BeginInvoke(new Action(SyncStartMenuSoon)));
                var d = StartLayout.Fit(StartDesign.Parse(_settings.StartMenuLook), SystemParameters.PrimaryScreenWidth, SystemParameters.PrimaryScreenHeight);
                rules = StartMenuRules.Build(ThemeManager.Style, d, StartMenuHost.AppsView == 0);
                _describeSearch ??= !new StartMenuHost(StartWindow.Search).Described;
                search = StartMenuRules.BuildSearch(ThemeManager.Style, d, _bareSearch, _describeSearch.Value);
            }
            _startMenu.Apply(rules);
            _searchMenu.Apply(search);
        }

        /// <summary>Okno wyszukiwania w tym wydaniu Windows nie ma osobnego elementu z tłem.</summary>
        private bool _bareSearch;
        /// <summary>Raz na wydanie Windows dziennik dostaje pełny opis okna wyszukiwania.</summary>
        private bool? _describeSearch;
        private bool _newSearchLogged;

        private void OnSearchState(StartMenuStyler.State state)
        {
            if (state == StartMenuStyler.State.Off) return;
            bool failed = state is StartMenuStyler.State.Failed or StartMenuStyler.State.Crashed;
            _vm.Personalize!.Start.SearchFailed = failed;
            // przełącznik na stronie wraca na "nie", żeby kolejne uruchomienie Watted nie próbowało od nowa
            if (failed) _settingsVm.StartMenuDesign = (StartDesign.Parse(_settings.StartMenuLook) with { PlainSearch = true }).ToString();
            var parts = _searchMenu.Report.Parts;
            if (state == StartMenuStyler.State.On && !_newSearchLogged && StartMenuHost.NewSearch)
            {
                _newSearchLogged = true;
                Log.Write("Wyszukiwanie: ten Windows ma też nowe okno (ShellHost), bez stylu");
            }
            if (state != StartMenuStyler.State.On || parts.GetValueOrDefault(StartMenuRules.SearchPage) == 0) return;
            bool bare = parts.GetValueOrDefault(StartMenuRules.SearchPanel) == 0;
            if (bare == _bareSearch) return;
            _bareSearch = bare;
            SyncStartMenuSoon();
        }

        private System.Windows.Threading.DispatcherTimer? _startMenuTimer;
        private KeyWatch? _startView;

        /// <summary>Po serii zmian (przeglądanie stylów, przesuwanie suwaka) do menu trafia ostatnia.</summary>
        private void SyncStartMenuSoon()
        {
            if (_startMenuTimer == null)
            {
                _startMenuTimer = new() { Interval = TimeSpan.FromSeconds(0.25) };
                _startMenuTimer.Tick += (_, _) => SyncStartMenu();
            }
            _startMenuTimer.Stop();
            _startMenuTimer.Start();
        }

        /// <summary>Układ nie wszedł albo zamykał menu Start: wraca wygląd Windows, a strona mówi dlaczego. Przycisk obok próbuje jeszcze raz.</summary>
        private void OnStartMenuState(StartMenuStyler.State state)
        {
            var page = _vm.Personalize!.Start;
            if (state == StartMenuStyler.State.On)
            {
                var parts = _startMenu.Report.Parts;
                page.OldMenu = parts.GetValueOrDefault(StartMenuRules.NewMenu, 1) == 0;
                StartApps.Counted = parts.GetValueOrDefault(StartMenuRules.Pins);
            }
            if (state is not (StartMenuStyler.State.Failed or StartMenuStyler.State.Crashed) || !_settings.StartMenuStyle) return;
            _settingsVm.StartMenuStyle = false;
            page.Notice = Loc.T(state == StartMenuStyler.State.Crashed ? "PzStartStyleCrash" : "PzStartStyleFail");
        }

        private void StartEditor_Loaded(object sender, RoutedEventArgs e)
        {
            var editor = (StartEditor)sender;
            void Wall() { if (editor.IsVisible) editor.Wallpaper = (PreviewBackground() as System.Windows.Media.ImageBrush)?.ImageSource; }
            Wall();
            if (editor.Tag != null) return;
            editor.Tag = "ok";
            editor.IsVisibleChanged += (_, _) => Wall();
        }

        private void StartUndo_Click(object sender, RoutedEventArgs e) => ((sender as FrameworkElement)?.Tag as StartEditor)?.Undo();

        private void StartShow_Click(object sender, RoutedEventArgs e)
        {
            if (_settingsVm.DraftStartDirty) SavePage();
            if (_startMenuTimer?.IsEnabled == true) SyncStartMenu();
            SystemControls.OpenStart();
        }

        private void StartRetry_Click(object sender, RoutedEventArgs e) => _settingsVm.StartMenuStyle = true;

        private void OnSettingChanged(string name)
        {
            if (name == "UiAnimations") { Anim.Enabled = _settings.UiAnimations; SyncShelf(); }
            switch (name)
            {
                case nameof(SettingsVM.Style):
                case nameof(SettingsVM.StyleAuto):
                    Crossfade.Run(this, RootGrid, () =>
                    {
                        ThemeManager.Apply(_settings.Style, _settings.StyleAuto, _settings.Accent);
                        _settingsVm.RaiseStyle();
                    });
                    SyncBarSoon();
                    ApplyWindowsStyleSoon();
                    break;
                case nameof(SettingsVM.StartMenuDesign):
                case nameof(SettingsVM.StartMenuStyle):
                    if (_settings.StartMenuStyle) _vm.Personalize!.Start.Notice = "";
                    SyncStartMenuSoon();
                    break;
                case nameof(SettingsVM.StyleWindows):
                    if (_settings.StyleWindows) ApplyWindowsStyle();
                    else WindowsStyle.Restore(_settings);
                    break;
                case nameof(SettingsVM.Backdrop):
                    ThemeManager.SetLook(_settings.Corners, _settings.Density, BackdropWanted);
                    break;
                case nameof(SettingsVM.Corners):
                case nameof(SettingsVM.Density):
                    ThemeManager.SetLook(_settings.Corners, _settings.Density, BackdropWanted);
                    break;
                case nameof(SettingsVM.UiScale):
                    ApplyScale();
                    break;
                case nameof(SettingsVM.TbShape):
                case nameof(SettingsVM.TbTray):
                case nameof(SettingsVM.TbRadius):
                case nameof(SettingsVM.TbMargin):
                case nameof(SettingsVM.TbAllMonitors):
                case nameof(SettingsVM.StartIcon):
                case nameof(SettingsVM.StartIconTile):
                case nameof(SettingsVM.StartIconLetter):
                case nameof(SettingsVM.StartIconPath):
                case nameof(SettingsVM.TrayLook):
                case nameof(SettingsVM.WidgetEnabled):
                case nameof(SettingsVM.WidgetAnchor):
                case nameof(SettingsVM.WidgetLayout):
                case nameof(SettingsVM.WidgetFontSize):
                case nameof(SettingsVM.WidgetBold):
                case nameof(SettingsVM.WidgetColor):
                case nameof(SettingsVM.WidgetLabels):
                case nameof(SettingsVM.WidgetSeparator):
                case nameof(SettingsVM.WidgetBackground):
                case nameof(SettingsVM.WidgetOpacity):
                case "WidgetItems":
                    SyncBarSoon();
                    break;
                case nameof(SettingsVM.AlwaysOnTop):
                    Topmost = _settings.AlwaysOnTop;
                    break;
                case nameof(SettingsVM.ChartMinutes):
                case nameof(SettingsVM.RefreshSeconds):
                    ApplySensorInterval();
                    ApplyChartSettings();
                    break;
                case nameof(SettingsVM.ExpertMode):
                    _power.Expert = _settings.ExpertMode;
                    break;
                case nameof(SettingsVM.TrayAlwaysVisible):
                    if (_settings.TrayAlwaysVisible) Tray.Visible = true;
                    else RefreshTrayVisibility();
                    break;
                case nameof(SettingsVM.Accent):
                    Crossfade.Run(this, RootGrid, () => ThemeManager.SetAccent(_settings.Accent));
                    SyncBarSoon();
                    ApplyWindowsStyleSoon();
                    break;
                case nameof(SettingsVM.Language):
                    Loc.Apply(_settings.Language);
                    break;
                case nameof(SettingsVM.AutoDark):
                case nameof(SettingsVM.AutoDarkFrom):
                case nameof(SettingsVM.AutoDarkTo):
                    // włączenie albo nowe godziny: od razu stan zgodny z harmonogramem
                    _autoDarkLast = null;
                    AutoDarkTick();
                    break;
                case nameof(SettingsVM.PingHost):
                    TrayFeed.Use(_settings.Tray, _settings.PingHost);
                    break;
                case nameof(SettingsVM.OverlayEnabled):
                    if (_settings.OverlayEnabled) ShowOverlay(); else CloseOverlay();
                    break;
                case nameof(SettingsVM.OverlayOpacity):
                case nameof(SettingsVM.OverlayFontSize):
                case nameof(SettingsVM.OverlayLocked):
                    _overlay?.ApplyStyle();
                    break;
                case nameof(SettingsVM.OverlayTemps):
                case nameof(SettingsVM.OverlayLoads):
                case nameof(SettingsVM.OverlayBattery):
                    _overlay?.Rebuild();
                    break;
                case nameof(SettingsVM.OverlayFps):
                    UpdateFpsMonitor();
                    _overlay?.Rebuild();
                    break;
                case nameof(SettingsVM.HotkeysEnabled):
                case nameof(SettingsVM.FlyoutEnabled):
                    RegisterHotkeys();
                    break;
                case nameof(SettingsVM.FlyoutPosition):
                case nameof(SettingsVM.FlyoutColor):
                case nameof(SettingsVM.FlyoutCover):
                case nameof(SettingsVM.FlyoutMusic):
                    if (_settings.FlyoutEnabled) Flyout.Preview();   // zmianę od razu widać na prawdziwym pasku
                    break;
                case nameof(SettingsVM.FlyoutAnim):
                case nameof(SettingsVM.FlyoutStay):
                    if (_settings.FlyoutEnabled) Flyout.Replay();
                    break;
                case nameof(SettingsVM.DeskEnabled):
                case "DeskItems":
                    SyncDesk();
                    SyncShelf();
                    break;
                case nameof(SettingsVM.CountName):
                case nameof(SettingsVM.CountDate): _desk?.Rebuild("countdown"); break;
                case nameof(SettingsVM.PhotoFile): _desk?.Rebuild("photo"); break;
                case nameof(SettingsVM.OledCare):
                    _oled.Apply();
                    SyncBarSoon();
                    break;
                case nameof(SettingsVM.OledScreen):
                case nameof(SettingsVM.OledMinutes): _oled.Apply(); break;
                case nameof(SettingsVM.ShelfEnabled): SyncShelf(); break;
                case nameof(SettingsVM.DeskScale):
                case nameof(SettingsVM.DeskOpacity):
                case nameof(SettingsVM.DeskLocked):
                    _desk?.ApplyLook();
                    SyncShelf();
                    break;
                case "WeatherPlace":
                    _desk?.WeatherPlaceChanged();
                    break;
                case nameof(SettingsVM.HistoryEnabled):
                    if (!_settings.HistoryEnabled) _history.Flush();
                    _history.Enabled = _settings.HistoryEnabled;
                    if (!_settings.HistoryEnabled && _vm.IsHistoryView) _vm.ViewTab = "home";
                    break;
                case nameof(SettingsVM.HistoryDays):
                    _history.KeepDays = _settings.HistoryDays;
                    _history.Cleanup();
                    break;
                case nameof(SettingsVM.TrayValue):
                case nameof(SettingsVM.TrayStyle):
                    if (_lastSnap != null && !_lastSnap.Initializing) UpdateTrayValue(_lastSnap);
                    break;
            }
        }

        private void ApplyChartSettings()
        {
            Chart.Configure(_settings.ChartMinutes, _settings.RefreshSeconds);
            _vm.ChartTitle = Loc.T(_settings.ChartMinutes switch
            {
                1 => "ChartTitle1",
                15 => "ChartTitle15",
                _ => "ChartTitle5",
            });
        }

        /// <summary>Liczba na ikonie przy zegarze, zależnie od wybranej opcji; kolor wg obciążenia.</summary>
        private void UpdateTrayValue(Snapshot snap)
        {
            if (_tray == null) return; // ikona nieużywana - nic nie rysujemy

            Func<ComponentReading, bool> cpu = c => c.Kind == ComponentKind.Cpu;
            Func<ComponentReading, bool> dgpu = c => c.Kind == ComponentKind.Gpu && !c.IsIntegratedGpu;
            Func<ComponentReading, bool> anyGpu = c => c.Kind == ComponentKind.Gpu;
            bool hasDgpu = snap.Components.Any(dgpu);

            double? value, load;
            switch (_settings.TrayValue)
            {
                case "cpu":
                    value = SumOrNull(snap, cpu);
                    load = MaxLoad(snap, cpu);
                    break;
                case "gpu":
                    value = SumOrNull(snap, hasDgpu ? dgpu : anyGpu);
                    load = MaxLoad(snap, hasDgpu ? dgpu : anyGpu);
                    break;
                case "total":
                    value = snap.TotalWatts;
                    // przy łącznym poborze kolor wg najbardziej obciążonego z CPU / GPU
                    load = MaxLoad(snap, c => c.Kind != ComponentKind.Rest);
                    break;
                default:
                    value = null;
                    load = null;
                    break;
            }
            _tray.SetValue(value, load, _settings.TrayValue != "logo", _settings.TrayStyle);
        }

        private static double? MaxLoad(Snapshot snap, Func<ComponentReading, bool> filter)
        {
            double? max = null;
            foreach (var c in snap.Components)
                if (filter(c) && c.LoadPercent is { } l && (max == null || l > max)) max = l;
            return max;
        }

        private static double? SumOrNull(Snapshot snap, Func<ComponentReading, bool> filter)
        {
            var list = snap.Components.Where(filter).Where(c => c.Watts.HasValue).ToList();
            return list.Count > 0 ? list.Sum(c => c.Watts!.Value) : null;
        }

        // ------------------------------------------------------------- skróty w oknie

        /// <summary>Ctrl+1…5 – strony, Ctrl+, – ustawienia, Esc – powrót z ustawień.</summary>
        private void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape && _vm.IsSettingsView && Keyboard.FocusedElement is not System.Windows.Controls.TextBox)
            {
                _vm.ViewTab = "home";
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Escape && _vm.IsHomeView && _vm.Hardware is { IsOpen: true } hw)
            {
                hw.Close();
                e.Handled = true;
                return;
            }
            if (Keyboard.Modifiers != ModifierKeys.Control) return;
            // w polu tekstowym Ctrl+cyfra zostawiamy polu
            if (Keyboard.FocusedElement is System.Windows.Controls.TextBox) return;
            string? tab = e.Key switch
            {
                Key.D1 or Key.NumPad1 => "home",
                Key.D2 or Key.NumPad2 => "power",
                Key.D3 or Key.NumPad3 => "personalize",
                Key.D4 or Key.NumPad4 => _settings.HistoryEnabled ? "history" : null,
                Key.D5 or Key.NumPad5 => "tests",
                Key.D6 or Key.NumPad6 => "tools",
                _ => null,
            };
            if (tab != null)
            {
                _vm.ViewTab = tab;
                e.Handled = true;
            }
            else if (e.Key == Key.OemComma)
            {
                OpenSettings_Click(this, new RoutedEventArgs());
                e.Handled = true;
            }
        }

        // ------------------------------------------------------------- pierwszy ekran

        /// <summary>Panel szczegółów: szerszy dla wykresu mocy, ale nigdy nie więcej niż połowa miejsca.</summary>
        private void SizeHomePanel()
        {
            double want = _vm.Hardware!.Panel switch { "power" => 460, "system" => 400, "view" => 360, _ => 340 };
            double w = Math.Round(Math.Clamp(Home.ActualWidth * 0.5, 280, want));
            HomePanel.Width = w;
            Stage.PanelWidth = w;
            HomeList.Margin = _vm.Hardware.IsOpen ? new Thickness(0, 0, w + 28, -16) : new Thickness(0, 0, -24, -16);
        }

        private void HomePower_Click(object sender, RoutedEventArgs e) => OpenHomePanel("power");
        private void HomeSystem_Click(object sender, RoutedEventArgs e) => OpenHomePanel("system");

        private void OpenHomePanel(string panel)
        {
            HomeScroll.ScrollToTop();
            _vm.Hardware!.Toggle(panel);
            if (panel == "power") Chart.InvalidateVisual();
        }

        private void HomeClose_Click(object sender, RoutedEventArgs e) => _vm.Hardware!.Close();
        private void HomeView_Click(object sender, RoutedEventArgs e) => OpenHomePanel("view");

        private void HomeCase_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.Tag is string key) _vm.Hardware!.ChooseCase(key);
        }

        private void HomeRadiator_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.Tag is string key) _vm.Hardware!.ChooseRadiator(key);
        }

        /// <summary>
        /// Czy okno jest otwarte (nie zminimalizowane, nie w zasobniku). Nie chodzi o to, czy jest aktywne -
        /// na drugim monitorze ma się odświeżać tak samo.
        /// </summary>
        private bool IsShowing => IsVisible && WindowState != WindowState.Minimized;

        /// <summary>Okno otwarte, a ekran świeci i nie jest zablokowany - ktoś może na nie patrzeć.</summary>
        private bool IsSeen => IsShowing && ScreenState.On;

        /// <summary>Ekran zgasł albo komputer został zablokowany (i z powrotem).</summary>
        private void OnScreenChanged()
        {
            Log.Write("perf: ekran " + (ScreenState.On ? "włączony" : "zgaszony albo zablokowany"));
            ApplySensorInterval();
            if (!ScreenState.On) { ScheduleMemoryTrim(); return; }
            _monitor?.Hurry();
            if (IsShowing) RefreshIfVisible();
        }

        // okno schowane: po chwili oddajemy systemowi pamięć, której ukryte okno nie używa
        private System.Windows.Threading.DispatcherTimer? _trimTimer;
        private int _trims;

        private bool _released;

        /// <summary>
        /// Okno schowane na dłużej: strony (Wygląd, Widżety, Zasilanie, Statystyki, Ustawienia) i widoki modułów znikają z pamięci,
        /// a WPF rysuje bez karty graficznej - sterownik nie trzyma wtedy kilkudziesięciu MB na okno, którego nie widać.
        /// Po powrocie strona powstaje na nowo przy pierwszym narysowaniu, tak jak przy pierwszym otwarciu.
        /// </summary>
        private void ReleaseHiddenWindow()
        {
            if (_released) return;
            _released = true;
            try
            {
                foreach (var old in PageHost.Children.OfType<ContentControl>().Where(c => c.ContentTemplate != null).ToList())
                {
                    if (System.Windows.Media.VisualTreeHelper.GetChildrenCount(old) == 0) continue;   // jeszcze nieotwarta
                    var vis = System.Windows.Data.BindingOperations.GetBinding(old, VisibilityProperty);
                    var content = System.Windows.Data.BindingOperations.GetBinding(old, ContentProperty);
                    if (vis == null || content == null) continue;
                    var fresh = new ContentControl { ContentTemplate = old.ContentTemplate, Focusable = false, IsTabStop = false };
                    fresh.SetBinding(VisibilityProperty, vis);
                    fresh.SetBinding(ContentProperty, content);
                    int i = PageHost.Children.IndexOf(old);
                    PageHost.Children.RemoveAt(i);
                    PageHost.Children.Insert(i, fresh);
                    old.Content = null;
                }
                _testsSlot.ReleaseView();
                _toolsSlot.ReleaseView();
                System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
            }
            catch (Exception ex) { Log.Write("Release window", ex); }
        }

        private void RestoreShownWindow()
        {
            if (!_released) return;
            _released = false;
            System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.Default;
            if (_vm.IsTestsView) _testsSlot.Show();
            if (_vm.IsToolsView) _toolsSlot.Show();
        }

        private void ScheduleMemoryTrim()
        {
            if (IsSeen)
            {
                _trimTimer?.Stop();
                RestoreShownWindow();
                return;
            }
            if (_trimTimer == null)
            {
                _trimTimer = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Background);
                _trimTimer.Tick += (_, _) =>
                {
                    if (IsSeen) { _trimTimer.Stop(); return; }
                    if (!IsShowing) ReleaseHiddenWindow();   // otwarte okno przy zgaszonym ekranie zostaje, jak było
                    MemoryTrim.Now();
                    // drugi raz po 10 minutach (po starcie i zmianach zostaje jeszcze trochę śmieci), potem spokój
                    if (++_trims >= 2) _trimTimer.Stop();
                    else _trimTimer.Interval = TimeSpan.FromMinutes(10);
                };
            }
            _trims = 0;
            _trimTimer.Interval = TimeSpan.FromSeconds(15);
            _trimTimer.Stop();
            _trimTimer.Start();
        }

        private void RefreshIfVisible()
        {
            ScheduleMemoryTrim();
            ApplySensorInterval();
            if (IsSeen) _monitor?.Hurry();
            // po pokazaniu okna: elementy menu są widoczne dopiero po ułożeniu
            if (IsShowing) Dispatcher.BeginInvoke(new Action(() => MoveNavIndicator(false)), System.Windows.Threading.DispatcherPriority.Loaded);
            if (!IsShowing || _lastSnap == null) return;
            try
            {
                if (_lastSnap.Initializing) _vm.Apply(_lastSnap, render: true);
                else _vm.Render(_lastSnap);
                Chart.InvalidateVisual();
            }
            catch (Exception ex) { Log.Write("Refresh", ex); }
        }

        // ------------------------------------------------------------- zasobnik

        private void ShowNotification(Notification n)
        {
            Log.Write($"Notification ({_settings.NotifyStyle}): {n.Title} - {n.Text}");
            _vm.AddEvent(n.Title + " – " + n.Text);
            if (_settings.NotifyStyle == "windows")
            {
                Tray.Notify(n.Title, n.Text);
                _balloonUntil = DateTime.Now.AddSeconds(12);
            }
            else
            {
                NotificationPopup.Notify(n.Title, n.Text, ShowFromTray);
            }
        }

        /// <summary>Ikona przy zegarze: widoczna, gdy ma być stale, gdy okno jest schowane albo trwa powiadomienie.</summary>
        private void RefreshTrayVisibility()
        {
            if (_tray == null) return;
            bool want = _settings.TrayAlwaysVisible || !IsVisible || DateTime.Now < _balloonUntil;
            _tray.Visible = want;
        }

        private TrayIcon Tray
        {
            get
            {
                if (_tray == null)
                {
                    _tray = new TrayIcon();
                    _tray.ShowRequested += ShowFromTray;
                    _tray.ExitRequested += ExitApp;
                    _tray.BalloonDone += () => { _balloonUntil = DateTime.MinValue; RefreshTrayVisibility(); };
                    _tray.StateProvider = () => (_power.CurrentProfileKey, _settings.WidgetEnabled, _settings.OverlayEnabled);
                    _tray.ProfileRequested += key => _power.SelectProfile(key);
                    _tray.WidgetToggleRequested += () => _settingsVm.WidgetEnabled = !_settingsVm.WidgetEnabled;
                    _tray.OverlayToggleRequested += () => _settingsVm.OverlayEnabled = !_settingsVm.OverlayEnabled;
                    _tray.ActionRequested += RunQuickAction;
                    _tray.SetText(_vm.TrayText);
                    if (_lastSnap != null && !_lastSnap.Initializing) UpdateTrayValue(_lastSnap);
                }
                return _tray;
            }
        }

        private void OnStateChanged(object? sender, EventArgs e)
        {
            if (WindowState == WindowState.Minimized && _settings.MinimizeToTray)
            {
                Hide();
                Tray.Visible = true;
            }
            else
            {
                RefreshIfVisible();
            }
        }

        public void ShowFromTray()
        {
            bool wasHidden = !IsVisible || WindowState == WindowState.Minimized;
            Show();
            if (wasHidden && WindowState != WindowState.Minimized) AnimateWindowIn();
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
            Topmost = true;  // wyciągnięcie na wierzch
            Topmost = _settings.AlwaysOnTop;
            Focus();
            RefreshTrayVisibility();
        }

        private void OnClosing(object? sender, CancelEventArgs e)
        {
            // okno zamykane / chowane na stronie z niezapisanymi zmianami - pytanie, czy je zapisać
            if (!_forceExit && !_exiting && IsVisible && _vm.IsPersonalizeView)
            {
                AskToSave();
                _pzChanges?.Snapshot();
                QueueChangeCheck();
            }

            // X chowa okno do zasobnika tylko, gdy program i tak "żyje" na pasku zadań (widżet albo stała
            // ikona przy zegarze) albo użytkownik sam zaznaczył tę opcję. Inaczej X zamyka program całkowicie.
            // (zmiany na pasku zadań też działają tylko, dopóki Watted jest uruchomiony)
            bool keepRunning = _settings.CloseToTray || _settings.WidgetEnabled || _settings.TrayAlwaysVisible
                               || _settings.TbShape != "default" || _settings.StartIcon != "default" || _settings.Tray.Own
                               || _settings.DeskEnabled || _settings.FlyoutEnabled || _settings.StartMenuStyle || _settings.OledCare || _settings.OledScreen || _settings.ShelfEnabled;
            if (!_forceExit && !_exiting && keepRunning)
            {
                e.Cancel = true;
                Hide();
                Tray.Visible = true;
                return;
            }

            // Zakończenie programu: zamykamy bibliotekę czujników i sterownik
            if (_exiting) return;
            _exiting = true;
            try { _history.Flush(); } catch { }
            foreach (var mod in ModuleManager.LoadedModules())
                try { mod.Shutdown(); } catch (Exception ex) { Log.Write("Module shutdown " + mod.Id, ex); }
            try { _rulesTimer.Stop(); } catch { }
            try { _drivesTimer.Stop(); } catch { }
            try { if (_power.LimitActive) _power.RestoreBase(); } catch (Exception ex) { Log.Write("Power limit restore", ex); }
            try { Microsoft.Win32.SystemEvents.PowerModeChanged -= OnPowerModeChanged; ScreenState.Detach(); } catch { }
            try { _updateTimer.Stop(); } catch { }
            // znak życia znika pierwszy: pasek wraca do wyglądu Windows, zanim znikną obrazy
            try { _windowsPanels?.Dispose(); _board?.Dispose(); _pictures?.Dispose(); _region?.Dispose(); _widget?.Close(); } catch (Exception ex) { Log.Write("Taskbar off", ex); }
            try { _oled.Dispose(); _clock.Close(); _shelf?.Dispose(); } catch { }
            try { CloseOverlay(); } catch { }
            try { _desk?.Dispose(); _flyout?.Close(); } catch { }
            try { _fps?.Stop(); } catch { }
            try { _startView?.Dispose(); if (!_sessionEnding) System.Threading.Tasks.Parallel.Invoke(_startMenu.Dispose, _searchMenu.Dispose, _bar.Dispose); } catch { }
            try { UnregisterHotkeys(); _osd?.Dispose(); } catch { }
            try { _monitor?.Dispose(); } catch (Exception ex) { Log.Write("Monitor stop", ex); }
            try { _tray?.Dispose(); } catch { }
        }

        private void ExitApp()
        {
            // z menu ikony w zasobniku
            _forceExit = true;
            if (new WindowInteropHelper(this).Handle == IntPtr.Zero)
            {
                // okno nigdy nie było pokazane (start w zasobniku) - Close() nie wywoła zdarzeń
                OnClosing(this, new CancelEventArgs());
                Application.Current.Shutdown();
            }
            else
            {
                Close();
            }
        }

        // ------------------------------------------------------------- okno ustawień

        private void OpenSettings_Click(object sender, RoutedEventArgs e) => _vm.ViewTab = "settings";

        // ------------------------------------------------------------- elementy stron tworzonych przy pierwszym otwarciu
        // (strony są szablonami - ich elementy nie są polami okna, więc zapamiętujemy je, gdy powstaną)

        private HistoryChart? HistChart;
        private Border? ShapePreviewHost, ButtonsPreviewHost, WidgetPreviewHost;
        private CheckBox? AutostartCheck;
        private TextBlock? AutostartError, InfoText, HistoryInfo;
        private bool _settingsPrepQueued;

        private void HistChart_Loaded(object sender, RoutedEventArgs e)
        {
            HistChart = (HistoryChart)sender;
            _vm.History.Chart = HistChart;
            _vm.History.Refresh();
        }

        private void ShapePreviewHost_Loaded(object sender, RoutedEventArgs e)
        {
            if (((Border)sender).Name == nameof(ButtonsPreviewHost)) ButtonsPreviewHost = Rounded((Border)sender);
            else ShapePreviewHost = Rounded((Border)sender);
            UpdateShapePreview();
        }

        private void WidgetPreviewHost_Loaded(object sender, RoutedEventArgs e)
        {
            WidgetPreviewHost = Rounded((Border)sender);
            UpdateShapePreview();
        }

        private bool _previewQueued;

        /// <summary>Podgląd z rogami jak u kafelków (ClipToBounds przycina tylko do prostokąta).</summary>
        private Border Rounded(Border host)
        {
            void Cut() => host.Clip = new System.Windows.Media.RectangleGeometry(new Rect(host.RenderSize), host.CornerRadius.TopLeft, host.CornerRadius.TopLeft);
            Cut();
            host.SizeChanged += (_, e) =>
            {
                Cut();
                if (!e.WidthChanged || _previewQueued) return;
                _previewQueued = true;   // pasek w podglądzie dobiera skalę do szerokości
                Dispatcher.BeginInvoke(new Action(() => { _previewQueued = false; UpdateShapePreview(); }), System.Windows.Threading.DispatcherPriority.Background);
            };
            return host;
        }

        private bool WidgetPreviewShown => _vm.IsPersonalizeView && _vm.LookTab == "bar";

        /// <summary>Otwiera stronę Wygląd na wybranym dziale.</summary>
        private void OpenLook(string tab)
        {
            _vm.LookTab = tab;
            _vm.ViewTab = "personalize";
        }

        private void SettingsElement_Loaded(object sender, RoutedEventArgs e)
        {
            switch ((sender as FrameworkElement)?.Name)
            {
                case "AutostartCheck": AutostartCheck = (CheckBox)sender; break;
                case "AutostartError": AutostartError = (TextBlock)sender; break;
                case "InfoText": InfoText = (TextBlock)sender; break;
                case "HistoryInfo": HistoryInfo = (TextBlock)sender; break;
            }
            if (_settingsPrepQueued) return;
            _settingsPrepQueued = true;
            Dispatcher.BeginInvoke(new Action(() => { _settingsPrepQueued = false; PrepareSettingsPage(); }),
                System.Windows.Threading.DispatcherPriority.Loaded);
        }

        /// <summary>Stan opcji, których nie ma w ustawieniach (autostart, informacje).</summary>
        private void PrepareSettingsPage()
        {
            // każda grupa powstaje dopiero po rozwinięciu - ustawiamy tylko to, co już jest
            if (AutostartCheck != null) AutostartCheck.IsChecked = Autostart.IsEnabled();
            if (AutostartError != null) Motion.SetShow(AutostartError, false);
            if (HistoryInfo != null) HistoryInfo.Text = HistoryRecorder.Folder;
            if (InfoText != null)
                InfoText.Text = $"Watted {typeof(App).Assembly.GetName().Version?.ToString(3)} · © 2026 Maciej Adamczyk (KYOTO) · " +
                            $"{Loc.T("InfoDriver")}: {Loc.T(SystemChecks.PawnIoInstalledCached ? "InfoInstalled" : "InfoMissing")} · " +
                            $"{Loc.T("InfoAdmin")}: {Loc.T(SystemChecks.IsAdministrator() ? "Yes" : "No")} · " +
                            $"{Loc.T("InfoSettings")}: %AppData%\\Watted";
        }

        private void AutostartCheck_Click(object sender, RoutedEventArgs e)
        {
            AutostartCheck ??= (CheckBox)sender;
            if (AutostartError == null) return;
            bool want = AutostartCheck.IsChecked == true;
            bool ok = want ? Autostart.Enable() : Autostart.Disable();
            if (!ok)
            {
                AutostartError.Text = Loc.T(want ? "AutostartErrOn" : "AutostartErrOff");
                Motion.SetShow(AutostartError, true);
            }
            else
            {
                Motion.SetShow(AutostartError, false);
            }
            AutostartCheck.IsChecked = Autostart.IsEnabled();
            _settings.StartWithWindows = AutostartCheck.IsChecked == true;
            _settings.Save();
        }

        // ------------------------------------------------------------- pasek zadań: kształt, zegar, widżet i ikona Start

        private bool _barQueued;

        /// <summary>Kilka ustawień zmienionych naraz (zapis strony) to jedna zmiana na pasku.</summary>
        private void SyncBarSoon()
        {
            if (_barQueued) return;
            _barQueued = true;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                _barQueued = false;
                if (_exiting) return;
                SyncBar();
                SyncShelf();
                if (_vm.IsPersonalizeView) UpdateShapePreview();
            }));
        }

        /// <summary>Przy tym wydaniu Watted i Windows Eksplorator zamykał się z błędem: pasek czeka, aż któreś się zmieni.</summary>
        private static string BarStamp => UpdateChecker.Current + "/" + Environment.OSVersion.Version.Build;

        private void SyncBar()
        {
            try
            {
                TrayFeed.Use(_settings.Tray, _settings.PingHost);
                var snap = _lastSnap is { Initializing: false } s ? s : null;
                if (!StartMenuHost.Supported)
                {
                    bool round = _settings.TbShape != "default";
                    if (round || _region != null) (_region ??= new TaskbarRegion()).Apply(round ? (_settings.TbRadius, _settings.TbMargin, _settings.TbAllMonitors) : null);
                    if (_settings.WidgetEnabled) ShowWidget(snap); else _widget?.Close();
                    return;
                }
                var look = _settings.BarBlocked == BarStamp ? new BarLook() : BarLook.From(_settings, ThemeManager.TaskbarIsLight());
                _dock = look.Kind == BarKind.Dock;
                if (look.IsWindows)
                {
                    _bar.Apply(null);
                    _pictures?.Use(look, snap);
                    SyncPanels();
                    return;
                }
                _board ??= new BarBoard();
                if (_pictures == null)
                {
                    _pictures = new BarPictures(_settings, _board);
                    _pictures.Clicked += OnBarClick;
                    _pictures.MenuRequested += () => Tray.OpenMenu();
                    _pictures.BarMoved += SyncPanels;
                }
                _pictures.Use(look, snap);
                _board.Drift(_oled.Now.X);
                SyncPanels();
                _bar.Apply(BarRules.Build(look, _board.Owner, _board.Share, _pictures.Window));
            }
            catch (Exception ex) { Log.Write("Taskbar", ex); }
        }

        private bool _dock;
        private WindowsPanels? _windowsPanels;

        /// <summary>Panele Windows otwierane z doku stoją nad nim, a nie w rogu ekranu.</summary>
        private void SyncPanels()
        {
            if (_dock && !_exiting && _bar.Current == TaskbarLink.State.On && _pictures?.BarRight is { } right)
            {
                if (_windowsPanels == null) _windowsPanels = new WindowsPanels(right); else _windowsPanels.Right = right;
                return;
            }
            _windowsPanels?.Dispose();
            _windowsPanels = null;
        }

        private void OnBarState(TaskbarLink.State state)
        {
            SyncPanels();
            if (state == TaskbarLink.State.Crashed && _settings.BarBlocked != BarStamp)
            {
                _settings.BarBlocked = BarStamp;
                _settings.Save();
            }
            ShowBarNotice();
        }

        private void ShowBarNotice()
        {
            if (_vm.Personalize == null) return;
            _vm.Personalize.ShapeNotice = StartMenuHost.Supported && _settings.BarBlocked == BarStamp ? Loc.T("PzBarCrashed") : _bar.Current == TaskbarLink.State.Failed ? Loc.T("PzBarFailed") : "";
        }

        private void RetryBar_Click(object sender, RoutedEventArgs e)
        {
            _settings.BarBlocked = "";
            _settings.Save();
            _bar.Retry();
            ShowBarNotice();
            SyncBar();
        }

        private void OnBarClick(string what)
        {
            switch (what)
            {
                case "clock": if (!ShowDockPanel("calendar")) SystemControls.OpenCalendar(); break;
                case "quick": if (!ShowDockPanel("quick")) SystemControls.OpenQuickSettings(); break;
                case "bell": SystemControls.OpenCalendar(); break;
                default: ShowFromTray(); break;
            }
        }

        private void ShowWidget(Snapshot? snap)
        {
            if (_widget == null)
            {
                var w = _widget = new TaskbarWidget(_settings);
                w.OpenRequested += ShowFromTray;
                w.MenuRequested += () => Tray.OpenMenu();
                w.Closed += (_, _) => { if (ReferenceEquals(_widget, w)) _widget = null; };
                w.Rebuild();
                w.Show();
            }
            if (snap != null) _widget.Update(snap); else _widget.Rebuild();
        }

        // ------------------------------------------------------------- panele nad paskiem (kalendarz, szybkie ustawienia)

        private DockFlyout? _dockPanel;
        private string? _dockPanelKind;

        /// <summary>Kliknięcie zegara albo ikon systemu: panel Watted nad paskiem (drugie kliknięcie zamyka). false - mają się otwierać panele Windows.</summary>
        private bool ShowDockPanel(string kind)
        {
            if (!_settings.Tray.Panels) return false;
            try
            {
                var open = _dockPanel;
                if (open is { IsOpen: true })
                {
                    bool same = _dockPanelKind == kind;
                    open.SafeClose();
                    if (same) return true;
                }
                // ten sam klik, który przed chwilą zamknął panel (utrata fokusu) - nie otwieramy od nowa
                else if (open != null && _dockPanelKind == kind && DateTime.UtcNow - open.ClosedAt < TimeSpan.FromMilliseconds(350))
                    return true;

                DockFlyout panel = kind == "calendar"
                    ? new DockCalendarPanel(() => { ShowFromTray(); OpenLook("tray"); })
                    : new DockQuickPanel(_lastSnap is { Initializing: false } s ? s : null);
                panel.Anchor = () => _pictures?.TrayOnScreen;
                _dockPanel = panel;
                _dockPanelKind = kind;
                bool start = SystemControls.IsStartOpen();
                panel.Show();
                if (start) panel.ReplaceStart();
                return true;
            }
            catch (Exception ex)
            {
                Log.Write("Dock panel", ex);
                return false;
            }
        }

        // ------------------------------------------------------------- nakładka na ekranie

        // ------------------------------------------------------------- widżety na pulpicie i pasek głośności

        private readonly OledCare _oled;
        private readonly OledClock _clock = new();

        /// <summary>Ochrona OLED: wszystko, co stoi na ekranie cały czas, staje o parę punktów dalej.</summary>
        private void OnOledMoved()
        {
            var by = _oled.Now;
            _desk?.Shift(by);
            _overlay?.Shift(by);
            _board?.Drift(by.X);
            SyncShelf();
        }

        private ShelfLink? _shelf;

        /// <summary>Półka na pliki: działa i wygląda tak jak w ustawieniach.</summary>
        /// <summary>Program z półką i widżetami z plikami: działa, gdy choć jedno z nich jest włączone.</summary>
        private void SyncShelf()
        {
            var boards = DeskBoards.Wanted(_settings);
            bool on = _settings.ShelfEnabled || boards.Count > 0;
            if (_exiting || _shelf == null && !on) return;
            if (boards.Count == 0) _settingsVm.FilesFailed = false;
            if (_shelf == null)
            {
                _shelf = new ShelfLink();
                _shelf.Changed += ok => Dispatcher.BeginInvoke(new Action(() =>
                {
                    _settingsVm.FilesFailed = !ok && DeskBoards.Wanted(_settings).Count > 0;
                    if (ok) return;
                    _settingsVm.ShelfFailed = _settings.ShelfEnabled;
                    _settingsVm.ShelfEnabled = false;
                }));
                ThemeManager.Changed += SyncShelf;
                Loc.Changed += SyncShelf;
            }
            string Color(string key, double opacity = 1)
            {
                if ((TryFindResource(key) as System.Windows.Media.SolidColorBrush)?.Color is not { } c) return "";
                c.A = (byte)Math.Round(c.A * opacity);
                return c.ToString();
            }
            string Number(double v) => v.ToString(System.Globalization.CultureInfo.InvariantCulture);
            bool shaped = _settings.TbShape is "dock" or "pill" or "floating";
            var lines = new List<(string, string)>
            {
                ("slide", _settings.ShelfEnabled ? "1" : "0"),
                ("back", Color("PopupBrush")), ("border", Color("CardBorderBrush")), ("text", Color("TextBrush")), ("muted", Color("MutedBrush")), ("accent", Color("AccentBrush")),
                ("on", Color("OnAccentBrush")), ("hover", Color("ButtonHoverBrush")), ("motion", _settings.UiAnimations ? "1" : "0"),
                ("gap", Number(shaped ? _settings.TbMargin : 0)), ("shift", Number(_oled.Now.X)),
                ("drop", Loc.T("ShDrop")), ("put", Loc.T("ShPut")), ("all", Loc.T("ShAll")), ("clear", Loc.T("ShClear")),
                ("boards", "1"),
            };
            if (_desk != null && boards.Count > 0)
            {
                // tło całkiem przezroczyste przepuszczałoby kliknięcia
                lines.AddRange(new[]
                {
                    ("deskback", Color("BgBrush", Math.Clamp(_settings.DeskOpacity / 100.0, 0.02, 1))), ("deskborder", Color("CardBorderBrush", Math.Clamp(_settings.DeskOpacity / 100.0, 0.02, 1))),
                    ("deskscale", Number(_settings.DeskScale / 100.0)), ("locked", _settings.DeskLocked ? "1" : "0"),
                    ("pin", Loc.T("DkPin")), ("shelfempty", Loc.T("DkShelfEmpty")), ("pinsempty", Loc.T("DkPinsEmpty")), ("folderempty", Loc.T("DkFolderEmpty")), ("foldergone", Loc.T("DkFolderGone")),
                });
                lines.AddRange(_desk.Files.Lines());
            }
            _shelf.Apply(on, ShelfLink.Text(lines));
        }

        private void ShelfTry_Click(object sender, RoutedEventArgs e) => _shelf?.Show();

        private void OledTry_Click(object sender, RoutedEventArgs e) => _clock.Open();
        private void FolderAdd_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new Microsoft.Win32.OpenFolderDialog { Title = Loc.T("DkFolderPick"), Multiselect = true };
            if (dlg.ShowDialog(this) == true) foreach (string f in dlg.FolderNames) _settingsVm.AddFolder(f);
        }
        private void FolderDownloads_Click(object sender, RoutedEventArgs e) => _settingsVm.AddFolder(DeskPins.Downloads);
        private void PhotoPick_Click(object sender, RoutedEventArgs e) { if (PhotoView.PickFile() is { } file) _settingsVm.PhotoFile = file; }

        private DesktopWidgets? _desk;
        private VolumeFlyout? _flyout;
        private VolumeFlyout Flyout => _flyout ??= new VolumeFlyout(_settings);
        private OsdGuard? _osd;

        /// <summary>Pasek jasności: pilnuje paska Windows tylko przy włączonym własnym.</summary>
        private void SyncOsd(IntPtr hwnd, bool on)
        {
            if (on == (_osd != null)) return;
            _osd?.Dispose();
            _osd = null;
            if (!on) return;
            _osd = new OsdGuard(hwnd);
            _osd.BrightnessKey += v => Flyout.PopupBrightness(v);
            _osd.VolumeShown += () => Flyout.Popup();
        }

        private void SyncDesk()
        {
            if (!_settings.DeskEnabled)
            {
                _desk?.Dispose();
                _desk = null;
                return;
            }
            if (_desk == null)
            {
                _desk = new DesktopWidgets(_settings) { HasBattery = _settingsVm.HasLaptopBattery };
                _desk.SettingsRequested += () =>
                {
                    OpenLook("desk");
                    ShowFromTray();
                };
                _desk.HideRequested += _settingsVm.HideDesk;
                _desk.LockToggled += () => _settingsVm.DeskLocked = !_settingsVm.DeskLocked;
                _desk.ContentChanged += _settingsVm.RaisePhoto;
                _desk.Files.Changed += SyncShelf;
                _desk.Files.Command += t => _shelf?.Tell(t);
                _desk.Shift(_oled.Now);
                if (_lastSnap is { Initializing: false }) _desk.Update(_lastSnap);
            }
            _desk.Sync();
        }

        /// <summary>Koniec ekranu wyboru stylu: okno pod spodem płynnie się odsłania.</summary>
        private void WelcomeDone_Click(object sender, RoutedEventArgs e)
        {
            void Done()
            {
                _settingsVm.FinishWelcome();
                Welcome.BeginAnimation(OpacityProperty, null);
            }
            if (!Anim.Enabled) { Done(); return; }
            var fade = new System.Windows.Media.Animation.DoubleAnimation(0, TimeSpan.FromMilliseconds(260)) { EasingFunction = Motion.Out };
            fade.Completed += (_, _) => Done();
            Welcome.BeginAnimation(OpacityProperty, fade);
        }

        private void DeskReset_Click(object sender, RoutedEventArgs e) => _desk?.ResetPositions();
        private void FlyoutTry_Click(object sender, RoutedEventArgs e) => Flyout.Replay();
        private void WeatherQuery_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key != System.Windows.Input.Key.Enter) return;
            _settingsVm.Weather.SearchCommand.Execute(null);
            e.Handled = true;
        }

        private void ShowOverlay()
        {
            if (_overlay != null) return;
            var o = new OverlayWindow(_settings);
            o.OpenRequested += ShowFromTray;
            o.HideRequested += () => _settingsVm.OverlayEnabled = false;
            o.LockChanged += () => _settingsVm.RaiseOverlayLocked();
            o.Closed += (_, _) => { if (ReferenceEquals(_overlay, o)) _overlay = null; };
            _overlay = o;
            o.FpsSource = () => _fps is { IsRunning: true } f ? f.Foreground() : (null, "");
            o.Show();
            o.Shift(_oled.Now);
            if (_lastSnap != null && !_lastSnap.Initializing) o.Update(_lastSnap);
            UpdateFpsMonitor();
        }

        private void CloseOverlay()
        {
            var o = _overlay;
            _overlay = null;
            o?.Close();
            UpdateFpsMonitor();
        }

        /// <summary>Licznik klatek działa tylko przy widocznej nakładce z włączonym FPS.</summary>
        private void UpdateFpsMonitor()
        {
            bool want = _overlay != null && _settings.OverlayFps && !_exiting;
            if (want)
            {
                _fps ??= new FpsMonitor();
                if (!_fps.IsRunning && !_fps.Start()) _vm.AddEvent(Loc.T("EvFpsFailed"));
                _overlay?.StartFps();
            }
            else
            {
                _overlay?.StopFps();
                if (_fps != null)
                {
                    var f = _fps;
                    _fps = null;
                    // przy zamykaniu programu od razu - sesja ETW nie może zostać w systemie
                    if (_exiting) f.Stop();
                    else System.Threading.Tasks.Task.Run(f.Stop);
                }
            }
        }

        private void OverlayResetPos_Click(object sender, RoutedEventArgs e)
        {
            _settings.OverlayX = _settings.OverlayY = null;
            _settings.Save();
            if (_overlay != null)
            {
                CloseOverlay();
                ShowOverlay();
            }
        }

        // ------------------------------------------------------------- skróty globalne

        private const int HotkeyShow = 0x5701, HotkeyOverlay = 0x5702, HotkeyProfile = 0x5703, HotkeyVolUp = 0x5704, HotkeyVolDown = 0x5705, HotkeyVolMute = 0x5706;
        private const uint ModAlt = 0x1, ModControl = 0x2, ModNoRepeat = 0x4000;

        [DllImport("user32.dll", SetLastError = true)] private static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint vk);
        [DllImport("user32.dll", SetLastError = true)] private static extern bool UnregisterHotKey(IntPtr hwnd, int id);

        /// <summary>Ctrl+Alt+W – pokaż/schowaj okno, Ctrl+Alt+O – nakładka, Ctrl+Alt+P – następny tryb mocy.</summary>
        private void RegisterHotkeys()
        {
            try
            {
                var hwnd = new WindowInteropHelper(this).EnsureHandle();
                if (_hwndSource == null)
                {
                    _hwndSource = HwndSource.FromHwnd(hwnd);
                    _hwndSource?.AddHook(HotkeyHook);
                    ScreenState.Changed += OnScreenChanged;
                    ScreenState.Attach(hwnd);
                }
                UnregisterHotkeys();
                // klawisze głośności: Windows oddaje je programowi, który je zarejestruje, i nie pokazuje wtedy swojego paska
                _settingsVm.FlyoutStatus = "";
                SyncOsd(hwnd, _settings.FlyoutEnabled);
                if (_settings.FlyoutEnabled)
                {
                    bool ok = RegisterHotKey(hwnd, HotkeyVolUp, 0, 0xAF);
                    ok &= RegisterHotKey(hwnd, HotkeyVolDown, 0, 0xAE);
                    ok &= RegisterHotKey(hwnd, HotkeyVolMute, ModNoRepeat, 0xAD);
                    if (!ok)
                    {
                        Log.Write("Volume keys busy");
                        foreach (int id in new[] { HotkeyVolUp, HotkeyVolDown, HotkeyVolMute }) UnregisterHotKey(hwnd, id);
                        _settingsVm.FlyoutStatus = Loc.T("FlBusy");
                    }
                }
                if (!_settings.HotkeysEnabled) { _settingsVm.HotkeyStatus = ""; return; }

                var busy = new System.Collections.Generic.List<string>();
                if (!RegisterHotKey(hwnd, HotkeyShow, ModControl | ModAlt | ModNoRepeat, 0x57)) busy.Add("Ctrl+Alt+W");
                if (!RegisterHotKey(hwnd, HotkeyOverlay, ModControl | ModAlt | ModNoRepeat, 0x4F)) busy.Add("Ctrl+Alt+O");
                if (!RegisterHotKey(hwnd, HotkeyProfile, ModControl | ModAlt | ModNoRepeat, 0x50)) busy.Add("Ctrl+Alt+P");
                _settingsVm.HotkeyStatus = busy.Count == 0 ? "" : Loc.F("HkBusy", string.Join(", ", busy));
                if (busy.Count > 0) Log.Write("Hotkeys busy: " + string.Join(", ", busy));
            }
            catch (Exception ex) { Log.Write("Hotkeys", ex); }
        }

        private void UnregisterHotkeys()
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;
            UnregisterHotKey(hwnd, HotkeyShow);
            UnregisterHotKey(hwnd, HotkeyOverlay);
            UnregisterHotKey(hwnd, HotkeyProfile);
            foreach (int id in new[] { HotkeyVolUp, HotkeyVolDown, HotkeyVolMute }) UnregisterHotKey(hwnd, id);
        }

        private IntPtr HotkeyHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            _osd?.OnMessage(msg, wParam, lParam);
            ScreenState.OnMessage(msg, wParam, lParam);
            if (msg != 0x0312) return IntPtr.Zero; // WM_HOTKEY
            handled = true;
            try
            {
                switch (wParam.ToInt32())
                {
                    case HotkeyShow:
                        ToggleWindow();
                        break;
                    case HotkeyVolUp: Flyout.Step(2); break;
                    case HotkeyVolDown: Flyout.Step(-2); break;
                    case HotkeyVolMute: Flyout.Step(0); break;
                    case HotkeyOverlay:
                        _settingsVm.OverlayEnabled = !_settingsVm.OverlayEnabled;
                        break;
                    case HotkeyProfile:
                        var name = _power.NextProfile();
                        if (name != null) NotificationPopup.Notify("Watted", Loc.F("HkProfile", name), ShowFromTray);
                        break;
                }
            }
            catch (Exception ex) { Log.Write("Hotkey", ex); }
            return IntPtr.Zero;
        }

        /// <summary>Skrót Ctrl+Alt+W: okno na wierzchu → schowaj, inaczej pokaż.</summary>
        private void ToggleWindow()
        {
            if (IsShowing && IsActive)
            {
                bool tray = _settings.MinimizeToTray || _settings.CloseToTray || _settings.WidgetEnabled || _settings.TrayAlwaysVisible;
                if (tray)
                {
                    Hide();
                    Tray.Visible = true;
                }
                else WindowState = WindowState.Minimized;
            }
            else ShowFromTray();
        }

        private void RunQuickAction(string action)
        {
            switch (action)
            {
                case "screenoff": ScreenOffSoon(); break;
                case "lock": QuickActions.Lock(); break;
                case "sleep": DoSleep(false); break;
                case "hibernate": DoSleep(true); break;
            }
        }

        // ------------------------------------------------------------- historia

        private void HistPrev_Click(object sender, RoutedEventArgs e) => _vm.History.Previous();
        private void HistNext_Click(object sender, RoutedEventArgs e) => _vm.History.Next();
        private void HistToday_Click(object sender, RoutedEventArgs e) => _vm.History.Today();

        private void HistExport_Click(object sender, RoutedEventArgs e)
        {
            _history.Flush();
            var (from, to) = _vm.History.Range();
            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                FileName = from == to ? $"Watted-{from:yyyy-MM-dd}.csv" : $"Watted-{from:yyyy-MM-dd}_{to:yyyy-MM-dd}.csv",
                Filter = "CSV (*.csv)|*.csv",
                DefaultExt = ".csv",
            };
            if (dlg.ShowDialog(this) != true) return;
            try
            {
                HistoryRecorder.Export(dlg.FileName, from, to);
                MessageBox.Show(this, Loc.F("HistExported", dlg.FileName), "Watted", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                Log.Write("Export", ex);
                MessageBox.Show(this, ex.Message, "Watted", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void HistOpenFolder_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                System.IO.Directory.CreateDirectory(HistoryRecorder.Folder);
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{HistoryRecorder.Folder}\"") { UseShellExecute = true });
            }
            catch (Exception ex) { Log.Write("Open folder", ex); }
        }

        private void PowerOpenWindows_Click(object sender, RoutedEventArgs e)
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("control.exe", "powercfg.cpl") { UseShellExecute = true }); }
            catch (Exception ex) { Log.Write("Open power options", ex); }
        }

        private void NotifyTest_Click(object sender, RoutedEventArgs e)
            => ShowNotification(new Notification("Watted", Loc.T("NtTestText")));

        private void HistDelete_Click(object sender, RoutedEventArgs e)
        {
            if (MessageBox.Show(this, Loc.T("HistDeleteConfirm"), "Watted", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                return;
            HistoryRecorder.DeleteAll();
            if (HistoryInfo != null) HistoryInfo.Text = Loc.T("HistDeleted");
            if (_vm.IsHistoryView) _vm.History.Refresh();
        }


        // ------------------------------------------------------------- zdarzenia systemu

        private void OnPowerModeChanged(object? sender, Microsoft.Win32.PowerModeChangedEventArgs e)
        {
            string? key = e.Mode switch
            {
                Microsoft.Win32.PowerModes.Suspend => "EvSuspend",
                Microsoft.Win32.PowerModes.Resume => "EvResume",
                _ => null,
            };
            if (key == null) return;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                _vm.AddEvent(Loc.T(key));
                if (e.Mode == Microsoft.Win32.PowerModes.Suspend) { try { _history.Flush(); } catch { } }
                else _monitor?.Resumed();
            }));
        }

        // ------------------------------------------------------------- podsumowanie dnia

        /// <summary>Raz dziennie (przy pierwszej okazji po północy): wczorajsze zużycie i koszt.</summary>
        private void CheckDailySummary()
        {
            if (!_settings.NotifyEnabled || !_settings.NotifyDailySummary || !_settings.HistoryEnabled) return;
            var yesterday = DateTime.Today.AddDays(-1);
            string key = yesterday.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
            if (_settings.LastSummaryDay == key) return;
            _settings.LastSummaryDay = key;
            _settings.Save();

            var sum = HistoryRecorder.Summarize(yesterday, HistoryRecorder.LoadDay(yesterday));
            if (sum.Minutes < 10) return;
            var c = Loc.Culture;
            string hours = sum.Minutes >= 60 ? $"{sum.Minutes / 60} h {sum.Minutes % 60:00} min" : $"{sum.Minutes} min";
            string energy = sum.EnergyWh >= 1000 ? (sum.EnergyWh / 1000).ToString("0.00", c) + " kWh" : sum.EnergyWh.ToString("0", c) + " Wh";
            ShowNotification(new Notification(Loc.T("NtDayTitle"), Loc.F("NtDayText",
                energy,
                hours,
                sum.AvgW is { } avg ? avg.ToString("0", c) : "—")));
        }

        // ------------------------------------------------------------- aktualizacje

        private async void CheckForUpdates(bool manual)
        {
            if (_updateBusy || (!manual && !_settings.UpdateCheck)) return;
            _updateBusy = true;
            try
            {
                if (manual) _settingsVm.UpdateStatus = Loc.T("UpChecking");
                var info = await UpdateChecker.CheckAsync();
                if (info == null)
                {
                    if (manual) _settingsVm.UpdateStatus = Loc.T("UpFailed");
                    return;
                }
                if (!UpdateChecker.IsNewer(info.Version))
                {
                    _settingsVm.UpdateStatus = Loc.F("UpLatest", UpdateChecker.Current.ToString(3));
                    _vm.UpdateAvailable = false;
                    return;
                }

                _vm.UpdateTag = info.Tag;
                _vm.UpdateUrl = info.Url;
                _updateInfo = info;
                // wersja portable: tylko strona wydania (instalator zrobiłby drugą kopię w Program Files)
                _vm.UpdateCanInstall = info.SetupUrl != null && UpdateInstaller.IsInstalledCopy();
                _vm.UpdateText = Loc.F("UpBanner", info.Version.ToString(3), UpdateChecker.Current.ToString(3));
                _settingsVm.UpdateStatus = Loc.F("UpAvailable", info.Version.ToString(3));
                if (!manual && string.Equals(_settings.UpdateSkip, info.Tag, StringComparison.OrdinalIgnoreCase)) return;
                _vm.UpdateAvailable = true;
                if (!_updateNotified)
                {
                    _updateNotified = true;
                    if (_settings.NotifyEnabled && _settings.NotifyUpdate)
                        ShowNotification(new Notification(Loc.T("NtUpdateTitle"), Loc.F("NtUpdateText", info.Version.ToString(3))));
                    else
                        _vm.AddEvent(Loc.F("UpAvailable", info.Version.ToString(3)));
                }
            }
            catch (Exception ex) { Log.Write("Update", ex); }
            finally { _updateBusy = false; }
        }

        private void UpdateCheckNow_Click(object sender, RoutedEventArgs e) => CheckForUpdates(manual: true);

        private UpdateInfo? _updateInfo;
        private System.Threading.CancellationTokenSource? _updateCts;

        /// <summary>Pobranie instalatora, zamknięcie Watted i cicha instalacja (moduły zostają te same).</summary>
        private async void UpdateInstall_Click(object sender, RoutedEventArgs e)
        {
            if (_updateInfo is not { SetupUrl: not null } info || _vm.UpdateBusy) return;
            string size = info.SetupSize > 0 ? $" ({info.SetupSize / 1048576.0:0} MB)" : "";
            if (MessageBox.Show(this, Loc.F("UpInstallAsk", info.Version.ToString(3), size), "Watted",
                    MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            foreach (var mod in ModuleManager.LoadedModules())
            {
                if (!mod.IsBusy) continue;
                if (MessageBox.Show(this, Loc.T("UpBusyAsk"), "Watted", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
                break;
            }
            _vm.UpdateBusy = true;
            _updateCts = new System.Threading.CancellationTokenSource();
            try
            {
                _vm.UpdateProgress = Loc.T("UpDownloading");
                _settingsVm.UpdateStatus = _vm.UpdateProgress;
                var progress = new Progress<double>(p =>
                {
                    _vm.UpdateProgress = Loc.F("UpDownloadingPct", Math.Round(p * 100));
                    _settingsVm.UpdateStatus = _vm.UpdateProgress;
                });
                string path = await UpdateInstaller.DownloadAsync(info, progress, _updateCts.Token);
                _vm.UpdateProgress = Loc.T("UpStarting");
                _settingsVm.UpdateStatus = _vm.UpdateProgress;
                if (!UpdateInstaller.RunAfterExit(path)) throw new UpdateInstaller.UpdateException("UpDownloadFailed");
                _vm.AddEvent(Loc.F("UpInstalling", info.Version.ToString(3)));
                ExitApp();
            }
            catch (UpdateInstaller.UpdateException ex)
            {
                Log.Write($"Update install: {ex.Key} {ex.Message}");
                _settingsVm.UpdateStatus = Loc.T(ex.Key);
                _vm.UpdateBusy = false;
                MessageBox.Show(this, Loc.T(ex.Key), "Watted", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            catch (OperationCanceledException) { _vm.UpdateBusy = false; }
            catch (Exception ex)
            {
                Log.Write("Update install", ex);
                _vm.UpdateBusy = false;
                MessageBox.Show(this, ex.Message, "Watted", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void UpdateDownload_Click(object sender, RoutedEventArgs e)
            => OpenUrl(string.IsNullOrEmpty(_vm.UpdateUrl) ? UpdateChecker.ReleasesPage : _vm.UpdateUrl);

        private void UpdateSkip_Click(object sender, RoutedEventArgs e)
        {
            _settings.UpdateSkip = _vm.UpdateTag;
            _settings.Save();
            _vm.UpdateAvailable = false;
        }

        private void UpdateHide_Click(object sender, RoutedEventArgs e) => _vm.UpdateAvailable = false;

        private static void OpenUrl(string url)
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); }
            catch (Exception ex) { Log.Write("Open url", ex); }
        }

        private void OpenGitHub_Click(object sender, RoutedEventArgs e) => OpenUrl("https://github.com/KYOT8/Watted");

        // ------------------------------------------------------------- kopia ustawień i diagnostyka

        /// <summary>Ustawienia zależne od tego komputera - nie przenosimy ich przy imporcie ani nie zerujemy.</summary>
        private static readonly string[] MachineSettings =
        {
            nameof(AppSettings.PowerLimitBaseAc), nameof(AppSettings.PowerLimitBaseDc), nameof(AppSettings.CreatedPlans),
            nameof(AppSettings.CpuPeakW), nameof(AppSettings.StartWithWindows), nameof(AppSettings.SettingsVersion),
        };

        private void CopySettingsFrom(AppSettings src)
        {
            foreach (var p in typeof(AppSettings).GetProperties())
            {
                if (!p.CanRead || !p.CanWrite || MachineSettings.Contains(p.Name)) continue;
                p.SetValue(_settings, p.GetValue(src));
            }
            _settings.Normalize();
            _settings.Save();
        }

        private void SettingsExport_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                FileName = "Watted-settings.json",
                Filter = "JSON (*.json)|*.json",
                DefaultExt = ".json",
            };
            if (dlg.ShowDialog(this) != true) return;
            try
            {
                System.IO.File.WriteAllText(dlg.FileName, System.Text.Json.JsonSerializer.Serialize(_settings,
                    new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
                MessageBox.Show(this, Loc.F("BkExported", dlg.FileName), "Watted", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                Log.Write("Settings export", ex);
                MessageBox.Show(this, ex.Message, "Watted", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void SettingsImport_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "JSON (*.json)|*.json" };
            if (dlg.ShowDialog(this) != true) return;
            AppSettings? imported;
            try
            {
                imported = System.Text.Json.JsonSerializer.Deserialize<AppSettings>(System.IO.File.ReadAllText(dlg.FileName));
            }
            catch (Exception ex)
            {
                Log.Write("Settings import", ex);
                imported = null;
            }
            if (imported == null)
            {
                MessageBox.Show(this, Loc.T("BkBadFile"), "Watted", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (MessageBox.Show(this, Loc.T("BkImportAsk"), "Watted", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            imported.Normalize();
            ApplyAndRestart(imported);
        }

        private void SettingsReset_Click(object sender, RoutedEventArgs e)
        {
            if (MessageBox.Show(this, Loc.T("BkResetAsk"), "Watted", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
            var fresh = new AppSettings();
            fresh.Normalize();
            ApplyAndRestart(fresh);
        }

        /// <summary>Nowe ustawienia + ponowne uruchomienie (najpewniejszy sposób, żeby wszystko je przejęło).</summary>
        private void ApplyAndRestart(AppSettings src)
        {
            try { if (_power.LimitActive) _power.RestoreBase(); } catch (Exception ex) { Log.Write("Power limit restore", ex); }
            CopySettingsFrom(src);
            try
            {
                var exe = Environment.ProcessPath;
                if (exe != null)
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe, "--restart-wait=" + Environment.ProcessId) { UseShellExecute = false });
            }
            catch (Exception ex) { Log.Write("Restart", ex); }
            ExitApp();
        }

        private void OpenAppFolder_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                System.IO.Directory.CreateDirectory(Log.Folder);
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{Log.Folder}\"") { UseShellExecute = true });
            }
            catch (Exception ex) { Log.Write("Open folder", ex); }
        }

        /// <summary>Informacje do zgłoszenia błędu (po angielsku, bez danych osobowych).</summary>
        private void CopyDiagnostics_Click(object sender, RoutedEventArgs e)
        {
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            var sb = new System.Text.StringBuilder();
            var spec = _vm.Specs.Data;
            sb.AppendLine($"Watted {UpdateChecker.Current.ToString(3)}");
            if (spec != null)
            {
                sb.AppendLine($"PC: {spec.ComputerName}");
                sb.AppendLine($"OS: {spec.OsName} ({spec.OsVersion})");
                sb.AppendLine($"CPU: {spec.CpuName} | {spec.CpuCores} cores / {spec.CpuThreads} threads");
                sb.AppendLine($"RAM: {spec.RamTotalText} {spec.RamType} {spec.RamSpeedText}");
                foreach (var g in spec.Gpus) sb.AppendLine($"GPU: {g.Name} | {g.MemoryText} | driver {g.Driver}");
            }
            if (_lastSnap is { Initializing: false } snap)
            {
                foreach (var c in snap.Components)
                    sb.AppendLine($"{c.Kind}{(c.IsIntegratedGpu ? " (integrated)" : "")}: {c.Name} | power {(c.Watts.HasValue ? c.Watts.Value.ToString("0.0", inv) + " W" : "n/a")}" +
                                  $" | temp {(c.TemperatureC.HasValue ? c.TemperatureC.Value.ToString("0", inv) + " C" : "n/a")}" +
                                  $" | load {(c.LoadPercent.HasValue ? c.LoadPercent.Value.ToString("0", inv) + " %" : "n/a")}");
                sb.AppendLine($"Total: {(snap.TotalWatts.HasValue ? snap.TotalWatts.Value.ToString("0.0", inv) + " W" : "n/a")} ({(snap.OnBattery ? "battery" : "sum")})");
                if (snap.Battery is { } b)
                    sb.AppendLine($"Battery: {b.Name} | health {(b.HealthPercent.HasValue ? b.HealthPercent.Value.ToString("0", inv) + " %" : "n/a")} | cycles {b.CycleCount?.ToString(inv) ?? "n/a"} | AC {b.OnAcPower}");
                else sb.AppendLine("Battery: none");
                sb.AppendLine($"Bluetooth devices with battery: {snap.Peripherals.Count}");
                if (snap.HardwareError != null) sb.AppendLine($"Sensor error: {snap.HardwareError}");
            }
            sb.AppendLine($"PawnIO: {(SystemChecks.PawnIoInstalledCached ? "installed" : "missing")} | Admin: {SystemChecks.IsAdministrator()}");
            sb.AppendLine($"Language: {Loc.Lang} | Expert: {_settings.ExpertMode} | Refresh: {_settings.RefreshSeconds} s | History: {_settings.HistoryEnabled}");
            sb.AppendLine($"Widget: {_settings.WidgetEnabled} | Overlay: {_settings.OverlayEnabled} | Power limit: {_power.LimitActive} | Rules: {_settings.Rules.Count}");
            sb.AppendLine();
            sb.AppendLine($"Taskbar shape: {_settings.TbShape} r={_settings.TbRadius} m={_settings.TbMargin} tray={_settings.TbTray} autohide={WinTweaks.GetAutoHide()} build={Environment.OSVersion.Version.Build}");
            sb.AppendLine($"Taskbar changes: {_bar.Current}{(_settings.BarBlocked.Length > 0 ? ", blocked " + _settings.BarBlocked : "")}");
            foreach (var line in _bar.Report.Split('\n').TakeWhile(l => l.Contains('\t'))) sb.AppendLine("  " + line);
            sb.AppendLine();
            sb.AppendLine("Sensors:");
            sb.Append(_monitor?.DescribeSensors() ?? "");
            sb.AppendLine();
            sb.AppendLine("Log (last lines):");
            foreach (var line in Log.Tail(40)) sb.AppendLine(line);

            for (int i = 0; i < 3; i++)
            {
                try
                {
                    Clipboard.SetText(sb.ToString());
                    MessageBox.Show(this, Loc.T("DgCopied"), "Watted", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }
                catch (System.Runtime.InteropServices.COMException) { System.Threading.Thread.Sleep(100); }
                catch (Exception ex) { Log.Write("Clipboard", ex); break; }
            }
            MessageBox.Show(this, Loc.T("DgCopyFailed"), "Watted", MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        // ------------------------------------------------------------- reguły aplikacji

        /// <summary>Co 5 s: nazwy uruchomionych programów (w tle) → reguły w zakładce Tryby mocy.</summary>
        private async void CheckRules()
        {
            if (_rulesBusy || _exiting || !_power.RulesNeeded) return;
            _rulesBusy = true;
            try
            {
                var names = await System.Threading.Tasks.Task.Run(() =>
                {
                    var set = new System.Collections.Generic.HashSet<string>();
                    foreach (var p in System.Diagnostics.Process.GetProcesses())
                    {
                        try { set.Add(p.ProcessName.ToLowerInvariant()); }
                        catch { }
                        finally { p.Dispose(); }
                    }
                    return set;
                });
                if (!_exiting) _power.CheckRules(names);
            }
            catch (Exception ex) { Log.Write("Rules", ex); }
            finally { _rulesBusy = false; }
        }

        // ------------------------------------------------------------- szybkie akcje

        private void QuickScreenOff_Click(object sender, RoutedEventArgs e) => ScreenOffSoon();

        /// <summary>Chwila opóźnienia - inaczej puszczenie przycisku myszy od razu budzi ekran.</summary>
        private void ScreenOffSoon()
        {
            var hwnd = new WindowInteropHelper(this).EnsureHandle();
            var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
            t.Tick += (_, _) => { t.Stop(); QuickActions.ScreenOff(hwnd); };
            t.Start();
        }

        private void QuickLock_Click(object sender, RoutedEventArgs e) => QuickActions.Lock();

        private void QuickSleep_Click(object sender, RoutedEventArgs e) => DoSleep(false);
        private void QuickHibernate_Click(object sender, RoutedEventArgs e) => DoSleep(true);

        private void DoSleep(bool hibernate)
        {
            _history.Flush();
            bool ok = hibernate ? QuickActions.Hibernate() : QuickActions.Sleep();
            if (ok) return;
            if (IsVisible) MessageBox.Show(this, Loc.T("QaFailed"), "Watted", MessageBoxButton.OK, MessageBoxImage.Warning);
            else MessageBox.Show(Loc.T("QaFailed"), "Watted", MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        // ------------------------------------------------------------- wygląd okna (3.0)

        /// <summary>Mica / Akryl tylko w Windows 11 22H2+ i gdy użytkownik ich chce.</summary>
        private bool BackdropWanted => _settings.Backdrop != "solid" && Environment.OSVersion.Version.Build >= 22621;

        private void ApplyBackdrop()
        {
            try
            {
                var hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd == IntPtr.Zero) return;
                var src = HwndSource.FromHwnd(hwnd);
                bool on = BackdropWanted;
                if (src?.CompositionTarget != null)
                    src.CompositionTarget.BackgroundColor = on
                        ? System.Windows.Media.Colors.Transparent
                        : (Application.Current.Resources["BgBrush"] as System.Windows.Media.SolidColorBrush)?.Color ?? System.Windows.Media.Colors.Black;
                var margins = on ? new MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 } : new MARGINS();
                DwmExtendFrameIntoClientArea(hwnd, ref margins);
                // 38 = DWMWA_SYSTEMBACKDROP_TYPE: 1 brak, 2 Mica, 3 Akryl, 4 Mica Alt
                int type = !on ? 1 : _settings.Backdrop switch { "acrylic" => 3, "tabbed" => 4, _ => 2 };
                DwmSetWindowAttribute(hwnd, 38, ref type, sizeof(int));
            }
            catch (Exception ex) { Log.Write("Backdrop", ex); }
        }

        private void ApplyScale()
        {
            double s = _settings.UiScale / 100.0;
            RootGrid.LayoutTransform = Math.Abs(s - 1) < 0.001 ? null : new System.Windows.Media.ScaleTransform(s, s);
        }

        /// <summary>Kolejność stron w menu - strona niżej wjeżdża od dołu, wyżej od góry.</summary>
        private static int PageOrder(string tab) => tab switch
        {
            "home" => 0, "history" => 1, "power" => 2, "personalize" => 3, "tests" => 4, "tools" => 5, _ => 6,
        };

        private void AnimatePage(string from, string to)
        {
            if (!_settings.UiAnimations || !IsShowing || from == to) return;
            double dir = PageOrder(to) >= PageOrder(from) ? 1 : -1;
            var ease = new System.Windows.Media.Animation.QuinticEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut };
            var fade = new System.Windows.Media.Animation.DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200)) { EasingFunction = ease };
            var move = new System.Windows.Media.Animation.DoubleAnimation(18 * dir, 0, TimeSpan.FromMilliseconds(320)) { EasingFunction = ease };
            if (PageHost.RenderTransform is not System.Windows.Media.TranslateTransform tt)
            {
                tt = new System.Windows.Media.TranslateTransform();
                PageHost.RenderTransform = tt;
            }
            PageHost.BeginAnimation(OpacityProperty, fade);
            tt.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty, move);
            // karty strony wjeżdżają po kolei (po ułożeniu strony - wtedy istnieją)
            Dispatcher.BeginInvoke(new Action(StaggerCards), System.Windows.Threading.DispatcherPriority.Loaded);
        }

        // ------------------------------------------------------------- znacznik wybranej strony w menu

        private bool _navPlaced;

        private RadioButton? CheckedNavItem()
        {
            if (NavSettingsItem.IsChecked == true) return NavSettingsItem;
            foreach (var c in NavPanel.Children)
                if (c is RadioButton rb && rb.IsChecked == true) return rb;
            return null;
        }

        /// <summary>
        /// Jeden znacznik przesuwa się do wybranej pozycji menu (zamiast znikać i pojawiać się w nowym miejscu);
        /// pasek akcentu na chwilę się wydłuża w ruchu, jak w Ustawieniach Windows 11.
        /// </summary>
        private void MoveNavIndicator(bool animate)
        {
            try
            {
                if (!IsVisible) return;   // schowane okno - pozycja zostaje, odświeżenie przy pokazaniu
                var item = CheckedNavItem();
                if (item == null || !item.IsVisible || item.ActualHeight <= 0)
                {
                    NavIndicator.Opacity = 0;
                    return;
                }
                var p = item.TranslatePoint(new Point(0, 0), SidebarRoot);
                Canvas.SetLeft(NavIndicator, p.X);
                NavIndicator.Width = item.ActualWidth;
                double h = item.ActualHeight;
                if (animate && _navPlaced && _settings.UiAnimations && IsShowing && NavIndicator.Opacity > 0)
                {
                    var dur = TimeSpan.FromMilliseconds(280);
                    var ease = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseInOut };
                    NavIndicatorMove.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty,
                        new System.Windows.Media.Animation.DoubleAnimation(p.Y, dur) { EasingFunction = ease });
                    NavIndicator.BeginAnimation(HeightProperty, new System.Windows.Media.Animation.DoubleAnimation(h, dur) { EasingFunction = ease });
                    var stretch = new System.Windows.Media.Animation.DoubleAnimationUsingKeyFrames { Duration = dur };
                    stretch.KeyFrames.Add(new System.Windows.Media.Animation.LinearDoubleKeyFrame(1, System.Windows.Media.Animation.KeyTime.FromPercent(0)));
                    stretch.KeyFrames.Add(new System.Windows.Media.Animation.EasingDoubleKeyFrame(1.9, System.Windows.Media.Animation.KeyTime.FromPercent(0.45), ease));
                    stretch.KeyFrames.Add(new System.Windows.Media.Animation.EasingDoubleKeyFrame(1, System.Windows.Media.Animation.KeyTime.FromPercent(1), ease));
                    NavIndicatorStretch.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleYProperty, stretch);
                }
                else
                {
                    NavIndicatorMove.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty, null);
                    NavIndicator.BeginAnimation(HeightProperty, null);
                    NavIndicatorMove.Y = p.Y;
                    NavIndicator.Height = h;
                }
                NavIndicator.Opacity = 1;
                _navPlaced = true;
            }
            catch (Exception ex) { Log.Write("Nav indicator", ex); }
        }

        /// <summary>Pierwsze karty widocznej strony pojawiają się jedna po drugiej (lekki ruch w górę).</summary>
        private void StaggerCards()
        {
            try
            {
                if (TryFindResource("Card") is not Style card) return;
                FrameworkElement? page = null;
                foreach (var child in PageHost.Children)
                    if (child is FrameworkElement fe && fe.Visibility == Visibility.Visible) { page = fe; break; }
                if (page == null) return;

                var found = new System.Collections.Generic.List<FrameworkElement>();
                var stack = new System.Collections.Generic.Stack<System.Windows.DependencyObject>();
                stack.Push(page);
                while (stack.Count > 0 && found.Count < 12)
                {
                    var d = stack.Pop();
                    if (d is FrameworkElement el && el.Style == card && el.IsVisible) { found.Add(el); continue; } // kart w kartach nie ruszamy
                    int n = System.Windows.Media.VisualTreeHelper.GetChildrenCount(d);
                    for (int k = n - 1; k >= 0; k--) stack.Push(System.Windows.Media.VisualTreeHelper.GetChild(d, k));
                }
                var ease = new System.Windows.Media.Animation.QuinticEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut };
                for (int k = 0; k < found.Count; k++)
                {
                    var el = found[k];
                    if (el.RenderTransform is not System.Windows.Media.TranslateTransform t)
                    {
                        if (el.RenderTransform != null && !el.RenderTransform.Value.IsIdentity) continue;
                        t = new System.Windows.Media.TranslateTransform();
                        el.RenderTransform = t;
                    }
                    // klatki: niewidoczna do swojej kolejki, potem wjazd; po końcu animacja się zwalnia
                    var delay = System.Windows.Media.Animation.KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(40 + k * 40));
                    var end = System.Windows.Media.Animation.KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(40 + k * 40 + 420));
                    var op = new System.Windows.Media.Animation.DoubleAnimationUsingKeyFrames();
                    op.KeyFrames.Add(new System.Windows.Media.Animation.DiscreteDoubleKeyFrame(0, System.Windows.Media.Animation.KeyTime.FromTimeSpan(TimeSpan.Zero)));
                    op.KeyFrames.Add(new System.Windows.Media.Animation.DiscreteDoubleKeyFrame(0, delay));
                    op.KeyFrames.Add(new System.Windows.Media.Animation.EasingDoubleKeyFrame(1, end, ease));
                    var y = new System.Windows.Media.Animation.DoubleAnimationUsingKeyFrames();
                    y.KeyFrames.Add(new System.Windows.Media.Animation.DiscreteDoubleKeyFrame(16, System.Windows.Media.Animation.KeyTime.FromTimeSpan(TimeSpan.Zero)));
                    y.KeyFrames.Add(new System.Windows.Media.Animation.DiscreteDoubleKeyFrame(16, delay));
                    y.KeyFrames.Add(new System.Windows.Media.Animation.EasingDoubleKeyFrame(0, end, ease));
                    var target = el;
                    var tr = t;
                    op.Completed += (_, _) => target.BeginAnimation(OpacityProperty, null);
                    y.Completed += (_, _) => { tr.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty, null); tr.Y = 0; };
                    el.BeginAnimation(OpacityProperty, op);
                    t.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty, y);
                }
            }
            catch (Exception ex) { Log.Write("Card animation", ex); }
        }

        /// <summary>
        /// Odświeżanie czujników: jak w ustawieniach, gdy okno jest otwarte, a rzadziej, gdy nikt na nie nie patrzy.
        /// Test stabilności dostaje odczyt co sekundę zawsze.
        /// </summary>
        private void ApplySensorInterval()
        {
            if (_monitor == null) return;
            bool testing = _fastSensorOwners.Count > 0;
            bool busy = ModuleManager.LoadedModules().Any(m => m.IsBusy);
            bool widgets = _settings.WidgetEnabled || (_settings.DeskEnabled && _settings.DeskItems.Contains("hardware"));
            _monitor.SetPace(SensorPace.Seconds(_settings.RefreshSeconds, testing, busy, ScreenState.On, IsShowing || _overlay != null, widgets,
                                                _tray is { Visible: true } && _settings.TrayValue != "logo"), eager: testing);
        }

        /// <summary>Okno pojawia się płynnie (pierwsze pokazanie i powrót z zasobnika).</summary>
        private void AnimateWindowIn()
        {
            if (!_settings.UiAnimations || Content is not FrameworkElement root) return;
            var ease = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut };
            root.RenderTransformOrigin = new Point(0.5, 0.5);
            if (root.RenderTransform is not System.Windows.Media.ScaleTransform sc)
            {
                sc = new System.Windows.Media.ScaleTransform(1, 1);
                root.RenderTransform = sc;
            }
            root.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(240)) { EasingFunction = ease });
            var grow = new System.Windows.Media.Animation.DoubleAnimation(0.985, 1, TimeSpan.FromMilliseconds(300)) { EasingFunction = ease };
            sc.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleXProperty, grow);
            sc.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleYProperty, grow);
        }

        private System.Windows.Threading.DispatcherTimer? _toastTimer;

        /// <summary>Krótki komunikat na dole okna (np. po zapisaniu zmian).</summary>
        private void ShowToast(string text, string glyph = "\uE73E")
        {
            try
            {
                ToastText.Text = text;
                ToastGlyph.Text = glyph;
                Toast.Visibility = Visibility.Visible;
                var ease = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut };
                Toast.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)));
                if (Toast.RenderTransform is System.Windows.Media.TranslateTransform tt)
                    tt.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty,
                                      new System.Windows.Media.Animation.DoubleAnimation(16, 0, TimeSpan.FromMilliseconds(260)) { EasingFunction = ease });
                _toastTimer?.Stop();
                _toastTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(2200) };
                _toastTimer.Tick += (_, _) =>
                {
                    _toastTimer?.Stop();
                    var hide = new System.Windows.Media.Animation.DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(220));
                    hide.Completed += (_, _) => { if (Toast.Opacity < 0.05) Toast.Visibility = Visibility.Collapsed; };
                    Toast.BeginAnimation(OpacityProperty, hide);
                };
                _toastTimer.Start();
            }
            catch (Exception ex) { Log.Write("Toast", ex); }
        }

        private void ToggleSidebar_Click(object sender, RoutedEventArgs e) => _settingsVm.SidebarCompact = !_settingsVm.SidebarCompact;

        // ------------------------------------------------------------- podgląd kształtu paska (Personalizacja)

        private string? _wallPath;
        private System.Windows.Media.ImageBrush? _wallBrush;

        /// <summary>Tapeta użytkownika jako tło podglądu (wczytana raz, zmniejszona).</summary>
        private System.Windows.Media.Brush PreviewBackground()
        {
            try
            {
                var path = WinTweaks.GetWallpaper();
                if (path != _wallPath)
                {
                    _wallPath = path;
                    _wallBrush = null;
                    if (!string.IsNullOrEmpty(path) && System.IO.File.Exists(path))
                    {
                        var bi = new System.Windows.Media.Imaging.BitmapImage();
                        bi.BeginInit();
                        bi.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                        bi.DecodePixelWidth = 900;
                        bi.UriSource = new Uri(path);
                        bi.EndInit();
                        bi.Freeze();
                        _wallBrush = new System.Windows.Media.ImageBrush(bi) { Stretch = System.Windows.Media.Stretch.UniformToFill };
                        _wallBrush.Freeze();
                    }
                }
            }
            catch (Exception ex) { Log.Write("Preview wallpaper", ex); _wallBrush = null; }
            return _wallBrush ?? (System.Windows.Media.Brush)FindResource("PreviewWallpaper");
        }

        /// <summary>Podgląd paska (z niezapisanym szkicem) w otwartym dziale: kształt, ikony i przyciski albo odczyty.</summary>
        private void UpdateShapePreview()
        {
            var host = _vm.LookTab switch { "taskbar" => ShapePreviewHost, "buttons" => ButtonsPreviewHost, "bar" => WidgetPreviewHost, _ => null };
            if (host == null) return;
            try
            {
                var draft = _settingsVm.DraftBar();
                bool light = ThemeManager.TaskbarIsLight();
                var snap = _lastSnap is { Initializing: false } s ? s : null;
                _previewRender ??= new WidgetRenderer(_settings, () => 1);
                host.Child = new Grid
                {
                    Background = PreviewBackground(),
                    Children =
                    {
                        BarPreview.Build(BarLook.From(draft, light), draft.Tray.Own ? draft.Tray : null, draft.WidgetEnabled ? _previewRender.Build(snap) : null,
                                         _settings.StartIcon != "default" ? StartIcons.Picture(_settings, light) : null, _vm.Personalize?.IconsLeft ?? false, _settingsVm.HasLaptopBattery, host.ActualWidth, _vm.LookTab == "taskbar" ? 0.86 : 0.92,
                                         _vm.Personalize?.SearchMode ?? 0, _vm.Personalize?.TaskView ?? false),
                    },
                };
            }
            catch (Exception ex) { Log.Write("Taskbar preview", ex); }
        }

        private void ApplyShape_Click(object sender, RoutedEventArgs e) => SavePage();

        private void RevertShape_Click(object sender, RoutedEventArgs e) => RevertPage();

        // ------------------------------------------------------------- automatyczny tryb ciemny

        private bool? _autoDarkLast;
        private System.Windows.Threading.DispatcherTimer? _autoDarkTimer;

        private void SetupAutoDark()
        {
            // tryb ciemny przełączony kafelkiem w szybkich ustawieniach - widok i "niezapisane zmiany" na bieżąco
            DockQuickPanel.WindowsThemeChanged += () => Dispatcher.BeginInvoke(new Action(() =>
            {
                _vm.Personalize?.Refresh();
                _pzChanges?.Rebase("AppsLight", "SystemLight");
                QueueChangeCheck();
            }));
            _autoDarkTimer = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromSeconds(30),
            };
            _autoDarkTimer.Tick += (_, _) => AutoDarkTick();
            _autoDarkTimer.Start();
            AutoDarkTick();
        }

        /// <summary>
        /// Harmonogram trybu ciemnego: przełącza Windows tylko w chwili zmiany (początek / koniec zakresu albo
        /// włączenie harmonogramu). Ręczna zmiana w międzyczasie zostaje do następnej zmiany.
        /// </summary>
        private void AutoDarkTick()
        {
            _settingsVm.RaiseAutoDark();
            if (!_settings.AutoDark)
            {
                _autoDarkLast = null;
                return;
            }
            var from = DarkSchedule.ParseOr(_settings.AutoDarkFrom, TimeSpan.FromHours(20));
            var to = DarkSchedule.ParseOr(_settings.AutoDarkTo, TimeSpan.FromHours(7));
            bool dark = DarkSchedule.IsDark(DateTime.Now.TimeOfDay, from, to);
            if (_autoDarkLast == dark) return;
            _autoDarkLast = dark;
            try
            {
                int want = dark ? 0 : 1;
                bool apps = (WinTweaks.GetDword(WinTweaks.Personalize, "AppsUseLightTheme") ?? 1) == want;
                bool sys = (WinTweaks.GetDword(WinTweaks.Personalize, "SystemUsesLightTheme") ?? 1) == want;
                if (apps && sys) return;
                bool ok = WinTweaks.SetDword(WinTweaks.Personalize, "AppsUseLightTheme", want)
                          & WinTweaks.SetDword(WinTweaks.Personalize, "SystemUsesLightTheme", want);
                WinTweaks.NotifyColors();
                Log.Write($"Auto dark mode: {(dark ? "dark" : "light")}{(ok ? "" : " (blocked)")}");
                _vm.Personalize?.Refresh();
                // zmiana zrobiona przez harmonogram - nie jest "niezapisaną zmianą" użytkownika
                _pzChanges?.Rebase("AppsLight", "SystemLight");
                QueueChangeCheck();
            }
            catch (Exception ex) { Log.Write("Auto dark mode", ex); }
        }

        private void AutoDarkStep_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.Tag is not string tag) return;
            var parts = tag.Split(':');
            if (parts.Length != 2 || !int.TryParse(parts[1], out int steps)) return;
            if (parts[0] == "from")
                _settingsVm.AutoDarkFrom = DarkSchedule.Format(DarkSchedule.Step(DarkSchedule.ParseOr(_settings.AutoDarkFrom, TimeSpan.FromHours(20)), steps));
            else
                _settingsVm.AutoDarkTo = DarkSchedule.Format(DarkSchedule.Step(DarkSchedule.ParseOr(_settings.AutoDarkTo, TimeSpan.FromHours(7)), steps));
        }

        // ------------------------------------------------------------- niezapisane zmiany (strona Wygląd)

        private ChangeTracker? _pzChanges;
        private string _lastView = "";
        private bool _checkQueued;

        /// <summary>
        /// Co śledzimy na stronie Wygląd. Zmiany działają od razu (widać je na pasku i w aplikacji),
        /// a pasek na dole strony pyta, czy je zapisać; "Cofnij" i "Nie" przy wyjściu przywracają stan sprzed zmian.
        /// </summary>
        private void SetupChangeTracking()
        {
            var pz = _vm.Personalize!;
            _pzChanges = new ChangeTracker()
                .Track(_settingsVm, "PingHost", "StartIcon", "StartIconTile", "StartIconLetter", "StartIconPath",
                       "Style", "StyleAuto", "StyleWindows", "Accent", "Backdrop", "Corners", "Density", "UiScale", "SidebarCompact", "UiAnimations", "UiSplash", "StartPage", "AlwaysOnTop")
                .Track(_settingsVm, "AutoDark", "AutoDarkFrom", "AutoDarkTo")
                .Track(pz, "Alignment", "SearchMode", "TaskView", "Widgets", "AutoHide", "ClockSeconds", "Badges", "EndTask", "AllDisplays",
                       "ShowDesktopCorner", "Combine", "AppsLight", "SystemLight", "Transparency", "AccentOnTaskbar", "AccentOnTitleBars",
                       "Animations", "DesktopIcons", "ClassicMenu", "FileExtensions", "HiddenFiles", "CompactView", "LaunchTo", "RecentFiles",
                       "StartLayout", "StartRecent", "StartTips", "SnapFlyout", "ShakeMinimize")
                .Track("Wallpaper", () => pz.WallpaperSignature, v => pz.RestoreWallpaper(v as string));

            // widżet na pasku, ikona przy zegarze i nakładka
            _pzChanges
                .Track(_settingsVm, "WidgetAnchor", "WidgetEnabled", "WidgetLayout", "WidgetFontSize", "WidgetBold", "WidgetColor",
                       "WidgetLabels", "WidgetSeparator", "WidgetBackground", "WidgetOpacity",
                       "TrayAlwaysVisible", "TrayValue", "TrayStyle",
                       "OverlayEnabled", "OverlayOpacity", "OverlayFontSize", "OverlayLocked", "OverlayTemps", "OverlayLoads", "OverlayBattery")
                .Track("WidgetOrder", () => _settings.WidgetOrder.ToList(),
                       v => _settingsVm.RestoreWidgetItems((System.Collections.Generic.List<string>)v!, _settings.WidgetItems.ToList()))
                .Track("WidgetItems", () => _settings.WidgetItems.ToList(),
                       v => _settingsVm.RestoreWidgetItems(_settings.WidgetOrder.ToList(), (System.Collections.Generic.List<string>)v!));

            _settingsVm.PropertyChanged += (_, _) => QueueChangeCheck();
            _settingsVm.Changed += _ => QueueChangeCheck();
            pz.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName is nameof(PersonalizeVM.Status) or nameof(PersonalizeVM.HasStatus)
                    or nameof(PersonalizeVM.ShapeNotice) or nameof(PersonalizeVM.HasShapeNotice)) return;
                QueueChangeCheck();
            };

            // strona otwarta od startu (strona startowa)
            _lastView = _vm.ViewTab;
            if (_vm.IsPersonalizeView)
            {
                pz.Refresh();
                _settingsVm.LoadDraft();
                _pzChanges.Snapshot();
            }
        }

        /// <summary>Sprawdzenie zmian po serii powiadomień (raz, w tle wątku okna).</summary>
        private void QueueChangeCheck()
        {
            if (_checkQueued) return;
            _checkQueued = true;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                _checkQueued = false;
                try
                {
                    _vm.PersonalizeUnsaved = _pzChanges is { Active: true } pzc && (pzc.Changed() || _settingsVm.DraftDirty);
                }
                catch (Exception ex) { Log.Write("Unsaved changes", ex); }
            }), System.Windows.Threading.DispatcherPriority.Background);
        }

        private bool HasChanges() => _pzChanges is { Active: true } p && (p.Changed() || _settingsVm.DraftDirty);

        /// <summary>"Zapisz": kształt paska na pasek, obecny stan staje się zapisanym.</summary>
        private void SavePage()
        {
            if (HasChanges()) ShowToast(Loc.T("ToastSaved"));
            if (_settingsVm.DraftDirty) _settingsVm.ApplyDraft();
            _pzChanges?.Snapshot();
            QueueChangeCheck();
        }

        /// <summary>"Cofnij": ustawienia sprzed zmian (zapamiętany stan zostaje).</summary>
        private void RevertPage()
        {
            if (HasChanges()) ShowToast(Loc.T("ToastReverted"), "\uE7A7");
            _pzChanges?.Revert();
            _settingsVm.LoadDraft();
            QueueChangeCheck();
        }

        /// <summary>Pytanie "Zapisać zmiany?" - tak: zapis, nie: cofnięcie.</summary>
        private void AskToSave()
        {
            try
            {
                if (!HasChanges()) return;
                var r = MessageBox.Show(this, Loc.T("PzSaveAsk"), "Watted", MessageBoxButton.YesNo, MessageBoxImage.Question);
                if (r == MessageBoxResult.Yes) SavePage();
                else RevertPage();
            }
            catch (Exception ex) { Log.Write("Save changes question", ex); }
        }

        /// <summary>Wyjście ze strony: pytanie o niezapisane zmiany, potem koniec śledzenia (do następnego wejścia).</summary>
        private void LeavePage()
        {
            if (_vm.IsPersonalizeView) return; // użytkownik zdążył wrócić
            AskToSave();
            _pzChanges?.Stop();
            QueueChangeCheck();
        }

        private void GoTaskbarShape_Click(object sender, RoutedEventArgs e) => OpenLook("taskbar");

        // ------------------------------------------------------------- zasobnik i kalendarze


        private void TrayEditor_Loaded(object sender, RoutedEventArgs e)
        {
            var editor = (TrayEditor)sender;
            void Wall() { if (editor.IsVisible) editor.Background = PreviewBackground(); }
            Wall();
            if (editor.Tag != null) return;
            editor.Tag = "ok";
            editor.IsVisibleChanged += (_, _) => Wall();
        }

        private void CalendarAddress_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            _vm.Personalize!.Tray.Calendars.AddCommand.Execute(null);
        }

        private void CalendarFile_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new Microsoft.Win32.OpenFileDialog { Filter = Loc.T("CalFileFilter") + " (*.ics)|*.ics" };
            if (dlg.ShowDialog(this) == true) _ = _vm.Personalize!.Tray.Calendars.Add(dlg.FileName);
        }

        private void CalendarPage_Click(object sender, RoutedEventArgs e) => SystemControls.OpenSettings(CalendarsVM.Page(_vm.Personalize!.Tray.Calendars.Help));

        private void PickStartIcon_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = Loc.T("PzPickWallpaper"),
                Filter = Loc.T("PzImages") + "|*.png;*.ico;*.jpg;*.jpeg;*.bmp;*.gif|*.*|*.*",
            };
            if (dlg.ShowDialog(this) != true) return;
            _settingsVm.StartIconPath = dlg.FileName;
        }

        private async void RestartExplorer_Click(object sender, RoutedEventArgs e)
        {
            if (sender is UIElement el) el.IsEnabled = false;
            try
            {
                await System.Threading.Tasks.Task.Run(WinTweaks.RestartExplorer);
                await System.Threading.Tasks.Task.Delay(1500);
                if (_vm.Personalize != null)
                {
                    _vm.Personalize.Refresh();
                    _vm.Personalize.Status = "";
                }
            }
            finally
            {
                if (sender is UIElement el2) el2.IsEnabled = true;
            }
        }

        private void RestoreWindows_Click(object sender, RoutedEventArgs e)
        {
            if (MessageBox.Show(this, Loc.T("PzRestoreAsk"), "Watted", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            WinTweaks.RestoreAll(_settings);
            _settingsVm.RaiseStyle();
            _settingsVm.TbShape = "default";
            _vm.Personalize?.Refresh();
            if (_vm.Personalize != null) _vm.Personalize.Status = Loc.T("PzRestored");
            // przywrócenie ustawień Windows to osobna, potwierdzona akcja - nowy stan jest zapisany
            _settingsVm.LoadDraft();
            _pzChanges?.Snapshot();
            QueueChangeCheck();
        }

        private void PickWallpaper_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = Loc.T("PzPickWallpaper"),
                Filter = Loc.T("PzImages") + "|*.jpg;*.jpeg;*.png;*.bmp;*.webp;*.jfif|*.*|*.*",
            };
            if (dlg.ShowDialog(this) != true) return;
            _vm.Personalize?.SetWallpaper(dlg.FileName);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MARGINS { public int Left, Right, Top, Bottom; }

        [DllImport("dwmapi.dll")]
        private static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref MARGINS margins);

        // ------------------------------------------------------------- pasek tytułu w kolorze motywu

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        private void ApplyTitleBarTheme()
        {
            try
            {
                var hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd == IntPtr.Zero) return;
                int dark = ThemeManager.IsLight ? 0 : 1;
                // 20 = DWMWA_USE_IMMERSIVE_DARK_MODE (Win10 20H1+ / Win11), 19 = starsze buildy Win10
                if (DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int)) != 0)
                    DwmSetWindowAttribute(hwnd, 19, ref dark, sizeof(int));
            }
            catch { /* tylko kosmetyka */ }
        }

        // ------------------------------------------------------------- gotowe zestawy i zapisane wyglądy

        private void SetSave_Click(object sender, RoutedEventArgs e)
        {
            var sets = _settingsVm.Sets;
            string name = LookProfiles.Trim(sets.NewName);
            if (name.Length == 0) name = Loc.F("LpDefaultName", _settings.LookProfiles.Count + 1);
            var existing = _settings.LookProfiles.FindIndex(p => p.Name.Equals(name, StringComparison.CurrentCultureIgnoreCase));
            if (existing >= 0 && MessageBox.Show(this, Loc.F("LpReplaceAsk", name), "Watted", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                return;
            var profile = LookProfiles.Capture(_settings, name);
            if (existing >= 0) _settings.LookProfiles[existing] = profile;
            else _settings.LookProfiles.Add(profile);
            _settings.Normalize();
            _settings.Save();
            sets.NewName = "";
            sets.Fill(name);
            ShowToast(Loc.F("LpSaved", name));
        }

        private void SetSave_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key != System.Windows.Input.Key.Enter) return;
            e.Handled = true;
            SetSave_Click(sender, e);
        }

        private void SetApply_Click(object sender, RoutedEventArgs e)
        {
            var sets = _settingsVm.Sets;
            if (sets.Selected is not { } vm) return;
            var parts = sets.Parts;
            string art = parts.Contains("wall") ? vm.Look.Art : "";
            _settings.LookUndo = LookProfiles.Capture(_settings, vm.Name);
            _settings.LookUndoWall = art.Length > 0 ? _vm.Personalize!.WallpaperSignature : "";
            ApplyLook(LookSets.Only(LookSets.Build(vm.Look, _settings), parts));
            if (art == "windows") { if (WinTweaks.OriginalWallpaper is { Length: > 0 } was) _vm.Personalize!.SetWallpaper(was, "fill"); }
            else if (art.Length > 0) SetArtWallpaper(art);
            AfterLook();
            ShowToast(Loc.F("LpApplied", vm.Name));
            _vm.AddEvent(Loc.F("EvLookProfile", vm.Name));
        }

        /// <summary>Galeria na ekranie: który zestaw jest włączony i jaka tapeta pod tymi, które jej nie zmieniają.</summary>
        private void ShowSets()
        {
            _settingsVm.Sets.Refresh();
            SetPreview.Desk = PreviewBackground() as System.Windows.Media.ImageBrush;
        }

        /// <summary>Wygląd i tapeta sprzed ostatniego zestawu.</summary>
        private void SetUndo_Click(object sender, RoutedEventArgs e)
        {
            if (_settings.LookUndo is not { } was) return;
            string wall = _settings.LookUndoWall;
            _settings.LookUndo = null;
            _settings.LookUndoWall = "";
            ApplyLook(was);
            if (wall.Length > 0) _vm.Personalize!.RestoreWallpaper(wall);
            AfterLook();
            ShowToast(Loc.T("LpUndone"));
        }

        private void AfterLook()
        {
            _vm.Personalize?.Refresh();
            // włączony zestaw to nie jest "niezapisana zmiana" - ma własne cofanie
            _pzChanges?.Snapshot();
            QueueChangeCheck();
            ShowSets();
            _settingsVm.Sets.RaiseUndo();
        }

        /// <summary>Tapeta zestawu rysuje się w tle - przy ekranie 4K trwa to dłuższą chwilę.</summary>
        private void SetArtWallpaper(string art)
        {
            var t = new System.Threading.Thread(() =>
            {
                try
                {
                    string file = SetArt.Save(art);
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (_exiting) return;
                        _vm.Personalize!.SetWallpaper(file, "fill");
                        _pzChanges?.Rebase("Wallpaper");
                        QueueChangeCheck();
                    }));
                }
                catch (Exception ex) { Log.Write("Set wallpaper", ex); }
                finally { System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeShutdown(); }
            }) { IsBackground = true, Name = "Wallpaper" };
            t.SetApartmentState(System.Threading.ApartmentState.STA);
            t.Start();
        }

        /// <summary>Ustawienia z profilu, zmieniane tak, jakby zrobił to użytkownik na stronie - każda zmiana od razu działa.</summary>
        private void ApplyLook(LookProfile profile)
        {
            List<string>? order = null, items = null;
            foreach (var (key, value) in LookProfiles.Diff(profile, _settings))
            {
                try
                {
                    switch (key)
                    {
                        case "WidgetOrder": order = value as List<string>; continue;
                        case "WidgetItems": items = value as List<string>; continue;
                    }
                    var vp = typeof(SettingsVM).GetProperty(key);
                    if (vp != null && vp.CanWrite && vp.GetSetMethod() != null && value != null && vp.PropertyType.IsInstanceOfType(value))
                        vp.SetValue(_settingsVm, value);
                    else
                    {
                        LookProfiles.SetDirect(_settings, key, value);
                        OnSettingChanged(key);
                    }
                }
                catch (Exception ex) { Log.Write("Profile " + key, ex); }
            }
            if (order != null || items != null) _settingsVm.RestoreWidgetItems(order ?? _settings.WidgetOrder, items ?? _settings.WidgetItems);
            _settings.Normalize();
            _settings.Save();
            _settingsVm.RaiseDesk();
            _settingsVm.LoadDraft();
        }

        private void SetExport_Click(object sender, RoutedEventArgs e)
        {
            if (_settingsVm.Sets.Selected?.Look.Mine is not { } profile) return;
            var safe = string.Concat(profile.Name.Select(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '_' ? c : '_')).Trim();
            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                FileName = (safe.Length > 0 ? safe : "Watted") + LookProfiles.FileExtension,
                Filter = Loc.T("LpFilter") + " (*" + LookProfiles.FileExtension + ")|*" + LookProfiles.FileExtension,
                DefaultExt = LookProfiles.FileExtension,
            };
            if (dlg.ShowDialog(this) != true) return;
            try
            {
                System.IO.File.WriteAllText(dlg.FileName, LookProfiles.Export(profile));
                ShowToast(Loc.T("LpExported"));
            }
            catch (Exception ex)
            {
                Log.Write("Profile export", ex);
                MessageBox.Show(this, ex.Message, "Watted", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void SetImport_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Filter = Loc.T("LpFilter") + " (*" + LookProfiles.FileExtension + ")|*" + LookProfiles.FileExtension,
            };
            if (dlg.ShowDialog(this) != true) return;
            LookProfile? p = null;
            try
            {
                var info = new System.IO.FileInfo(dlg.FileName);
                if (info.Length < 256 * 1024)
                    p = LookProfiles.Import(System.IO.File.ReadAllText(dlg.FileName),
                                            LookProfiles.Trim(System.IO.Path.GetFileNameWithoutExtension(dlg.FileName)));
            }
            catch (Exception ex) { Log.Write("Profile import", ex); }
            if (p == null)
            {
                MessageBox.Show(this, Loc.T("LpBadFile"), "Watted", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            // nazwa nie może się powtarzać
            string baseName = p.Name;
            for (int i = 2; _settings.LookProfiles.Any(x => x.Name.Equals(p.Name, StringComparison.CurrentCultureIgnoreCase)); i++)
                p.Name = LookProfiles.Trim($"{baseName} ({i})");
            _settings.LookProfiles.Add(p);
            _settings.Normalize();
            _settings.Save();
            _settingsVm.Sets.Fill(p.Name);
            ShowToast(Loc.F("LpImported", p.Name));
        }

        private void SetDelete_Click(object sender, RoutedEventArgs e)
        {
            if (_settingsVm.Sets.Selected?.Look.Mine is not { } profile) return;
            if (MessageBox.Show(this, Loc.F("LpDeleteAsk", profile.Name), "Watted", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            _settings.LookProfiles.Remove(profile);
            _settings.Save();
            _settingsVm.Sets.Selected = null;
            _settingsVm.Sets.Fill();
        }

        // ------------------------------------------------------------- dyski: zdrowie (SMART) i wolne miejsce

        /// <summary>
        /// Odczyt zdrowia dysków w tle: co 3 min, gdy widać stronę Start, w przeciwnym razie co 15 min
        /// (dla powiadomień) i wtedy bez liczników dysków talerzowych - żeby nie budzić uśpionego dysku.
        /// </summary>
        private async void RefreshDrives(bool force)
        {
            var now = DateTime.Now;
            if ((now - _spaceAt).TotalMinutes >= 5)
            {
                _spaceAt = now;
                try
                {
                    foreach (var n in _notifier.CheckSpace(_settings)) ShowNotification(n);
                }
                catch (Exception ex) { Log.Write("Disk space check", ex); }
            }

            if (_drivesBusy) return;
            bool looking = IsSeen && _vm.IsHomeView;
            bool due = force
                       || (looking && (now - _drivesFullAt).TotalMinutes >= 3)
                       || (now - _drivesAt).TotalMinutes >= 15;
            if (!due) return;
            bool full = looking || _drivesFullAt == DateTime.MinValue;
            _drivesBusy = true;
            try
            {
                var list = await System.Threading.Tasks.Task.Run(() => DriveHealth.Read(includeHdd: full));
                _drivesAt = DateTime.Now;
                if (full) _drivesFullAt = _drivesAt;
                _vm.Drives.Update(list);
                if (IsShowing && _vm.IsHomeView) _vm.Hardware!.Refresh();
                foreach (var n in _notifier.CheckDrives(_vm.Drives.Last, _settings)) ShowNotification(n);
            }
            catch (Exception ex) { Log.Write("Drive health refresh", ex); }
            finally { _drivesBusy = false; }
        }

        // ------------------------------------------------------------- moduły: usługi Watted dla modułów

        private sealed class ModuleHost : IModuleHost
        {
            private readonly MainWindow _w;
            public ModuleHost(MainWindow w) { _w = w; }

            public AppSettings Settings => _w._settings;
            public SystemSpecData? Specs => _w._vm.Specs.Data;
            public System.Windows.Threading.Dispatcher Dispatcher => _w.Dispatcher;

            public void AddEvent(string text) => Run(() => _w._vm.AddEvent(text));

            public void RequestFastSensors(string owner, bool on) => Run(() =>
            {
                if (on) _w._fastSensorOwners.Add(owner);
                else _w._fastSensorOwners.Remove(owner);
                _w.ApplySensorInterval();
            });

            public void InstallPawnIo() => Run(_w.InstallPawnIo);

            public void ShowToast(string text) => Run(() => _w.ShowToast(text));

            private void Run(Action a)
            {
                if (_w.Dispatcher.CheckAccess()) a();
                else _w.Dispatcher.BeginInvoke(a);
            }
        }
    }
}
