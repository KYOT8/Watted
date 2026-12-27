using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Threading;
using Watted.Core;

namespace Watted.UI
{
    public sealed class SpecRowVM : ObservableObject
    {
        private string _label = "", _value = "";
        private bool _hasBar;
        private double _bar;
        public string Label { get => _label; set => Set(ref _label, value); }
        public string Value { get => _value; set => Set(ref _value, value); }
        public bool HasBar { get => _hasBar; set => Set(ref _hasBar, value); }
        public double Bar { get => _bar; set => Set(ref _bar, value); }
    }

    public sealed class SpecGroupVM
    {
        public SpecGroupVM(string key, string title) { Key = key; Title = title; }
        public string Key { get; }
        public string Title { get; }
        public ObservableCollection<SpecRowVM> Rows { get; } = new();

        public SpecRowVM Add(string label, string value)
        {
            var r = new SpecRowVM { Label = label, Value = value };
            Rows.Add(r);
            return r;
        }
    }

    /// <summary>
    /// Specyfikacja komputera na stronie głównej. Dane sprzętu zbierane raz w tle;
    /// na żywo (rzadko) tylko zajętość pamięci, wolne miejsce na dyskach i czas pracy.
    /// </summary>
    public sealed class SpecsVM : ObservableObject
    {
        public SystemSpecData? Data { get; private set; }

        private bool _ready;
        private string _computerName = "", _kindText = "", _uptimeText = "", _ramUseText = "";
        private double _ramUsePct;

        public bool Ready { get => _ready; private set { if (Set(ref _ready, value)) Raise(nameof(HomeLine)); } }
        public string ComputerName { get => _computerName; private set => Set(ref _computerName, value); }
        public string KindText { get => _kindText; private set => Set(ref _kindText, value); }
        public string UptimeText { get => _uptimeText; private set { if (Set(ref _uptimeText, value)) Raise(nameof(HomeLine)); } }
        /// <summary>Linia pod nazwą komputera: system i czas pracy.</summary>
        public string HomeLine => !_ready ? "" : Loc.F("HwOsLine", Data?.OsName ?? "", _uptimeText);
        public string RamUseText { get => _ramUseText; private set => Set(ref _ramUseText, value); }
        public double RamUsePct { get => _ramUsePct; private set => Set(ref _ramUsePct, value); }

        public ObservableCollection<SpecGroupVM> Groups { get; } = new();

        private SpecRowVM? _ramRow;
        private readonly System.Collections.Generic.List<(string Name, SpecRowVM Row)> _volumes = new();
        private SpecGroupVM? _disks;
        private DateTime _lastRam, _lastDisks, _lastUptime;

        public void Start(Dispatcher dispatcher)
        {
            Task.Run(SystemSpecs.Collect).ContinueWith(t =>
            {
                if (t.IsFaulted) { Log.Write("Specs", t.Exception!.GetBaseException()); return; }
                dispatcher.BeginInvoke(new Action(() => Load(t.Result)));
            });
        }

        /// <summary>Po zmianie języka: przebudowa opisów.</summary>
        public void Rebuild()
        {
            if (Data != null) Load(Data);
        }

        private void Load(SystemSpecData d)
        {
            Data = d;
            var c = Loc.Culture;
            ComputerName = d.ComputerName;
            KindText = Loc.T(d.IsLaptop ? "SpLaptop" : "SpDesktop");

            Groups.Clear();
            _volumes.Clear();

            // --- pamięć
            var mem = new SpecGroupVM("ram", Loc.T("SpGroupMemory"));
            mem.Add(Loc.T("SpTotal"), string.Join(" · ", new[] { d.RamTotalText, d.RamType, d.RamSpeedText }.Where(x => x.Length > 0)));
            if (d.RamModules.Count > 0)
                mem.Add(Loc.T("SpModules"), d.RamSlots >= d.RamModules.Count
                    ? Loc.F("SpModulesOf", d.RamModules.Count, d.RamSlots)
                    : d.RamModules.Count.ToString(c));
            var makers = d.RamModules.Select(m => m.Maker).Where(m => m.Length > 0).Distinct().ToList();
            if (makers.Count > 0) mem.Add(Loc.T("SpMaker"), string.Join(", ", makers));
            _ramRow = mem.Add(Loc.T("SpInUse"), "");
            _ramRow.HasBar = true;
            Groups.Add(mem);

            // --- miejsce na dyskach (dyski fizyczne - model, typ, stan - są w karcie "Dyski" na stronie Start)
            _disks = new SpecGroupVM("disks", Loc.T("SpGroupSpace"));
            try
            {
                foreach (var v in DriveInfo.GetDrives().Where(x => x.DriveType == DriveType.Fixed && x.IsReady))
                {
                    var row = _disks.Add(Loc.F("SpVolume", v.Name.TrimEnd('\\')), "");
                    row.HasBar = true;
                    _volumes.Add((v.Name, row));
                }
            }
            catch { }
            if (_disks.Rows.Count > 0) Groups.Add(_disks);

            // --- ekrany
            if (d.Displays.Count > 0)
            {
                var disp = new SpecGroupVM("displays", Loc.T("SpGroupDisplays"));
                int i = 1;
                foreach (var s in d.Displays)
                {
                    string name = s.Name.Length > 0 ? s.Name : Loc.F("SpDisplay", i);
                    if (s.Primary && d.Displays.Count > 1) name += " (" + Loc.T("SpPrimary") + ")";
                    string val = $"{s.Width} × {s.Height}" + (s.Hz > 1 ? $" · {s.Hz} Hz" : "") + (s.ScalePercent != 100 ? $" · {s.ScalePercent} %" : "");
                    disp.Add(name, val);
                    i++;
                }
                Groups.Add(disp);
            }

            // --- system
            var sys = new SpecGroupVM("system", Loc.T("SpGroupSystem"));
            sys.Add(Loc.T("SpWindows"), d.OsName);
            if (d.OsVersion.Length > 0) sys.Add(Loc.T("SpVersion"), d.OsVersion);
            if (d.OsInstalled is { } inst) sys.Add(Loc.T("SpInstalled"), inst.ToString("d", c));
            Groups.Add(sys);

            // --- płyta i BIOS
            if (d.Board.Length > 0 || d.Bios.Length > 0)
            {
                var board = new SpecGroupVM("board", Loc.T("SpGroupBoard"));
                if (d.Board.Length > 0) board.Add(Loc.T("SpBoard"), d.Board);
                if (d.Bios.Length > 0) board.Add("BIOS", d.Bios);
                Groups.Add(board);
            }

            // --- sieć
            if (d.Network.Count > 0)
            {
                var net = new SpecGroupVM("network", Loc.T("SpGroupNetwork"));
                foreach (var n in d.Network)
                {
                    int dot = n.LastIndexOf(" · ", StringComparison.Ordinal);
                    if (dot > 0) net.Add(n[..dot], n[(dot + 3)..]);
                    else net.Add(n, "");
                }
                Groups.Add(net);
            }

            _lastRam = _lastDisks = _lastUptime = DateTime.MinValue;
            Ready = true;
            Tick();
            Raise(nameof(HomeLine));
        }

        /// <summary>Odczyty na żywo; wywoływane przy odświeżaniu widoku, same pilnują rzadkości.</summary>
        public void Tick()
        {
            if (!Ready) return;
            var now = DateTime.UtcNow;
            var c = Loc.Culture;

            if (now - _lastRam > TimeSpan.FromSeconds(2))
            {
                _lastRam = now;
                var (total, used) = SystemSpecs.MemoryNow();
                if (total > 0)
                {
                    double pct = used * 100.0 / total;
                    RamUsePct = pct;
                    RamUseText = SpecFmt.Bytes(used) + " / " + SpecFmt.Bytes(total);
                    if (_ramRow != null)
                    {
                        _ramRow.Value = SpecFmt.Bytes(used) + " (" + pct.ToString("0", c) + " %)";
                        _ramRow.Bar = pct;
                    }
                }
            }

            if (now - _lastUptime > TimeSpan.FromSeconds(20))
            {
                _lastUptime = now;
                var up = TimeSpan.FromMilliseconds(Environment.TickCount64);
                UptimeText = up.TotalDays >= 1
                    ? Loc.F("SpUptimeDays", (int)up.TotalDays, up.Hours)
                    : Fmt.Duration(up);
            }

            if (now - _lastDisks > TimeSpan.FromSeconds(60))
            {
                _lastDisks = now;
                foreach (var (name, row) in _volumes)
                {
                    try
                    {
                        var di = new DriveInfo(name);
                        if (!di.IsReady || di.TotalSize <= 0) continue;
                        row.Value = Loc.F("SpFree", SpecFmt.Bytes((ulong)di.AvailableFreeSpace), SpecFmt.Bytes((ulong)di.TotalSize));
                        row.Bar = (di.TotalSize - di.AvailableFreeSpace) * 100.0 / di.TotalSize;
                    }
                    catch { }
                }
            }
        }
    }
}
