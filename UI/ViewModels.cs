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

    public sealed class DetailVM : ObservableObject
    {
        private string _label = "";
        private string _value = "";
        public string Label { get => _label; set => Set(ref _label, value); }
        public string Value { get => _value; set => Set(ref _value, value); }
    }

    public sealed class ComponentVM : ObservableObject
    {
        public ComponentVM(string id, Color color)
        {
            Id = id;
            Color = color;
            Brush = new SolidColorBrush(color);
            Brush.Freeze();
        }

        public string Id { get; }
        public Color Color { get; }
        public SolidColorBrush Brush { get; }
        public ObservableCollection<DetailVM> Details { get; } = new();

        private string _typeLabel = "", _name = "", _wattsNumber = "", _tempText = "", _loadText = "";
        private string? _note;
        private bool _hasWatts, _isEstimate, _showTempLoad = true;

        public string TypeLabel { get => _typeLabel; set => Set(ref _typeLabel, value); }
        public string Name { get => _name; set => Set(ref _name, value); }
        public string WattsNumber { get => _wattsNumber; set => Set(ref _wattsNumber, value); }
        public string TempText { get => _tempText; set => Set(ref _tempText, value); }
        public string LoadText { get => _loadText; set => Set(ref _loadText, value); }
        public bool IsEstimate { get => _isEstimate; set => Set(ref _isEstimate, value); }
        public bool ShowTempLoad { get => _showTempLoad; set => Set(ref _showTempLoad, value); }

        // Pole jest widoczne, jeśli choć raz miało wartość - czujnik, którego komputer
        // w ogóle nie ma, nie zajmuje miejsca na karcie (a chwilowy brak nie powoduje migania).
        private bool _showTemp, _showLoad;
        public bool ShowTemp { get => _showTemp; private set => Set(ref _showTemp, value); }
        public bool ShowLoad { get => _showLoad; private set => Set(ref _showLoad, value); }

        public string? Note
        {
            get => _note;
            set { if (Set(ref _note, value)) Raise(nameof(HasNote)); }
        }
        public bool HasNote => !string.IsNullOrEmpty(_note);

        public bool HasWatts
        {
            get => _hasWatts;
            set { if (Set(ref _hasWatts, value)) Raise(nameof(NoWatts)); }
        }
        public bool NoWatts => !_hasWatts;

        private bool _hasDetails;
        public bool HasDetails { get => _hasDetails; private set => Set(ref _hasDetails, value); }

        public void Update(ComponentReading r)
        {
            TypeLabel = r.TypeLabel.ToUpper(Fmt.Pl);
            Name = r.Name;
            HasWatts = r.Watts.HasValue;
            WattsNumber = r.Watts.HasValue ? Fmt.Watts(r.Watts.Value) : "";
            IsEstimate = r.IsEstimate;
            if (r.TemperatureC.HasValue) ShowTemp = true;
            if (r.LoadPercent.HasValue) ShowLoad = true;
            ShowTempLoad = r.Kind != ComponentKind.Rest && (ShowTemp || ShowLoad);
            TempText = Fmt.Temp(r.TemperatureC);
            LoadText = Fmt.Load(r.LoadPercent);
            Note = r.Note;

            // aktualizacja szczegółów w miejscu (bez migania)
            while (Details.Count > r.Details.Count) Details.RemoveAt(Details.Count - 1);
            for (int i = 0; i < r.Details.Count; i++)
            {
                if (i >= Details.Count) Details.Add(new DetailVM());
                Details[i].Label = r.Details[i].Label;
                Details[i].Value = Fmt.WattsUnit(r.Details[i].Watts);
            }
            HasDetails = Details.Count > 0;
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
            Glyph = TaskbarWidget.DeviceGlyph(r.Kind);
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

        public int VisibleTiles => 1 + (HasHealth ? 1 : 0) + (HasCycles ? 1 : 0) + (HasCharge ? 1 : 0) + (HasTime ? 1 : 0);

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

            TimeLabel = b.TimeLabel.ToUpper(Fmt.Pl);
            TimeText = (b.IsDischarging || b.IsCharging) ? Fmt.Duration(b.TimeEstimate) : "—";
            Raise(nameof(VisibleTiles));
        }
    }

    public sealed class MainViewModel : ObservableObject
    {
        private static readonly Color CpuColor = Color.FromRgb(0xFF, 0xB5, 0x47);
        private static readonly Color RestColor = Color.FromRgb(0x94, 0xA3, 0xB8);
        private static Color TotalColor => ThemeManager.TotalColor;
        private static readonly Color[] GpuPalette =
        {
            Color.FromRgb(0x4C, 0xC2, 0xFF),
            Color.FromRgb(0xB7, 0x94, 0xF6),
            Color.FromRgb(0x4A, 0xDE, 0x80),
            Color.FromRgb(0xF4, 0x72, 0xB6),
            Color.FromRgb(0x22, 0xD3, 0xEE),
            Color.FromRgb(0xFA, 0xCC, 0x15),
        };
        private static readonly Color[] CpuPalette =
        {
            CpuColor,
            Color.FromRgb(0xFB, 0x92, 0x3C),
        };

        private readonly Dictionary<string, ComponentVM> _byId = new();
        private int _gpuColorIdx, _cpuColorIdx;

        public ObservableCollection<ComponentVM> Components { get; } = new();
        public BatteryVM Battery { get; } = new();
        public PowerChart? Chart { get; set; }

        private string _totalNumber = "", _totalLabel = "", _trayText = "Watted";
        private bool _hasTotal, _hasBattery, _isLoading = true, _showPawnIo, _showAdmin, _showError, _isSettingsOpen;
        private string _errorText = "";
        private int _columns = 3;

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
        public bool IsSettingsOpen { get => _isSettingsOpen; set => Set(ref _isSettingsOpen, value); }
        public string TrayText { get => _trayText; private set => Set(ref _trayText, value); }

        private bool _pawnIoBusy;
        private string _pawnIoStatus = "";
        public bool PawnIoBusy { get => _pawnIoBusy; set { if (Set(ref _pawnIoBusy, value)) Raise(nameof(PawnIoIdle)); } }
        public bool PawnIoIdle => !_pawnIoBusy;
        public string PawnIoStatus { get => _pawnIoStatus; set => Set(ref _pawnIoStatus, value); }

        /// <summary>Liczba kolumn kart (zależna od szerokości okna).</summary>
        public int Columns { get => _columns; set => Set(ref _columns, Math.Max(1, value)); }

        private int _batteryColumns = 5;
        public int BatteryColumns { get => _batteryColumns; set => Set(ref _batteryColumns, Math.Max(1, value)); }

        private string _chartTitle = "";
        public string ChartTitle { get => _chartTitle; set => Set(ref _chartTitle, value); }

        /// <summary>Ustawienia (do powiązań w oknie ustawień).</summary>
        public SettingsVM? Settings { get; set; }

        public HistoryVM History { get; } = new();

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

        /// <summary>Widok główny: "live", "power" albo "history".</summary>
        private string _viewTab = "live";
        public string ViewTab
        {
            get => _viewTab;
            set
            {
                if (!Set(ref _viewTab, value)) return;
                Raise(nameof(IsLiveView));
                Raise(nameof(IsHistoryView));
                Raise(nameof(IsPowerView));
            }
        }
        public bool IsLiveView => _viewTab is not ("history" or "power");
        public bool IsHistoryView => _viewTab == "history";
        public bool IsPowerView => _viewTab == "power";

        /// <summary>Zakładka Zasilanie (tworzy ją MainWindow).</summary>
        public PowerVM? Power { get; set; }

        /// <summary>Po zmianie motywu: kolor linii "Łącznie" musi być czytelny na nowym tle.</summary>
        public void OnThemeChanged() => Chart?.SetSeriesColor("total", TotalColor);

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
                Chart.Push(values, redraw: render);
            }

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

            // --- komunikaty
            ShowPawnIoBanner = (!PawnIoInstalled && snap.CpuPowerMissing && _ticks > 2) || PawnIoBusy;
            ShowErrorBanner = !string.IsNullOrEmpty(snap.HardwareError);
            ErrorText = snap.HardwareError != null ? Loc.T("SensorInitError") + snap.HardwareError : "";
        }

        private ComponentVM GetVm(ComponentReading r)
        {
            if (!_byId.TryGetValue(r.Id, out var vm))
            {
                vm = new ComponentVM(r.Id, PickColor(r));
                _byId[r.Id] = vm;
            }
            return vm;
        }

        private Color PickColor(ComponentReading r) => r.Kind switch
        {
            ComponentKind.Cpu => CpuPalette[_cpuColorIdx++ % CpuPalette.Length],
            ComponentKind.Rest => RestColor,
            _ => GpuPalette[_gpuColorIdx++ % GpuPalette.Length],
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
