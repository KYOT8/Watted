using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using Watted.Core;

namespace Watted.UI
{
    /// <summary>Jeden plan zasilania Windows na liście.</summary>
    public sealed class PlanVM : ObservableObject
    {
        private readonly PowerVM _owner;
        public PlanVM(PowerVM owner, PowerPlan p)
        {
            _owner = owner;
            Id = p.Id;
            Name = p.Name;
            Description = p.Description;
            CanDelete = !p.IsBuiltIn;
            DeleteCommand = new RelayCommand(() => _owner.DeletePlan(this));
        }

        public Guid Id { get; }
        public string Name { get; }
        public string Description { get; }
        public bool HasDescription => Description.Length > 0;
        public bool CanDelete { get; }
        public RelayCommand DeleteCommand { get; }

        private bool _isActive;
        public bool IsActive
        {
            get => _isActive;
            set { if (value && !_isActive) _owner.Activate(this); }
        }
        internal void SetActive(bool v) { _isActive = v; Raise(nameof(IsActive)); Raise(nameof(ShowDelete)); }
        public bool ShowDelete => CanDelete && !_isActive;
    }

    /// <summary>Plan wbudowany, którego brakuje na liście.</summary>
    public sealed class TemplateVM
    {
        public TemplateVM(string name, Action add) { Name = name; AddCommand = new RelayCommand(add); }
        public string Name { get; }
        public string Label => Loc.F("PwAdd", Name);
        public RelayCommand AddCommand { get; }
    }

    /// <summary>
    /// Tryb pracy Watted: zestaw ustawień, które realnie zmieniają pobór mocy
    /// (tryb zasilania Windows, maks. wydajność procesora, turbo). Działa także,
    /// gdy Windows ma tylko jeden plan zasilania.
    /// </summary>
    public sealed class ProfileVM : ObservableObject
    {
        private readonly PowerVM _owner;
        public ProfileVM(PowerVM owner, string key, string glyph, string mode, int cpuMax, bool boost)
        {
            _owner = owner;
            Key = key; Glyph = glyph; Mode = mode; CpuMax = cpuMax; Boost = boost;
        }

        public string Key { get; }
        public string Glyph { get; }
        public string Mode { get; }
        public int CpuMax { get; }
        public bool Boost { get; }

        public string Name => Loc.T("Pf_" + Key);
        /// <summary>Opis bez wzmianek o baterii na komputerze stacjonarnym.</summary>
        public string Description => Loc.T("Pf_" + Key + (_owner.HasBattery ? "_D" : "_Dpc"));

        private bool _selected, _autoAc, _autoDc;
        /// <summary>Kliknięcie = zastosowanie trybu.</summary>
        public bool IsSelected { get => _selected; set { if (value && !_selected) _owner.ApplyProfile(this, userChoice: true); } }
        public bool IsAutoAc { get => _autoAc; set { if (value) _owner.SetAuto(this, ac: true); } }
        public bool IsAutoDc { get => _autoDc; set { if (value) _owner.SetAuto(this, ac: false); } }

        internal void SetState(bool selected, bool ac, bool dc)
        {
            _selected = selected; _autoAc = ac; _autoDc = dc;
            Raise(nameof(IsSelected)); Raise(nameof(IsAutoAc)); Raise(nameof(IsAutoDc));
        }

        internal void Relocalize() { Raise(nameof(Name)); Raise(nameof(Description)); }
    }

    /// <summary>Reguła aplikacji na liście (program → tryb).</summary>
    public sealed class RuleVM : ObservableObject
    {
        public RuleVM(PowerVM owner, AppRule rule)
        {
            Rule = rule;
            RemoveCommand = new RelayCommand(() => owner.RemoveRule(this));
        }

        public AppRule Rule { get; }
        public string Process => Rule.Process;
        public string ProfileName => Loc.T("Pf_" + Rule.Profile);
        public RelayCommand RemoveCommand { get; }

        private bool _isActive;
        public bool IsActive { get => _isActive; set => Set(ref _isActive, value); }
        public void Relocalize() => Raise(nameof(ProfileName));
    }

    /// <summary>Podpowiedź przy dodawaniu reguły: uruchomiony program z oknem.</summary>
    public sealed class AppSuggestionVM
    {
        public AppSuggestionVM(string name, Action<string> pick) { Name = name; PickCommand = new RelayCommand(() => pick(name)); }
        public string Name { get; }
        public RelayCommand PickCommand { get; }
    }

    public sealed class PowerVM : ObservableObject
    {
        private readonly AppSettings _settings;
        private Guid? _active;
        private bool? _lastOnAc;

        public Func<string, bool>? Confirm;
        public Action<string>? ShowError;

        public PowerVM(AppSettings settings)
        {
            _settings = settings;
            Profiles.Add(new ProfileVM(this, "eco", "", "efficiency", 50, false));
            Profiles.Add(new ProfileVM(this, "quiet", "", "efficiency", 80, false));
            Profiles.Add(new ProfileVM(this, "balanced", "", "balanced", 100, true));
            Profiles.Add(new ProfileVM(this, "performance", "", "performance", 100, true));
            foreach (var r in settings.Rules) Rules.Add(new RuleVM(this, r));
            AddRuleCommand = new RelayCommand(AddRule);
            ToggleAddCommand = new RelayCommand(() => ShowAddRule = !ShowAddRule);
        }

        /// <summary>Zdarzenia do dziennika (zmiana trybu, reguły).</summary>
        public event Action<string>? Event;

        public bool CanSleep { get; } = QuickActions.CanSleep;
        public bool CanHibernate { get; } = QuickActions.CanHibernate;

        public ObservableCollection<ProfileVM> Profiles { get; } = new();
        public ObservableCollection<PlanVM> Plans { get; } = new();
        public ObservableCollection<TemplateVM> Missing { get; } = new();
        public bool HasMissing => Missing.Count > 0;

        /// <summary>Karta planów Windows tylko, gdy jest z czego wybierać.</summary>
        public bool ShowPlans => _expert && Plans.Count > 1;

        // ================================================================== odświeżanie

        public void Refresh()
        {
            EditSource = _onAc ? "ac" : "dc";
            var plans = PowerPlans.List();
            _active = PowerPlans.Active();

            Plans.Clear();
            foreach (var p in plans.OrderBy(p => p.IsBuiltIn ? 0 : 1).ThenBy(p => p.Name))
            {
                var vm = new PlanVM(this, p);
                vm.SetActive(p.Id == _active);
                Plans.Add(vm);
            }

            Missing.Clear();
            if (plans.Count > 1)
            {
                foreach (var (tpl, key) in new[] { (PowerPlans.HighPerformance, "PwHigh"), (PowerPlans.Ultimate, "PwUltimate"), (PowerPlans.PowerSaver, "PwSaver") })
                {
                    if (plans.Any(p => p.Id == tpl)) continue;
                    var name = PowerPlans.TemplateName(tpl) ?? Loc.T(key);
                    if (plans.Any(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))) continue;
                    var t = tpl;
                    Missing.Add(new TemplateVM(name, () => AddPlan(t, name)));
                }
            }
            Raise(nameof(HasMissing));
            Raise(nameof(ShowPlans));

            ReadState();
            RefreshBrightness();
        }

        /// <summary>Co kilka sekund: coś mogło zostać zmienione w Windows.</summary>
        public void Poll()
        {
            RefreshBrightness();
            var a = PowerPlans.Active();
            if (a != null && a != _active && Plans.All(p => p.Id != a)) { Refresh(); return; }
            if (a != _active)
            {
                _active = a;
                foreach (var p in Plans) p.SetActive(p.Id == a);
            }
            ReadState();
        }

        // ================================================================== tryby Watted

        private string _profileKey = "";
        public bool IsCustom => _profileKey == "";

        internal void ApplyProfile(ProfileVM p, bool userChoice)
        {
            var plan = _active ?? PowerPlans.Active();
            if (plan is not { } a) return;
            _active = a;
            bool ok = true;

            // na zasilaczu i na baterii to samo - tryb dotyczy całego komputera
            if (LimitActive) { _baseAc = _baseDc = p.CpuMax; SaveBase(); }
            foreach (bool ac in new[] { true, false })
            {
                int cpu = LimitActive ? Math.Min(p.CpuMax, _limitPct) : p.CpuMax;
                ok &= PowerPlans.Write(a, PowerPlans.SubProcessor, PowerPlans.ProcMax, ac, (uint)cpu);
                if (_hasBoost) ok &= PowerPlans.Write(a, PowerPlans.SubProcessor, PowerPlans.ProcBoost, ac, p.Boost ? 2u : 0u);
            }
            if (_mode != null) ok &= PowerPlans.SetMode(p.Mode);
            if (!ok) ShowError?.Invoke(Loc.T("PwErrWrite"));

            // przy auto-przełączaniu ręczny wybór zapamiętujemy dla obecnego źródła zasilania
            if (userChoice && _settings.PowerAuto && _hasBattery)
            {
                if (_onAc) _settings.PowerAutoAc = p.Key; else _settings.PowerAutoDc = p.Key;
                _settings.Save();
            }
            Log.Write($"Profile {p.Key} ({(_onAc ? "AC" : "DC")})");
            ReadState();
            Event?.Invoke(Loc.F("EvProfile", p.Name));
        }

        /// <summary>Bieżący tryb Watted ("" = ustawienia własne).</summary>
        public string CurrentProfileKey => _profileKey;

        /// <summary>Wybór trybu z menu ikony albo skrótem klawiszowym.</summary>
        public string? SelectProfile(string key)
        {
            _active = PowerPlans.Active();
            ReadState();
            var p = Profiles.FirstOrDefault(x => x.Key == key);
            if (p == null) return null;
            ApplyProfile(p, userChoice: true);
            return p.Name;
        }

        /// <summary>Następny tryb (Eko → Cichy → Zrównoważony → Wydajny → Eko…).</summary>
        public string? NextProfile()
        {
            _active = PowerPlans.Active();
            ReadState();
            int i = Profiles.ToList().FindIndex(x => x.Key == _profileKey);
            var p = Profiles[(i + 1) % Profiles.Count];
            ApplyProfile(p, userChoice: true);
            return p.Name;
        }

        /// <summary>Który tryb pasuje do obecnych ustawień (dla bieżącego źródła zasilania).</summary>
        private void DetectProfile()
        {
            int cpu = _onAc ? _cpuAc : _cpuDc;
            bool boost = _onAc ? _boostAc : _boostDc;
            var match = Profiles.FirstOrDefault(p =>
                p.CpuMax == cpu &&
                (!_hasBoost || p.Boost == boost) &&
                (_mode == null || p.Mode == _mode));
            _profileKey = match?.Key ?? "";
            foreach (var p in Profiles)
                p.SetState(p.Key == _profileKey, p.Key == _settings.PowerAutoAc, p.Key == _settings.PowerAutoDc);
            Raise(nameof(IsCustom));
        }

        // ================================================================== zasilacz / bateria + auto

        private bool _hasBattery;
        public bool HasBattery { get => _hasBattery; private set => Set(ref _hasBattery, value); }

        private bool _onAc = true;
        public string SourceText => Loc.T(!_hasBattery ? "PwOnPc" : _onAc ? "PwOnAc" : "PwOnDc");

        public void OnPowerSource(bool hasBattery, bool onAc)
        {
            if (HasBattery != hasBattery) { HasBattery = hasBattery; Raise(nameof(SourceText)); Raise(nameof(LimitMax)); Raise(nameof(LimitMin)); RaiseEdit(); foreach (var p in Profiles) p.Relocalize(); }
            if (_onAc != onAc)
            {
                _onAc = onAc;
                EditSource = onAc ? "ac" : "dc";
                Raise(nameof(SourceText));
                ReapplyLimit();
                ReadState();
            }
            if (!hasBattery) return;
            if (_lastOnAc != null && _lastOnAc != onAc && _settings.PowerAuto && _activeRule == null) ApplyAuto();
            _lastOnAc = onAc;
        }

        public bool AutoEnabled
        {
            get => _settings.PowerAuto;
            set
            {
                if (_settings.PowerAuto == value) return;
                _settings.PowerAuto = value;
                if (value)
                {
                    if (Profiles.All(p => p.Key != _settings.PowerAutoAc)) _settings.PowerAutoAc = "balanced";
                    if (Profiles.All(p => p.Key != _settings.PowerAutoDc)) _settings.PowerAutoDc = "quiet";
                }
                _settings.Save();
                Raise(nameof(AutoEnabled));
                DetectProfile();
                if (value) ApplyAuto();
            }
        }

        internal void SetAuto(ProfileVM p, bool ac)
        {
            if (ac) _settings.PowerAutoAc = p.Key; else _settings.PowerAutoDc = p.Key;
            _settings.Save();
            DetectProfile();
            if (_settings.PowerAuto && ac == _onAc) ApplyAuto();
        }

        private void ApplyAuto()
        {
            var key = _onAc ? _settings.PowerAutoAc : _settings.PowerAutoDc;
            var p = Profiles.FirstOrDefault(x => x.Key == key);
            if (p == null || p.Key == _profileKey) return;
            ApplyProfile(p, userChoice: false);
        }

        // ================================================================== plany Windows

        internal void Activate(PlanVM plan)
        {
            if (!PowerPlans.SetActive(plan.Id)) ShowError?.Invoke(Loc.T("PwErrActivate"));
            _active = PowerPlans.Active();
            foreach (var p in Plans) p.SetActive(p.Id == _active);
            ReadState();
        }

        private void AddPlan(Guid template, string name)
        {
            var created = PowerPlans.Duplicate(template);
            if (created == null) { ShowError?.Invoke(Loc.F("PwErrAdd", name)); return; }
            // zapamiętujemy plan, żeby deinstalator mógł go na życzenie usunąć
            if (!_settings.CreatedPlans.Contains(created.Value.ToString())) { _settings.CreatedPlans.Add(created.Value.ToString()); _settings.Save(); }
            Refresh();
        }

        internal void DeletePlan(PlanVM plan)
        {
            if (Confirm != null && !Confirm(Loc.F("PwDeleteAsk", plan.Name))) return;
            if (!PowerPlans.Delete(plan.Id)) ShowError?.Invoke(Loc.T("PwErrDelete"));
            Refresh();
        }

        // ================================================================== tryb eksperta

        private bool _expert;
        /// <summary>Widoczność ustawień zaawansowanych (przełącznik obok zakładek).</summary>
        public bool Expert
        {
            get => _expert;
            set
            {
                if (!Set(ref _expert, value)) return;
                Raise(nameof(ShowPlans));
                RaiseShown();
                UpdateLimiterState();
            }
        }

        // ================================================================== szczegóły (ręczne ustawienia)

        private string? _mode;
        public bool ModeSupported => _mode != null;
        public string Mode
        {
            get => _mode ?? "";
            set
            {
                if (value == _mode || _mode == null) return;
                // jak w Ustawieniach Windows: tylko dla obecnego źródła zasilania
                if (!PowerPlans.SetMode(value, ac: _onAc || !_hasBattery, dc: !_onAc || !_hasBattery)) ShowError?.Invoke(Loc.T("PwErrMode"));
                ReadState();
            }
        }
        public bool ModeHintVisible => ModeSupported && _active != PowerPlans.Balanced;

        private static readonly uint[] Times = { 60, 120, 180, 300, 600, 900, 1200, 1800, 2700, 3600, 7200, 10800, 18000, 0 };
        public int TimeSteps => Times.Length - 1;

        private int _screenAc, _screenDc, _sleepAc, _sleepDc, _cpuAc = 100, _cpuDc = 100, _minAc, _minDc, _eppAc, _eppDc;
        private string _boostModeAc = "2", _boostModeDc = "2";
        private bool _boostAc, _boostDc, _hasBoost, _hasSettings, _hasEpp, _hasMin;
        private bool _reading;

        public bool HasSettings { get => _hasSettings; private set => Set(ref _hasSettings, value); }
        public bool HasBoost { get => _hasBoost; private set { if (Set(ref _hasBoost, value)) RaiseShown(); } }
        public bool BoostSimple => HasBoost && !Expert;
        public bool BoostModes => HasBoost && Expert;
        public bool MinShown => HasMin && Expert;
        public bool EppShown => HasEpp && Expert;
        private void RaiseShown() { foreach (var n in new[] { nameof(BoostSimple), nameof(BoostModes), nameof(MinShown), nameof(EppShown) }) Raise(n); }
        public bool HasEpp { get => _hasEpp; private set { if (Set(ref _hasEpp, value)) RaiseShown(); } }
        public bool HasMin { get => _hasMin; private set { if (Set(ref _hasMin, value)) RaiseShown(); } }

        // --- edytujemy ustawienia jednego źródła zasilania naraz (przełącznik Zasilacz / Bateria)
        private string _editSource = "ac";
        public string EditSource
        {
            get => _editSource;
            set { if (Set(ref _editSource, value)) RaiseEdit(); }
        }
        private bool Ed => _editSource != "dc" || !_hasBattery;

        public int Screen { get => Ed ? ScreenAc : ScreenDc; set { if (Ed) ScreenAc = value; else ScreenDc = value; Raise(nameof(Screen)); Raise(nameof(ScreenText)); } }
        public int Sleep { get => Ed ? SleepAc : SleepDc; set { if (Ed) SleepAc = value; else SleepDc = value; Raise(nameof(Sleep)); Raise(nameof(SleepText)); } }
        public string ScreenText => Ed ? ScreenAcText : ScreenDcText;
        public string SleepText => Ed ? SleepAcText : SleepDcText;
        public int Cpu { get => Ed ? CpuAc : CpuDc; set { if (Ed) CpuAc = value; else CpuDc = value; Raise(nameof(Cpu)); } }
        public int MinCpu { get => Ed ? MinAc : MinDc; set { if (Ed) MinAc = value; else MinDc = value; Raise(nameof(MinCpu)); } }
        public int Epp { get => Ed ? EppAc : EppDc; set { if (Ed) EppAc = value; else EppDc = value; Raise(nameof(Epp)); } }
        public bool Boost { get => Ed ? BoostAc : BoostDc; set { if (Ed) BoostAc = value; else BoostDc = value; } }
        public string BoostMode { get => Ed ? BoostModeAc : BoostModeDc; set { if (Ed) BoostModeAc = value; else BoostModeDc = value; } }

        private void RaiseEdit()
        {
            foreach (var n in new[] { nameof(Screen), nameof(Sleep), nameof(ScreenText), nameof(SleepText), nameof(Cpu),
                                      nameof(MinCpu), nameof(Epp), nameof(Boost), nameof(BoostMode) })
                Raise(n);
        }

        public int ScreenAc { get => _screenAc; set => SetTime(ref _screenAc, value, PowerPlans.SubVideo, PowerPlans.VideoIdle, true, nameof(ScreenAc)); }
        public int ScreenDc { get => _screenDc; set => SetTime(ref _screenDc, value, PowerPlans.SubVideo, PowerPlans.VideoIdle, false, nameof(ScreenDc)); }
        public int SleepAc { get => _sleepAc; set => SetTime(ref _sleepAc, value, PowerPlans.SubSleep, PowerPlans.StandbyIdle, true, nameof(SleepAc)); }
        public int SleepDc { get => _sleepDc; set => SetTime(ref _sleepDc, value, PowerPlans.SubSleep, PowerPlans.StandbyIdle, false, nameof(SleepDc)); }

        public string ScreenAcText => TimeText(_screenAc);
        public string ScreenDcText => TimeText(_screenDc);
        public string SleepAcText => TimeText(_sleepAc);
        public string SleepDcText => TimeText(_sleepDc);

        public int CpuAc { get => _cpuAc; set => SetCpu(ref _cpuAc, value, true, nameof(CpuAc)); }
        public int CpuDc { get => _cpuDc; set => SetCpu(ref _cpuDc, value, false, nameof(CpuDc)); }
        public bool BoostAc { get => _boostAc; set => SetBoost(value, true); }
        public bool BoostDc { get => _boostDc; set => SetBoost(value, false); }

        /// <summary>Tryb turbo w trybie eksperta: "0" wyłączone, "1" włączone, "2" agresywne.</summary>
        public string BoostModeAc { get => _boostModeAc; set => SetBoostMode(value, true); }
        public string BoostModeDc { get => _boostModeDc; set => SetBoostMode(value, false); }

        public int MinAc { get => _minAc; set => SetPct(ref _minAc, value, 0, PowerPlans.ProcMin, true, nameof(MinAc)); }
        public int MinDc { get => _minDc; set => SetPct(ref _minDc, value, 0, PowerPlans.ProcMin, false, nameof(MinDc)); }
        public int EppAc { get => _eppAc; set => SetPct(ref _eppAc, value, 0, PowerPlans.ProcEpp, true, nameof(EppAc)); }
        public int EppDc { get => _eppDc; set => SetPct(ref _eppDc, value, 0, PowerPlans.ProcEpp, false, nameof(EppDc)); }

        /// <summary>Czyta z Windows wszystko, co pokazuje zakładka.</summary>
        private void ReadState()
        {
            _active ??= PowerPlans.Active();
            _mode = PowerPlans.GetMode(_onAc);
            Raise(nameof(Mode)); Raise(nameof(ModeSupported)); Raise(nameof(ModeHintVisible));

            if (_active is not { } a) { HasSettings = false; DetectProfile(); return; }
            _reading = true;
            try
            {
                var screen = PowerPlans.Read(a, PowerPlans.SubVideo, PowerPlans.VideoIdle);
                var sleep = PowerPlans.Read(a, PowerPlans.SubSleep, PowerPlans.StandbyIdle);
                var cpu = PowerPlans.Read(a, PowerPlans.SubProcessor, PowerPlans.ProcMax);
                var boost = PowerPlans.Read(a, PowerPlans.SubProcessor, PowerPlans.ProcBoost);
                var min = PowerPlans.Read(a, PowerPlans.SubProcessor, PowerPlans.ProcMin);
                var epp = PowerPlans.Read(a, PowerPlans.SubProcessor, PowerPlans.ProcEpp);

                _screenAc = TimeIndex(screen.Ac); _screenDc = TimeIndex(screen.Dc);
                _sleepAc = TimeIndex(sleep.Ac); _sleepDc = TimeIndex(sleep.Dc);
                // przy działającym limicie pokazujemy ustawienie użytkownika, a nie chwilową wartość limitu
                _cpuAc = LimitActive ? _baseAc : (int)Math.Clamp(cpu.Ac ?? 100, 5, 100);
                _cpuDc = LimitActive ? _baseDc : (int)Math.Clamp(cpu.Dc ?? 100, 5, 100);
                HasBoost = boost.Ac != null;
                _boostAc = (boost.Ac ?? 1) != 0; _boostDc = (boost.Dc ?? 1) != 0;
                _boostModeAc = (boost.Ac ?? 2).ToString(); _boostModeDc = (boost.Dc ?? 2).ToString();
                HasMin = min.Ac != null;
                _minAc = (int)Math.Clamp(min.Ac ?? 5, 0, 100); _minDc = (int)Math.Clamp(min.Dc ?? 5, 0, 100);
                HasEpp = epp.Ac != null;
                _eppAc = (int)Math.Clamp(epp.Ac ?? 50, 0, 100); _eppDc = (int)Math.Clamp(epp.Dc ?? 50, 0, 100);
                HasSettings = screen.Ac != null || cpu.Ac != null;

                foreach (var n in new[] { nameof(ScreenAc), nameof(ScreenDc), nameof(SleepAc), nameof(SleepDc),
                                          nameof(ScreenAcText), nameof(ScreenDcText), nameof(SleepAcText), nameof(SleepDcText),
                                          nameof(CpuAc), nameof(CpuDc), nameof(BoostAc), nameof(BoostDc),
                                          nameof(BoostModeAc), nameof(BoostModeDc), nameof(MinAc), nameof(MinDc),
                                          nameof(EppAc), nameof(EppDc) })
                    Raise(n);
                RaiseEdit();
            }
            finally { _reading = false; }
            DetectProfile();
        }

        private void SetTime(ref int field, int value, Guid sub, Guid setting, bool ac, string name)
        {
            value = Math.Clamp(value, 0, Times.Length - 1);
            if (field == value) return;
            field = value;
            Raise(name); Raise(name + "Text");
            if (_reading || _active is not { } a) return;
            if (!PowerPlans.Write(a, sub, setting, ac, Times[value])) ShowError?.Invoke(Loc.T("PwErrWrite"));
        }

        private void SetCpu(ref int field, int value, bool ac, string name)
        {
            value = Math.Clamp(value, 5, 100);
            if (field == value) return;
            field = value;
            Raise(name);
            if (_reading || _active is not { } a) return;
            int write = value;
            if (LimitActive)
            {
                if (ac) _baseAc = value; else _baseDc = value;
                SaveBase();
                write = Math.Min(value, _limitPct);
            }
            if (!PowerPlans.Write(a, PowerPlans.SubProcessor, PowerPlans.ProcMax, ac, (uint)write)) ShowError?.Invoke(Loc.T("PwErrWrite"));
            DetectProfile();
        }

        private void SetPct(ref int field, int value, int min, Guid setting, bool ac, string name)
        {
            value = Math.Clamp(value, min, 100);
            if (field == value) return;
            field = value;
            Raise(name);
            if (_reading || _active is not { } a) return;
            if (!PowerPlans.Write(a, PowerPlans.SubProcessor, setting, ac, (uint)value)) ShowError?.Invoke(Loc.T("PwErrWrite"));
        }

        private void SetBoost(bool value, bool ac)
        {
            if ((ac ? _boostAc : _boostDc) == value) return;
            WriteBoost(ac, value ? 2u : 0u);
        }

        private void SetBoostMode(string value, bool ac)
        {
            if (!uint.TryParse(value, out var v) || (ac ? _boostModeAc : _boostModeDc) == value) return;
            WriteBoost(ac, v);
        }

        private void WriteBoost(bool ac, uint v)
        {
            if (_reading || _active is not { } a) return;
            if (!PowerPlans.Write(a, PowerPlans.SubProcessor, PowerPlans.ProcBoost, ac, v)) ShowError?.Invoke(Loc.T("PwErrWrite"));
            ReadState();
        }

        // ================================================================== limit mocy procesora (tryb eksperta)
        //
        // Windows nie pozwala ustawić limitu w watach, więc Watted robi to sam: co 2 s porównuje
        // pobór procesora z limitem i obniża albo podnosi "maks. wydajność procesora".

        private int _limitPct = 100, _baseAc = 100, _baseDc = 100;
        private int _belowTicks;
        private double? _cpuW;
        private bool _limitActive;

        public bool LimitActive => _limitActive;

        public bool LimitEnabled
        {
            get => _settings.PowerLimitEnabled;
            set
            {
                if (_settings.PowerLimitEnabled == value) return;
                _settings.PowerLimitEnabled = value;
                // pierwsze włączenie: rozsądny start zamiast sztywnych 25 W (na PC to byłoby bardzo mało)
                if (value && !_settings.PowerLimitChosen)
                {
                    int peak = _settings.CpuPeakW;
                    int start = peak > 0 ? (int)Math.Round(peak * 0.7 / 5) * 5 : (_hasBattery ? 25 : 90);
                    _settings.PowerLimitW = Math.Clamp(start, LimitMin, LimitMax);
                    Raise(nameof(LimitW));
                    Raise(nameof(LimitMax));
                }
                _settings.Save();
                Raise(nameof(LimitEnabled));
                UpdateLimiterState();
            }
        }

        public int LimitW
        {
            get => _settings.PowerLimitW;
            set
            {
                value = Math.Clamp(value, LimitMin, 600);
                if (_settings.PowerLimitW == value) return;
                _settings.PowerLimitW = value;
                _settings.PowerLimitChosen = true;
                _settings.Save();
                Raise(nameof(LimitW));
                _belowTicks = 0;
            }
        }

        /// <summary>
        /// Najniższy limit: 10 W na laptopie, 30 W na PC (niżej komputer byłby praktycznie nieużywalny).
        /// </summary>
        public int LimitMin => _hasBattery ? 10 : 30;

        /// <summary>
        /// Najwyższy limit: co najmniej 150 W (laptop) / 400 W (PC) - mocne procesory z PBO biorą ponad 300 W.
        /// Gdy procesor zmierzy więcej, zakres sam się rozszerza (125% rekordu, maks. 600 W).
        /// </summary>
        public int LimitMax
        {
            get
            {
                double max = Math.Max(_hasBattery ? 150 : 400, _settings.CpuPeakW * 1.25);
                max = Math.Max(max, _settings.PowerLimitW);
                return (int)Math.Clamp(Math.Ceiling(max / 10) * 10, 50, 600);
            }
        }

        private DateTime _peakSaved = DateTime.MinValue;

        /// <summary>Zapamiętuje najwyższy pobór procesora (do zakresu suwaka).</summary>
        private void TrackPeak(double w)
        {
            if (w <= _settings.CpuPeakW + 0.5 || w > 800) return;
            int before = LimitMax;
            _settings.CpuPeakW = (int)Math.Ceiling(w);
            if ((DateTime.Now - _peakSaved).TotalSeconds >= 30) { _peakSaved = DateTime.Now; _settings.Save(); }
            if (LimitMax != before) Raise(nameof(LimitMax));
        }

        private string _limitStatus = "";
        public string LimitStatus { get => _limitStatus; private set => Set(ref _limitStatus, value); }

        /// <summary>Uruchamia albo zatrzymuje limit zależnie od ustawień (działa tylko w trybie eksperta).</summary>
        private void UpdateLimiterState()
        {
            bool want = _expert && _settings.PowerLimitEnabled;
            if (want == _limitActive) return;
            var plan = _active ?? PowerPlans.Active();
            if (plan is not { } a) return;
            _active = a;

            if (want)
            {
                // ustawienie sprzed limitu - z pliku (po awarii/restarcie) albo z Windows
                if (_settings.PowerLimitBaseAc > 0) { _baseAc = _settings.PowerLimitBaseAc; _baseDc = _settings.PowerLimitBaseDc; }
                else
                {
                    var cpu = PowerPlans.Read(a, PowerPlans.SubProcessor, PowerPlans.ProcMax);
                    _baseAc = (int)Math.Clamp(cpu.Ac ?? 100, 5, 100);
                    _baseDc = (int)Math.Clamp(cpu.Dc ?? 100, 5, 100);
                }
                _limitPct = Math.Max(_baseAc, _baseDc);
                _limitActive = true;
                SaveBase();
                Log.Write($"Power limit on: {_settings.PowerLimitW} W (base {_baseAc}/{_baseDc} %)");
            }
            else
            {
                RestoreBase();
                Log.Write("Power limit off");
            }
            Raise(nameof(LimitActive));
            LimitActiveChanged?.Invoke(_limitActive);
            ReadState();
        }

        /// <summary>MainWindow włącza wtedy szybkie odczyty procesora (co 250 ms).</summary>
        public event Action<bool>? LimitActiveChanged;

        /// <summary>Przywraca maks. wydajność procesora sprzed limitu (np. przy zamykaniu programu).</summary>
        public void RestoreBase()
        {
            var a = _active ?? PowerPlans.Active();
            if (_settings.PowerLimitBaseAc > 0 && a is { } plan)
            {
                PowerPlans.Write(plan, PowerPlans.SubProcessor, PowerPlans.ProcMax, true, (uint)_settings.PowerLimitBaseAc);
                PowerPlans.Write(plan, PowerPlans.SubProcessor, PowerPlans.ProcMax, false, (uint)Math.Max(5, _settings.PowerLimitBaseDc));
            }
            _settings.PowerLimitBaseAc = _settings.PowerLimitBaseDc = 0;
            _settings.Save();
            _limitActive = false;
            LimitStatus = "";
        }

        /// <summary>Po starcie: dokończenie przerwanego limitu albo jego wznowienie.</summary>
        public void Start(bool expert)
        {
            if (!(expert && _settings.PowerLimitEnabled) && _settings.PowerLimitBaseAc > 0) RestoreBase();
            Expert = expert;
            UpdateLimiterState();
        }

        private void SaveBase()
        {
            _settings.PowerLimitBaseAc = _baseAc;
            _settings.PowerLimitBaseDc = _baseDc;
            _settings.Save();
        }

        /// <summary>
        /// Wywoływane przy każdym odczycie poboru procesora - przy działającym limicie co 250 ms
        /// (także gdy okno jest schowane). Regulator proporcjonalny: im dalej od limitu, tym większy krok.
        /// </summary>
        public void OnCpuPower(double? cpuW)
        {
            _cpuW = cpuW;
            if (cpuW is { } peak) TrackPeak(peak);
            if (!_limitActive) return;
            if (cpuW is not { } w || w <= 0)
            {
                LimitStatus = Loc.T("PwLimitNoData");
                return;
            }

            double limit = Math.Max(LimitMin, _settings.PowerLimitW);
            int baseNow = _onAc ? _baseAc : _baseDc;
            int pct = Math.Min(_limitPct, baseNow);
            int next = pct;

            if (w > limit * 1.02)
            {
                // ponad limit: szybko w dół (wydajność ~ proporcjonalna do mocy)
                double ideal = pct * limit / w;
                next = (int)Math.Floor(pct - Math.Max(1, (pct - ideal) * 0.7));
                _belowTicks = 0;
            }
            else if (w < limit * 0.94 && pct < baseNow)
            {
                // zapas: w górę ostrożniej i dopiero po 2 kolejnych odczytach (bez "piłowania")
                if (++_belowTicks >= 2)
                {
                    double ideal = pct * limit / w;
                    next = (int)Math.Ceiling(pct + Math.Clamp((ideal - pct) * 0.35, 1, 10));
                    _belowTicks = 0;
                }
            }
            else _belowTicks = 0;

            next = Math.Clamp(next, 5, baseNow);
            if (next != pct && _active is { } a)
            {
                _limitPct = next;
                PowerPlans.Write(a, PowerPlans.SubProcessor, PowerPlans.ProcMax, _onAc, (uint)next);
            }
            UpdateLimitStatus(w);
        }

        /// <summary>Po zmianie zasilacz/bateria limit przenosi się na nowe źródło.</summary>
        private void ReapplyLimit()
        {
            if (!_limitActive || _active is not { } a) return;
            int baseNow = _onAc ? _baseAc : _baseDc;
            PowerPlans.Write(a, PowerPlans.SubProcessor, PowerPlans.ProcMax, _onAc, (uint)Math.Min(_limitPct, baseNow));
        }

        private void UpdateLimitStatus(double w)
        {
            int baseNow = _onAc ? _baseAc : _baseDc;
            int pct = Math.Min(_limitPct, baseNow);
            LimitStatus = pct < baseNow
                ? Loc.F("PwLimitActive", Math.Round(w), pct)
                : Loc.F("PwLimitIdle", Math.Round(w));
        }

        // ================================================================== pomocnicze

        private static int TimeIndex(uint? seconds)
        {
            if (seconds is not { } s || s == 0) return Times.Length - 1;
            int best = 0;
            for (int i = 0; i < Times.Length - 1; i++)
                if (Math.Abs((long)Times[i] - s) < Math.Abs((long)Times[best] - s)) best = i;
            return best;
        }

        private static string TimeText(int index)
        {
            uint s = Times[Math.Clamp(index, 0, Times.Length - 1)];
            if (s == 0) return Loc.T("PwNever");
            if (s < 3600) return Loc.F("PwMin", s / 60);
            return Loc.F("PwHours", s / 3600);
        }

        // ================================================================== jasność ekranu (laptop)

        private bool _brightnessSupported, _brightnessLoading, _brightnessWriting, _brightnessReading;
        private int _brightness;
        private int? _pendingBrightness;
        private DateTime _brightnessChanged = DateTime.MinValue;

        public bool BrightnessSupported { get => _brightnessSupported; private set => Set(ref _brightnessSupported, value); }

        public int Brightness
        {
            get => _brightness;
            set
            {
                value = Math.Clamp(value, 0, 100);
                if (!Set(ref _brightness, value) || _brightnessLoading) return;
                _brightnessChanged = DateTime.Now;
                _pendingBrightness = value;
                if (!_brightnessWriting) WriteBrightness();
            }
        }

        /// <summary>Zapisy w tle - przy przeciąganiu suwaka trafia tylko najnowsza wartość.</summary>
        private async void WriteBrightness()
        {
            _brightnessWriting = true;
            try
            {
                while (_pendingBrightness is int v)
                {
                    _pendingBrightness = null;
                    await Task.Run(() => ScreenBrightness.Set(v));
                }
            }
            catch (Exception ex) { Log.Write("Brightness", ex); }
            finally { _brightnessWriting = false; }
        }

        /// <summary>Jasność mogła zmienić się klawiszami - odczyt w tle (nie w trakcie przeciągania suwaka).</summary>
        private async void RefreshBrightness()
        {
            if (_brightnessReading || _brightnessWriting || (DateTime.Now - _brightnessChanged).TotalSeconds < 3) return;
            _brightnessReading = true;
            try
            {
                var v = await Task.Run(ScreenBrightness.Get);
                if (_brightnessWriting || (DateTime.Now - _brightnessChanged).TotalSeconds < 3) return;
                if (v is int b)
                {
                    _brightnessLoading = true;
                    Brightness = b;
                    _brightnessLoading = false;
                    BrightnessSupported = true;
                }
                else BrightnessSupported = false;
            }
            catch (Exception ex) { Log.Write("Brightness read", ex); }
            finally { _brightnessReading = false; _brightnessLoading = false; }
        }

        // ================================================================== reguły aplikacji (tryb eksperta)

        public ObservableCollection<RuleVM> Rules { get; } = new();
        public ObservableCollection<AppSuggestionVM> Suggestions { get; } = new();
        public RelayCommand AddRuleCommand { get; }
        public RelayCommand ToggleAddCommand { get; }
        public bool HasRules => Rules.Count > 0;

        public bool RulesEnabled
        {
            get => _settings.RulesEnabled;
            set
            {
                if (_settings.RulesEnabled == value) return;
                _settings.RulesEnabled = value;
                _settings.Save();
                Raise(nameof(RulesEnabled));
            }
        }

        private bool _showAddRule;
        public bool ShowAddRule
        {
            get => _showAddRule;
            set
            {
                if (!Set(ref _showAddRule, value)) return;
                if (value) LoadSuggestions();
            }
        }

        private string _newRuleName = "", _newRuleProfile = "performance", _ruleStatus = "", _ruleError = "";
        public string NewRuleName { get => _newRuleName; set { if (Set(ref _newRuleName, value ?? "")) RuleError = ""; } }
        public string NewRuleProfile { get => _newRuleProfile; set => Set(ref _newRuleProfile, value ?? "performance"); }
        public string RuleStatus { get => _ruleStatus; private set => Set(ref _ruleStatus, value); }
        public string RuleError { get => _ruleError; private set => Set(ref _ruleError, value); }

        private AppRule? _activeRule;
        private string _beforeRule = "";

        private async void LoadSuggestions()
        {
            try
            {
                var names = await Task.Run(() =>
                {
                    var set = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var p in System.Diagnostics.Process.GetProcesses())
                    {
                        try
                        {
                            // programy z oknem - tych użytkownik szuka (gry, przeglądarki, edytory)
                            if (p.MainWindowHandle != IntPtr.Zero && p.Id != Environment.ProcessId) set.Add(p.ProcessName);
                        }
                        catch { }
                        finally { p.Dispose(); }
                    }
                    foreach (var skip in new[] { "explorer", "ApplicationFrameHost", "TextInputHost", "SystemSettings", "ShellExperienceHost", "StartMenuExperienceHost", "SearchHost" })
                        set.Remove(skip);
                    return set.ToList();
                });
                Suggestions.Clear();
                foreach (var n in names.Take(40)) Suggestions.Add(new AppSuggestionVM(n, x => NewRuleName = x));
            }
            catch (Exception ex) { Log.Write("Rule suggestions", ex); }
        }

        private void AddRule()
        {
            var name = AppSettings.NormalizeProcessName(NewRuleName);
            if (name.Length == 0) { RuleError = Loc.T("RlErrEmpty"); return; }
            if (_settings.Rules.Any(r => r.Process.Equals(name, StringComparison.OrdinalIgnoreCase))) { RuleError = Loc.T("RlErrExists"); return; }
            var rule = new AppRule { Process = name, Profile = NewRuleProfile };
            _settings.Rules.Add(rule);
            _settings.Save();
            Rules.Add(new RuleVM(this, rule));
            Raise(nameof(HasRules));
            NewRuleName = "";
            ShowAddRule = false;
            Log.Write($"Rule added: {name} -> {rule.Profile}");
        }

        internal void RemoveRule(RuleVM vm)
        {
            _settings.Rules.Remove(vm.Rule);
            _settings.Save();
            Rules.Remove(vm);
            Raise(nameof(HasRules));
        }

        /// <summary>Czy w ogóle trzeba sprawdzać procesy (MainWindow pyta co 5 s).</summary>
        public bool RulesNeeded => (_expert && _settings.RulesEnabled && _settings.Rules.Count > 0) || _activeRule != null;

        /// <summary>
        /// Co 5 s: lista uruchomionych programów (nazwy bez ".exe", małe litery). Pierwsza pasująca reguła
        /// włącza swój tryb; gdy program się zamknie, wraca tryb automatyczny albo ten sprzed reguły.
        /// </summary>
        public void CheckRules(HashSet<string> running)
        {
            AppRule? match = null;
            if (_expert && _settings.RulesEnabled)
                match = _settings.Rules.FirstOrDefault(r => running.Contains(r.Process.ToLowerInvariant()));

            if (match != null)
            {
                if (_activeRule == null || !_activeRule.Process.Equals(match.Process, StringComparison.OrdinalIgnoreCase))
                {
                    if (_activeRule == null) _beforeRule = _profileKey;
                    _activeRule = match;
                    _active = PowerPlans.Active();
                    ReadState();
                    var p = Profiles.FirstOrDefault(x => x.Key == match.Profile);
                    if (p != null && p.Key != _profileKey) ApplyProfile(p, userChoice: false);
                    Event?.Invoke(Loc.F("EvRuleOn", match.Process, p?.Name ?? match.Profile));
                    UpdateRuleState();
                }
            }
            else if (_activeRule != null)
            {
                var ended = _activeRule;
                _activeRule = null;
                _active = PowerPlans.Active();
                ReadState();
                if (_settings.PowerAuto && _hasBattery) ApplyAuto();
                else if (Profiles.FirstOrDefault(x => x.Key == _beforeRule) is { } back && back.Key != _profileKey) ApplyProfile(back, userChoice: false);
                Event?.Invoke(Loc.F("EvRuleOff", ended.Process));
                UpdateRuleState();
            }
        }

        private void UpdateRuleState()
        {
            foreach (var r in Rules) r.IsActive = ReferenceEquals(r.Rule, _activeRule);
            RuleStatus = _activeRule == null ? "" : Loc.F("RlActive", _activeRule.Process, Loc.T("Pf_" + _activeRule.Profile));
        }

        public void Relocalize()
        {
            foreach (var r in Rules) r.Relocalize();
            UpdateRuleState();
            Raise(nameof(SourceText));
            foreach (var p in Profiles) p.Relocalize();
            foreach (var n in new[] { nameof(ScreenAcText), nameof(ScreenDcText), nameof(SleepAcText), nameof(SleepDcText) }) Raise(n);
            if (_cpuW is { } w && _limitActive) UpdateLimitStatus(w);
        }
    }
}
