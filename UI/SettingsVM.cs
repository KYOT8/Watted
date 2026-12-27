using System;
using System.Collections.Generic;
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

        public SettingsVM(AppSettings settings)
        {
            _s = settings;
            // ekran wyboru stylu: startuje od tego, co widać, a wybór działa od razu (także przy jasnym Windows)
            if (!_s.StyleChosen && _s.StyleAuto)
            {
                _s.Style = AppStyles.Resolve(_s.Style, true, ThemeManager.SystemAppsUseLightTheme()).Key;
                _s.StyleAuto = false;
            }
        }

        public AppSettings Model => _s;

        private void Update<T>(T current, T value, Action<T> assign, [CallerMemberName] string? name = null)
        {
            if (Equals(current, value)) return;
            assign(value);
            _s.Save();
            Raise(name!);
            Changed?.Invoke(name!);
        }

        // --- wybrany dział ustawień (nie zapisywany)
        private string _tab = "look";
        public string Tab { get => _tab; set => Set(ref _tab, value); }

        // --- ogólne
        public string Language { get => _s.Language; set => Update(_s.Language, value, v => _s.Language = v); }
        /// <summary>Styl całego programu. Własny kolor akcentu nie przechodzi na nowy styl.</summary>
        public string Style
        {
            get => _s.Style;
            set
            {
                if (!AppStyles.IsKnown(value) || value == _s.Style) return;
                if (_s.Accent != "style") { _s.Accent = "style"; Raise(nameof(Accent)); }
                // wybrany styl ma być widać: nie może go zaraz zasłonić jasność z Windows
                bool autoOff = _s.StyleAuto && AppStyles.Resolve(value, true, ThemeManager.SystemAppsUseLightTheme()).Key != value;
                if (autoOff) { _s.StyleAuto = false; Raise(nameof(StyleAuto)); }
                Update(_s.Style, value, v => _s.Style = v);
            }
        }
        public bool StyleAuto
        {
            get => _s.StyleAuto;
            set
            {
                if (value && _s.StyleWindows) StyleWindows = false;   // Windows nie może iść za Watted, gdy Watted idzie za Windows
                Update(_s.StyleAuto, value, v => _s.StyleAuto = v);
            }
        }
        /// <summary>Pierwsze uruchomienie (także pierwsze po aktualizacji do 3.9): ekran wyboru stylu na całe okno.</summary>
        public bool ShowWelcome => !_s.StyleChosen;
        public void FinishWelcome()
        {
            if (_s.StyleChosen) return;
            _s.StyleChosen = true;
            _s.Save();
            Raise(nameof(ShowWelcome));
        }

        public bool StyleWindows
        {
            get => _s.StyleWindows;
            set
            {
                if (value && _s.StyleAuto) StyleAuto = false;
                Update(_s.StyleWindows, value, v => _s.StyleWindows = v);
            }
        }
        /// <summary>Menu Start zmienione według <see cref="StartMenuDesign"/>; Watted wyłącza to samo, gdy zmiany nie działają.</summary>
        public bool StartMenuStyle
        {
            get => _s.StartMenuStyle;
            set
            {
                bool saved = !DraftStartDirty;
                Update(_s.StartMenuStyle, value, v => _s.StartMenuStyle = v);
                if (saved) DraftStart = _s.StartMenuLook;
            }
        }
        /// <summary>Układ menu Start z edytora. Układ Windows to pusty tekst - wtedy Watted menu nie dotyka.</summary>
        public string StartMenuDesign
        {
            get => _s.StartMenuLook;
            set
            {
                bool saved = !DraftStartDirty;
                Update(_s.StartMenuDesign, value, v => _s.StartMenuDesign = v);
                StartMenuStyle = value.Length > 0;
                if (saved) DraftStart = _s.StartMenuLook;
            }
        }
        public bool AlwaysOnTop { get => _s.AlwaysOnTop; set => Update(_s.AlwaysOnTop, value, v => _s.AlwaysOnTop = v); }
        public string Accent { get => _s.Accent; set => Update(_s.Accent, value, v => _s.Accent = v); }

        /// <summary>Po zmianie stylu poza przełącznikami (profil wyglądu, przywrócenie Windows).</summary>
        public void RaiseStyle()
        {
            foreach (var n in new[] { nameof(Style), nameof(StyleAuto), nameof(StyleWindows), nameof(Accent) }) Raise(n);
        }

        /// <summary>Tryb eksperta (przełącznik obok zakładek).</summary>
        public bool ExpertMode
        {
            get => _s.ExpertMode;
            set { Update(_s.ExpertMode, value, v => _s.ExpertMode = v); }
        }

        public int ChartMinutes { get => _s.ChartMinutes; set => Update(_s.ChartMinutes, value, v => _s.ChartMinutes = v); }
        public int RefreshSeconds { get => _s.RefreshSeconds; set => Update(_s.RefreshSeconds, value, v => _s.RefreshSeconds = v); }
        public bool MinimizeToTray { get => _s.MinimizeToTray; set => Update(_s.MinimizeToTray, value, v => _s.MinimizeToTray = v); }
        public bool CloseToTray { get => _s.CloseToTray; set => Update(_s.CloseToTray, value, v => _s.CloseToTray = v); }

        // --- wygląd aplikacji
        public string Backdrop { get => _s.Backdrop; set => Update(_s.Backdrop, value, v => _s.Backdrop = v); }
        public string Corners { get => _s.Corners; set => Update(_s.Corners, value, v => _s.Corners = v); }
        public string Density { get => _s.Density; set => Update(_s.Density, value, v => _s.Density = v); }
        public bool SidebarCompact { get => _s.SidebarCompact; set => Update(_s.SidebarCompact, value, v => _s.SidebarCompact = v); }
        public int UiScale { get => _s.UiScale; set => Update(_s.UiScale, Math.Clamp(value, 80, 140), v => _s.UiScale = v); }
        public bool UiAnimations { get => _s.UiAnimations; set => Update(_s.UiAnimations, value, v => _s.UiAnimations = v); }
        public bool UiSplash { get => _s.UiSplash; set => Update(_s.UiSplash, value, v => _s.UiSplash = v); }

        // --- automatyczny tryb ciemny Windows
        public bool AutoDark
        {
            get => _s.AutoDark;
            set { Update(_s.AutoDark, value, v => _s.AutoDark = v); RaiseAutoDark(); }
        }
        public string AutoDarkFrom
        {
            get => _s.AutoDarkFrom;
            set { if (DarkSchedule.TryParse(value, out var t)) { Update(_s.AutoDarkFrom, DarkSchedule.Format(t), v => _s.AutoDarkFrom = v); RaiseAutoDark(); } }
        }
        public string AutoDarkTo
        {
            get => _s.AutoDarkTo;
            set { if (DarkSchedule.TryParse(value, out var t)) { Update(_s.AutoDarkTo, DarkSchedule.Format(t), v => _s.AutoDarkTo = v); RaiseAutoDark(); } }
        }

        /// <summary>Co teraz robi harmonogram ("Teraz ciemny, jasny od 07:00").</summary>
        public string AutoDarkStatus
        {
            get
            {
                if (!_s.AutoDark) return "";
                var from = DarkSchedule.ParseOr(_s.AutoDarkFrom, TimeSpan.FromHours(20));
                var to = DarkSchedule.ParseOr(_s.AutoDarkTo, TimeSpan.FromHours(7));
                if (from == to) return Loc.T("PzAutoDarkSame");
                return DarkSchedule.IsDark(DateTime.Now.TimeOfDay, from, to)
                    ? Loc.F("PzAutoDarkNowDark", DarkSchedule.Format(to))
                    : Loc.F("PzAutoDarkNowLight", DarkSchedule.Format(from));
            }
        }

        public void RaiseAutoDark() => Raise(nameof(AutoDarkStatus));
        public string StartPage { get => _s.StartPage; set => Update(_s.StartPage, value, v => _s.StartPage = v); }

        /// <summary>Tło Mica/Akryl działa od Windows 11 22H2.</summary>
        public bool BackdropSupported => Environment.OSVersion.Version.Build >= 22621;

        // --- kształt paska zadań Windows
        public string TbShape
        {
            get => _s.TbShape;
            set { Update(_s.TbShape, value, v => _s.TbShape = v); RaiseWidgetPlace(); }
        }
        /// <summary>Zasobnik Watted: kto go rysuje, co pokazuje i jak wygląda zegar (<see cref="TrayDesign"/>).</summary>
        public string TrayLook
        {
            get => _s.TrayLook ?? "";
            set
            {
                bool saved = !DraftTrayDirty;
                Update(_s.TrayLook, value, v => _s.TrayLook = v);
                if (saved) DraftTrayLook = value;
            }
        }
        public string PingHost { get => _s.PingHost; set => Update(_s.PingHost, value, v => _s.PingHost = v); }
        public int TbRadius { get => _s.TbRadius; set => Update(_s.TbRadius, Math.Clamp(value, 0, 40), v => _s.TbRadius = v); }
        public int TbMargin { get => _s.TbMargin; set => Update(_s.TbMargin, Math.Clamp(value, 0, 24), v => _s.TbMargin = v); }
        /// <summary>Zegar i zasobnik przy wyspie: "island" (osobna wyspa) albo "hidden".</summary>
        public string TbTray { get => _s.TbTray; set { Update(_s.TbTray, value, v => _s.TbTray = v); RaiseWidgetPlace(); } }

        /// <summary>Gdzie jest widżet: "tray" (przy zegarze), "left" (przy lewej krawędzi), "beside" (za ikonami aplikacji) albo "off".</summary>
        public string WidgetPlace
        {
            get => _s.WidgetEnabled ? OwnPlace : "off";
            set
            {
                if (value == WidgetPlace) return;
                if (value != "off" && value != OwnPlace) WidgetAnchor = value;
                WidgetEnabled = value != "off";
            }
        }

        /// <summary>Wybrane miejsce, o ile ten kształt paska je ma (<see cref="BarLook.PlaceOf"/>).</summary>
        private string OwnPlace => !InBar ? (_s.WidgetAnchor == "left" ? "left" : "tray") : BarLook.PlaceOf(_s) switch { BarPlace.Left => "left", BarPlace.Icons => "beside", _ => "tray" };

        // miejsca, których ten kształt paska nie ma, znikają z listy
        public bool PlaceTray => !InBar || BarLook.Places(_s).Contains(BarPlace.Tray);
        public bool PlaceBeside => InBar && BarLook.Places(_s).Contains(BarPlace.Icons);
        public bool PlaceLeft => !InBar || BarLook.Places(_s).Contains(BarPlace.Left);

        /// <summary>Widżet jest na pasku (opcje wyglądu mają sens).</summary>
        public bool WidgetActive => _s.WidgetEnabled;
        /// <summary>Jest co ustawiać w dwóch liniach i czym oddzielać.</summary>
        public bool WidgetMany => _s.WidgetItems.Count > 1;

        private void RaiseWidgetPlace()
        {
            Raise(nameof(WidgetPlace));
            Raise(nameof(WidgetActive));
            Raise(nameof(PlaceTray));
            Raise(nameof(PlaceBeside));
            Raise(nameof(PlaceLeft));
        }

        /// <summary>Więcej niż jeden ekran - bez tego opcje dla pasków na innych ekranach nic nie zmieniają.</summary>
        public bool ManyMonitors => System.Windows.Forms.SystemInformation.MonitorCount > 1;

        /// <summary>Zmiany w samym pasku (dok, wyspa, zegar, widżet za ikonami) - Windows 11 na procesorach x64.</summary>
        public bool InBar => StartMenuHost.Supported;
        public bool TbAllMonitors { get => _s.TbAllMonitors; set => Update(_s.TbAllMonitors, value, v => _s.TbAllMonitors = v); }

        // --- szkic kształtu paska (Personalizacja): podgląd najpierw, na pasek dopiero po "Zastosuj"
        private string _dShape = "default", _dTray = "island";
        private int _dRadius = 12, _dMargin = 4;
        private bool _dAll = true;
        private string _dStart = "";

        /// <summary>Zmiana szkicu - odświeżenie podglądu.</summary>
        public event Action? DraftChanged;

        public void LoadDraft()
        {
            _dShape = _s.TbShape;
            _dTray = _s.TbTray;
            _dRadius = _s.TbRadius;
            _dMargin = _s.TbMargin;
            _dAll = _s.TbAllMonitors;
            _dStart = _s.StartMenuLook;
            _dTrayLook = TrayLook;
            RaiseDraft();
        }

        private void RaiseDraft()
        {
            foreach (var n in new[] { nameof(DraftShape), nameof(DraftTray), nameof(DraftRadius), nameof(DraftMargin), nameof(DraftAllMonitors),
                                      nameof(DraftShaped), nameof(DraftIsPill), nameof(DraftIsDock), nameof(DraftRadiusSteps), nameof(DraftRadiusStep), nameof(ManyMonitors), nameof(ShapeMonitors), nameof(DraftStart), nameof(DraftStartDirty), nameof(DraftTrayLook), nameof(DraftDirty) })
                Raise(n);
            DraftChanged?.Invoke();
        }

        public string DraftShape { get => _dShape; set { if (Set(ref _dShape, value)) RaiseDraft(); } }
        public string DraftTray { get => _dTray; set { if (Set(ref _dTray, value)) RaiseDraft(); } }
        public int DraftRadius { get => _dRadius; set { if (Set(ref _dRadius, Math.Clamp(value, 0, 40))) RaiseDraft(); } }
        public int DraftMargin { get => _dMargin; set { if (Set(ref _dMargin, Math.Clamp(value, 0, 24))) RaiseDraft(); } }
        /// <summary>Zaokrąglenia, które na pasku tej wysokości czymś się różnią; ostatnie to pełne półkole.</summary>
        public string DraftRadiusSteps => BarLook.Roundings(_dMargin);
        public int DraftRadiusStep { get => _dRadius >= BarLook.RoundLimit(_dMargin) ? 40 : _dRadius; set => DraftRadius = value; }
        public bool DraftAllMonitors { get => _dAll; set { if (Set(ref _dAll, value)) RaiseDraft(); } }
        public bool DraftShaped => _dShape != "default";
        /// <summary>Pytanie o kształt na pozostałych monitorach ma sens tylko, gdy są i gdy pasek ma swój kształt.</summary>
        public bool ShapeMonitors => ManyMonitors && DraftShaped;
        public bool DraftIsPill => _dShape == "pill";
        public bool DraftIsDock => _dShape == "dock";

        /// <summary>Pasek ze szkicem: tyle, ile potrzebuje podgląd.</summary>
        internal AppSettings DraftBar() => new()
        {
            TbShape = _dShape, TbTray = _dTray, TbRadius = _dRadius, TbMargin = _dMargin, TrayLook = _dTrayLook,
            WidgetAnchor = _s.WidgetAnchor, WidgetEnabled = _s.WidgetEnabled, StartIcon = _s.StartIcon,
        };

        /// <summary>Układ menu Start z edytora; w prawdziwym menu dopiero po zapisaniu.</summary>
        public string DraftStart
        {
            get => _dStart;
            set { if (Set(ref _dStart, value)) { Raise(nameof(DraftStartDirty)); Raise(nameof(DraftDirty)); } }
        }
        public bool DraftStartDirty => _dStart != _s.StartMenuLook;

        /// <summary>Zasobnik z edytora; na pasku dopiero po zapisaniu.</summary>
        public string DraftTrayLook
        {
            get => _dTrayLook;
            set { if (Set(ref _dTrayLook, value)) Raise(nameof(DraftDirty)); }
        }
        private string _dTrayLook = "";
        private bool DraftTrayDirty => _dTrayLook != TrayLook;

        /// <summary>Szkic różni się od tego, co jest na pasku i w menu Start.</summary>
        public bool DraftDirty => DraftStartDirty || DraftTrayDirty || _dShape != _s.TbShape || _dTray != _s.TbTray || _dRadius != _s.TbRadius
                                  || _dMargin != _s.TbMargin || _dAll != _s.TbAllMonitors;

        /// <summary>Szkic na prawdziwy pasek (zapis ustawień).</summary>
        public void ApplyDraft()
        {
            TbTray = _dTray;
            TbRadius = _dRadius;
            TbMargin = _dMargin;
            TbAllMonitors = _dAll;
            TbShape = _dShape;
            if (DraftStartDirty) StartMenuDesign = _dStart;
            if (DraftTrayDirty) TrayLook = _dTrayLook;
            RaiseDraft();
        }

        // --- ikona przycisku Start
        public string StartIcon
        {
            get => _s.StartIcon;
            set { Update(_s.StartIcon, value, v => _s.StartIcon = v); Raise(nameof(StartIconIsLetter)); Raise(nameof(StartIconIsCustom)); Raise(nameof(StartIconOn)); }
        }
        public bool StartIconOn => _s.StartIcon != "default";
        public bool StartIconIsLetter => _s.StartIcon == "letter";
        public bool StartIconIsCustom => _s.StartIcon == "custom";
        public string StartIconTile { get => _s.StartIconTile; set => Update(_s.StartIconTile, value, v => _s.StartIconTile = v); }
        public string StartIconLetter
        {
            get => _s.StartIconLetter;
            set
            {
                var v = (value ?? "").Trim();
                if (v.Length > 2) v = v[..2];
                Update(_s.StartIconLetter, v, x => _s.StartIconLetter = x);
                Raise(nameof(StartIconLetterPreview));
            }
        }
        public string StartIconLetterPreview => _s.StartLetterOrDefault;
        public string StartIconPath
        {
            get => _s.StartIconPath;
            set { Update(_s.StartIconPath, value ?? "", v => _s.StartIconPath = v); Raise(nameof(StartIconFileName)); }
        }
        public string StartIconFileName => string.IsNullOrEmpty(_s.StartIconPath) ? "" : System.IO.Path.GetFileName(_s.StartIconPath);

        // --- ikona przy zegarze
        public bool TrayAlwaysVisible { get => _s.TrayAlwaysVisible; set => Update(_s.TrayAlwaysVisible, value, v => _s.TrayAlwaysVisible = v); }
        public string TrayValue { get => _s.TrayValue; set { Update(_s.TrayValue, value, v => _s.TrayValue = v); Raise(nameof(TrayNumber)); } }
        /// <summary>Na ikonie jest liczba, a nie logo - tylko ona ma kolor do wyboru.</summary>
        public bool TrayNumber => _s.TrayValue != "logo";
        public string TrayStyle { get => _s.TrayStyle; set => Update(_s.TrayStyle, value, v => _s.TrayStyle = v); }

        // --- widżet na pasku zadań
        public bool WidgetEnabled
        {
            get => _s.WidgetEnabled;
            set { Update(_s.WidgetEnabled, value, v => _s.WidgetEnabled = v); RaiseWidgetPlace(); }
        }
        public string WidgetLayout { get => _s.WidgetLayout; set => Update(_s.WidgetLayout, value, v => _s.WidgetLayout = v); }
        public int WidgetFontSize { get => _s.WidgetFontSize; set => Update(_s.WidgetFontSize, Math.Clamp(value, 8, 20), v => _s.WidgetFontSize = v); }
        public bool WidgetBold { get => _s.WidgetBold; set => Update(_s.WidgetBold, value, v => _s.WidgetBold = v); }
        public string WidgetColor { get => _s.WidgetColor; set => Update(_s.WidgetColor, value, v => _s.WidgetColor = v); }
        public string WidgetLabels { get => _s.WidgetLabels; set => Update(_s.WidgetLabels, value, v => _s.WidgetLabels = v); }
        public string WidgetSeparator { get => _s.WidgetSeparator; set => Update(_s.WidgetSeparator, value, v => _s.WidgetSeparator = v); }
        public string WidgetBackground { get => _s.WidgetBackground; set => Update(_s.WidgetBackground, value, v => _s.WidgetBackground = v); }
        public int WidgetOpacity { get => _s.WidgetOpacity; set => Update(_s.WidgetOpacity, Math.Clamp(value, 10, 100), v => _s.WidgetOpacity = v); }
        public string WidgetAnchor
        {
            get => _s.WidgetAnchor;
            set { Update(_s.WidgetAnchor, value, v => _s.WidgetAnchor = v); RaiseWidgetPlace(); }
        }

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

        internal void RestoreWidgetItems(List<string> order, List<string> items)
        {
            _s.WidgetOrder = new List<string>(order);
            _s.WidgetItems = new List<string>(items);
            var list = WidgetItemList;
            for (int target = 0; target < order.Count && target < list.Count; target++)
            {
                int cur = -1;
                for (int j = 0; j < list.Count; j++)
                    if (list[j].Key == order[target]) { cur = j; break; }
                if (cur >= 0 && cur != target) list.Move(cur, target);
            }
            foreach (var it in list)
            {
                it.SyncFrom(_s);
                it.Up.Refresh();
                it.Down.Refresh();
            }
            _s.Save();
            Raise(nameof(WidgetMany));
            Changed?.Invoke("WidgetItems");
        }

        private void SaveWidgetItems()
        {
            _s.WidgetOrder = WidgetItemList.Select(i => i.Key).ToList();
            _s.WidgetItems = WidgetItemList.Where(i => i.IsOn).Select(i => i.Key).ToList();
            _s.Save();
            Raise(nameof(WidgetMany));
            Changed?.Invoke("WidgetItems");
        }

        // --- gotowe zestawy i zapisane wyglądy
        private SetsVM? _sets;
        public SetsVM Sets => _sets ??= new SetsVM(_s);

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
        public bool NotifyFanStop { get => _s.NotifyFanStop; set => Update(_s.NotifyFanStop, value, v => _s.NotifyFanStop = v); }
        public bool NotifyDriveTemp { get => _s.NotifyDriveTemp; set => Update(_s.NotifyDriveTemp, value, v => _s.NotifyDriveTemp = v); }
        public int NotifyDriveTempC { get => _s.NotifyDriveTempC; set => Update(_s.NotifyDriveTempC, value, v => _s.NotifyDriveTempC = v); }
        public bool NotifyDriveHealth { get => _s.NotifyDriveHealth; set => Update(_s.NotifyDriveHealth, value, v => _s.NotifyDriveHealth = v); }
        public bool NotifyDiskSpace { get => _s.NotifyDiskSpace; set => Update(_s.NotifyDiskSpace, value, v => _s.NotifyDiskSpace = v); }
        public int NotifyDiskSpacePct { get => _s.NotifyDiskSpacePct; set => Update(_s.NotifyDiskSpacePct, value, v => _s.NotifyDiskSpacePct = v); }
        public bool NotifyGpuTemp { get => _s.NotifyGpuTemp; set => Update(_s.NotifyGpuTemp, value, v => _s.NotifyGpuTemp = v); }
        public int NotifyGpuTempC { get => _s.NotifyGpuTempC; set => Update(_s.NotifyGpuTempC, value, v => _s.NotifyGpuTempC = v); }
        public bool NotifyPowerSource { get => _s.NotifyPowerSource; set => Update(_s.NotifyPowerSource, value, v => _s.NotifyPowerSource = v); }
        public bool NotifyDailySummary { get => _s.NotifyDailySummary; set => Update(_s.NotifyDailySummary, value, v => _s.NotifyDailySummary = v); }
        public bool NotifyUpdate { get => _s.NotifyUpdate; set => Update(_s.NotifyUpdate, value, v => _s.NotifyUpdate = v); }
        public bool NotifyPower { get => _s.NotifyPower; set => Update(_s.NotifyPower, value, v => _s.NotifyPower = v); }
        public int NotifyPowerW { get => _s.NotifyPowerW; set => Update(_s.NotifyPowerW, value, v => _s.NotifyPowerW = v); }

        // --- nakładka na ekranie
        public bool OverlayEnabled { get => _s.OverlayEnabled; set => Update(_s.OverlayEnabled, value, v => _s.OverlayEnabled = v); }
        public int OverlayOpacity { get => _s.OverlayOpacity; set => Update(_s.OverlayOpacity, Math.Clamp(value, 20, 100), v => _s.OverlayOpacity = v); }
        public int OverlayFontSize { get => _s.OverlayFontSize; set => Update(_s.OverlayFontSize, Math.Clamp(value, 9, 28), v => _s.OverlayFontSize = v); }
        public bool OverlayLocked { get => _s.OverlayLocked; set => Update(_s.OverlayLocked, value, v => _s.OverlayLocked = v); }
        public bool OverlayTemps { get => _s.OverlayTemps; set => Update(_s.OverlayTemps, value, v => _s.OverlayTemps = v); }
        public bool OverlayLoads { get => _s.OverlayLoads; set => Update(_s.OverlayLoads, value, v => _s.OverlayLoads = v); }
        public bool OverlayBattery { get => _s.OverlayBattery; set => Update(_s.OverlayBattery, value, v => _s.OverlayBattery = v); }
        // --- widżety na pulpicie
        public bool DeskEnabled { get => _s.DeskEnabled; set { Update(_s.DeskEnabled, value, v => _s.DeskEnabled = v); RaiseDeskParts(); } }
        /// <summary>Miejsce prognozy jest potrzebne tylko widżetowi pogody.</summary>
        public bool WeatherShown => DeskEnabled && DeskWeather;
        public bool FoldersShown => DeskEnabled && DeskFoldersOn;
        public bool CountShown => DeskEnabled && DeskCountdown;
        public bool PhotoShown => DeskEnabled && DeskPhoto;
        private void RaiseDeskParts() { foreach (var n in new[] { nameof(WeatherShown), nameof(FoldersShown), nameof(CountShown), nameof(PhotoShown) }) Raise(n); }
        private bool DeskGet(string kind) => _s.DeskItems.Contains(kind);
        private void DeskSet(string kind, bool on, [CallerMemberName] string? name = null)
        {
            if (DeskGet(kind) == on) return;
            if (on) _s.DeskItems.Add(kind); else _s.DeskItems.Remove(kind);
            _s.Save();
            Raise(name!);
            RaiseDeskParts();
            Changed?.Invoke("DeskItems");
        }
        public bool DeskClock { get => DeskGet("clock"); set => DeskSet("clock", value); }
        public bool DeskCalendar { get => DeskGet("calendar"); set => DeskSet("calendar", value); }
        public bool DeskWeather { get => DeskGet("weather"); set => DeskSet("weather", value); }
        public bool DeskHardware { get => DeskGet("hardware"); set => DeskSet("hardware", value); }
        public bool DeskBattery { get => DeskGet("battery"); set => DeskSet("battery", value); }
        public bool DeskShelf { get => DeskGet("shelf"); set => DeskSet("shelf", value); }
        public bool DeskFoldersOn
        {
            get => DeskGet("folders");
            set
            {
                if (value && _s.DeskFolders.Count == 0) _s.DeskFolders.Add(Core.DeskPins.Downloads);
                DeskSet("folders", value);
                RaiseFolders();
            }
        }
        public bool DeskPinned { get => DeskGet("pins"); set => DeskSet("pins", value); }
        public bool DeskNote { get => DeskGet("note"); set => DeskSet("note", value); }
        public bool DeskCountdown { get => DeskGet("countdown"); set => DeskSet("countdown", value); }
        public bool DeskPhoto { get => DeskGet("photo"); set => DeskSet("photo", value); }

        // --- zawartość widżetów: foldery, odliczanie, zdjęcie
        public sealed record FolderRow(string Path, string Name, RelayCommand Remove);
        public IReadOnlyList<FolderRow> FolderRows => _s.DeskFolders.Select(f => new FolderRow(f, Core.DeskPins.TitleOf(f), new RelayCommand(() => RemoveFolder(f)))).ToList();
        public bool CanAddFolder => _s.DeskFolders.Count < Core.DeskPins.MaxFolders;
        public bool CanAddDownloads => CanAddFolder && !_s.DeskFolders.Contains(Core.DeskPins.Downloads, StringComparer.OrdinalIgnoreCase);
        public void AddFolder(string folder) { if (CanAddFolder && folder.IndexOf('|') < 0) FoldersNow(Core.DeskPins.Add(_s.DeskFolders, new[] { folder })); }
        private void RemoveFolder(string folder)
        {
            _s.DeskPos.Remove(AppSettings.FolderKey(folder));
            FoldersNow(_s.DeskFolders.Where(f => f != folder).ToList());
        }
        private void FoldersNow(List<string> folders)
        {
            _s.DeskFolders = folders;
            if (folders.Count == 0) _s.DeskItems.Remove("folders");
            _s.Save();
            RaiseDesk();
            Changed?.Invoke("DeskItems");
        }
        private bool _filesFailed;
        /// <summary>Program, który rysuje widżety z plikami, nie działa.</summary>
        public bool FilesFailed { get => _filesFailed; set => Set(ref _filesFailed, value); }

        public string CountName { get => _s.DeskCountName; set => Update(_s.DeskCountName, value, v => _s.DeskCountName = v); }
        public DateTime? CountDate { get => Countdown.Parse(_s.DeskCountDate); set => Update(_s.DeskCountDate, value is { } d ? Countdown.Text(d) : "", v => _s.DeskCountDate = v); }
        public string PhotoFile { get => _s.DeskPhoto; set { Update(_s.DeskPhoto, value, v => _s.DeskPhoto = v); RaisePhoto(); } }
        public string PhotoName => _s.DeskPhoto.Length > 0 ? System.IO.Path.GetFileName(_s.DeskPhoto) : Loc.T("DkPhotoNone");
        /// <summary>Zdjęcie wybrane na samym widżecie.</summary>
        public void RaisePhoto() => Raise(nameof(PhotoName));
        /// <summary>Widżety zmienione poza stroną (zestaw, zapisany wygląd).</summary>
        public void RaiseDesk()
        {
            foreach (var n in new[] { nameof(DeskClock), nameof(DeskCalendar), nameof(DeskWeather), nameof(DeskHardware), nameof(DeskBattery), nameof(DeskShelf), nameof(DeskFoldersOn), nameof(DeskPinned), nameof(DeskNote), nameof(DeskCountdown), nameof(DeskPhoto) }) Raise(n);
            RaiseDeskParts();
            RaiseFolders();
        }
        private void RaiseFolders() { foreach (var n in new[] { nameof(FolderRows), nameof(CanAddFolder), nameof(CanAddDownloads) }) Raise(n); }
        /// <summary>Ukrycie z menu widżetu na pulpicie.</summary>
        public void HideDesk(string kind)
        {
            if (_s.DeskFolders.FirstOrDefault(f => AppSettings.FolderKey(f) == kind) is { } folder) { RemoveFolder(folder); return; }
            if (!_s.DeskItems.Remove(kind)) return;
            _s.Save();
            RaiseDesk();
            Changed?.Invoke("DeskItems");
        }
        public int DeskScale { get => _s.DeskScale; set => Update(_s.DeskScale, value, v => _s.DeskScale = v); }
        public int DeskOpacity { get => _s.DeskOpacity; set => Update(_s.DeskOpacity, value, v => _s.DeskOpacity = v); }
        public bool DeskLocked { get => _s.DeskLocked; set => Update(_s.DeskLocked, value, v => _s.DeskLocked = v); }

        private WeatherVM? _weather;
        /// <summary>Wybór miejsca do pogody.</summary>
        public WeatherVM Weather => _weather ??= new WeatherVM(_s, () => Changed?.Invoke("WeatherPlace"));

        // --- półka na pliki
        public bool ShelfEnabled { get => _s.ShelfEnabled; set { if (value) ShelfFailed = false; Update(_s.ShelfEnabled, value, v => _s.ShelfEnabled = v); } }
        private bool _shelfFailed;
        public bool ShelfFailed { get => _shelfFailed; set => Set(ref _shelfFailed, value); }

        // --- ochrona ekranu OLED
        public bool OledCare { get => _s.OledCare; set => Update(_s.OledCare, value, v => _s.OledCare = v); }
        public bool OledScreen { get => _s.OledScreen; set => Update(_s.OledScreen, value, v => _s.OledScreen = v); }
        public int OledMinutes { get => _s.OledMinutes; set => Update(_s.OledMinutes, value, v => _s.OledMinutes = v); }

        // --- własny pasek głośności
        public bool FlyoutEnabled { get => _s.FlyoutEnabled; set { Update(_s.FlyoutEnabled, value, v => _s.FlyoutEnabled = v); Raise(nameof(FlyoutHasCover)); } }
        public string FlyoutPosition { get => _s.FlyoutPosition; set => Update(_s.FlyoutPosition, value, v => _s.FlyoutPosition = v); }
        public bool FlyoutMusic { get => _s.FlyoutMusic; set { Update(_s.FlyoutMusic, value, v => _s.FlyoutMusic = v); Raise(nameof(FlyoutHasCover)); } }
        public bool FlyoutHasCover => FlyoutEnabled && FlyoutMusic;
        public string FlyoutColor { get => _s.FlyoutColor; set => Update(_s.FlyoutColor, value, v => _s.FlyoutColor = v); }
        public bool FlyoutCover { get => _s.FlyoutCover; set => Update(_s.FlyoutCover, value, v => _s.FlyoutCover = v); }
        public string FlyoutAnim { get => _s.FlyoutAnim; set => Update(_s.FlyoutAnim, value, v => _s.FlyoutAnim = v); }
        public int FlyoutStay { get => _s.FlyoutStay; set => Update(_s.FlyoutStay, value, v => _s.FlyoutStay = v); }
        private string _flyoutStatus = "";
        /// <summary>Inny program zajął klawisze głośności.</summary>
        public string FlyoutStatus { get => _flyoutStatus; set { if (Set(ref _flyoutStatus, value)) Raise(nameof(HasFlyoutStatus)); } }
        public bool HasFlyoutStatus => _flyoutStatus.Length > 0;

        public bool OverlayFps { get => _s.OverlayFps; set => Update(_s.OverlayFps, value, v => _s.OverlayFps = v); }

        /// <summary>Blokada zmieniona z menu samej nakładki.</summary>
        public void RaiseOverlayLocked() => Raise(nameof(OverlayLocked));

        // --- skróty klawiszowe i aktualizacje
        public bool HotkeysEnabled { get => _s.HotkeysEnabled; set => Update(_s.HotkeysEnabled, value, v => _s.HotkeysEnabled = v); }
        public bool UpdateCheck { get => _s.UpdateCheck; set => Update(_s.UpdateCheck, value, v => _s.UpdateCheck = v); }

        private string _hotkeyStatus = "", _updateStatus = "";
        /// <summary>Np. "Ctrl+Alt+P jest zajęty przez inny program".</summary>
        public string HotkeyStatus { get => _hotkeyStatus; set => Set(ref _hotkeyStatus, value); }
        public string UpdateStatus { get => _updateStatus; set => Set(ref _updateStatus, value); }

        // --- historia
        public bool HistoryEnabled { get => _s.HistoryEnabled; set => Update(_s.HistoryEnabled, value, v => _s.HistoryEnabled = v); }
        public int HistoryDays { get => _s.HistoryDays; set => Update(_s.HistoryDays, value, v => _s.HistoryDays = v); }
    }
}
