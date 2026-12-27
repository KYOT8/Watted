using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using Watted.Core;

namespace Watted.UI
{
    /// <summary>Etykieta części na pierwszym ekranie.</summary>
    public sealed class HwPartVM : ObservableObject
    {
        public HwPartVM(string id) { Id = id; }
        /// <summary>"cpu0", "igpu", "gpu1", "ram", "nvme", "ssd", "hdd", "ext", "fan", "cool", "bat", "board".</summary>
        public string Id { get; }

        private string _title = "", _value = "";
        private bool _isRight, _isWarn;
        public string Title { get => _title; set => Set(ref _title, value); }
        public string Value { get => _value; set { if (Set(ref _value, value)) Raise(nameof(HasValue)); } }
        public bool HasValue => _value.Length > 0;
        /// <summary>Etykieta stoi po prawej stronie modelu (tekst do prawej).</summary>
        public bool IsRight { get => _isRight; set => Set(ref _isRight, value); }
        /// <summary>Coś wymaga uwagi: bardzo gorąco, zły stan dysku, stojący wentylator.</summary>
        public bool IsWarn { get => _isWarn; set => Set(ref _isWarn, value); }
    }

    /// <summary>Wiersz w panelu części.</summary>
    public sealed class HwFactVM : ObservableObject
    {
        private string _label = "", _value = "", _tip = "";
        private double? _bar;
        private bool _warn;
        public string Label { get => _label; set => Set(ref _label, value); }
        public string Value { get => _value; set => Set(ref _value, value); }
        public string? Tip { get => _tip.Length > 0 ? _tip : null; set => Set(ref _tip, value ?? ""); }
        /// <summary>Pasek pod wierszem 0..100.</summary>
        public double? Bar { get => _bar; set { if (Set(ref _bar, value)) { Raise(nameof(HasBar)); Raise(nameof(BarValue)); } } }
        public bool HasBar => _bar != null;
        public double BarValue => _bar ?? 0;
        public bool Warn { get => _warn; set => Set(ref _warn, value); }
    }

    /// <summary>Grupa wierszy: jedna karta, jeden dysk, jedna kość pamięci.</summary>
    public sealed class HwGroupVM : ObservableObject
    {
        private string _title = "", _sub = "", _state = "", _note = "";
        private bool _good, _warn;
        public string Title { get => _title; set { if (Set(ref _title, value)) Raise(nameof(HasTitle)); } }
        public bool HasTitle => _title.Length > 0;
        public string Sub { get => _sub; set { if (Set(ref _sub, value)) Raise(nameof(HasSub)); } }
        public bool HasSub => _sub.Length > 0;
        public string State { get => _state; set => Set(ref _state, value); }
        public bool Good { get => _good; set => Set(ref _good, value); }
        public bool Warn { get => _warn; set => Set(ref _warn, value); }
        public string Note { get => _note; set { if (Set(ref _note, value)) Raise(nameof(HasNote)); } }
        public bool HasNote => _note.Length > 0;
        public ObservableCollection<HwFactVM> Facts { get; } = new();
    }

    /// <summary>Liczba z przebiegiem w panelu części (temperatura, pobór mocy...).</summary>
    public sealed class HwTrendVM : ObservableObject
    {
        private string _label = "", _value = "";
        private IReadOnlyList<double> _points = Array.Empty<double>();
        public string Label { get => _label; set => Set(ref _label, value); }
        public string Value { get => _value; set => Set(ref _value, value); }
        public IReadOnlyList<double> Points { get => _points; set { _points = value; Raise(nameof(Points)); } }
    }

    /// <summary>Obudowa (z podglądem na tym samym sprzęcie) albo miejsce chłodnicy do wyboru.</summary>
    public sealed class HwCaseVM : ObservableObject
    {
        public HwCaseVM(string key, string title) { Key = key; Title = title; }
        public string Key { get; }
        public string Title { get; }
        private RigScene? _scene;
        private bool _selected;
        public RigScene? Scene { get => _scene; set => Set(ref _scene, value); }
        public bool IsSelected { get => _selected; set => Set(ref _selected, value); }
    }

    /// <summary>
    /// Pierwszy ekran: z odczytów i specyfikacji składa listę części, model komputera i panel ze szczegółami.
    /// Rodzaj komputera i liczba części pochodzą z wykrytego sprzętu, użytkownik wybiera tylko obudowę i chłodzenie.
    /// </summary>
    public sealed class HardwareVM : ObservableObject
    {
        private readonly MainViewModel _vm;
        private readonly AppSettings _settings;
        private const int Keep = 150;
        private readonly Dictionary<string, List<double>> _trends = new();

        public HardwareVM(MainViewModel vm, AppSettings settings)
        {
            _vm = vm;
            _settings = settings;
        }

        public ObservableCollection<HwPartVM> Parts { get; } = new();
        public RigInfo? Rig { get; private set; }
        public RigScene? Scene { get; private set; }
        public Dictionary<string, PartReading> Readings { get; private set; } = new();

        /// <summary>Nowy model (true - pierwszy raz, z animacją otwierania).</summary>
        public event Action<bool>? SceneChanged;
        /// <summary>Nowe odczyty: kolory, wypełnienia i teksty.</summary>
        public event Action? Updated;

        /// <summary>Obroty wentylatorów: obudowa (albo laptop) i procesor; null - komputer ich nie podaje.</summary>
        public double? CaseRpm { get; private set; }
        public double? CpuRpm { get; private set; }
        public double? CpuTemp { get; private set; }

        private Snapshot? _snap;
        private DateTime _firstAt = DateTime.MinValue;

        private bool _ready;
        public bool Ready { get => _ready; private set => Set(ref _ready, value); }

        // ------------------------------------------------------------------ odczyty

        /// <summary>Historia do wykresów w panelu; działa też przy schowanym oknie (kilka liczb na odczyt).</summary>
        public void Record(Snapshot snap)
        {
            if (snap.Initializing) return;
            if (snap.AfterGap) _trends.Clear();   // komputer spał: "2 minuty temu" nie może znaczyć "wczoraj"
            int steps = Math.Min(Keep, snap.Steps(_settings.RefreshSeconds));
            foreach (var (key, c) in Named(snap))
            {
                Push(key + ".t", c.TemperatureC);
                Push(key + ".w", c.Watts);
                Push(key + ".l", c.LoadPercent);
            }
            Push("total", snap.TotalWatts);
            Push("bat", snap.Battery?.ChargePercent);
            if (_vm.Specs.Data != null) Push("ram", _vm.Specs.RamUsePct);
            Push("fan", snap.Fans.Where(f => !f.IsGpu && !RigInfo.IsPump(f)).Select(f => (double?)f.Rpm).DefaultIfEmpty(null).Max());

            void Push(string key, double? v)
            {
                if (v is not { } x || double.IsNaN(x)) return;
                if (!_trends.TryGetValue(key, out var list)) _trends[key] = list = new List<double>(Keep + 1);
                for (int i = 0; i < steps; i++) list.Add(x);
                if (list.Count > Keep) list.RemoveRange(0, list.Count - Keep);
            }
        }

        public IReadOnlyList<double> Trend(string key) => _trends.TryGetValue(key, out var l) ? l : Array.Empty<double>();

        /// <summary>Procesory i karty z ich kluczami w modelu.</summary>
        private static IEnumerable<(string Key, ComponentReading C)> Named(Snapshot snap)
        {
            int cpu = 0, gpu = 0;
            foreach (var c in snap.Components)
                if (c.Kind == ComponentKind.Cpu) yield return ("cpu" + cpu++, c);
                else if (c.Kind == ComponentKind.Gpu) yield return (c.IsIntegratedGpu ? "igpu" : "gpu" + gpu++, c);
        }

        /// <summary>Dyski: ze stanu SMART, a zanim się wczyta - ze specyfikacji.</summary>
        private List<(string Key, string Name, string Type, ulong Size, DriveHealthInfo? H)> Drives()
        {
            var list = _vm.Drives.Last.Count > 0
                ? _vm.Drives.Last.Select(d => (d.Name.Length > 0 ? d.Name : Loc.F("DrDisk", d.Number), d.Type, d.SizeBytes, (DriveHealthInfo?)d))
                : (_vm.Specs.Data?.Disks ?? new()).Select(d => (d.Name, d.Type, d.SizeBytes, (DriveHealthInfo?)null));
            var count = new Dictionary<string, int>();
            var result = new List<(string, string, string, ulong, DriveHealthInfo?)>();
            foreach (var (name, type, size, h) in list)
            {
                string g = RigInfo.DriveGroup(type);
                int i = count.TryGetValue(g, out var n) ? n : 0;
                count[g] = i + 1;
                result.Add(($"{g}:{i}", name, type, size, h));
            }
            return result;
        }

        /// <summary>Odświeża ekran; wywoływane tylko, gdy okno jest widoczne.</summary>
        public void Update(Snapshot snap)
        {
            if (snap.Initializing) return;
            _snap = snap;
            if (_firstAt == DateTime.MinValue) _firstAt = DateTime.UtcNow;
            // specyfikacja (WMI) przychodzi chwilę później; czekamy na nią, żeby model nie przebudowywał się na oczach
            if (_vm.Specs.Data == null && DateTime.UtcNow - _firstAt < TimeSpan.FromSeconds(6)) return;

            var rig = Detect(snap);
            bool fresh = Rig == null, changed = rig != Rig;
            if (changed)
            {
                Rig = rig;
                Scene = RigScene.Build(rig);
                Raise(nameof(HasCase));
                Raise(nameof(HasInside));
                RefreshOptions();
            }
            Read(snap);
            FillParts(snap);
            FillSplit(snap);
            FillCaptions(snap);
            if (changed)
            {
                Ready = true;
                SceneChanged?.Invoke(fresh);
            }
            // stacjonarny, pierwszy raz: obudowy i chłodzenia Windows nie zna, więc pytamy - obok modelu, bez zasłaniania programu
            if (fresh && HasCase && IsModel && !_settings.HomeAsked) Toggle("view");
            Updated?.Invoke();
            if (IsOpen) FillPanel();
            if (!IsModel) FillSheet();
        }

        private RigInfo Detect(Snapshot snap)
        {
            string kind = _settings.HomeCase;
            // bez wyboru: dużo wentylatorów mieści się w "akwarium", reszta to zwykła obudowa
            if (kind.Length == 0) kind = snap.Fans.Count(f => !f.IsGpu && !f.IsCpuFan && !RigInfo.IsPump(f)) >= 6 ? "aquarium" : "classic";
            return RigInfo.From(_vm.Specs.Data, snap.Components, Drives().Select(d => d.Type).ToList(), snap.Fans, snap.Battery != null, kind, _settings.HomeCooler, _settings.HomeRadiator);
        }

        /// <summary>Po zmianie obudowy, chłodzenia albo nowym odczycie dysków.</summary>
        public void Refresh()
        {
            if (_snap != null) Update(_snap);
        }

        public void Relocalize()
        {
            Cases.Clear();
            Radiators.Clear();
            RefreshOptions();
            Refresh();
        }

        private void Read(Snapshot snap)
        {
            var r = new Dictionary<string, PartReading>();
            foreach (var (key, c) in Named(snap)) r[key] = new(c.TemperatureC, (c.LoadPercent ?? 0) / 100);
            r["ram"] = new(null, _vm.Specs.RamUsePct / 100);
            if (snap.Battery?.ChargePercent is { } ch) r["bat"] = new(null, ch / 100);
            foreach (var d in Drives()) r[d.Key] = new(d.H?.TempC, 0);
            Readings = r;
            CpuTemp = r.TryGetValue("cpu0", out var cpu) ? cpu.Temp : null;
            CpuRpm = snap.Fans.Where(f => f.IsCpuFan).Select(f => (double?)f.Rpm).FirstOrDefault();
            CaseRpm = snap.Fans.Where(f => !f.IsGpu && !f.IsCpuFan && !RigInfo.IsPump(f)).Select(f => (double?)f.Rpm).DefaultIfEmpty(null).Average()
                      ?? (Rig?.Form == RigForm.Desktop ? null : CpuRpm);
        }

        // ------------------------------------------------------------------ etykiety

        public static string PartOf(string key)
        {
            int i = key.IndexOf(':');
            return i > 0 ? key[..i] : key;
        }

        /// <summary>Klucz w modelu, do którego prowadzi linia etykiety.</summary>
        public static string AnchorKey(string part) => part is "nvme" or "ssd" or "hdd" or "ext" ? part + ":0" : part;

        private static string Join(params string?[] parts) => string.Join(", ", parts.Where(p => !string.IsNullOrEmpty(p)));

        private void FillParts(Snapshot snap)
        {
            var c = Loc.Culture;
            var want = new List<(string Id, string Title, string Value, bool Warn)>();
            var named = Named(snap).ToList();
            int cpus = named.Count(x => x.C.Kind == ComponentKind.Cpu), gpus = named.Count(x => x.C.Kind == ComponentKind.Gpu && !x.C.IsIntegratedGpu);
            foreach (var (key, r) in named)
            {
                if (Scene?.Anchors.ContainsKey(key) != true) continue;
                string title = key == "igpu" ? Loc.T(gpus > 0 ? "HwIgpu" : "HwGpu")
                    : r.Kind == ComponentKind.Cpu ? Loc.T("TypeCpu") + (cpus > 1 ? " " + (key[3] - '0' + 1) : "")
                    : Loc.T("HwGpu") + (gpus > 1 ? " " + (key[3] - '0' + 1) : "");
                string value = Join(r.TemperatureC is { } t ? Fmt.Temp(t) : null, r.Watts is { } w ? Fmt.WattsUnit(w) : null);
                if (value.Length == 0 && r.LoadPercent is { } l) value = Fmt.Load(l);
                want.Add((key, title, value, r.TemperatureC is >= 92));
            }

            if (_vm.Specs.Data is { RamTotalBytes: > 0 } sd)
                want.Add(("ram", Loc.T("HwRam"), Loc.F("HwOf", (sd.RamTotalBytes / 1073741824.0 * _vm.Specs.RamUsePct / 100).ToString("0.0", c), SpecFmt.Bytes(sd.RamTotalBytes)), _vm.Specs.RamUsePct > 95));

            foreach (var g in Drives().GroupBy(d => PartOf(d.Key)))
            {
                var temps = g.Where(d => d.H?.TempC != null).Select(d => d.H!.TempC!.Value).ToList();
                bool bad = g.Any(d => d.H is { State: DriveState.Warning or DriveState.Bad });
                int n = g.Count();
                string kind = Loc.T(g.Key switch { "nvme" => "HwNvme", "ssd" => "HwSsd", "hdd" => "HwHdd", _ => "HwExt" });
                string value = bad ? Loc.T("HwCheck") : temps.Count > 0 ? Fmt.Temp(temps.Max()) : SpecFmt.DiskSize((ulong)g.Sum(d => (double)d.Size));
                want.Add((g.Key, n > 1 ? $"{n} × {kind}" : kind, value, bad));
            }

            var air = snap.Fans.Where(f => !f.IsGpu && !RigInfo.IsPump(f)).ToList();
            if (air.Count > 0 && Scene?.Anchors.ContainsKey("fan") == true)
            {
                double max = air.Max(f => f.Rpm);
                want.Add(("fan", Loc.T(air.Count > 1 ? "HwFans" : "HwFan"), max < 1 ? Loc.T("HwFanIdle") : max.ToString("N0", c) + " " + Loc.T("BdRpm"),
                    air.Any(f => f.Rpm < 1 && !f.IsIntentionalStop && _spun.Contains(f.Id))));
                foreach (var f in air) if (f.Rpm > 100) _spun.Add(f.Id);
            }
            if (Rig is { Water: true })
                want.Add(("cool", Loc.T("HwCool"), snap.Fans.FirstOrDefault(RigInfo.IsPump) is { } pump ? Loc.F("HwPump", pump.Rpm.ToString("N0", c)) : "", false));
            if (snap.Battery is { } b && Scene?.Anchors.ContainsKey("bat") == true)
                want.Add(("bat", Loc.T("Battery"), Join(b.ChargePercent is { } p ? Fmt.Percent(p) : null, b.IsCharging ? Loc.T("HwCharging") : null), b.ChargePercent is < 10 && b.IsDischarging));
            if (Rig?.Form == RigForm.Desktop && (snap.BoardTemps.Count > 0 || _vm.Specs.Data?.Board.Length > 0))
                want.Add(("board", Loc.T("SpBoard"), snap.BoardTemps.Count > 0 ? Fmt.Temp(snap.BoardTemps.Max(x => x.Celsius)) : "", false));

            for (int i = Parts.Count - 1; i >= 0; i--)
                if (want.All(x => x.Id != Parts[i].Id)) Parts.RemoveAt(i);
            for (int i = 0; i < want.Count; i++)
            {
                var vm = Parts.FirstOrDefault(p => p.Id == want[i].Id);
                if (vm == null) Parts.Insert(Math.Min(i, Parts.Count), vm = new HwPartVM(want[i].Id));
                vm.Title = want[i].Title;
                vm.Value = want[i].Value;
                vm.IsWarn = want[i].Warn;
            }
        }

        private readonly HashSet<string> _spun = new();

        // ------------------------------------------------------------------ panel ze szczegółami

        private string _panel = "part", _part = "", _panelTitle = "", _panelSub = "", _panelNote = "";
        private bool _isOpen;
        /// <summary>Co pokazuje panel: "part" (część), "power" (pobór mocy), "system" (komputer) albo "view" (wygląd pierwszego ekranu).</summary>
        public string Panel { get => _panel; private set => Set(ref _panel, value); }
        public bool IsOpen { get => _isOpen; private set => Set(ref _isOpen, value); }
        /// <summary>Wybrana część; pusty tekst - żadna.</summary>
        public string Selected { get => _part; private set => Set(ref _part, value); }
        public string PanelTitle { get => _panelTitle; private set => Set(ref _panelTitle, value); }
        public string PanelSub { get => _panelSub; private set { if (Set(ref _panelSub, value)) Raise(nameof(HasPanelSub)); } }
        public bool HasPanelSub => _panelSub.Length > 0;
        public string PanelNote { get => _panelNote; private set { if (Set(ref _panelNote, value)) Raise(nameof(HasPanelNote)); } }
        public bool HasPanelNote => _panelNote.Length > 0;
        public ObservableCollection<HwTrendVM> Trends { get; } = new();
        public ObservableCollection<HwGroupVM> Groups { get; } = new();
        private int _unit;

        /// <summary>Kliknięcie w część albo etykietę: ten sam wybór drugi raz zamyka panel.</summary>
        public void Pick(string key)
        {
            if (key.Length == 0) { Close(); return; }
            if (key == "screen") { Toggle("power"); return; }
            string part = PartOf(key);
            if (part is "deck" or "base") { Close(); return; }
            if (part == "board" && Parts.All(p => p.Id != "board")) { Close(); return; }
            int unit = key.Length > part.Length + 1 && int.TryParse(key[(part.Length + 1)..], out var u) ? u : 0;
            if (IsOpen && Panel == "part" && Selected == part && (unit == _unit || key == part)) { Close(); return; }
            _unit = unit;
            Answered();
            Panel = "part";
            Selected = part;
            Groups.Clear();
            Trends.Clear();
            FillPanel();
            IsOpen = true;
        }

        public void Toggle(string panel)
        {
            if (IsOpen && Panel == panel) { Close(); return; }
            Selected = "";
            if (panel != "view") Answered();
            Panel = panel;
            Groups.Clear();
            Trends.Clear();
            FillPanel();
            IsOpen = true;
            if (panel == "view") RefreshOptions();
        }

        public void Close()
        {
            Answered();
            Selected = "";
            IsOpen = false;
        }

        /// <summary>Panel z pytaniem zamknięty: nie otworzy się już sam.</summary>
        private void Answered()
        {
            if (!IsOpen || Panel != "view" || _settings.HomeAsked) return;
            _settings.HomeAsked = true;
            _settings.Save();
        }

        private sealed record Fact(string Label, string Value, double? Bar = null, bool Warn = false, string? Tip = null);
        private sealed record Group(string Title, string Sub, List<Fact> Facts, string State = "", bool Good = false, bool Warn = false, string Note = "");

        private void FillPanel()
        {
            if (_snap == null) return;
            var groups = new List<Group>();
            var trends = new List<(string Label, string Value, IReadOnlyList<double> Points)>();
            string title = "", sub = "", note = "";
            if (Panel == "power") (title, sub) = (Loc.T("HwPower"), _vm.TotalLabel);
            else if (Panel == "view") (title, sub) = (Loc.T("HwView"), HasCase && IsModel ? Loc.T("HwViewHint") : "");
            else if (Panel == "system") (title, sub) = System(groups);
            else (title, sub, note) = Part(Selected, groups, trends);
            PanelTitle = title;
            PanelSub = sub;
            PanelNote = note;
            Sync(Trends, trends, () => new HwTrendVM(), (vm, t) => { vm.Label = t.Label; vm.Value = t.Value; vm.Points = t.Points; });
            Sync(Groups, groups);
        }

        /// <summary>Podmienia treść w istniejących wierszach - panel nie miga i nie przewija się na początek co sekundę.</summary>
        private static void Sync<TVm, T>(ObservableCollection<TVm> list, IReadOnlyList<T> items, Func<TVm> make, Action<TVm, T> fill)
        {
            while (list.Count > items.Count) list.RemoveAt(list.Count - 1);
            for (int i = 0; i < items.Count; i++)
            {
                if (i < list.Count) { fill(list[i], items[i]); continue; }
                var vm = make();
                fill(vm, items[i]);
                list.Add(vm);
            }
        }

        private (string Title, string Sub, string Note) Part(string id, List<Group> groups, List<(string, string, IReadOnlyList<double>)> trends)
        {
            var snap = _snap!;
            var c = Loc.Culture;
            var d = _vm.Specs.Data;
            var facts = new List<Fact>();
            string label = Parts.FirstOrDefault(p => p.Id == id)?.Title ?? "";

            var hit = Named(snap).FirstOrDefault(x => x.Key == id);
            if (hit.C is { } r)
            {
                if (r.TemperatureC is { } t) trends.Add((Loc.T("DrTemp"), Fmt.Temp(t), Trend(id + ".t")));
                if (r.Watts is { } w) trends.Add((Loc.T("HwPower"), Fmt.WattsUnit(w), Trend(id + ".w")));
                if (r.LoadPercent is { } l) facts.Add(new(Loc.T("HwLoad"), Fmt.Load(l), l));
                if (r.ClockMHz is { } mhz) facts.Add(new(Loc.T("HwClock"), (mhz / 1000).ToString("0.00", c) + " GHz"));
                foreach (var x in r.Details) if (x.Watts is { } dw) facts.Add(new(x.Label, Fmt.WattsUnit(dw)));
                if (r.Kind == ComponentKind.Cpu && d != null)
                {
                    int n = Math.Max(1, Rig?.Cpus ?? 1);
                    if (d.CpuCores > 0) facts.Add(new(Loc.T("DetCores"), d.CpuThreads > d.CpuCores ? Loc.F("HwCores", d.CpuCores / n, d.CpuThreads / n) : (d.CpuCores / n).ToString(c)));
                    if (d.CpuMaxMhz > 0) facts.Add(new(Loc.T("HwBase"), (d.CpuMaxMhz / 1000.0).ToString("0.0#", c) + " GHz"));
                    if (d.CpuL3Kb > 0) facts.Add(new(Loc.T("HwL3"), d.CpuL3Kb >= 1024 ? (d.CpuL3Kb / 1024.0 / n).ToString("0.#", c) + " MB" : d.CpuL3Kb + " KB"));
                }
                else if (d != null)
                {
                    var g = d.Gpus.FirstOrDefault(x => x.Name.Equals(r.Name, StringComparison.OrdinalIgnoreCase))
                         ?? d.Gpus.FirstOrDefault(x => x.Name.Contains(r.Name, StringComparison.OrdinalIgnoreCase) || r.Name.Contains(x.Name, StringComparison.OrdinalIgnoreCase));
                    if (g?.MemoryText.Length > 0) facts.Add(new(Loc.T("HwRam"), g.MemoryText));
                    if (g?.Driver.Length > 0) facts.Add(new(Loc.T("HwDriver"), g.Driver));
                }
                foreach (var f in snap.Fans.Where(f => r.Kind == ComponentKind.Cpu ? f.IsCpuFan && id == "cpu0" : f.IsGpu && id == "gpu0")) facts.Add(FanFact(f));
                groups.Add(new("", "", facts));
                return (r.Name.Length > 0 ? r.Name : label, r.Name.Length > 0 ? r.TypeLabel : "", r.Note ?? "");
            }

            switch (id)
            {
                case "ram" when d != null:
                    facts.Add(new(Loc.T("SpInUse"), _vm.Specs.RamUseText, _vm.Specs.RamUsePct));
                    if (d.RamSpeedText.Length > 0) facts.Add(new(Loc.T("HwSpeed"), d.RamSpeedText));
                    if (d.RamModules.Count > 0 && Rig is { RamSoldered: false })
                        facts.Add(new(Loc.T("SpModules"), d.RamSlots >= d.RamModules.Count ? Loc.F("SpModulesOf", d.RamModules.Count, d.RamSlots) : d.RamModules.Count.ToString(c)));
                    if (Rig is { RamSoldered: true }) facts.Add(new(Loc.T("HwMount"), Loc.T("HwSoldered")));
                    groups.Add(new("", "", facts));
                    if (Rig is { RamSoldered: false })
                        foreach (var m in d.RamModules)
                        {
                            var mf = new List<Fact> { new(Loc.T("HwSize"), SpecFmt.Bytes(m.Size)) };
                            if (m.Part.Length > 0) mf.Add(new(Loc.T("HwModel"), m.Part));
                            groups.Add(new(m.Slot.Length > 0 ? m.Slot : Loc.T("HwRam"), m.Maker, mf));
                        }
                    return ((d.RamTotalText + " " + d.RamType).Trim(), Loc.T("SpGroupMemory"), "");

                case "nvme" or "ssd" or "hdd" or "ext":
                    var all = Drives().Where(x => PartOf(x.Key) == id).ToList();
                    // kliknięty dysk pierwszy
                    foreach (var x in all.OrderBy(x => x.Key == $"{id}:{_unit}" ? 0 : 1)) groups.Add(DriveGroup(x.Name, x.Type, x.Size, x.H));
                    if (id != "ext" && Space() is { } space) groups.Add(space);
                    return (label, all.Any(x => x.H != null) ? _vm.Drives.Updated : "", "");

                case "fan":
                    var fans = snap.Fans.Where(f => !f.IsGpu && !RigInfo.IsPump(f)).ToList();
                    if (fans.Count == 0) return (Loc.T("HwFans"), "", Loc.T("HwFanUnknown"));
                    trends.Add((Loc.T("HwTopRpm"), fans.Max(f => f.Rpm).ToString("N0", c) + " " + Loc.T("BdRpm"), Trend("fan")));
                    groups.Add(new("", "", fans.Select(FanFact).ToList()));
                    return (Loc.T("HwFans"), "", "");

                case "cool":
                    foreach (var f in snap.Fans.Where(RigInfo.IsPump)) facts.Add(FanFact(f));
                    if (CpuTemp is { } ct) facts.Add(new(Loc.T("TypeCpu"), Fmt.Temp(ct)));
                    groups.Add(new("", "", facts));
                    return (Loc.T("HwCool"), "", "");

                case "bat" when snap.Battery != null:
                    var b = _vm.Battery;
                    if (b.HasCharge) trends.Add((b.ChargeSub.Length > 0 ? b.ChargeSub : Loc.T("BatCharge"), b.ChargeText, Trend("bat")));
                    if (b.HasHealth) facts.Add(new(Loc.T("BatHealth"), b.HealthText, b.HealthValue, b.HealthValue < 60, b.HealthSub));
                    if (snap.Battery.FullChargeWh is { } full) facts.Add(new(Loc.T("HwCapacity"), snap.Battery.DesignWh is { } des ? Loc.F("HwOf", Fmt.Wh(full), Fmt.Wh(des)) : Fmt.Wh(full)));
                    if (b.HasCycles) facts.Add(new(Loc.T("BatCycles"), b.CyclesText));
                    facts.Add(new(b.PowerLabel, b.PowerText));
                    if (b.HasTime && b.TimeText != "—") facts.Add(new(b.TimeLabel, b.TimeText));
                    groups.Add(new("", "", facts));
                    return (Loc.T("Battery"), b.Name, "");

                case "board":
                    if (d?.Bios.Length > 0) facts.Add(new("BIOS", d.Bios));
                    foreach (var t in snap.BoardTemps) facts.Add(new(t.Name, Fmt.Temp(t.Celsius)));
                    groups.Add(new("", "", facts));
                    return (d?.Board.Length > 0 ? d.Board : snap.BoardName.Length > 0 ? snap.BoardName : Loc.T("SpBoard"), Loc.T("SpBoard"), "");
            }
            return (label, "", "");
        }

        private Fact FanFact(FanReading f) => new(f.Name, f.Rpm < 1 ? Loc.T("HwFanIdle") : f.Rpm.ToString("N0", Loc.Culture) + " " + Loc.T("BdRpm"),
            f.ControlPercent, f.Rpm < 1 && !f.IsGpu && !f.IsIntentionalStop && _spun.Contains(f.Id));

        private Group DriveGroup(string name, string type, ulong size, DriveHealthInfo? h)
        {
            var sub = Join(type, size > 0 ? SpecFmt.DiskSize(size) : null);
            var row = h == null ? null : _vm.Drives.Rows.FirstOrDefault(x => x.Number == h.Number);
            if (row == null) return new(name, sub, new());
            var f = new List<Fact>();
            if (row.HasTemp) f.Add(new(Loc.T("DrTemp"), row.Temp, null, h!.TempC is >= 70));
            if (row.HasLife) f.Add(new(Loc.T("DrLife"), row.Life, row.LifeFraction * 100, row.LifeFraction < 0.1));
            if (row.HasBadSectors) f.Add(new(Loc.T("DrBadSectors"), row.BadSectors, null, row.BadSectorsWarn, row.BadSectorsTip));
            if (row.HasMediaErrors) f.Add(new(Loc.T("DrMedia"), row.MediaErrors, null, row.MediaErrorsWarn));
            if (row.HasSpare) f.Add(new(Loc.T("DrSpare"), row.Spare));
            if (row.HasUnsafe) f.Add(new(Loc.T("DrUnsafe"), row.Unsafe));
            if (row.HasCrc) f.Add(new(Loc.T("DrCrc"), row.Crc, null, true));
            if (row.HasWritten) f.Add(new(Loc.T("DrWritten"), row.Written));
            if (row.HasHours) f.Add(new(Loc.T("DrHours"), row.Hours));
            return new(name, sub, f, row.IsUnknown ? "" : row.StateText, row.IsGood, row.IsWarn || row.IsBad, row.Problems);
        }

        /// <summary>Wolne miejsce na partycjach.</summary>
        private Group? Space() => FromSpecs("disks");

        private Group? FromSpecs(string key)
        {
            var g = _vm.Specs.Groups.FirstOrDefault(x => x.Key == key);
            return g == null || g.Rows.Count == 0 ? null
                : new(g.Title, "", g.Rows.Select(r => new Fact(r.Label, r.Value, r.HasBar ? r.Bar : null, r.HasBar && r.Bar > 92)).ToList());
        }

        private (string Title, string Sub) System(List<Group> groups)
        {
            var keys = new List<string> { "system", "displays", "network" };
            if (Parts.All(p => p.Id != "board")) keys.Insert(2, "board");
            if (Parts.All(p => p.Id is not ("nvme" or "ssd" or "hdd"))) keys.Add("disks");
            foreach (var k in keys)
                if (FromSpecs(k) is { } g) groups.Add(g);
            if (_vm.Peripherals.Count > 0)
                groups.Add(new(Loc.T("Devices"), "", _vm.Peripherals.Select(p => new Fact(p.Name, p.PercentText, p.Percent, p.Percent < 15)).ToList()));
            return (_vm.Specs.KindText.Length > 0 ? _vm.Specs.KindText : Loc.T("NavHome"), "");
        }

        // ------------------------------------------------------------------ suma mocy

        /// <summary>Z czego składa się łączny pobór: grafika wbudowana jest już w poborze procesora, a kilka kart to jedna liczba.</summary>
        public ObservableCollection<HwFactVM> Split { get; } = new();

        private void FillSplit(Snapshot snap)
        {
            var rows = snap.Components.Where(c => c.CountsToTotal && c.Watts != null).GroupBy(c => c.Kind).OrderBy(g => g.Key)
                .Select(g => (Label: Loc.T(g.Key switch { ComponentKind.Cpu => "TypeCpu", ComponentKind.Gpu => "HwGpu", _ => "HwRest" }), Watts: g.Sum(c => c.Watts!.Value))).ToList();
            Sync(Split, rows, () => new HwFactVM(), (f, x) => { f.Label = x.Label; f.Value = Fmt.Watts(x.Watts); });
        }

        // ------------------------------------------------------------------ widok: model albo zwykła lista

        /// <summary>"model" (3D) albo "list" (specyfikacja z odczytami).</summary>
        public string View
        {
            get => _settings.HomeView;
            set
            {
                if (value is not ("model" or "list") || value == _settings.HomeView) return;
                _settings.HomeView = value;
                _settings.Save();
                foreach (var n in new[] { nameof(View), nameof(IsModel), nameof(IsList) }) Raise(n);
                Refresh();
            }
        }
        public bool IsModel => _settings.HomeView != "list";
        public bool IsList => !IsModel;

        /// <summary>Wszystkie części naraz, jedna pod drugą.</summary>
        public ObservableCollection<HwGroupVM> Sheet { get; } = new();

        private void FillSheet()
        {
            var list = new List<Group>();
            foreach (var p in Parts)
            {
                var groups = new List<Group>();
                var trends = new List<(string Label, string Value, IReadOnlyList<double> Points)>();
                var (title, sub, note) = Part(p.Id, groups, trends);
                if (p.Id is "nvme" or "ssd" or "hdd" or "ext")
                {
                    list.AddRange(groups.Where(g => list.All(x => x.Title != g.Title || x.Sub != g.Sub || g.Sub.Length > 0)));
                    continue;
                }
                var facts = trends.Select(t => new Fact(t.Label, t.Value)).Concat(groups.Take(1).SelectMany(g => g.Facts)).ToList();
                // kości pamięci po jednym wierszu
                if (p.Id == "ram" && Rig is { RamSoldered: false } && _vm.Specs.Data is { } d)
                    facts.AddRange(d.RamModules.Select(m => new Fact(m.Slot.Length > 0 ? m.Slot : Loc.T("HwRam"), (SpecFmt.Bytes(m.Size) + " " + m.Maker).Trim())));
                list.Add(new(p.Title, title == p.Title ? sub : title, facts, Note: note));
            }
            System(list);
            Sync(Sheet, list);
        }

        private static void Sync(ObservableCollection<HwGroupVM> target, List<Group> groups) => Sync(target, groups, () => new HwGroupVM(), (vm, g) =>
        {
            vm.Title = g.Title; vm.Sub = g.Sub; vm.State = g.State; vm.Good = g.Good; vm.Warn = g.Warn; vm.Note = g.Note;
            Sync(vm.Facts, g.Facts, () => new HwFactVM(), (f, x) => { f.Label = x.Label; f.Value = x.Value; f.Bar = x.Bar; f.Warn = x.Warn; f.Tip = x.Tip; });
        });

        // ------------------------------------------------------------------ laptop: podpisy, ekran, podzespoły pod klawiaturą

        public bool HasInside => Rig?.Form == RigForm.Laptop;

        /// <summary>Podzespoły laptopa: "hover" (po najechaniu na klawiaturę), "always" albo "never".</summary>
        public string Inside
        {
            get => _settings.HomeInside;
            set
            {
                if (value is not ("hover" or "always" or "never") || value == _settings.HomeInside) return;
                _settings.HomeInside = value;
                _settings.Save();
                Raise(nameof(Inside));
            }
        }

        private Dictionary<string, string> _captions = new();

        /// <summary>Podpis na części modelu: pojemność kości i dysków, naładowanie, nazwa karty.</summary>
        public string Caption(string key) => _captions.TryGetValue(key, out var t) ? t : "";

        private void FillCaptions(Snapshot snap)
        {
            var c = new Dictionary<string, string> { ["ram:empty"] = Loc.T("HwFree") };
            var mods = _vm.Specs.Data?.RamModules;
            for (int i = 0; mods != null && i < mods.Count; i++) c["ram:" + i] = SpecFmt.Bytes(mods[i].Size);
            foreach (var d in Drives()) if (d.Size > 0) c[d.Key] = SpecFmt.DiskSize(d.Size);
            if (snap.Battery?.ChargePercent is { } ch) c["bat"] = Fmt.Percent(ch);
            foreach (var (key, r) in Named(snap)) 
                if (r.Kind == ComponentKind.Gpu) c[key] = ShortGpu(r.Name);
                else if (r.Kind == ComponentKind.Cpu && r.TemperatureC is { } t) c["temp:" + key] = t.ToString("0") + "°";   // wyświetlacz na pompie
            _captions = c;
        }

        /// <summary>"NVIDIA GeForce RTX 4060 Laptop GPU" to na modelu po prostu "RTX 4060".</summary>
        public static string ShortGpu(string name)
        {
            foreach (var cut in new[] { "NVIDIA", "GeForce", "AMD", "Radeon", "Intel", "(R)", "(TM)", "Laptop GPU", "Graphics" })
                name = name.Replace(cut, "", StringComparison.OrdinalIgnoreCase);
            return string.Join(' ', name.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        }

        private const int ScreenPoints = 60;

        /// <summary>Wykres na ekranie laptopa: pobór mocy, a dla wskazanej części jej temperatura, zajętość albo naładowanie.</summary>
        public RigScreen ScreenFor(string part)
        {
            string label = Parts.FirstOrDefault(p => p.Id == part)?.Title ?? "";
            RigScreen? Of(string trend, string what, Func<double, string> text, double low, double high)
            {
                var t = Trend(trend);
                return t.Count == 0 ? null : Make(label.Length > 0 && what.Length > 0 ? label + ", " + what : label + what, text(t[^1]), t, low, high);
            }
            RigScreen? s = part switch
            {
                "ram" => Of("ram", "", v => Fmt.Percent(v), 0, 100),
                "bat" => Of("bat", "", v => Fmt.Percent(v), 0, 100),
                "fan" => Of("fan", "", v => v.ToString("N0", Loc.Culture) + " " + Loc.T("BdRpm"), 0, 0),
                _ when part.StartsWith("cpu", StringComparison.Ordinal) || part.StartsWith("gpu", StringComparison.Ordinal) || part == "igpu" =>
                    Of(part + ".t", Loc.T("HwTempShort"), v => Fmt.Temp(v), 20, 100) ?? Of(part + ".l", Loc.T("HwLoadShort"), v => Fmt.Load(v), 0, 100),
                _ => null,
            };
            return s ?? Make(Loc.T("HwPower"), _vm.HasTotal ? _vm.TotalNumber + " W" : "", Trend("total"), 0, 0);
        }

        private RigScreen Make(string title, string value, IReadOnlyList<double> trend, double low, double high)
        {
            var pts = trend.Skip(Math.Max(0, trend.Count - ScreenPoints)).ToArray();
            double sec = Math.Max(1, _settings.RefreshSeconds) * Math.Max(1, pts.Length - 1);
            string span = sec < 90 ? Loc.F("HwSecondsAgo", Math.Round(sec)) : Loc.F("HwMinutesAgo", (sec / 60).ToString("0.#", Loc.Culture));
            return new RigScreen(title, value, span, pts, low, high);
        }

        /// <summary>Wiersze "BIOS-u" w ukrytym żarcie - z prawdziwego sprzętu.</summary>
        public IReadOnlyList<string> BootLines()
        {
            var d = _vm.Specs.Data;
            var list = new List<string> { $"WATTED BIOS {UpdateChecker.Current.ToString(3)}  (C) KYOTO", "" };
            if (d != null)
            {
                list.Add("CPU     " + (d.CpuName.Length > 0 ? d.CpuName : "?"));
                list.Add($"RAM     {d.RamTotalBytes >> 20} MB OK");
            }
            foreach (var x in Drives().Take(2)) list.Add($"DISK    {SpecFmt.DiskSize(x.Size)} OK");
            list.Add("RGB     " + Loc.T("HwBootRgb"));
            list.Add(Loc.T("HwBootCoffee"));
            return list;
        }

        // ------------------------------------------------------------------ obudowa i chłodzenie (tylko stacjonarny)

        public bool HasCase => Rig?.Form == RigForm.Desktop;
        public ObservableCollection<HwCaseVM> Cases { get; } = new();
        /// <summary>Miejsca na chłodnicę w wybranej obudowie.</summary>
        public ObservableCollection<HwCaseVM> Radiators { get; } = new();

        /// <summary>Podglądy powstają dopiero przy otwartym panelu.</summary>
        private void RefreshOptions()
        {
            Raise(nameof(Cooler));
            Raise(nameof(HasRadiator));
            if (Rig == null || !HasCase) return;
            var places = RigInfo.Radiators(Rig.Case);
            if (!Radiators.Select(x => x.Key).SequenceEqual(places))
            {
                Radiators.Clear();
                foreach (var k in places) Radiators.Add(new HwCaseVM(k, Loc.T("HwRad_" + k)));
            }
            foreach (var x in Radiators) x.IsSelected = x.Key == Rig.Radiator;
            if (!IsOpen || Panel != "view") return;
            if (Cases.Count == 0)
                foreach (var k in RigInfo.Cases) Cases.Add(new HwCaseVM(k, Loc.T("HwCase_" + k)));
            foreach (var x in Cases)
            {
                x.IsSelected = x.Key == Rig.Case;
                x.Scene = RigScene.Build(Rig with { Case = x.Key, External = 0, Radiator = RigInfo.Radiators(x.Key).Contains(_settings.HomeRadiator) ? _settings.HomeRadiator : "top" });
            }
        }

        public void ChooseCase(string key)
        {
            _settings.HomeCase = key;
            _settings.Save();
            Refresh();
        }

        public void ChooseRadiator(string key)
        {
            _settings.HomeRadiator = key;
            _settings.Save();
            Refresh();
        }

        public bool HasRadiator => Rig is { Water: true };

        /// <summary>"air" albo "water"; dopóki nikt nie wybrał, decydują czujniki (pompa na płycie).</summary>
        public string Cooler
        {
            get => Rig is { Water: true } ? "water" : "air";
            set
            {
                if (value is not ("air" or "water") || value == Cooler) return;
                _settings.HomeCooler = value;
                _settings.Save();
                Refresh();
            }
        }
    }
}
