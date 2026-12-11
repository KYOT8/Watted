using System;
using System.Linq;
using System.Runtime.CompilerServices;
using Watted.Core;

namespace Watted.UI
{
    /// <summary>
    /// Ustawienia widoczne w oknie. Każda zmiana zapisuje się od razu
    /// i wywołuje <see cref="Changed"/> z nazwą zmienionej opcji.
    /// </summary>
    public sealed class SettingsVM : ObservableObject
    {
        private readonly AppSettings _s;

        public event Action<string>? Changed;

        public SettingsVM(AppSettings settings) { _s = settings; }

        public AppSettings Model => _s;

        private void Update<T>(T current, T value, Action<T> assign, [CallerMemberName] string? name = null)
        {
            if (Equals(current, value)) return;
            assign(value);
            _s.Save();
            Raise(name!);
            Changed?.Invoke(name!);
        }

        // --- zakładka okna ustawień (nie zapisywana)
        private string _tab = "general";
        public string Tab { get => _tab; set => Set(ref _tab, value); }

        // --- ogólne
        public string Language { get => _s.Language; set => Update(_s.Language, value, v => _s.Language = v); }
        public string Theme { get => _s.Theme; set => Update(_s.Theme, value, v => _s.Theme = v); }
        public bool AlwaysOnTop { get => _s.AlwaysOnTop; set => Update(_s.AlwaysOnTop, value, v => _s.AlwaysOnTop = v); }
        public bool ShowChart
        {
            get => _s.ShowChart;
            set { Update(_s.ShowChart, value, v => _s.ShowChart = v); Raise(nameof(ChartVisible)); }
        }

        /// <summary>Tryb eksperta (przełącznik obok zakładek).</summary>
        public bool ExpertMode
        {
            get => _s.ExpertMode;
            set { Update(_s.ExpertMode, value, v => _s.ExpertMode = v); Raise(nameof(ChartVisible)); }
        }

        /// <summary>Wykres na stronie głównej tylko w trybie eksperta.</summary>
        public bool ChartVisible => _s.ShowChart && _s.ExpertMode;
        public int ChartMinutes { get => _s.ChartMinutes; set => Update(_s.ChartMinutes, value, v => _s.ChartMinutes = v); }
        public int RefreshSeconds { get => _s.RefreshSeconds; set => Update(_s.RefreshSeconds, value, v => _s.RefreshSeconds = v); }
        public bool MinimizeToTray { get => _s.MinimizeToTray; set => Update(_s.MinimizeToTray, value, v => _s.MinimizeToTray = v); }
        public bool CloseToTray { get => _s.CloseToTray; set => Update(_s.CloseToTray, value, v => _s.CloseToTray = v); }

        // --- ikona przy zegarze
        public bool TrayAlwaysVisible { get => _s.TrayAlwaysVisible; set => Update(_s.TrayAlwaysVisible, value, v => _s.TrayAlwaysVisible = v); }
        public string TrayValue { get => _s.TrayValue; set => Update(_s.TrayValue, value, v => _s.TrayValue = v); }
        public string TrayStyle { get => _s.TrayStyle; set => Update(_s.TrayStyle, value, v => _s.TrayStyle = v); }

        // --- widżet na pasku zadań
        public bool WidgetEnabled { get => _s.WidgetEnabled; set => Update(_s.WidgetEnabled, value, v => _s.WidgetEnabled = v); }
        public string WidgetLayout { get => _s.WidgetLayout; set => Update(_s.WidgetLayout, value, v => _s.WidgetLayout = v); }
        public int WidgetFontSize { get => _s.WidgetFontSize; set => Update(_s.WidgetFontSize, Math.Clamp(value, 8, 20), v => _s.WidgetFontSize = v); }
        public bool WidgetBold { get => _s.WidgetBold; set => Update(_s.WidgetBold, value, v => _s.WidgetBold = v); }
        public string WidgetColor { get => _s.WidgetColor; set => Update(_s.WidgetColor, value, v => _s.WidgetColor = v); }
        public string WidgetLabels { get => _s.WidgetLabels; set => Update(_s.WidgetLabels, value, v => _s.WidgetLabels = v); }
        public string WidgetSeparator { get => _s.WidgetSeparator; set => Update(_s.WidgetSeparator, value, v => _s.WidgetSeparator = v); }
        public string WidgetBackground { get => _s.WidgetBackground; set => Update(_s.WidgetBackground, value, v => _s.WidgetBackground = v); }
        public int WidgetOpacity { get => _s.WidgetOpacity; set => Update(_s.WidgetOpacity, Math.Clamp(value, 10, 100), v => _s.WidgetOpacity = v); }
        public string WidgetAnchor { get => _s.WidgetAnchor; set => Update(_s.WidgetAnchor, value, v => _s.WidgetAnchor = v); }
        public int WidgetOffset { get => _s.WidgetOffset; set => Update(_s.WidgetOffset, value, v => _s.WidgetOffset = v); }
        public bool WidgetHideFullscreen { get => _s.WidgetHideFullscreen; set => Update(_s.WidgetHideFullscreen, value, v => _s.WidgetHideFullscreen = v); }

        /// <summary>Tryb przesuwania widżetu myszą (nie zapisywany).</summary>
        private bool _widgetUnlocked;
        public bool WidgetUnlocked
        {
            get => _widgetUnlocked;
            set { if (Set(ref _widgetUnlocked, value)) Changed?.Invoke(nameof(WidgetUnlocked)); }
        }

        /// <summary>Odświeża wartość po przeciągnięciu widżetu myszą.</summary>
        public void NotifyOffset() { _s.Save(); Raise(nameof(WidgetOffset)); }

        // --- wartości widżetu: wybór i kolejność ustawiane przez użytkownika
        private System.Collections.ObjectModel.ObservableCollection<WidgetItemVM>? _widgetItems;

        public System.Collections.ObjectModel.ObservableCollection<WidgetItemVM> WidgetItemList
        {
            get
            {
                if (_widgetItems == null)
                {
                    _widgetItems = new();
                    foreach (var key in _s.WidgetOrder)
                        _widgetItems.Add(new WidgetItemVM(this, key, _s.WidgetItems.Contains(key)));
                }
                return _widgetItems;
            }
        }

        internal bool CanMove(WidgetItemVM item, int dir)
        {
            int i = WidgetItemList.IndexOf(item);
            return i >= 0 && i + dir >= 0 && i + dir < WidgetItemList.Count;
        }

        internal void MoveWidgetItem(WidgetItemVM item, int dir)
        {
            if (!CanMove(item, dir)) return;
            int i = WidgetItemList.IndexOf(item);
            WidgetItemList.Move(i, i + dir);
            foreach (var it in WidgetItemList) { it.Up.Refresh(); it.Down.Refresh(); }
            SaveWidgetItems();
        }

        internal void OnWidgetItemToggled() => SaveWidgetItems();

        private void SaveWidgetItems()
        {
            _s.WidgetOrder = WidgetItemList.Select(i => i.Key).ToList();
            _s.WidgetItems = WidgetItemList.Where(i => i.IsOn).Select(i => i.Key).ToList();
            _s.Save();
            Changed?.Invoke("WidgetItems");
        }

        // --- powiadomienia
        /// <summary>Opcje baterii laptopa pokazujemy tylko tam, gdzie bateria jest.</summary>
        private bool _hasLaptopBattery;
        public bool HasLaptopBattery
        {
            get => _hasLaptopBattery;
            set { if (Set(ref _hasLaptopBattery, value)) foreach (var i in WidgetItemList) i.RaiseAvailable(); }
        }

        public string NotifyStyle { get => _s.NotifyStyle; set => Update(_s.NotifyStyle, value, v => _s.NotifyStyle = v); }
        public bool NotifyEnabled { get => _s.NotifyEnabled; set => Update(_s.NotifyEnabled, value, v => _s.NotifyEnabled = v); }
        public bool NotifyDeviceLow { get => _s.NotifyDeviceLow; set => Update(_s.NotifyDeviceLow, value, v => _s.NotifyDeviceLow = v); }
        public int NotifyDeviceLowPct { get => _s.NotifyDeviceLowPct; set => Update(_s.NotifyDeviceLowPct, value, v => _s.NotifyDeviceLowPct = v); }
        public bool NotifyBatteryLow { get => _s.NotifyBatteryLow; set => Update(_s.NotifyBatteryLow, value, v => _s.NotifyBatteryLow = v); }
        public int NotifyBatteryLowPct { get => _s.NotifyBatteryLowPct; set => Update(_s.NotifyBatteryLowPct, value, v => _s.NotifyBatteryLowPct = v); }
        public bool NotifyBatteryFull { get => _s.NotifyBatteryFull; set => Update(_s.NotifyBatteryFull, value, v => _s.NotifyBatteryFull = v); }
        public int NotifyBatteryFullPct { get => _s.NotifyBatteryFullPct; set => Update(_s.NotifyBatteryFullPct, value, v => _s.NotifyBatteryFullPct = v); }
        public bool NotifyCpuTemp { get => _s.NotifyCpuTemp; set => Update(_s.NotifyCpuTemp, value, v => _s.NotifyCpuTemp = v); }
        public int NotifyCpuTempC { get => _s.NotifyCpuTempC; set => Update(_s.NotifyCpuTempC, value, v => _s.NotifyCpuTempC = v); }
        public bool NotifyGpuTemp { get => _s.NotifyGpuTemp; set => Update(_s.NotifyGpuTemp, value, v => _s.NotifyGpuTemp = v); }
        public int NotifyGpuTempC { get => _s.NotifyGpuTempC; set => Update(_s.NotifyGpuTempC, value, v => _s.NotifyGpuTempC = v); }
        public bool NotifyPower { get => _s.NotifyPower; set => Update(_s.NotifyPower, value, v => _s.NotifyPower = v); }
        public int NotifyPowerW { get => _s.NotifyPowerW; set => Update(_s.NotifyPowerW, value, v => _s.NotifyPowerW = v); }

        // --- historia
        public bool HistoryEnabled { get => _s.HistoryEnabled; set => Update(_s.HistoryEnabled, value, v => _s.HistoryEnabled = v); }
        public int HistoryDays { get => _s.HistoryDays; set => Update(_s.HistoryDays, value, v => _s.HistoryDays = v); }
    }
}
