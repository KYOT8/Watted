using System;
using System.ComponentModel;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using Watted.Core;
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
        private bool _exiting;
        private bool _forceExit;
        private readonly bool _startHidden;
        private readonly HistoryRecorder _history = new();
        private readonly Notifier _notifier = new();
        private DateTime _balloonUntil = DateTime.MinValue;
        private TaskbarWidget? _widget;
        private DateTime _lastHistoryRefresh = DateTime.MinValue;
        private readonly PowerVM _power;
        private DateTime _lastPowerPoll = DateTime.MinValue;

        public MainWindow(bool startHidden)
        {
            _startHidden = startHidden;
            _settingsVm = new SettingsVM(_settings);

            // Język i motyw przed zbudowaniem okna, żeby nic nie mignęło
            Loc.Apply(_settings.Language);
            ThemeManager.Apply(_settings.Theme);

            InitializeComponent();

            _power = new PowerVM(_settings)
            {
                Confirm = q => MessageBox.Show(this, q, "Watted", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes,
                ShowError = m => MessageBox.Show(this, m, "Watted", MessageBoxButton.OK, MessageBoxImage.Warning),
            };
            _vm.Power = _power;
            if (_settings.PowerAuto) _power.Refresh();
            _power.LimitActiveChanged += on => { if (_monitor != null) _monitor.FastCpuEnabled = on; };
            _power.Start(_settings.ExpertMode);
            _vm.Settings = _settingsVm;
            _vm.Chart = Chart;
            _vm.History.Chart = HistChart;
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
                if (e.PropertyName == nameof(MainViewModel.ViewTab) && _vm.IsHistoryView) _vm.History.Refresh();
                if (e.PropertyName == nameof(MainViewModel.ViewTab) && _vm.IsPowerView) _power.Refresh();
            };
            Loc.Changed += () =>
            {
                ApplyChartSettings();
                RefreshIfVisible();
                if (_vm.IsHistoryView) _vm.History.Refresh();
                _power.Relocalize();
                if (_vm.IsPowerView) _power.Refresh();
            };
            _vm.Components.CollectionChanged += (_, _) => UpdateColumns();
            _vm.Battery.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(BatteryVM.VisibleTiles)) UpdateColumns();
            };
            _settingsVm.Changed += OnSettingChanged;
            ThemeManager.Changed += () =>
            {
                ApplyTitleBarTheme();
                _vm.OnThemeChanged();
                Chart.InvalidateVisual();
                if (_vm.IsHistoryView) _vm.History.Refresh();
            };

            SizeChanged += (_, _) => UpdateColumns();
            SourceInitialized += (_, _) => ApplyTitleBarTheme();
            StateChanged += OnStateChanged;
            IsVisibleChanged += (_, _) => RefreshIfVisible();
            Closing += OnClosing;
            Closed += (_, _) => Application.Current.Shutdown();
        }

        public void Start()
        {
            // Czujniki startują od razu, równolegle z budową okna
            StartSensors();

            if (_settings.TrayAlwaysVisible) Tray.Visible = true;
            if (_settings.WidgetEnabled) ShowWidget();

            if (_startHidden)
            {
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

        // ------------------------------------------------------------- czujniki

        private void StartSensors()
        {
            var monitor = new SensorMonitor { Interval = TimeSpan.FromSeconds(_settings.RefreshSeconds) };
            monitor.Updated += snap =>
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    // ignoruj odczyty ze starego wątku po restarcie czujników
                    if (!ReferenceEquals(monitor, _monitor)) return;
                    if (!snap.Initializing || _lastSnap == null) _lastSnap = snap;
                    try
                    {
                        _vm.Apply(snap, render: IsShowing);
                        if (!snap.Initializing)
                        {
                            UpdateTrayValue(snap);
                            _widget?.Update(snap);
                            if (snap.Battery != null) _settingsVm.HasLaptopBattery = true;
                            _history.Add(snap);
                            if (snap.Battery != null) _history.AddBattery(snap.Battery);
                            foreach (var n in _notifier.Check(snap, _settings, _settings.RefreshSeconds))
                                ShowNotification(n);
                            if (_balloonUntil != DateTime.MinValue && DateTime.Now > _balloonUntil)
                            {
                                _balloonUntil = DateTime.MinValue;
                                RefreshTrayVisibility();
                            }
                            // zasilacz/bateria (auto-przełączanie planu) i odświeżanie zakładki Zasilanie
                            if (!snap.Initializing || snap.Battery != null)
                                _power.OnPowerSource(snap.Battery != null, snap.Battery?.OnAcPower ?? true);
                            if (!snap.Initializing && !monitor.FastCpuEnabled)
                                _power.OnCpuPower(snap.Components.Where(c => c.Kind == ComponentKind.Cpu).Select(c => c.Watts).FirstOrDefault(w => w.HasValue));
                            if (_vm.IsPowerView && IsShowing && (DateTime.Now - _lastPowerPoll).TotalSeconds >= 3)
                            {
                                _lastPowerPoll = DateTime.Now;
                                _power.Poll();
                            }
                            // widok historii odświeżany co minutę (nowy wiersz w pliku)
                            if (_vm.IsHistoryView && IsShowing && (DateTime.Now - _lastHistoryRefresh).TotalSeconds >= 60)
                            {
                                _lastHistoryRefresh = DateTime.Now;
                                _vm.History.Refresh();
                            }
                        }
                    }
                    catch (Exception ex) { Log.Write("Apply", ex); }
                }));
            // limit mocy: pobór procesora co 250 ms
            monitor.FastCpuEnabled = _power.LimitActive;
            monitor.FastCpu += w => Dispatcher.BeginInvoke(new Action(() =>
            {
                if (ReferenceEquals(monitor, _monitor)) _power.OnCpuPower(w);
            }));
            _monitor = monitor;
            monitor.Start();
        }

        private async void InstallPawnIo_Click(object sender, RoutedEventArgs e)
        {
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
            }
            _vm.PawnIoBusy = false;
        }

        // ------------------------------------------------------------- ustawienia: reakcja na zmiany

        private void OnSettingChanged(string name)
        {
            switch (name)
            {
                case nameof(SettingsVM.Theme):
                    ThemeManager.Apply(_settings.Theme);
                    break;
                case nameof(SettingsVM.AlwaysOnTop):
                    Topmost = _settings.AlwaysOnTop;
                    break;
                case nameof(SettingsVM.ChartMinutes):
                case nameof(SettingsVM.RefreshSeconds):
                    if (_monitor != null) _monitor.Interval = TimeSpan.FromSeconds(_settings.RefreshSeconds);
                    ApplyChartSettings();
                    break;
                case nameof(SettingsVM.ShowChart):
                    if (_settings.ShowChart) Chart.InvalidateVisual();
                    break;
                case nameof(SettingsVM.ExpertMode):
                    _power.Expert = _settings.ExpertMode;
                    if (_settings.ExpertMode && _settings.ShowChart) Chart.InvalidateVisual();
                    break;
                case nameof(SettingsVM.TrayAlwaysVisible):
                    if (_settings.TrayAlwaysVisible) Tray.Visible = true;
            if (_settings.WidgetEnabled) ShowWidget();
                    else if (IsVisible && _tray != null) _tray.Visible = false;
                    break;
                case nameof(SettingsVM.Language):
                    Loc.Apply(_settings.Language);
                    break;
                case nameof(SettingsVM.WidgetEnabled):
                    if (_settings.WidgetEnabled) ShowWidget(); else CloseWidget();
                    break;
                case nameof(SettingsVM.WidgetUnlocked):
                    if (_widget != null)
                    {
                        _widget.Unlocked = _settingsVm.WidgetUnlocked;
                        _widget.Rebuild();
                    }
                    break;
                case "WidgetItems":
                case nameof(SettingsVM.WidgetLayout):
                case nameof(SettingsVM.WidgetFontSize):
                case nameof(SettingsVM.WidgetBold):
                case nameof(SettingsVM.WidgetColor):
                case nameof(SettingsVM.WidgetLabels):
                case nameof(SettingsVM.WidgetSeparator):
                case nameof(SettingsVM.WidgetBackground):
                case nameof(SettingsVM.WidgetOpacity):
                    _widget?.Rebuild();
                    break;
                case nameof(SettingsVM.WidgetAnchor):
                case nameof(SettingsVM.WidgetOffset):
                case nameof(SettingsVM.WidgetHideFullscreen):
                    _widget?.Reposition();
                    break;
                case nameof(SettingsVM.HistoryEnabled):
                    if (!_settings.HistoryEnabled) _history.Flush();
                    _history.Enabled = _settings.HistoryEnabled;
                    if (!_settings.HistoryEnabled && _vm.IsHistoryView) _vm.ViewTab = "live";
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

        // ------------------------------------------------------------- układ

        private void UpdateColumns()
        {
            double w = Scroller.ActualWidth > 0 ? Scroller.ActualWidth : ActualWidth;
            const double cardMin = 300;
            int cols = Math.Max(1, (int)((w - 40) / cardMin));
            int count = Math.Max(1, _vm.Components.Count);
            _vm.Columns = Math.Min(cols, count);

            int maxTiles = w > 1100 ? 5 : w > 760 ? 3 : 2;
            _vm.BatteryColumns = Math.Min(maxTiles, _vm.Battery.VisibleTiles);
        }

        /// <summary>Czy okno jest faktycznie widoczne (nie zminimalizowane, nie w zasobniku).</summary>
        private bool IsShowing => IsVisible && WindowState != WindowState.Minimized;

        private void RefreshIfVisible()
        {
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
            Show();
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
            Topmost = true;  // wyciągnięcie na wierzch
            Topmost = _settings.AlwaysOnTop;
            Focus();
            RefreshTrayVisibility();
        }

        private void OnClosing(object? sender, CancelEventArgs e)
        {
            // X chowa okno do zasobnika tylko, gdy program i tak "żyje" na pasku zadań (widżet albo stała
            // ikona przy zegarze) albo użytkownik sam zaznaczył tę opcję. Inaczej X zamyka program całkowicie.
            bool keepRunning = _settings.CloseToTray || _settings.WidgetEnabled || _settings.TrayAlwaysVisible;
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
            try { if (_power.LimitActive) _power.RestoreBase(); } catch (Exception ex) { Log.Write("Power limit restore", ex); }
            try { CloseWidget(); } catch { }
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

        private void OpenSettings_Click(object sender, RoutedEventArgs e)
        {
            AutostartCheck.IsChecked = Autostart.IsEnabled();
            AutostartError.Visibility = Visibility.Collapsed;
            InfoText.Text = $"Watted {typeof(App).Assembly.GetName().Version?.ToString(3)} · © 2026 Maciej Adamczyk (KYOTO) · " +
                            $"{Loc.T("InfoDriver")}: {Loc.T(SystemChecks.PawnIoInstalledCached ? "InfoInstalled" : "InfoMissing")} · " +
                            $"{Loc.T("InfoAdmin")}: {Loc.T(SystemChecks.IsAdministrator() ? "Yes" : "No")} · " +
                            $"{Loc.T("InfoSettings")}: %AppData%\\Watted";
            HistoryInfo.Text = HistoryRecorder.Folder;
            _vm.IsSettingsOpen = true;
        }

        private void CloseSettings_Click(object sender, RoutedEventArgs e) => _vm.IsSettingsOpen = false;

        private void Overlay_MouseLeftButtonDown(object sender, MouseButtonEventArgs e) => _vm.IsSettingsOpen = false;

        private void SettingsCard_MouseLeftButtonDown(object sender, MouseButtonEventArgs e) => e.Handled = true;

        private void AutostartCheck_Click(object sender, RoutedEventArgs e)
        {
            bool want = AutostartCheck.IsChecked == true;
            bool ok = want ? Autostart.Enable() : Autostart.Disable();
            if (!ok)
            {
                AutostartError.Text = Loc.T(want ? "AutostartErrOn" : "AutostartErrOff");
                AutostartError.Visibility = Visibility.Visible;
            }
            else
            {
                AutostartError.Visibility = Visibility.Collapsed;
            }
            AutostartCheck.IsChecked = Autostart.IsEnabled();
            _settings.StartWithWindows = AutostartCheck.IsChecked == true;
            _settings.Save();
        }

        // ------------------------------------------------------------- widżet na pasku zadań

        private void ShowWidget()
        {
            if (_widget != null) return;
            _widget = new TaskbarWidget(_settings) { Unlocked = _settingsVm.WidgetUnlocked };
            _widget.OpenRequested += ShowFromTray;
            _widget.SettingsRequested += () =>
            {
                ShowFromTray();
                _settingsVm.Tab = "taskbar";
                OpenSettings_Click(this, new RoutedEventArgs());
            };
            _widget.HideRequested += () => _settingsVm.WidgetEnabled = false;
            _widget.ExitRequested += ExitApp;
            _widget.OffsetChanged += _ => _settingsVm.NotifyOffset();
            var created = _widget;
            created.Closed += (_, _) =>
            {
                // Zamknięty nie przez nas (np. restart Eksploratora zamyka okna podrzędne paska) - odtwórz
                if (!ReferenceEquals(_widget, created)) return;
                _widget = null;
                if (_exiting || !_settings.WidgetEnabled) return;
                var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
                t.Tick += (_, _) => { t.Stop(); if (!_exiting && _settings.WidgetEnabled) ShowWidget(); };
                t.Start();
            };
            _widget.Show();
            if (_lastSnap != null && !_lastSnap.Initializing) _widget.Update(_lastSnap);
        }

        private void CloseWidget()
        {
            var w = _widget;
            _widget = null; // najpierw null - wtedy zdarzenie Closed wie, że zamykamy celowo
            w?.Close();
        }

        private void WidgetResetPos_Click(object sender, RoutedEventArgs e) => _settingsVm.WidgetOffset = 0;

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
            HistoryInfo.Text = Loc.T("HistDeleted");
            if (_vm.IsHistoryView) _vm.History.Refresh();
        }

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
    }
}
