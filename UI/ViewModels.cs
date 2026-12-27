using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows.Media;
using Watted.Core;

namespace Watted.UI
{
    public abstract class ObservableObject : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;

        protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
        {
            if (EqualityComparer<T>.Default.Equals(field, value)) return false;
            field = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
            return true;
        }

        protected void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    public static class Fmt
    {
        /// <summary>Kultura bieżącego języka (przecinek w PL, kropka w EN).</summary>
        public static CultureInfo Pl => Loc.Culture;
        public static string NoData => Loc.T("NoData");

        public static string Watts(double v) => v < 100 ? v.ToString("0.0", Pl) : v.ToString("0", Pl);
        public static string WattsUnit(double? v) => v.HasValue ? Watts(v.Value) + " W" : NoData;
        public static string Temp(double? v) => v.HasValue ? v.Value.ToString("0", Pl) + " °C" : NoData;
        public static string Load(double? v) => v.HasValue ? v.Value.ToString("0", Pl) + " %" : NoData;
        public static string Percent(double? v) => v.HasValue ? v.Value.ToString("0", Pl) + " %" : NoData;
        public static string Wh(double v) => v.ToString("0.0", Pl) + " Wh";

        public static string Duration(TimeSpan? t)
        {
            if (!t.HasValue) return NoData;
            var ts = t.Value;
            int h = (int)ts.TotalHours;
            return h > 0 ? $"{h} h {ts.Minutes:00} min" : $"{Math.Max(1, ts.Minutes)} min";
        }
    }

    public sealed class ComponentVM : ObservableObject
    {
        public ComponentVM(string id, ComponentKind kind, Color color)
        {
            Id = id;
            Kind = kind;
            SetColor(color);
        }

        public string Id { get; }
        public ComponentKind Kind { get; }
        public Color Color { get; private set; }
        private SolidColorBrush _brush = Brushes.Gray;
        public SolidColorBrush Brush { get => _brush; private set => Set(ref _brush, value); }

        public void SetColor(Color color)
        {
            if (Color == color) return;
            Color = color;
            var b = new SolidColorBrush(color);
            b.Freeze();
            Brush = b;
        }

        private string _typeLabel = "", _name = "", _wattsNumber = "";
        private string? _note;
        private bool _hasWatts;

        public string TypeLabel { get => _typeLabel; set => Set(ref _typeLabel, value); }
        public string Name { get => _name; set => Set(ref _name, value); }
        public string WattsNumber { get => _wattsNumber; set => Set(ref _wattsNumber, value); }

        public string? Note
        {
            get => _note;
            set { if (Set(ref _note, value)) Raise(nameof(HasNote)); }
        }
        public bool HasNote => !string.IsNullOrEmpty(_note);

        public bool HasWatts { get => _hasWatts; private set => Set(ref _hasWatts, value); }

        public void Update(ComponentReading r)
        {
            TypeLabel = r.TypeLabel;
            Name = r.Name;
            HasWatts = r.Watts.HasValue;
            WattsNumber = r.Watts.HasValue ? Fmt.Watts(r.Watts.Value) : "";
            Note = r.Note;
        }
    }

    public sealed class PeripheralVM : ObservableObject
    {
        public PeripheralVM(string id) { Id = id; }
        public string Id { get; }

        private string _name = "", _glyph = "", _percentText = "";
        private double _percent;
        public string Name { get => _name; set => Set(ref _name, value); }
        public string Glyph { get => _glyph; set => Set(ref _glyph, value); }
        public string PercentText { get => _percentText; set => Set(ref _percentText, value); }
        public double Percent { get => _percent; set => Set(ref _percent, value); }

        public void Update(PeripheralReading r)
        {
            Name = r.Name;
            Glyph = WidgetRenderer.DeviceGlyph(r.Kind);
            Percent = r.Percent;
            PercentText = r.Percent.ToString("0", Fmt.Pl) + " %";
        }
    }

    public sealed class BatteryVM : ObservableObject
    {
        private string _name = "", _healthText = "", _healthSub = "", _cyclesText = "", _chargeText = "",
                       _chargeSub = "", _powerText = "", _powerLabel = "", _timeText = "", _timeLabel = "";
        private double _chargeValue, _healthValue;

        public string Name { get => _name; set => Set(ref _name, value); }
        public string HealthText { get => _healthText; set => Set(ref _healthText, value); }
        public string HealthSub { get => _healthSub; set => Set(ref _healthSub, value); }
        public double HealthValue { get => _healthValue; set => Set(ref _healthValue, value); }
        public string CyclesText { get => _cyclesText; set => Set(ref _cyclesText, value); }
        public string ChargeText { get => _chargeText; set => Set(ref _chargeText, value); }
        public string ChargeSub { get => _chargeSub; set => Set(ref _chargeSub, value); }
        public double ChargeValue { get => _chargeValue; set => Set(ref _chargeValue, value); }
        public string PowerText { get => _powerText; set => Set(ref _powerText, value); }
        public string PowerLabel { get => _powerLabel; set => Set(ref _powerLabel, value); }
        public string TimeText { get => _timeText; set => Set(ref _timeText, value); }
        public string TimeLabel { get => _timeLabel; set => Set(ref _timeLabel, value); }

        // Kafelki pokazywane tylko, gdy bateria podaje te dane (np. wielu producentów nie podaje cykli)
        private bool _hasHealth, _hasCycles, _hasCharge, _hasTime;
        public bool HasHealth { get => _hasHealth; private set => Set(ref _hasHealth, value); }
        public bool HasCycles { get => _hasCycles; private set => Set(ref _hasCycles, value); }
        public bool HasCharge { get => _hasCharge; private set => Set(ref _hasCharge, value); }
        public bool HasTime { get => _hasTime; private set => Set(ref _hasTime, value); }

        public void Update(BatteryReading b)
        {
            if (b.HealthPercent.HasValue) HasHealth = true;
            if (b.CycleCount is > 0) HasCycles = true;
            if (b.ChargePercent.HasValue) HasCharge = true;
            if (b.TimeEstimate.HasValue) HasTime = true;

            Name = string.IsNullOrWhiteSpace(b.Name) ? "" : b.Name!;

            HealthText = Fmt.Percent(b.HealthPercent);
            HealthValue = Math.Clamp(b.HealthPercent ?? 0, 0, 100);
            HealthSub = b.FullChargeWh.HasValue && b.DesignWh.HasValue
                ? Loc.F("BatOfDesign", Fmt.Wh(b.FullChargeWh.Value), Fmt.Wh(b.DesignWh.Value))
                : b.FullChargeWh.HasValue ? Loc.F("BatFull", Fmt.Wh(b.FullChargeWh.Value)) : Loc.T("BatCapNA");

            CyclesText = b.CycleCount is > 0 ? b.CycleCount.Value.ToString(Fmt.Pl) : Loc.T("NotAvailable");

            ChargeText = Fmt.Percent(b.ChargePercent);
            ChargeValue = Math.Clamp(b.ChargePercent ?? 0, 0, 100);
            ChargeSub = b.IsCharging ? Loc.T("BatCharging")
                      : b.IsDischarging ? Loc.T("BatOnBattery")
                      : b.OnAcPower ? Loc.T("BatPlugged")
                      : "";
            if (b.RemainingWh.HasValue) ChargeSub += (ChargeSub.Length > 0 ? " · " : "") + Fmt.Wh(b.RemainingWh.Value);

            if (b.IsDischarging)
            {
                PowerLabel = Loc.T("BatDraw");
                PowerText = Fmt.WattsUnit(b.DischargeW);
            }
            else if (b.IsCharging)
            {
                PowerLabel = Loc.T("BatChargePower");
                PowerText = Fmt.WattsUnit(b.ChargeW);
            }
            else
            {
                PowerLabel = Loc.T("BatPower");
                PowerText = "0 W";
            }

            TimeLabel = b.TimeLabel;
            TimeText = (b.IsDischarging || b.IsCharging) ? Fmt.Duration(b.TimeEstimate) : "—";
        }
    }

    /// <summary>Wpis w dzienniku zdarzeń tej sesji.</summary>
    public sealed class EventVM
    {
        public EventVM(string text) { Text = text; TimeText = DateTime.Now.ToString("HH:mm:ss", Fmt.Pl); }
        public string TimeText { get; }
        public string Text { get; }
    }

    public sealed class MainViewModel : ObservableObject
    {
        private static Color TotalColor => ThemeManager.TotalColor;

        private readonly Dictionary<string, ComponentVM> _byId = new();
        private int _gpuColorIdx, _cpuColorIdx;

        public ObservableCollection<ComponentVM> Components { get; } = new();
        public BatteryVM Battery { get; } = new();
        /// <summary>Zdrowie dysków (SMART) - odświeżane w tle co kilka minut.</summary>
        public DrivesVM Drives { get; } = new();
        public PowerChart? Chart { get; set; }

        private string _totalNumber = "", _totalLabel = "", _trayText = "Watted";
        private bool _hasTotal, _hasBattery, _isLoading = true, _showPawnIo, _showAdmin, _showError;
        private string _errorText = "";

        public string TotalNumber { get => _totalNumber; set => Set(ref _totalNumber, value); }
        public string TotalLabel { get => _totalLabel; set => Set(ref _totalLabel, value); }
        public bool HasTotal { get => _hasTotal; set { if (Set(ref _hasTotal, value)) Raise(nameof(NoTotal)); } }
        public bool NoTotal => !_hasTotal;
        public bool HasBattery { get => _hasBattery; set => Set(ref _hasBattery, value); }
        public bool IsLoading { get => _isLoading; set => Set(ref _isLoading, value); }
        public bool ShowPawnIoBanner { get => _showPawnIo; set => Set(ref _showPawnIo, value); }
        public bool ShowAdminBanner { get => _showAdmin; set => Set(ref _showAdmin, value); }
        public bool ShowErrorBanner { get => _showError; set => Set(ref _showError, value); }
        public string ErrorText { get => _errorText; set => Set(ref _errorText, value); }
        public string TrayText { get => _trayText; private set => Set(ref _trayText, value); }

        private bool _pawnIoBusy;
        private string _pawnIoStatus = "";
        public bool PawnIoBusy { get => _pawnIoBusy; set { if (Set(ref _pawnIoBusy, value)) Raise(nameof(PawnIoIdle)); } }
        public bool PawnIoIdle => !_pawnIoBusy;
        public string PawnIoStatus { get => _pawnIoStatus; set => Set(ref _pawnIoStatus, value); }

        /// <summary>Pierwszy ekran: model komputera i szczegóły części (tworzy go MainWindow, gdy zna ustawienia).</summary>
        public HardwareVM? Hardware { get; set; }

        public SpecsVM Specs { get; } = new();
        public PersonalizeVM? Personalize { get; set; }

        public string VersionText { get; } = "v" + UpdateChecker.Current.ToString(3);

        private string _chartTitle = "";
        public string ChartTitle { get => _chartTitle; set => Set(ref _chartTitle, value); }

        /// <summary>Ustawienia (do powiązań w oknie ustawień).</summary>
        public SettingsVM? Settings { get; set; }

        public HistoryVM History { get; } = new();

        // --- nowa wersja na GitHubie
        private bool _updateAvailable;
        private string _updateText = "", _updateUrl = "", _updateTag = "";
        public bool UpdateAvailable { get => _updateAvailable; set => Set(ref _updateAvailable, value); }
        public string UpdateText { get => _updateText; set => Set(ref _updateText, value); }
        public string UpdateUrl { get => _updateUrl; set => Set(ref _updateUrl, value); }
        public string UpdateTag { get => _updateTag; set => Set(ref _updateTag, value); }
        /// <summary>Wydanie ma instalator - można zaktualizować z programu.</summary>
        private bool _updateCanInstall, _updateBusy;
        private string _updateProgress = "";
        public bool UpdateCanInstall { get => _updateCanInstall; set { if (Set(ref _updateCanInstall, value)) Raise(nameof(UpdateCannotInstall)); } }
        public bool UpdateCannotInstall => !_updateCanInstall;
        public bool UpdateBusy { get => _updateBusy; set { if (Set(ref _updateBusy, value)) Raise(nameof(UpdateIdle)); } }
        public bool UpdateIdle => !_updateBusy;
        public string UpdateProgress { get => _updateProgress; set => Set(ref _updateProgress, value); }

        /// <summary>Dziennik zdarzeń tej sesji (najnowsze na górze, tylko w pamięci).</summary>
        public ObservableCollection<EventVM> Events { get; } = new();
        public bool HasEvents => Events.Count > 0;

        public void AddEvent(string text)
        {
            Events.Insert(0, new EventVM(text));
            while (Events.Count > 60) Events.RemoveAt(Events.Count - 1);
            Raise(nameof(HasEvents));
        }





        public ObservableCollection<PeripheralVM> Peripherals { get; } = new();
        private bool _hasPeripherals;
        public bool HasPeripherals { get => _hasPeripherals; private set => Set(ref _hasPeripherals, value); }

        private void UpdatePeripherals(List<PeripheralReading> list)
        {
            var ids = list.Select(p => p.Id).ToList();
            if (!ids.SequenceEqual(Peripherals.Select(p => p.Id)))
            {
                var old = Peripherals.ToDictionary(p => p.Id);
                Peripherals.Clear();
                foreach (var r in list) Peripherals.Add(old.TryGetValue(r.Id, out var vm) ? vm : new PeripheralVM(r.Id));
            }
            for (int i = 0; i < list.Count; i++) Peripherals[i].Update(list[i]);
            HasPeripherals = Peripherals.Count > 0;
        }

        /// <summary>Strona: "home", "power", "personalize" (Wygląd), "history", "tests", "tools" albo "settings".</summary>
        private string _viewTab = "home";
        private string _lookTab = "sets";
        /// <summary>
        /// Dział strony Wygląd, ułożone według miejsca na ekranie. Motyw: sets (gotowe zestawy), app (styl i kolory). Pasek zadań: taskbar (kształt),
        /// buttons (ikony i przyciski), tray (zegar i zasobnik), bar (odczyty Watted), shelf (półka na pliki). Start i pulpit: start, wall (tapeta i ikony),
        /// desk (widżety). Ekran: sound (głośność i jasność), overlay (nakładka), oled. Okna: explorer (okna i pliki), window (okno Watted).
        /// </summary>
        public static readonly string[] LookTabs = { "sets", "app", "taskbar", "buttons", "tray", "bar", "shelf", "start", "wall", "desk", "sound", "overlay", "oled", "explorer", "window" };
        public string LookTab
        {
            get => _lookTab;
            set { if (Set(ref _lookTab, LookTabs.Contains(value) ? value : "sets")) Raise(nameof(UnsavedBar)); }
        }

        public string ViewTab
        {
            get => _viewTab;
            set
            {
                if (value is not ("home" or "power" or "personalize" or "history" or "tests" or "tools" or "settings")) value = "home";
                if (!Set(ref _viewTab, value)) return;
                Raise(nameof(IsHomeView));
                Raise(nameof(IsHistoryView));
                Raise(nameof(IsPowerView));
                Raise(nameof(IsPersonalizeView));
                Raise(nameof(IsSettingsView));
                Raise(nameof(IsTestsView));
                Raise(nameof(IsToolsView));
                Raise(nameof(PageTitle));
            }
        }
        public bool IsHomeView => _viewTab == "home";
        public bool IsHistoryView => _viewTab == "history";
        public bool IsPowerView => _viewTab == "power";
        public bool IsPersonalizeView => _viewTab == "personalize";
        public bool IsSettingsView => _viewTab == "settings";
        public bool IsTestsView => _viewTab == "tests";
        public bool IsToolsView => _viewTab == "tools";

        // --- niezapisane zmiany (pasek "Zapisz / Cofnij" na stronie Wygląd)
        private bool _personalizeUnsaved;
        public bool PersonalizeUnsaved { get => _personalizeUnsaved; set { if (Set(ref _personalizeUnsaved, value)) Raise(nameof(UnsavedBar)); } }
        /// <summary>Pasek "Zapisz" na dole strony; edytor menu Start ma własny przycisk, bo pasek zasłaniałby opcje.</summary>
        public bool UnsavedBar => _personalizeUnsaved && _lookTab != "start";

        public string PageTitle => _viewTab == "home" && Specs.ComputerName.Length > 0 ? Specs.ComputerName : Loc.T(_viewTab switch
        {
            "power" => "NavPower",
            "personalize" => "NavPersonalize",
            "history" => "NavStats",
            "tests" => "NavTests",
            "tools" => "NavTools",
            "settings" => "NavSettings",
            _ => "NavHome",
        });

        /// <summary>Po zmianie języka.</summary>
        public void RaisePageTexts()
        {
            Raise(nameof(PageTitle));
        }

        /// <summary>Zakładka Zasilanie (tworzy ją MainWindow).</summary>
        public PowerVM? Power { get; set; }

        /// <summary>Zakładki z modułów (tworzy je MainWindow): widok modułu albo karta z propozycją pobrania.</summary>
        public ModuleSlotVM? TestsSlot { get; set; }
        public ModuleSlotVM? ToolsSlot { get; set; }
        /// <summary>Lista modułów w Ustawieniach → Zaawansowane.</summary>
        public System.Collections.Generic.IReadOnlyList<ModuleSlotVM> Modules { get; set; } = System.Array.Empty<ModuleSlotVM>();

        /// <summary>Po zmianie motywu: kolor linii "Łącznie" musi być czytelny na nowym tle.</summary>
        private static Color ColorOf(ComponentKind kind, int index) => kind switch
        {
            ComponentKind.Cpu => ThemeManager.CpuShade(index),
            ComponentKind.Rest => ThemeManager.RestColor,
            _ => ThemeManager.GpuShade(index),
        };

        /// <summary>Nowy styl albo akcent: kolory podzespołów na kartach, w pierścieniu i na wykresie.</summary>
        public void OnThemeChanged()
        {
            Chart?.SetSeriesColor("total", TotalColor);
            int cpu = 0, gpu = 0;
            foreach (var c in Components)
            {
                var color = ColorOf(c.Kind, c.Kind == ComponentKind.Cpu ? cpu++ : c.Kind == ComponentKind.Rest ? 0 : gpu++);
                c.SetColor(color);
                Chart?.SetSeriesColor(c.Id, color);
            }
        }

        public bool PawnIoInstalled { get; set; } = true;

        private int _ticks;

        /// <summary>
        /// Przyjmuje nowy odczyt. Gdy okno jest ukryte (render = false), aktualizuje tylko historię
        /// wykresu i podpowiedź w zasobniku - bez przeliczania i rysowania interfejsu.
        /// </summary>
        public void Apply(Snapshot snap, bool render)
        {
            if (snap.Initializing)
            {
                // wczesny odczyt: na razie tylko bateria
                if (render)
                {
                    HasBattery = snap.Battery != null;
                    if (snap.Battery != null) Battery.Update(snap.Battery);
                }
                return;
            }

            _ticks++;

            // --- wykres (historia musi rosnąć także w tle)
            if (Chart != null)
            {
                var values = new Dictionary<string, double?>(snap.Components.Count + 1);
                foreach (var r in snap.Components)
                {
                    if (r.Watts.HasValue)
                        Chart.GetOrAdd(r.Id, ShortName(r), GetVm(r).Color, dashed: r.IsEstimate);
                    values[r.Id] = r.Watts;
                }
                if (snap.TotalWatts.HasValue) Chart.GetOrAdd("total", Loc.T("ChartTotal"), TotalColor, dashed: true);
                values["total"] = snap.TotalWatts;
                Chart.Push(values, redraw: render, steps: snap.Steps(Settings?.RefreshSeconds ?? 1), gap: snap.AfterGap);
            }

            Hardware?.Record(snap);

            // --- podpowiedź ikony w zasobniku
            TrayText = BuildTrayText(snap);

            if (render) Render(snap);
        }

        /// <summary>Odświeża widok (karty, sumę, baterię, komunikaty) na podstawie odczytu.</summary>
        public void Render(Snapshot snap)
        {
            if (snap.Initializing) return;
            IsLoading = false;

            // --- komponenty
            var wanted = new List<ComponentVM>(snap.Components.Count);
            foreach (var r in snap.Components)
            {
                var vm = GetVm(r);
                vm.Update(r);
                wanted.Add(vm);
            }
            Specs.Tick();

            if (!wanted.SequenceEqual(Components))
            {
                Components.Clear();
                foreach (var vm in wanted) Components.Add(vm);
            }

            // --- suma
            HasTotal = snap.TotalWatts.HasValue;
            TotalNumber = snap.TotalWatts.HasValue ? Fmt.Watts(snap.TotalWatts.Value) : "";
            TotalLabel = snap.TotalLabel;

            // --- bateria
            HasBattery = snap.Battery != null;
            if (snap.Battery != null) Battery.Update(snap.Battery);

            // --- urządzenia Bluetooth
            UpdatePeripherals(snap.Peripherals);

            if (IsHomeView) Hardware?.Update(snap);

            // --- komunikaty
            // pobór może przyjść z licznika Windows, ale temperatura i taktowanie i tak potrzebują sterownika
            ShowPawnIoBanner = (!PawnIoInstalled && (snap.CpuPowerMissing || snap.CpuSensorsLimited) && _ticks > 2) || PawnIoBusy;
            ShowErrorBanner = !string.IsNullOrEmpty(snap.HardwareError);
            ErrorText = snap.HardwareError != null ? Loc.T("SensorInitError") + snap.HardwareError : "";
        }

        private ComponentVM GetVm(ComponentReading r)
        {
            if (!_byId.TryGetValue(r.Id, out var vm))
            {
                vm = new ComponentVM(r.Id, r.Kind, PickColor(r));
                _byId[r.Id] = vm;
            }
            return vm;
        }

        private Color PickColor(ComponentReading r) => r.Kind switch
        {
            ComponentKind.Cpu => ColorOf(r.Kind, _cpuColorIdx++),
            ComponentKind.Rest => ColorOf(r.Kind, 0),
            _ => ColorOf(r.Kind, _gpuColorIdx++),
        };

        private static string ShortName(ComponentReading r) => r.Kind switch
        {
            ComponentKind.Cpu => "CPU",
            ComponentKind.Rest => Loc.T("ChartRest"),
            _ => (r.IsIntegratedGpu ? "iGPU " : "") + r.Name
                    .Replace("NVIDIA ", "", StringComparison.OrdinalIgnoreCase)
                    .Replace("GeForce ", "", StringComparison.OrdinalIgnoreCase)
                    .Replace("AMD ", "", StringComparison.OrdinalIgnoreCase)
                    .Replace("Intel ", "", StringComparison.OrdinalIgnoreCase),
        };

        private static string BuildTrayText(Snapshot snap)
        {
            var parts = new List<string>();
            foreach (var r in snap.Components)
            {
                if (r.Kind == ComponentKind.Rest || r.IsIntegratedGpu || !r.Watts.HasValue) continue;
                parts.Add((r.Kind == ComponentKind.Cpu ? "CPU" : "GPU") + " " + Fmt.Watts(r.Watts.Value) + " W");
            }
            var total = snap.TotalWatts.HasValue ? Fmt.Watts(snap.TotalWatts.Value) + " W" : Fmt.NoData;
            var text = $"Watted: {total}";
            if (parts.Count > 0) text += "\n" + string.Join(" · ", parts);
            if (snap.Battery?.ChargePercent is { } pct) text += $"\n{Loc.T("TrayBattery")} {pct.ToString("0", Fmt.Pl)} %";
            return text.Length > 127 ? text[..127] : text;
        }
    }
}
