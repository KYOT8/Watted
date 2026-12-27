using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Media;
using Watted.Core;

namespace Watted.UI
{
    /// <summary>
    /// Strona "Zasobnik i zegar". Podgląd i kafelki zmieniają ten sam szkic (<see cref="SettingsVM.DraftTrayLook"/>),
    /// a na pasek trafia on dopiero po zapisaniu.
    /// </summary>
    public sealed class TrayVM : ObservableObject
    {
        private readonly SettingsVM _settings;

        public TrayVM(SettingsVM settings)
        {
            _settings = settings;
            _settings.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName is nameof(SettingsVM.DeskEnabled) or nameof(SettingsVM.DeskCalendar)) Raise(nameof(CalendarsUsed));
                if (e.PropertyName is nameof(SettingsVM.DraftTrayLook) or nameof(SettingsVM.DraftShape) or nameof(SettingsVM.DraftTray) or nameof(SettingsVM.PingHost)) Raise("");
            };
            Calendars = new CalendarsVM(settings.Model);
            Calendars.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(CalendarsVM.Any)) Raise(nameof(NeedCalendar)); };
        }

        public CalendarsVM Calendars { get; }

        public string Design { get => _settings.DraftTrayLook; set => _settings.DraftTrayLook = value; }
        private TrayDesign D => TrayDesign.Parse(Design);
        private void Change(Func<TrayDesign, TrayDesign> f) => Design = f(D).ToString();

        // ------------------------------------------------------------------ czyj zasobnik

        /// <summary>Kształt Wyspa z ukrytym zegarem: nie ma gdzie go pokazać.</summary>
        public bool HiddenByIsland => _settings.DraftShape == "pill" && _settings.DraftTray == "hidden";
        /// <summary>Na tym pasku zegar Windows nie wchodzi w grę, więc nie ma czego wybierać (<see cref="TrayDesign.Needed"/>).</summary>
        public bool CanChoose => !TrayDesign.Needed(_settings.DraftShape);
        public bool ShowWhy => !CanChoose && !HiddenByIsland;
        /// <summary>"windows" albo "watted".</summary>
        public string Owner
        {
            get => D.Own || !CanChoose ? "watted" : "windows";
            set => Change(d => d with { Own = value == "watted" });
        }
        public bool IsOwn => Owner == "watted" && !HiddenByIsland;
        public bool HasClock => !HiddenByIsland;
        /// <summary>Kalendarze widać w panelu zegara, przy najbliższym wydarzeniu i w kalendarzu na pulpicie.</summary>
        public bool CalendarsUsed => (_settings.InBar && IsOwn && (Click == "watted" || ShowEvent)) || (_settings.DeskEnabled && _settings.DeskCalendar);

        // ------------------------------------------------------------------ pozycje

        public bool ShowApps { get => D.Has(TrayItem.Apps); set => Turn(TrayItem.Apps, value); }
        public bool ShowNetwork { get => D.Has(TrayItem.Network); set => Turn(TrayItem.Network, value); }
        public bool ShowVolume { get => D.Has(TrayItem.Volume); set => Turn(TrayItem.Volume, value); }
        public bool ShowBattery { get => D.Has(TrayItem.Battery); set => Turn(TrayItem.Battery, value); }
        public bool ShowPing { get => D.Has(TrayItem.Ping); set => Turn(TrayItem.Ping, value); }
        public bool ShowSpeed { get => D.Has(TrayItem.Speed); set => Turn(TrayItem.Speed, value); }
        public bool ShowEvent { get => D.Has(TrayItem.Event); set => Turn(TrayItem.Event, value); }
        public bool NeedCalendar => ShowEvent && !Calendars.Any;
        public bool ShowBell { get => D.Has(TrayItem.Bell); set => Turn(TrayItem.Bell, value); }

        private void Turn(TrayItem i, bool on) { if (D.Has(i) != on) Change(d => d.Toggle(i)); }

        public bool HasBattery => _settings.HasLaptopBattery;
        public bool PercentAvailable => HasBattery && ShowBattery;
        public bool Percent { get => D.Percent; set => Change(d => d with { Percent = value }); }

        // ------------------------------------------------------------------ zegar i kliknięcia

        /// <summary>"date", "weekday", "none", a z końcówką "1" - w jednej linii.</summary>
        public string Clock
        {
            get { var d = D; return d.Date == TrayDate.None ? "none" : d.Date.ToString().ToLowerInvariant() + (d.OneLine ? "1" : ""); }
            set
            {
                if (!Enum.TryParse<TrayDate>(value.TrimEnd('1'), true, out var date)) return;
                Change(d => d with { Date = date, OneLine = value.EndsWith('1') });
            }
        }

        /// <summary>"watted" albo "windows".</summary>
        public string Click { get => D.Panels || !CanChoose ? "watted" : "windows"; set => Change(d => d with { Panels = value == "watted" }); }

        // ------------------------------------------------------------------ ping

        public string PingTo
        {
            get => !_ownHost && NetMeter.Hosts.Contains(_settings.PingHost) ? _settings.PingHost : "own";
            set
            {
                _ownHost = value == "own";
                if (!_ownHost) { _settings.PingHost = value; _typed = ""; }
                Raise("");
            }
        }
        private bool _ownHost;
        private string _typed = "";
        public bool PingOwn => PingTo == "own";

        /// <summary>Własny adres; nieskończony albo zły nie zmienia tego, co działa.</summary>
        public string PingText
        {
            get => _typed.Length > 0 || NetMeter.Hosts.Contains(_settings.PingHost) ? _typed : _settings.PingHost;
            set
            {
                _typed = value ?? "";
                if (NetMeter.CleanHost(_typed) is { } host) { _ownHost = true; _settings.PingHost = host; }
                Raise(nameof(PingBad));
            }
        }
        public bool PingBad => _typed.Trim().Length > 0 && NetMeter.CleanHost(_typed) == null;
    }

    /// <summary>Podłączony kalendarz na liście.</summary>
    public sealed class CalendarVM : ObservableObject
    {
        private readonly int _index;

        public CalendarVM(CalendarLink link, int index, Action remove)
        {
            _index = index;
            Name = link.Name;
            Dot = new SolidColorBrush(Color(index));
            RemoveCommand = new RelayCommand(remove);
        }

        /// <summary>Kolor kalendarza w panelu i na liście.</summary>
        public static Color Color(int index) => ThemeManager.AccentSample(new[] { "blue", "green", "purple", "teal", "pink", "amber" }[index % Agenda.MaxLinks]);

        public string Name { get; }
        public Brush Dot { get; }
        public RelayCommand RemoveCommand { get; }

        /// <summary>Tylko gdy coś jest nie tak; działający kalendarz nie potrzebuje opisu.</summary>
        public string Trouble => Agenda.State(_index).Fault is var f and not CalendarFault.None ? CalendarsVM.Text(f) : "";
        public bool HasTrouble => Trouble.Length > 0;
        public void Refresh() { Raise(nameof(Trouble)); Raise(nameof(HasTrouble)); }
    }

    /// <summary>
    /// Kalendarze w panelu zegara: lista podłączonych i pole na prywatny adres iCal. Nic nie jest pobierane, dopóki użytkownik
    /// sam nie wklei adresu.
    /// </summary>
    public sealed class CalendarsVM : ObservableObject
    {
        private readonly AppSettings _s;
        private string _address = "", _status = "", _help = "";
        private bool _busy;

        public CalendarsVM(AppSettings s)
        {
            _s = s;
            AddCommand = new RelayCommand(() => _ = Add(Address), () => !IsBusy);
            Agenda.Changed += () => System.Windows.Application.Current?.Dispatcher.BeginInvoke(new Action(() => { foreach (var c in List) c.Refresh(); }));
            Loc.Changed += () => { Status = ""; Raise(""); };
            Fill();
        }

        public ObservableCollection<CalendarVM> List { get; } = new();
        public RelayCommand AddCommand { get; }
        public bool Any => List.Count > 0;
        public bool CanAdd => List.Count < Agenda.MaxLinks;

        public string Address { get => _address; set { if (Set(ref _address, value ?? "")) Status = ""; } }
        public bool IsBusy { get => _busy; private set { if (Set(ref _busy, value)) AddCommand.Refresh(); } }
        public string Status { get => _status; private set { if (Set(ref _status, value)) Raise(nameof(HasStatus)); } }
        public bool HasStatus => _status.Length > 0;

        /// <summary>Skąd wziąć adres: "google", "outlook", "icloud" albo nic.</summary>
        public string Help { get => _help; set { if (Set(ref _help, value)) { Raise(nameof(HelpText)); Raise(nameof(HasHelp)); } } }
        public bool HasHelp => _help.Length > 0;
        public string HelpText => HasHelp ? Loc.T("CalHelp_" + _help) : "";

        /// <summary>Strona z ustawieniami tego kalendarza.</summary>
        public static string Page(string service) => service switch
        {
            "google" => "https://calendar.google.com/calendar/r/settings",
            "outlook" => "https://outlook.live.com/calendar/0/options/calendar/SharedCalendars",
            _ => "https://www.icloud.com/calendar",
        };

        public static string Text(CalendarFault f) => Loc.T("CalFault_" + f.ToString().ToLowerInvariant());

        public async Task Add(string address)
        {
            if (IsBusy || !CanAdd || address.Trim().Length == 0) return;
            IsBusy = true;
            Status = "";
            try
            {
                var (link, fault) = await Agenda.Connect(address, Loc.F("CalUnnamed", List.Count + 1));
                if (link == null) { Status = Text(fault); return; }
                Address = "";
                Help = "";
                Save(_s.Calendars.Append(link).ToList());
            }
            finally { IsBusy = false; }
        }

        private void Remove(CalendarLink link) => Save(_s.Calendars.Where(c => c != link).ToList());

        private void Save(List<CalendarLink> links)
        {
            _s.Calendars = links;
            _s.Save();
            Agenda.Use(links);
            Fill();
        }

        private void Fill()
        {
            List.Clear();
            for (int i = 0; i < _s.Calendars.Count; i++)
            {
                var link = _s.Calendars[i];
                List.Add(new CalendarVM(link, i, () => Remove(link)));
            }
            Raise(nameof(Any));
            Raise(nameof(CanAdd));
        }
    }
}
