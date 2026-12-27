using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Threading;
using Watted.Core;
using Watted.Module.Tests.Bench;
using Watted.Module.Tests.Hardware;
using Watted.UI;

namespace Watted.Module.Tests
{
    /// <summary>Zmiana względem poprzedniego wyniku z historii testów (▲ / ▼).</summary>
    internal static class History
    {
        public static void SetDelta(TileVM t, double now, string key)
        {
            var (text, state) = TFmt.Delta(now, BenchHistory.Get(key).Last, BenchHistory.LowerIsBetter(key));
            t.Delta = text;
            t.DeltaState = state;
        }
    }

    // ======================================================================== zakładka

    /// <summary>
    /// Zakładka Testy: stabilność (obciążenie z kontrolą wyników) oraz wydajność procesora, pamięci RAM,
    /// karty graficznej i dysku. Naraz działa tylko jeden test.
    /// </summary>
    public sealed class TestsVM : ObservableObject
    {
        private readonly AppSettings _s;
        internal readonly Dispatcher Ui;
        internal readonly Func<SystemSpecData?> Specs;

        public TestsVM(AppSettings settings, Func<SystemSpecData?> specs)
        {
            _s = settings;
            Specs = specs;
            Ui = Dispatcher.CurrentDispatcher;
            Stability = new StabilityVM(this, settings);
            Cpu = new CpuBenchVM(this);
            Cores = new CoreTestVM(this);
            Ram = new MemBenchVM(this);
            Gpu = new GpuBenchVM(this);
            Disk = new DiskBenchVM(this, settings);
            Monitor = new MonitorTestVM(this);
            Input = new InputTestVM(this);
            Audio = new AudioTestVM(this);
            Battery = new BatteryTestVM(this);
            Report = new ReportVM(this);
        }

        public StabilityVM Stability { get; }
        public CpuBenchVM Cpu { get; }
        /// <summary>Test każdego rdzenia osobno (w sekcji Procesor).</summary>
        public CoreTestVM Cores { get; }
        public MemBenchVM Ram { get; }
        public GpuBenchVM Gpu { get; }
        public DiskBenchVM Disk { get; }
        public MonitorTestVM Monitor { get; }
        public InputTestVM Input { get; }
        public AudioTestVM Audio { get; }
        public BatteryTestVM Battery { get; }
        public ReportVM Report { get; }

        private string _section = "stability";
        /// <summary>Wydajność: "stability", "cpu", "ram", "gpu", "disk"; sprzęt: "monitor", "input", "audio", "battery", "report".</summary>
        public string Section
        {
            get => _section;
            set
            {
                if (value is not ("stability" or "cpu" or "ram" or "gpu" or "disk" or "monitor" or "input" or "audio" or "battery" or "report")) value = "stability";
                string old = _section;
                if (!Set(ref _section, value)) return;
                // przechwytywanie klawiatury i mikrofon tylko w swojej sekcji
                if (old == "input") Input.Stop();
                if (old == "audio") Audio.Stop();
                if (value == "monitor") Monitor.RefreshScreens();
                if (value == "audio") Audio.Refresh();
                if (value == "disk") Disk.RefreshDrives();
                if (value == "ram") Ram.RefreshInfo();
                if (value == "cpu") { Cpu.RefreshInfo(); Cores.Prepare(); }
            }
        }

        public bool AnyRunning => Stability.IsRunning || Cpu.IsRunning || Cores.IsRunning || Ram.IsRunning || Gpu.IsRunning || Disk.IsRunning || Battery.IsRunning;
        /// <summary>W sekcji Procesor coś trwa (kropka na zakładce).</summary>
        public bool CpuBusy => Cpu.IsRunning || Cores.IsRunning;
        /// <summary>Coś trwa (także test klawiatury albo włączony mikrofon) - np. przed aktualizacją programu.</summary>
        public bool AnyActive => AnyRunning || Input.IsActive || Audio.IsMicOn;
        public bool NoneRunning => !AnyRunning;

        /// <summary>Komunikat do dziennika zdarzeń.</summary>
        public event Action<string>? Event;
        internal void AddEvent(string text) => Event?.Invoke(text);

        /// <summary>Test stabilności potrzebuje czujników co sekundę (true) albo już nie (false).</summary>
        public event Action<bool>? FastSensors;
        internal void SetFastSensors(bool on) => FastSensors?.Invoke(on);

        internal void RunningChanged()
        {
            Raise(nameof(AnyRunning));
            Raise(nameof(NoneRunning));
            Raise(nameof(CpuBusy));
            Stability.RefreshCommands();
            Cpu.RefreshCommands();
            Cores.RefreshCommands();
            Ram.RefreshCommands();
            Gpu.RefreshCommands();
            Disk.RefreshCommands();
            Battery.RefreshCommands();
        }

        // ------------------------------------------------------------------ karty graficzne (wspólne dla stabilności i testu grafiki)

        public ObservableCollection<ChoiceVM> Adapters { get; } = new();
        private bool _adaptersBusy, _adaptersLoaded;
        private string _adapterStatus = "";
        public string AdapterStatus { get => _adapterStatus; private set { if (Set(ref _adapterStatus, value)) Raise(nameof(HasAdapterStatus)); } }
        public bool HasAdapterStatus => _adapterStatus.Length > 0;
        public bool HasAdapters => Adapters.Count > 0;
        public bool ManyAdapters => Adapters.Count > 1;
        public ChoiceVM? SelectedAdapter => Adapters.FirstOrDefault(a => a.IsSelected);

        /// <summary>Otwarcie zakładki: dane otwartej sekcji i (raz) lista kart graficznych z osobnego procesu.</summary>
        public async void EnsureLoaded()
        {
            switch (_section)
            {
                case "disk": Disk.RefreshDrives(); break;
                case "ram": Ram.RefreshInfo(); break;
                case "cpu": Cpu.RefreshInfo(); Cores.Prepare(); break;
            }
            if (_adaptersLoaded || _adaptersBusy) return;
            _adaptersBusy = true;
            AdapterStatus = Loc.T("TsGpuSearching");
            try
            {
                var list = await GpuClient.ListAsync();
                Adapters.Clear();
                // dedykowane karty najpierw (więcej pamięci = zwykle mocniejsza)
                foreach (var a in list.OrderByDescending(x => x.DedicatedMB))
                {
                    Adapters.Add(new ChoiceVM(a.Name, a.Name, AdapterSub(a), OnAdapterSelected)
                    {
                        Index = a.Index,
                        Tag = a,
                        Icon = "IcoGpu",
                    });
                }
                var pick = Adapters.FirstOrDefault(a => a.Id == _s.TestGpuName) ?? Adapters.FirstOrDefault();
                if (pick != null)
                {
                    pick.Select(true);
                    OnAdapterSelected(pick);
                }
                _adaptersLoaded = true;
                AdapterStatus = Adapters.Count == 0 ? Loc.T("TsGpuNone") : "";
            }
            catch (Exception ex)
            {
                Log.Write("GPU list", ex);
                AdapterStatus = GpuClient.IsElevationError(ex) ? Loc.T("TsNeedsAdmin") : Loc.F("TsGpuListError", ex.Message);
            }
            finally
            {
                _adaptersBusy = false;
                Raise(nameof(HasAdapters));
                Raise(nameof(ManyAdapters));
                Stability.RaiseGpuName();
                RunningChanged();
            }
        }

        private static string AdapterSub(GpuAdapter a) =>
            a.DedicatedMB >= 1024 ? Loc.F("TsVram", TFmt.Size(a.DedicatedMB << 20)) : Loc.T("TsGpuShared");

        private void OnAdapterSelected(ChoiceVM c)
        {
            foreach (var a in Adapters) if (!ReferenceEquals(a, c)) a.Select(false);
            if (_s.TestGpuName != c.Id)
            {
                _s.TestGpuName = c.Id;
                _s.Save();
            }
            Raise(nameof(SelectedAdapter));
            Stability.RaiseGpuName();
            Gpu.OnAdapterChanged();
        }

        // ------------------------------------------------------------------ czujniki

        public void OnSnapshot(Snapshot snap)
        {
            UpdateSensorHint(snap);
            Stability.OnSnapshot(snap);
            Battery.OnSnapshot(snap);
            Report.OnSnapshot(snap);
        }

        // ------------------------------------------------------------------ czego brakuje w czujnikach

        private string _sensorHint = "";
        private bool _showPawnInstall;
        /// <summary>Wyjaśnienie, gdy temperatura procesora jest niedostępna albo przybliżona (pusty = wszystko w porządku).</summary>
        public string SensorHint { get => _sensorHint; private set { if (Set(ref _sensorHint, value)) Raise(nameof(HasSensorHint)); } }
        public bool HasSensorHint => _sensorHint.Length > 0;
        /// <summary>Przycisk instalacji sterownika (gdy go nie ma).</summary>
        public bool ShowPawnInstall { get => _showPawnInstall; private set => Set(ref _showPawnInstall, value); }

        private void UpdateSensorHint(Snapshot snap)
        {
            if (snap.Initializing) return;
            var cpu = FindCpu(snap);
            if (cpu is not { CpuSensorsLimited: true })
            {
                SensorHint = "";
                ShowPawnInstall = false;
                return;
            }
            bool installed = SystemChecks.PawnIoInstalledCached;
            SensorHint = (cpu.TemperatureC == null, installed) switch
            {
                (true, false) => Loc.T("TsSensorNoTemp"),
                (true, true) => Loc.T("TsSensorNoTempInstalled"),
                (false, false) => Loc.T("TsSensorApprox"),
                _ => Loc.T("TsSensorApproxInstalled"),
            };
            ShowPawnInstall = !installed;
        }

        internal static ComponentReading? FindCpu(Snapshot snap) => snap.Components.FirstOrDefault(c => c.Kind == ComponentKind.Cpu);

        private static string Norm(string s) =>
            Regex.Replace(s.Replace("(R)", "").Replace("(TM)", "").Replace("(tm)", "").Replace("®", "").Replace("™", ""), @"\s+", " ").Trim().ToLowerInvariant();

        /// <summary>Odczyt czujników testowanej karty: po nazwie (DirectX i czujniki nazywają karty podobnie), inaczej najbardziej obciążona.</summary>
        internal static ComponentReading? FindGpu(Snapshot snap, string? name)
        {
            var gpus = snap.Components.Where(c => c.Kind == ComponentKind.Gpu).ToList();
            if (gpus.Count == 0) return null;
            if (!string.IsNullOrEmpty(name))
            {
                string n = Norm(name);
                var exact = gpus.FirstOrDefault(g => Norm(g.Name) == n)
                            ?? gpus.FirstOrDefault(g => n.Contains(Norm(g.Name)) || Norm(g.Name).Contains(n));
                if (exact != null) return exact;
            }
            return gpus.OrderByDescending(g => g.LoadPercent ?? -1).First();
        }

        public void StopAll()
        {
            Stability.Stop();
            Cpu.Cancel();
            Ram.Cancel();
            Gpu.Cancel();
            Disk.Cancel();
            Input.Stop();
            Audio.Stop();
            Battery.Stop(finished: false);
        }

        /// <summary>Zakładka schowana (inna strona Watted): klawiatura i mikrofon przestają być przechwytywane.</summary>
        public void OnHidden()
        {
            Input.Stop();
            Audio.StopMic();
        }

        public void Relocalize()
        {
            Stability.Relocalize();
            Cpu.Relocalize();
            Cores.Relocalize();
            Ram.Relocalize();
            Gpu.Relocalize();
            Disk.Relocalize();
            Monitor.Relocalize();
            Input.Relocalize();
            Audio.Relocalize();
            Battery.Relocalize();
            Report.Relocalize();
            foreach (var a in Adapters)
                if (a.Tag is GpuAdapter g) a.Sub = AdapterSub(g);
        }
    }

    // ======================================================================== test stabilności

    public sealed class StabilityVM : ObservableObject
    {
        private readonly TestsVM _owner;
        private readonly AppSettings _s;
        private readonly CpuStress _cpu = new();
        private GpuClient? _gpu;
        private readonly DispatcherTimer _timer;
        private DateTime _start;
        private RateTracker _rate = new();

        // statystyki bieżącego testu
        private double? _cpuTempMax, _cpuPowMax, _cpuClockMin, _gpuTempMax, _gpuPowMax, _gpuClockMin;
        private double? _perfMin, _gpuRate, _gpuRateMax;
        private int _gpuChecks, _gpuFails;
        private string? _gpuName, _gpuError;
        private bool _finishing;
        private double _hotValue;

        public StabilityVM(TestsVM owner, AppSettings settings)
        {
            _owner = owner;
            _s = settings;
            _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _timer.Tick += (_, _) => Tick();
            StartCommand = new RelayCommand(Start, () => CanStart);
            StopCommand = new RelayCommand(() => Finish(Outcome.Stopped), () => IsRunning);
        }

        public RelayCommand StartCommand { get; }
        public RelayCommand StopCommand { get; }

        /// <summary>Wykresy (ustawia okno).</summary>
        public LiveChart? TempChart { get; set; }
        public LiveChart? PowerChart { get; set; }
        public LiveChart? ClockChart { get; set; }

        public ObservableCollection<TileVM> Tiles { get; } = new();

        internal void RefreshCommands()
        {
            StartCommand.Refresh();
            StopCommand.Refresh();
            Raise(nameof(CanStart));
        }

        public bool CanStart => !_owner.AnyRunning && AnySelected && (!UseGpu || _owner.SelectedAdapter != null);
        private bool AnySelected => UseCpu || UseFpu || UseCache || UseRam || UseGpu;

        /// <summary>Podpis kafelka "Grafika": nazwa wybranej karty (gdy jest jedna, nie trzeba wybierać).</summary>
        public string GpuTileSub => _owner.SelectedAdapter is { } a ? ShortGpuName(a.Title) : Loc.T("TsUseGpuSub");
        public bool ShowGpuPicker => UseGpu && _owner.ManyAdapters;
        internal void RaiseGpuName()
        {
            Raise(nameof(GpuTileSub));
            Raise(nameof(ShowGpuPicker));
        }

        private static string ShortGpuName(string name)
        {
            string s = Regex.Replace(name.Replace("(R)", "").Replace("(TM)", ""), @"\b(NVIDIA|AMD|Intel|GeForce|Radeon)\b", "", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"\s+", " ").Trim();
            return s.Length > 0 ? s : name;
        }

        // ------------------------------------------------------------------ ustawienia (zapamiętane)

        private void Changed(string name)
        {
            _s.Save();
            Raise(name);
            RefreshCommands();
        }

        public bool UseCpu { get => _s.TestCpu; set { if (_s.TestCpu == value || IsRunning) return; _s.TestCpu = value; Changed(nameof(UseCpu)); } }
        public bool UseFpu { get => _s.TestFpu; set { if (_s.TestFpu == value || IsRunning) return; _s.TestFpu = value; Changed(nameof(UseFpu)); } }
        public bool UseCache { get => _s.TestCache; set { if (_s.TestCache == value || IsRunning) return; _s.TestCache = value; Changed(nameof(UseCache)); } }
        public bool UseRam { get => _s.TestRam; set { if (_s.TestRam == value || IsRunning) return; _s.TestRam = value; Changed(nameof(UseRam)); } }
        public bool UseGpu
        {
            get => _s.TestGpu;
            set
            {
                if (_s.TestGpu == value || IsRunning) return;
                _s.TestGpu = value;
                Changed(nameof(UseGpu));
                Raise(nameof(ShowGpuPicker));
                if (value) _owner.EnsureLoaded();
            }
        }

        /// <summary>Czas testu w minutach (0 = bez limitu).</summary>
        public int Minutes
        {
            get => _s.TestMinutes;
            set
            {
                if (value is not (0 or 1 or 5 or 15 or 30 or 60) || _s.TestMinutes == value || IsRunning) return;
                _s.TestMinutes = value;
                Changed(nameof(Minutes));
            }
        }

        public int TempLimit
        {
            get => _s.TestTempLimit;
            set
            {
                value = Math.Clamp(value, 70, 105);
                if (_s.TestTempLimit == value) return;
                _s.TestTempLimit = value;
                _s.Save();
                Raise(nameof(TempLimit));
                if (TempChart != null) { TempChart.Limit = value; TempChart.InvalidateVisual(); }
            }
        }

        public string FpuSub => Kernels.FpuName(Kernels.FpuMode.Auto);
        public string RamSub => Loc.F("TsRamAuto", TFmt.Size(CpuStress.AutoMemoryBytes()));

        // ------------------------------------------------------------------ stan

        private bool _isRunning, _hasResult, _hasLimit;
        private string _elapsed = "00:00", _remaining = "", _status = "", _headline = "", _details = "", _resultState = "";
        private double _progress;

        public bool IsRunning
        {
            get => _isRunning;
            private set
            {
                if (!Set(ref _isRunning, value)) return;
                Raise(nameof(IsIdle));
            }
        }
        public bool IsIdle => !_isRunning;
        public string ElapsedText { get => _elapsed; private set => Set(ref _elapsed, value); }
        public string RemainingText { get => _remaining; private set => Set(ref _remaining, value); }
        public double Progress { get => _progress; private set => Set(ref _progress, value); }
        public bool HasLimit { get => _hasLimit; private set => Set(ref _hasLimit, value); }
        public string StatusText { get => _status; private set { if (Set(ref _status, value)) Raise(nameof(HasStatus)); } }
        public bool HasStatus => _status.Length > 0;
        public string ResultHeadline { get => _headline; private set => Set(ref _headline, value); }
        public string ResultDetails { get => _details; private set => Set(ref _details, value); }
        public bool HasResult { get => _hasResult; private set => Set(ref _hasResult, value); }
        /// <summary>"ok", "warn" albo "bad" (kolor i ikona podsumowania).</summary>
        public string ResultState { get => _resultState; private set { if (Set(ref _resultState, value)) Raise(nameof(ResultIcon)); } }
        public string ResultIcon => _resultState switch { "bad" => "IcoCross", "warn" => "IcoAlert", _ => "IcoCheck" };
        public bool HasTiles => Tiles.Count > 0;

        private double Elapsed => (DateTime.Now - _start).TotalSeconds;

        // ------------------------------------------------------------------ start

        private void Start()
        {
            if (!CanStart) return;
            _cpuTempMax = _cpuPowMax = _cpuClockMin = _gpuTempMax = _gpuPowMax = _gpuClockMin = null;
            _perfMin = _gpuRate = _gpuRateMax = null;
            _gpuChecks = _gpuFails = 0;
            _gpuName = UseGpu ? _owner.SelectedAdapter?.Id : null;
            _gpuError = null;
            _finishing = false;
            _rate = new RateTracker();
            HasResult = false;
            StatusText = Loc.T("TsStarting");
            BuildTiles();
            ResetCharts();

            bool anyCpu = UseCpu || UseFpu || UseCache || UseRam;
            try
            {
                if (anyCpu)
                {
                    _cpu.Start(new CpuStress.Options
                    {
                        Integer = UseCpu,
                        Fpu = UseFpu,
                        Cache = UseCache,
                        Memory = UseRam,
                        Threads = Environment.ProcessorCount,
                    });
                    if (UseRam && _cpu.MemoryBytes == 0) throw new InvalidOperationException(Loc.T("TsRamFail"));
                }
                if (UseGpu && _owner.SelectedAdapter is { } ad) StartGpu(ad.Index);
            }
            catch (Exception ex)
            {
                Log.Write("Stability start", ex);
                _cpu.Stop();
                _gpu?.Stop();
                _gpu = null;
                StatusText = GpuClient.IsElevationError(ex) ? Loc.T("TsNeedsAdmin") : ex.Message;
                return;
            }

            _start = DateTime.Now;
            HasLimit = Minutes > 0;
            Progress = 0;
            ElapsedText = "00:00";
            RemainingText = HasLimit ? Loc.F("TsRemaining", TFmt.Duration(TimeSpan.FromMinutes(Minutes))) : Loc.T("TsNoLimitRunning");
            IsRunning = true;
            _timer.Start();
            _owner.RunningChanged();
            _owner.SetFastSensors(true);
            StatusText = "";
            _owner.AddEvent(Loc.F("EvTestStart", SelectedNames()));
        }

        private void StartGpu(int adapterIndex)
        {
            var g = new GpuClient();
            g.Line += f => _owner.Ui.BeginInvoke(new Action(() => OnGpuLine(g, f)));
            g.Exited += (code, _) => _owner.Ui.BeginInvoke(new Action(() => OnGpuExit(g, code)));
            _gpu = g;
            g.Start("stress", adapterIndex);
        }

        private void OnGpuLine(GpuClient g, string[] f)
        {
            if (!ReferenceEquals(g, _gpu) || !IsRunning) return;
            switch (f[0])
            {
                case "READY" when f.Length > 1:
                    _gpuName = f[1];
                    break;
                case "RATE" when f.Length > 1:
                    _gpuRate = GpuClient.ParseDouble(f[1]);
                    _gpuRateMax = Math.Max(_gpuRateMax ?? 0, _gpuRate.Value);
                    break;
                case "CHECK" when f.Length > 1:
                    _gpuChecks++;
                    if (f[1] != "ok") _gpuFails++;
                    break;
                case "ERROR":
                    _gpuError = f.Length > 1 ? f[1] : "?";
                    break;
            }
        }

        private void OnGpuExit(GpuClient g, int code)
        {
            if (!ReferenceEquals(g, _gpu)) return;
            _gpu = null;
            if (!IsRunning || _finishing) return;
            // koniec procesu w trakcie testu = błąd (sterownik, reset karty)
            _gpuError ??= Loc.F("TsGpuCrashed", GpuClient.ExitCodeText(code));
            Finish(Outcome.GpuFailed);
        }

        private string SelectedNames()
        {
            var parts = new List<string>();
            if (UseCpu) parts.Add(Loc.T("TsUseCpu"));
            if (UseFpu) parts.Add(Loc.T("TsUseFpu"));
            if (UseCache) parts.Add(Loc.T("TsUseCache"));
            if (UseRam) parts.Add(Loc.T("TsUseRam"));
            if (UseGpu) parts.Add(Loc.T("TsUseGpu"));
            return string.Join(", ", parts);
        }

        private void BuildTiles()
        {
            Tiles.Clear();
            void Add(string key, string icon) => Tiles.Add(new TileVM(key, icon));
            Add("cputemp", "IcoTemp");
            Add("cpupow", "IcoBolt");
            Add("cpuclk", "IcoGauge");
            if (UseCpu || UseFpu || UseCache || UseRam) Add("perf", "IcoTrend");
            Add("errors", "IcoShield");
            if (UseRam) Add("ram", "IcoRam");
            if (UseGpu)
            {
                Add("gputemp", "IcoTemp");
                Add("gpupow", "IcoBolt");
                Add("gpuclk", "IcoGauge");
                Add("gpurate", "IcoGpu");
            }
            RetitleTiles();
            Raise(nameof(HasTiles));
        }

        private void RetitleTiles()
        {
            foreach (var t in Tiles)
            {
                t.Title = Loc.T(t.Key switch
                {
                    "cputemp" => "TsTileCpuTemp",
                    "cpupow" => "TsTileCpuPower",
                    "cpuclk" => "TsTileCpuClock",
                    "perf" => "TsTilePerf",
                    "errors" => "TsTileErrors",
                    "ram" => "TsTileRam",
                    "gputemp" => "TsTileGpuTemp",
                    "gpupow" => "TsTileGpuPower",
                    "gpuclk" => "TsTileGpuClock",
                    _ => "TsTileGpuRate",
                });
            }
        }

        private TileVM? Tile(string key) => Tiles.FirstOrDefault(t => t.Key == key);

        private static Color CpuColor => ThemeManager.CpuColor;
        private static Color GpuColor => ThemeManager.GpuColor;

        private void ResetCharts()
        {
            var series = UseGpu
                ? new[] { ("CPU", CpuColor), ("GPU", GpuColor) }
                : new[] { ("CPU", CpuColor) };
            if (TempChart != null) { TempChart.Unit = "°C"; TempChart.MinTop = 60; TempChart.Limit = TempLimit; TempChart.Reset(series); }
            if (PowerChart != null) { PowerChart.Unit = "W"; PowerChart.MinTop = 20; PowerChart.Limit = null; PowerChart.Reset(series); }
            if (ClockChart != null)
            {
                ClockChart.Unit = "GHz";
                ClockChart.Scale = 1000;
                ClockChart.Format = "0.00";
                ClockChart.MinTop = 1000;
                ClockChart.Limit = null;
                ClockChart.Reset(series);
            }
        }

        // ------------------------------------------------------------------ w trakcie

        public void OnSnapshot(Snapshot snap)
        {
            if (!IsRunning || snap.Initializing) return;
            double t = Elapsed;
            var cpu = TestsVM.FindCpu(snap);
            var gpu = UseGpu ? TestsVM.FindGpu(snap, _gpuName) : null;

            double? cT = cpu?.TemperatureC, cW = cpu?.Watts, cC = cpu?.ClockMHz;
            double? gT = gpu?.TemperatureC, gW = gpu?.Watts, gC = gpu?.ClockMHz;
            _cpuTempMax = Max(_cpuTempMax, cT);
            _cpuPowMax = Max(_cpuPowMax, cW);
            _gpuTempMax = Max(_gpuTempMax, gT);
            _gpuPowMax = Max(_gpuPowMax, gW);
            // najniższe taktowanie liczymy po rozgrzaniu (pierwsze sekundy to wejście w obciążenie)
            if (t >= 15)
            {
                _cpuClockMin = Min(_cpuClockMin, cC);
                _gpuClockMin = Min(_gpuClockMin, gC);
            }

            int lim = TempLimit;
            string tempSub = cpu is { TempApprox: true } ? Loc.T("TsTempApprox")
                           : cT == null ? Loc.T("TsNoReading")
                           : MaxSub(_cpuTempMax, TFmt.Temp);
            SetTile("cputemp", TFmt.Temp(cT), tempSub, TempState(cT, lim));
            SetTile("cpupow", TFmt.Watts(cW), MaxSub(_cpuPowMax, TFmt.Watts), "");
            SetTile("cpuclk", TFmt.Ghz(cC), _cpuClockMin is { } m ? Loc.F("TsMin", TFmt.Ghz(m)) : cC == null ? Loc.T("TsNoReading") : "", "");
            if (UseGpu)
            {
                SetTile("gputemp", TFmt.Temp(gT), MaxSub(_gpuTempMax, TFmt.Temp), TempState(gT, lim));
                SetTile("gpupow", TFmt.Watts(gW), MaxSub(_gpuPowMax, TFmt.Watts), "");
                SetTile("gpuclk", TFmt.Ghz(gC), _gpuClockMin is { } gm ? Loc.F("TsMin", TFmt.Ghz(gm)) : "", "");
                TempChart?.Push(t, cT, gT);
                PowerChart?.Push(t, cW, gW);
                ClockChart?.Push(t, cC, gC);
            }
            else
            {
                TempChart?.Push(t, cT);
                PowerChart?.Push(t, cW);
                ClockChart?.Push(t, cC);
            }

            // bezpiecznik temperatury
            if (cT >= lim || gT >= lim)
            {
                _hotValue = Math.Max(cT ?? 0, gT ?? 0);
                Finish(Outcome.TooHot);
            }
        }

        private static string MaxSub(double? v, Func<double?, string> fmt) => v.HasValue ? Loc.F("TsMax", fmt(v)) : "";
        private static string TempState(double? t, int limit) => t is not { } v ? "" : v >= limit - 3 ? "bad" : v >= limit - 10 ? "warn" : "";
        private static double? Max(double? a, double? b) => b is not { } v ? a : a is { } x ? Math.Max(x, v) : v;
        private static double? Min(double? a, double? b) => b is not { } v ? a : a is { } x ? Math.Min(x, v) : v;

        private void SetTile(string key, string value, string sub, string state)
        {
            var tile = Tile(key);
            if (tile == null) return;
            tile.Value = value;
            tile.Sub = sub;
            tile.State = state;
        }

        private void Tick()
        {
            if (!IsRunning) { _timer.Stop(); return; }
            double t = Elapsed;
            ElapsedText = TFmt.Duration(TimeSpan.FromSeconds(t));
            if (HasLimit)
            {
                double total = Minutes * 60.0;
                Progress = Math.Clamp(t / total * 100, 0, 100);
                RemainingText = Loc.F("TsRemaining", TFmt.Duration(TimeSpan.FromSeconds(Math.Max(0, total - t))));
            }

            // wydajność względem początku (z pracy wykonanej przez wątki)
            if (_cpu.Running)
            {
                var work = new long[4];
                var active = new bool[4];
                for (int k = 0; k < 4; k++)
                {
                    work[k] = _cpu.Work((StressKind)k);
                    active[k] = _cpu.Count((StressKind)k) > 0;
                }
                _rate.Sample(t, work, active);
                if (_rate.Percent is { } p)
                {
                    if (t > 25) _perfMin = Math.Min(_perfMin ?? 100, p);
                    SetTile("perf", TFmt.Percent(Math.Min(100, p)), p < 90 ? Loc.T("TsPerfDrop") : Loc.T("TsPerfSub"), p < 90 ? "warn" : "ok");
                }
                else SetTile("perf", "…", Loc.T("TsPerfMeasuring"), "");

                if (UseRam)
                {
                    long mb = _cpu.MemoryBytes >> 20;
                    long passes = mb > 0 ? _cpu.Work(StressKind.Memory) / (2 * mb) : 0;
                    SetTile("ram", TFmt.Size(_cpu.MemoryBytes), Loc.F("TsRamPasses", passes), "");
                }
            }

            // licznik błędów CPU tylko z bieżącego testu (przy samej grafice wątki CPU nie działają)
            long cpuErrors = _cpu.Running ? _cpu.Errors : 0;
            long errors = cpuErrors + _gpuFails;
            SetTile("errors", errors.ToString(Loc.Culture), errors == 0 ? Loc.T("TsErrorsNone") : Loc.T("TsErrorsFound"), errors == 0 ? "ok" : "bad");

            if (UseGpu)
            {
                string sub = _gpuChecks > 0 ? Loc.F("TsGpuChecks", _gpuChecks - _gpuFails, _gpuChecks) : Loc.T("TsGpuWarmup");
                SetTile("gpurate", _gpuRate is { } r ? TFmt.Flops(r) : "…", sub, _gpuFails > 0 ? "bad" : _gpuChecks > 0 ? "ok" : "");
            }

            if (cpuErrors > 0) { Finish(Outcome.CpuError); return; }
            if (_gpuFails > 0) { Finish(Outcome.GpuError); return; }
            if (HasLimit && t >= Minutes * 60.0) Finish(Outcome.Completed);
        }

        // ------------------------------------------------------------------ koniec

        private enum Outcome { Completed, Stopped, TooHot, CpuError, GpuError, GpuFailed }

        private void Finish(Outcome how)
        {
            if (!IsRunning || _finishing) return;
            _finishing = true;
            double seconds = Elapsed;
            bool usedCpu = _cpu.Running;
            var firstError = usedCpu ? _cpu.FirstError : null;
            long cpuErrors = usedCpu ? _cpu.Errors : 0;
            long memBytes = _cpu.MemoryBytes, memWork = _cpu.Work(StressKind.Memory);
            _timer.Stop();
            try { _cpu.Stop(); } catch (Exception ex) { Log.Write("Stability stop", ex); }
            var g = _gpu;
            _gpu = null;
            g?.Stop();
            IsRunning = false;
            Progress = 0;
            RemainingText = "";
            _owner.RunningChanged();
            _owner.SetFastSensors(false);

            var c = Loc.Culture;
            string dur = TFmt.Duration(TimeSpan.FromSeconds(seconds));
            string head = how switch
            {
                Outcome.Completed => Loc.F("TsResOk", dur),
                Outcome.Stopped => Loc.F("TsResStopped", dur),
                Outcome.TooHot => Loc.F("TsResHot", _hotValue.ToString("0", c), dur),
                Outcome.CpuError => Loc.F("TsResCpuError", firstError is { } fe ? Loc.T("TsKind" + fe.Kind) : "?",
                                          firstError is { } fe2 ? (fe2.Thread + 1).ToString(c) : "?", dur),
                Outcome.GpuError => Loc.F("TsResGpuError", dur),
                _ => Loc.F("TsResGpuFailed", _gpuError ?? "?", dur),
            };
            var lines = new List<string>();
            if (usedCpu || _cpuTempMax.HasValue)
            {
                var parts = new List<string>();
                if (_cpuTempMax is { } ct) parts.Add(Loc.F("TsMax", TFmt.Temp(ct)));
                if (_cpuPowMax is { } cw) parts.Add(TFmt.Watts(cw));
                if (_cpuClockMin is { } cc) parts.Add(Loc.F("TsClockMin", TFmt.Ghz(cc)));
                if (_perfMin is { } pm) parts.Add(Loc.F("TsPerfMin", Math.Min(100, pm).ToString("0", c)));
                if (parts.Count > 0) lines.Add("CPU: " + string.Join(" · ", parts));
            }
            if (UseGpu)
            {
                var parts = new List<string>();
                if (_gpuTempMax is { } gt) parts.Add(Loc.F("TsMax", TFmt.Temp(gt)));
                if (_gpuPowMax is { } gw) parts.Add(TFmt.Watts(gw));
                if (_gpuClockMin is { } gc) parts.Add(Loc.F("TsClockMin", TFmt.Ghz(gc)));
                if (_gpuRateMax is { } gr) parts.Add(TFmt.Flops(gr));
                if (_gpuChecks > 0) parts.Add(Loc.F("TsGpuChecks", _gpuChecks - _gpuFails, _gpuChecks));
                if (parts.Count > 0) lines.Add("GPU: " + string.Join(" · ", parts));
            }
            if (UseRam && memBytes > 0)
            {
                long mb = memBytes >> 20;
                lines.Add(Loc.F("TsResRam", TFmt.Size(memBytes), memWork / Math.Max(1, 2 * mb)));
            }
            if (how is Outcome.Completed or Outcome.Stopped && _perfMin is < 90)
                lines.Add(Loc.F("TsResThrottle", _perfMin.Value.ToString("0", c)));

            ResultHeadline = head;
            ResultDetails = string.Join("\n", lines);
            ResultState = how switch
            {
                Outcome.CpuError or Outcome.GpuError or Outcome.GpuFailed => "bad",
                Outcome.TooHot => "warn",
                _ => _perfMin is < 90 ? "warn" : "ok",
            };
            HasResult = true;
            StatusText = "";
            _owner.AddEvent(Loc.T("EvTestEnd") + " " + head);
            Log.Write($"Stability test end: {how}, {dur}, cpu errors {cpuErrors}, gpu fails {_gpuFails}");
            _finishing = false;
        }

        /// <summary>Zamykanie programu: wszystko musi się zatrzymać.</summary>
        public void Stop()
        {
            if (IsRunning) Finish(Outcome.Stopped);
            else
            {
                _cpu.Stop();
                _gpu?.Stop();
            }
        }

        public void Relocalize()
        {
            RetitleTiles();
            Raise(nameof(RamSub));
            Raise(nameof(GpuTileSub));
        }
    }

    // ======================================================================== procesor

    public sealed class CpuBenchVM : ObservableObject
    {
        private readonly TestsVM _owner;
        private CancellationTokenSource? _cts;

        private static readonly (CpuBench.Test Test, string Key, string Icon)[] Map =
        {
            (CpuBench.Test.Compress, "compress", "IcoArchive"),
            (CpuBench.Test.Aes, "aes", "IcoLock"),
            (CpuBench.Test.Sha, "sha", "IcoHash"),
            (CpuBench.Test.Float, "float", "IcoSigma"),
            (CpuBench.Test.Integer, "int", "IcoInt"),
        };

        public CpuBenchVM(TestsVM owner)
        {
            _owner = owner;
            RunCommand = new RelayCommand(Run, () => !_owner.AnyRunning);
            CancelCommand = new RelayCommand(Cancel, () => IsRunning);
            foreach (var m in Map) Tiles.Add(new TileVM(m.Key, m.Icon));
            Tiles.Add(new TileVM("scaling", "IcoCores"));
            Relocalize();
            LoadPrevious();
        }

        public RelayCommand RunCommand { get; }
        public RelayCommand CancelCommand { get; }

        internal void RefreshCommands()
        {
            RunCommand.Refresh();
            CancelCommand.Refresh();
        }

        public ObservableCollection<TileVM> Tiles { get; } = new();

        private bool _isRunning, _hasResult;
        private double _progress;
        private string _status = "";
        private TileVM ScalingTile => Tiles[^1];

        public bool IsRunning
        {
            get => _isRunning;
            private set
            {
                if (!Set(ref _isRunning, value)) return;
                Raise(nameof(IsIdle));
                _owner.RunningChanged();
            }
        }
        public bool IsIdle => !_isRunning;
        public double Progress { get => _progress; private set => Set(ref _progress, value); }
        public string StatusText { get => _status; private set { if (Set(ref _status, value)) Raise(nameof(HasStatus)); } }
        public bool HasStatus => _status.Length > 0;
        public bool HasResult { get => _hasResult; private set => Set(ref _hasResult, value); }

        public string CpuName => _owner.Specs()?.CpuName is { Length: > 0 } n ? n : Loc.T("TsUseCpu");
        public string CpuInfo => Loc.F("TsCpuInfo", Environment.ProcessorCount, Kernels.FpuName(Kernels.FpuMode.Auto));

        private static string Key(string test, bool multi) => $"cpu.{test}.{(multi ? "mt" : "st")}";

        private static string Value(CpuBench.Test t, double v) => t switch
        {
            CpuBench.Test.Integer => TFmt.Gops(v),
            CpuBench.Test.Float => TFmt.Flops(v),
            _ => TFmt.Speed(v),
        };

        private static string Scaling(double s) => "× " + s.ToString("0.0", Loc.Culture);

        /// <summary>Wyniki z poprzedniego razu - żeby kafelki nie były puste.</summary>
        private void LoadPrevious()
        {
            bool any = false;
            foreach (var (test, key, _) in Map)
            {
                var tile = Tiles.First(x => x.Key == key);
                if (BenchHistory.Get(Key(key, true)).Last is { } mt)
                {
                    tile.Value = Value(test, mt);
                    tile.Sub = BenchHistory.Get(Key(key, false)).Last is { } st ? Loc.F("TsOneCore", Value(test, st)) : "";
                    any = true;
                }
            }
            if (BenchHistory.Get("cpu.scaling").Last is { } sc) ScalingTile.Value = Scaling(sc);
            if (any)
            {
                HasResult = true;
                StatusText = Loc.T("TsLastRun");
            }
        }

        private async void Run()
        {
            if (_owner.AnyRunning) return;
            _cts = new CancellationTokenSource();
            var ct = _cts.Token;
            IsRunning = true;
            Progress = 0;
            StatusText = Loc.T("TsBenchPrepare");
            foreach (var t in Tiles) { t.Value = "…"; t.Delta = ""; t.DeltaState = ""; }
            try
            {
                var res = await Task.Run(() => CpuBench.Run((p, t, multi) => _owner.Ui.BeginInvoke(new Action(() =>
                {
                    Progress = p * 100;
                    StatusText = Loc.F(multi ? "TsBenchStepMulti" : "TsBenchStepSingle", Loc.T("TsBench" + t));
                })), ct));

                var record = new Dictionary<string, double>();
                foreach (var (test, key, _) in Map)
                {
                    var row = res.Rows.FirstOrDefault(r => r.Test == test);
                    var tile = Tiles.First(x => x.Key == key);
                    if (row == null) { tile.Clear(); continue; }
                    tile.Value = Value(test, row.Multi);
                    string sub = Loc.F("TsOneCore", Value(test, row.Single));
                    if (test is CpuBench.Test.Compress or CpuBench.Test.Aes) sub += " · " + TFmt.PerGb(row.Multi);
                    tile.Sub = sub;
                    tile.State = "";
                    History.SetDelta(tile, row.Multi, Key(key, true));
                    record[Key(key, true)] = row.Multi;
                    record[Key(key, false)] = row.Single;
                }
                ScalingTile.Value = Scaling(res.Scaling);
                History.SetDelta(ScalingTile, res.Scaling, "cpu.scaling");
                record["cpu.scaling"] = res.Scaling;
                BenchHistory.Record(record);
                HasResult = true;
                StatusText = "";
                var comp = res.Rows.FirstOrDefault(r => r.Test == CpuBench.Test.Compress);
                _owner.AddEvent(Loc.F("EvBenchCpu", comp != null ? TFmt.Speed(comp.Multi) : "—", Scaling(res.Scaling)));
            }
            catch (OperationCanceledException) { StatusText = Loc.T("TsCancelled"); RestoreAfterAbort(); }
            catch (Exception ex)
            {
                Log.Write("CPU bench", ex);
                StatusText = ex.Message;
                RestoreAfterAbort();
            }
            finally
            {
                Progress = 0;
                IsRunning = false;
            }
        }

        public void Cancel()
        {
            try { _cts?.Cancel(); } catch { }
        }

        /// <summary>Po przerwaniu: z powrotem poprzednie wyniki (albo kreski), bez "…".</summary>
        private void RestoreAfterAbort()
        {
            foreach (var t in Tiles) if (t.Value == "…") t.Value = "—";
            string status = StatusText;
            LoadPrevious();
            StatusText = status;
        }

        public void Relocalize()
        {
            foreach (var (test, key, _) in Map) Tiles.First(x => x.Key == key).Title = Loc.T("TsBench" + test);
            ScalingTile.Title = Loc.T("TsScaling");
            ScalingTile.Sub = Loc.F("TsScalingSub", Environment.ProcessorCount);
            RefreshInfo();
        }

        /// <summary>Nazwa procesora pojawia się, gdy specyfikacja zostanie odczytana (w tle, po starcie).</summary>
        public void RefreshInfo()
        {
            Raise(nameof(CpuInfo));
            Raise(nameof(CpuName));
        }
    }

    // ======================================================================== każdy rdzeń osobno

    /// <summary>Wiersz testu rdzenia: nazwa, rodzaj (P/E), wynik względem najszybszego, ocena.</summary>
    public sealed class CoreRowVM : ObservableObject
    {
        public CoreRowVM(CoreTest.Core core, bool hybrid)
        {
            Core = core;
            Kind = hybrid ? (core.EfficiencyClass > 0 ? "P" : "E") : "";
        }

        public CoreTest.Core Core { get; }
        public string Kind { get; }
        public bool HasKind => Kind.Length > 0;

        private string _name = "", _percent = "", _detail = "", _state = "";
        private double _fraction;
        private bool _current;
        public string Name { get => _name; set => Set(ref _name, value); }
        /// <summary>Wynik względem najszybszego rdzenia ("100 %", "91 %").</summary>
        public string Percent { get => _percent; set => Set(ref _percent, value); }
        public string Detail { get => _detail; set => Set(ref _detail, value); }
        public double Fraction { get => _fraction; set => Set(ref _fraction, value); }
        /// <summary>"" (jeszcze nie), "ok", "slow", "error".</summary>
        public string State { get => _state; set => Set(ref _state, value); }
        /// <summary>Ten rdzeń jest teraz testowany.</summary>
        public bool IsCurrent { get => _current; set => Set(ref _current, value); }
    }

    /// <summary>
    /// Każdy rdzeń osobno: wydajność i poprawność obliczeń rdzenia po rdzeniu. Wykrywa rdzeń, który liczy z błędami
    /// (niestabilny przy obniżonym napięciu) albo wyraźnie odstaje od pozostałych.
    /// </summary>
    public sealed class CoreTestVM : ObservableObject
    {
        private readonly TestsVM _owner;
        private CancellationTokenSource? _cts;
        private List<CoreTest.Core>? _cores;

        public CoreTestVM(TestsVM owner)
        {
            _owner = owner;
            RunCommand = new RelayCommand(Run, () => !_owner.AnyRunning);
            CancelCommand = new RelayCommand(Cancel, () => IsRunning);
        }

        public RelayCommand RunCommand { get; }
        public RelayCommand CancelCommand { get; }
        internal void RefreshCommands()
        {
            RunCommand.Refresh();
            CancelCommand.Refresh();
        }

        public ObservableCollection<CoreRowVM> Rows { get; } = new();

        private bool _running, _hasResult, _hasErrors;
        private double _progress;
        private string _status = "", _summary = "";
        private int _seconds = 2;

        public bool IsRunning
        {
            get => _running;
            private set
            {
                if (!Set(ref _running, value)) return;
                Raise(nameof(IsIdle));
                _owner.RunningChanged();
            }
        }
        public bool IsIdle => !_running;
        public double Progress { get => _progress; private set => Set(ref _progress, value); }
        public string StatusText { get => _status; private set { if (Set(ref _status, value)) Raise(nameof(HasStatus)); } }
        public bool HasStatus => _status.Length > 0;
        public bool HasResult { get => _hasResult; private set => Set(ref _hasResult, value); }
        public string Summary { get => _summary; private set => Set(ref _summary, value); }
        public bool HasErrors { get => _hasErrors; private set => Set(ref _hasErrors, value); }

        /// <summary>Czas na rdzeń: 2 s (szybko), 10 s, 60 s (wykrywanie niestabilności).</summary>
        public int SecondsPerCore
        {
            get => _seconds;
            set { if (value is 2 or 10 or 60) Set(ref _seconds, value); }
        }

        /// <summary>Lista rdzeni widoczna od razu po otwarciu sekcji (przed testem).</summary>
        public void Prepare() => EnsureRows();

        private void EnsureRows()
        {
            if (_cores != null) return;
            _cores = CoreTest.Cores();
            bool hybrid = CoreTest.IsHybrid(_cores);
            Rows.Clear();
            foreach (var c in _cores) Rows.Add(new CoreRowVM(c, hybrid));
            Relocalize();
        }

        private async void Run()
        {
            if (_owner.AnyRunning) return;
            EnsureRows();
            var cores = _cores!;
            _cts = new CancellationTokenSource();
            var ct = _cts.Token;
            IsRunning = true;
            HasResult = false;
            HasErrors = false;
            Summary = "";
            Progress = 0;
            foreach (var r in Rows) { r.State = ""; r.Percent = ""; r.Detail = ""; r.Fraction = 0; r.IsCurrent = false; }
            StatusText = Loc.T("TsCorePrepare");
            var mode = Kernels.BestFpu;
            double seconds = SecondsPerCore;
            var results = new List<CoreTest.Result>();
            try
            {
                var refs = await Task.Run(() => CoreTest.References(mode), ct);
                if (refs == null)
                {
                    StatusText = Loc.T("TsCoreRefFail");
                    HasErrors = true;
                    return;
                }
                for (int i = 0; i < cores.Count; i++)
                {
                    var row = Rows[i];
                    row.IsCurrent = true;
                    StatusText = Loc.F("TsCoreStep", i + 1, cores.Count);
                    var res = await Task.Run(() => CoreTest.RunCore(cores[i], seconds, mode, refs.Value, ct), ct);
                    results.Add(res);
                    row.IsCurrent = false;
                    Progress = (i + 1) * 100.0 / cores.Count;
                    Show(results);
                }
                Finish(results);
            }
            catch (OperationCanceledException)
            {
                StatusText = Loc.T("TsCancelled");
                foreach (var r in Rows) r.IsCurrent = false;
                if (results.Count > 0) Show(results);
            }
            catch (Exception ex)
            {
                Log.Write("Core test", ex);
                StatusText = ex.Message;
            }
            finally
            {
                Progress = 0;
                IsRunning = false;
            }
        }

        /// <summary>Wyniki dotychczasowych rdzeni (odświeżane po każdym, bo najszybszy może się zmienić).</summary>
        private void Show(List<CoreTest.Result> results)
        {
            double best = results.Where(r => r.Errors == 0).Select(r => r.Score).DefaultIfEmpty(0).Max();
            foreach (var res in results)
            {
                var row = Rows[res.Core.Index];
                row.Fraction = best > 0 ? Math.Clamp(res.Score / best, 0, 1) : 0;
                row.Percent = best > 0 ? (res.Score / best * 100).ToString("0", Loc.Culture) + " %" : "—";
                row.Detail = TFmt.Gops(res.IntMops) + " · " + TFmt.Flops(res.FpuGflops)
                             + (res.Errors > 0 ? " · " + Loc.F("TsCoreErrors", res.Errors) : "");
                row.State = CoreTest.Judge(res, results) switch
                {
                    CoreTest.Verdict.Error => "error",
                    CoreTest.Verdict.Slow => "slow",
                    _ => "ok",
                };
            }
            HasResult = results.Count > 0;
        }

        private void Finish(List<CoreTest.Result> results)
        {
            StatusText = "";
            var bad = results.Where(r => r.Errors > 0).ToList();
            HasErrors = bad.Count > 0;
            if (bad.Count > 0)
            {
                Summary = Loc.F("TsCoreSumErrors", string.Join(", ", bad.Select(r => (r.Core.Index).ToString(Loc.Culture))));
                _owner.AddEvent(Summary);
                return;
            }
            var ok = results.Where(r => r.Score > 0).OrderByDescending(r => r.Score).ToList();
            if (ok.Count == 0) { Summary = ""; return; }
            var fastest = ok[0];
            var slowest = ok[^1];
            double gap = fastest.Score > 0 ? (1 - slowest.Score / fastest.Score) * 100 : 0;
            Summary = Loc.F("TsCoreSumOk", fastest.Core.Index, slowest.Core.Index, gap.ToString("0", Loc.Culture));
            _owner.AddEvent(Summary);
        }

        public void Cancel()
        {
            try { _cts?.Cancel(); } catch { }
        }

        public void Relocalize()
        {
            foreach (var r in Rows) r.Name = Loc.F("TsCoreName", r.Core.Index);
        }
    }

    // ======================================================================== pamięć RAM

    public sealed class MemBenchVM : ObservableObject
    {
        private readonly TestsVM _owner;
        private CancellationTokenSource? _cts;

        public MemBenchVM(TestsVM owner)
        {
            _owner = owner;
            RunCommand = new RelayCommand(Run, () => !_owner.AnyRunning);
            CancelCommand = new RelayCommand(Cancel, () => IsRunning);
            Tiles.Add(new TileVM("read", "IcoRead"));
            Tiles.Add(new TileVM("write", "IcoWrite"));
            Tiles.Add(new TileVM("copy", "IcoCopy"));
            Tiles.Add(new TileVM("lat", "IcoClock"));
            Relocalize();
            LoadPrevious();
        }

        public RelayCommand RunCommand { get; }
        public RelayCommand CancelCommand { get; }

        internal void RefreshCommands()
        {
            RunCommand.Refresh();
            CancelCommand.Refresh();
        }

        public ObservableCollection<TileVM> Tiles { get; } = new();
        public CompareVM Compare { get; } = new();

        private bool _isRunning, _hasResult;
        private double _progress, _lastRead;
        private string _status = "", _info = "", _efficiency = "";

        public bool IsRunning
        {
            get => _isRunning;
            private set
            {
                if (!Set(ref _isRunning, value)) return;
                Raise(nameof(IsIdle));
                _owner.RunningChanged();
            }
        }
        public bool IsIdle => !_isRunning;
        public double Progress { get => _progress; private set => Set(ref _progress, value); }
        public string StatusText { get => _status; private set { if (Set(ref _status, value)) Raise(nameof(HasStatus)); } }
        public bool HasStatus => _status.Length > 0;
        public bool HasResult { get => _hasResult; private set => Set(ref _hasResult, value); }
        /// <summary>Opis pamięci: "64 GB · DDR5 · 6000 MT/s · 2 kanały".</summary>
        public string RamInfo { get => _info; private set => Set(ref _info, value); }
        /// <summary>"Odczyt to 74 % teoretycznej przepustowości Twojej pamięci".</summary>
        public string Efficiency { get => _efficiency; private set { if (Set(ref _efficiency, value)) Raise(nameof(HasEfficiency)); } }
        public bool HasEfficiency => _efficiency.Length > 0;

        private (int Mts, int Channels, string Type) Config()
        {
            var d = _owner.Specs();
            if (d == null || d.RamSpeed <= 0) return (0, 0, "");
            int ch = References.GuessChannels(d.RamModules.Count);
            // laptop z jednym "modułem" wlutowanym: prawie zawsze to pamięć dwukanałowa (128 bitów)
            if (ch == 1 && d.IsLaptop && d.RamType.StartsWith("LP", StringComparison.OrdinalIgnoreCase)) ch = 2;
            return (d.RamSpeed, ch, d.RamType);
        }

        /// <summary>Opis pamięci i porównanie (dane ze specyfikacji mogą przyjść później niż otwarcie zakładki).</summary>
        public void RefreshInfo()
        {
            var d = _owner.Specs();
            var (mts, ch, type) = Config();
            var parts = new List<string>();
            if (d is { RamTotalBytes: > 0 }) parts.Add(TFmt.Size((long)d.RamTotalBytes));
            if (type.Length > 0) parts.Add(type);
            if (mts > 0) parts.Add(mts.ToString(Loc.Culture) + " MT/s");
            if (ch > 0) parts.Add(Loc.F(ch == 1 ? "TsChannel1" : "TsChannels", ch));
            RamInfo = string.Join(" · ", parts);

            // ta sama konfiguracja co Twoja (np. DDR5-6000 w 2 kanałach) nie powtarza się na liście
            var items = References.RamLadder
                .Where(r => !(r.Mts == mts && ch == 2))
                .Select(r => (r.Name, References.RamTheoretical(r.Mts, 2), false)).ToList();
            if (mts > 0 && ch > 0)
            {
                string label = Loc.F("TsYourRam", (type.Length > 0 ? type + "-" : "") + mts.ToString(Loc.Culture));
                items.Add((label, References.RamTheoretical(mts, ch), true));
            }
            Compare.Title = Loc.T("TsRamCompareTitle");
            Compare.Note = Loc.T("TsRamCompareNote");
            Compare.Set(items, TFmt.Gbs);
            UpdateEfficiency();
        }

        private void UpdateEfficiency()
        {
            var (mts, ch, _) = Config();
            if (_lastRead > 0 && mts > 0 && ch > 0)
            {
                double theo = References.RamTheoretical(mts, ch);
                // zmierzony odczyt nie może przekroczyć teorii - jeśli przekracza, liczba kanałów z Windows jest zła
                // (np. wlutowana pamięć laptopa opisana jako jeden moduł); wtedy procentu nie pokazujemy
                Efficiency = _lastRead <= theo * 0.98
                    ? Loc.F("TsRamEfficiency", TFmt.Percent(_lastRead / theo * 100), TFmt.Gbs(theo))
                    : "";
            }
            else Efficiency = "";
        }

        private void LoadPrevious()
        {
            var keys = new[] { "mem.read", "mem.write", "mem.copy", "mem.lat" };
            bool any = false;
            for (int i = 0; i < keys.Length; i++)
            {
                if (BenchHistory.Get(keys[i]).Last is not { } v) continue;
                Tiles[i].Value = i == 3 ? TFmt.Ns(v) : TFmt.Gbs(v);
                if (i == 0) _lastRead = v;
                any = true;
            }
            if (any)
            {
                HasResult = true;
                StatusText = Loc.T("TsLastRun");
            }
        }

        private async void Run()
        {
            if (_owner.AnyRunning) return;
            _cts = new CancellationTokenSource();
            var ct = _cts.Token;
            IsRunning = true;
            Progress = 0;
            StatusText = Loc.T("TsBenchPrepare");
            foreach (var t in Tiles) { t.Value = "…"; t.Delta = ""; t.DeltaState = ""; }
            try
            {
                var res = await Task.Run(() => MemoryBench.Run((p, phase) => _owner.Ui.BeginInvoke(new Action(() =>
                {
                    Progress = p * 100;
                    StatusText = Loc.T("TsMemPhase" + phase);
                })), ct));
                var values = new[] { res.ReadGBs, res.WriteGBs, res.CopyGBs, res.LatencyNs };
                var keys = new[] { "mem.read", "mem.write", "mem.copy", "mem.lat" };
                var record = new Dictionary<string, double>();
                for (int i = 0; i < 4; i++)
                {
                    Tiles[i].Value = i == 3 ? TFmt.Ns(values[i]) : TFmt.Gbs(values[i]);
                    History.SetDelta(Tiles[i], values[i], keys[i]);
                    record[keys[i]] = values[i];
                }
                BenchHistory.Record(record);
                _lastRead = res.ReadGBs;
                RefreshInfo();
                HasResult = true;
                StatusText = "";
                _owner.AddEvent(Loc.F("EvBenchMem", TFmt.Gbs(res.ReadGBs), TFmt.Gbs(res.WriteGBs), TFmt.Ns(res.LatencyNs)));
            }
            catch (OperationCanceledException) { StatusText = Loc.T("TsCancelled"); RestoreAfterAbort(); }
            catch (OutOfMemoryException) { StatusText = Loc.T("TsRamFail"); RestoreAfterAbort(); }
            catch (Exception ex)
            {
                Log.Write("Memory bench", ex);
                StatusText = ex.Message;
                RestoreAfterAbort();
            }
            finally
            {
                Progress = 0;
                IsRunning = false;
            }
        }

        public void Cancel()
        {
            try { _cts?.Cancel(); } catch { }
        }

        /// <summary>Po przerwaniu: z powrotem poprzednie wyniki (albo kreski), bez "…".</summary>
        private void RestoreAfterAbort()
        {
            foreach (var t in Tiles) if (t.Value == "…") t.Value = "—";
            string status = StatusText;
            LoadPrevious();
            StatusText = status;
        }

        public void Relocalize()
        {
            Tiles[0].Title = Loc.T("TsMemRead");
            Tiles[1].Title = Loc.T("TsMemWrite");
            Tiles[2].Title = Loc.T("TsMemCopy");
            Tiles[3].Title = Loc.T("TsMemLatency");
            Tiles[3].Sub = Loc.T("TsLowerBetter");
            RefreshInfo();
        }
    }

    // ======================================================================== karta graficzna

    public sealed class GpuBenchVM : ObservableObject
    {
        private readonly TestsVM _owner;
        private CancellationTokenSource? _cts;

        public GpuBenchVM(TestsVM owner)
        {
            _owner = owner;
            RunCommand = new RelayCommand(Run, () => !_owner.AnyRunning && _owner.SelectedAdapter != null);
            CancelCommand = new RelayCommand(Cancel, () => IsRunning);
            Tiles.Add(new TileVM("fp32", "IcoGpu"));
            Tiles.Add(new TileVM("fp64", "IcoSigma"));
            Tiles.Add(new TileVM("mem", "IcoRam"));
            Relocalize();
        }

        public RelayCommand RunCommand { get; }
        public RelayCommand CancelCommand { get; }

        internal void RefreshCommands()
        {
            RunCommand.Refresh();
            CancelCommand.Refresh();
        }

        public ObservableCollection<TileVM> Tiles { get; } = new();
        public CompareVM Compare { get; } = new();

        private bool _isRunning, _hasResult;
        private string _status = "";

        public bool IsRunning
        {
            get => _isRunning;
            private set
            {
                if (!Set(ref _isRunning, value)) return;
                Raise(nameof(IsIdle));
                _owner.RunningChanged();
            }
        }
        public bool IsIdle => !_isRunning;
        public bool HasResult { get => _hasResult; private set => Set(ref _hasResult, value); }
        public string StatusText { get => _status; private set { if (Set(ref _status, value)) Raise(nameof(HasStatus)); } }
        public bool HasStatus => _status.Length > 0;

        private static string Key(string name, string part) => "gpu." + BenchHistory.KeyPart(name) + "." + part;

        internal void OnAdapterChanged()
        {
            RefreshCommands();
            if (IsRunning || _owner.SelectedAdapter is not { } a) return;
            // poprzednie wyniki tej karty
            var f32 = BenchHistory.Get(Key(a.Id, "fp32")).Last;
            if (f32 is { } v)
            {
                Show(a.Id, v, BenchHistory.Get(Key(a.Id, "fp64")).Last ?? -1, BenchHistory.Get(Key(a.Id, "mem")).Last ?? 0, deltas: false);
                StatusText = Loc.T("TsLastRun");
            }
            else
            {
                foreach (var t in Tiles) t.Clear();
                Compare.Clear();
                HasResult = false;
                StatusText = "";
            }
        }

        /// <summary>Wyniki na kafelkach + procent specyfikacji + porównanie z innymi kartami.</summary>
        private void Show(string name, double fp32, double fp64, double mem, bool deltas)
        {
            var spec = References.FindGpu(name);
            var c = Loc.Culture;

            Tiles[0].Value = TFmt.Flops(fp32);
            Tiles[0].Sub = spec is { DualIssue: false }
                ? Loc.F("TsOfSpec", TFmt.Percent(fp32 / 1000 / spec.Tflops * 100), TFmt.Tflops(spec.Tflops))
                : spec != null ? Loc.F("TsSpecOnly", TFmt.Tflops(spec.Tflops)) : "";
            Tiles[1].Value = fp64 > 0 ? TFmt.Flops(fp64) : Loc.T("TsGpuNoFp64");
            Tiles[1].Sub = fp64 > 0 && fp32 > 0 ? Loc.F("TsFp64Ratio", (fp32 / fp64).ToString("0", c)) : "";
            Tiles[2].Value = TFmt.Gbs(mem);
            Tiles[2].Sub = spec is { BandwidthGBs: > 0 } && mem > 0
                ? Loc.F("TsOfSpec", TFmt.Percent(mem / spec.BandwidthGBs * 100), TFmt.Gbs(spec.BandwidthGBs))
                : "";
            if (deltas)
            {
                History.SetDelta(Tiles[0], fp32, Key(name, "fp32"));
                if (fp64 > 0) History.SetDelta(Tiles[1], fp64, Key(name, "fp64"));
                History.SetDelta(Tiles[2], mem, Key(name, "mem"));
            }
            else foreach (var t in Tiles) { t.Delta = ""; t.DeltaState = ""; }

            double tf = fp32 / 1000;
            bool integrated = _owner.SelectedAdapter?.Tag is GpuAdapter { DedicatedMB: < 1024 };
            var items = References.Neighbours(tf, spec, includeIntegrated: integrated)
                .Select(g => (g.Name + (g.DualIssue ? " *" : ""), g.Tflops, false))
                .ToList();
            items.Add((Loc.T("TsYourGpu"), tf, true));
            Compare.Title = Loc.T("TsGpuCompareTitle");
            Compare.Note = Loc.T("TsGpuCompareNote");
            Compare.Set(items, TFmt.Tflops);
            HasResult = true;
        }

        private async void Run()
        {
            if (_owner.AnyRunning || _owner.SelectedAdapter is not { } a) return;
            _cts = new CancellationTokenSource();
            IsRunning = true;
            StatusText = Loc.T("TsGpuStarting");
            foreach (var t in Tiles) { t.Value = "…"; t.Sub = ""; t.Delta = ""; t.DeltaState = ""; }
            HasResult = true; // kafelki widoczne od razu - wynik "odlicza się" na oczach
            bool aborted = false;
            try
            {
                var res = await GpuClient.BenchAsync(a.Index, step => _owner.Ui.BeginInvoke(new Action(() =>
                {
                    StatusText = step switch
                    {
                        "ready" => Loc.T("TsGpuStepFp32"),
                        "fp32" => Loc.T("TsGpuStepFp64"),
                        "fp64" => Loc.T("TsGpuStepMem"),
                        _ => StatusText,
                    };
                })), _cts.Token);
                Show(a.Id, res.Fp32, res.Fp64, res.MemGBs, deltas: true);
                var rec = new Dictionary<string, double> { [Key(a.Id, "fp32")] = res.Fp32, [Key(a.Id, "mem")] = res.MemGBs };
                if (res.Fp64 > 0) rec[Key(a.Id, "fp64")] = res.Fp64;
                BenchHistory.Record(rec);
                StatusText = "";
                _owner.AddEvent(Loc.F("EvBenchGpu", string.IsNullOrEmpty(res.Name) ? a.Id : res.Name, TFmt.Flops(res.Fp32), TFmt.Gbs(res.MemGBs)));
            }
            catch (OperationCanceledException) { StatusText = Loc.T("TsCancelled"); aborted = true; }
            catch (Exception ex)
            {
                Log.Write("GPU bench", ex);
                StatusText = GpuClient.IsElevationError(ex) ? Loc.T("TsNeedsAdmin") : Loc.F("TsGpuError", ex.Message);
                aborted = true;
            }
            finally
            {
                IsRunning = false;
            }
            if (aborted) RestoreAfterAbort();
        }

        public void Cancel()
        {
            try { _cts?.Cancel(); } catch { }
        }

        /// <summary>Po przerwaniu: poprzednie wyniki tej karty (albo pusto), bez "…".</summary>
        private void RestoreAfterAbort()
        {
            string status = StatusText;
            OnAdapterChanged();
            StatusText = status;
        }

        public void Relocalize()
        {
            Tiles[0].Title = Loc.T("TsGpuFp32");
            Tiles[1].Title = Loc.T("TsGpuFp64");
            Tiles[2].Title = Loc.T("TsGpuMem");
            if (!IsRunning) OnAdapterChanged();
        }
    }

    // ======================================================================== dysk

    public sealed class DiskBenchVM : ObservableObject
    {
        private readonly TestsVM _owner;
        private readonly AppSettings _s;
        private CancellationTokenSource? _cts;
        private const double SecondsPerTest = 5;

        public DiskBenchVM(TestsVM owner, AppSettings settings)
        {
            _owner = owner;
            _s = settings;
            RunCommand = new RelayCommand(Run, () => !_owner.AnyRunning && SelectedDrive != null);
            CancelCommand = new RelayCommand(Cancel, () => IsRunning);
            ToggleDetailsCommand = new RelayCommand(() => ShowDetails = !ShowDetails);
            Tiles.Add(new TileVM("seqr", "IcoRead"));
            Tiles.Add(new TileVM("seqw", "IcoWrite"));
            Tiles.Add(new TileVM("rndr", "IcoShuffle"));
            Tiles.Add(new TileVM("rndw", "IcoShuffle"));
            foreach (var k in DiskBench.All) Rows.Add(new DiskRowVM { Name = DiskBench.Label(k) });
            Relocalize();
        }

        public RelayCommand RunCommand { get; }
        public RelayCommand CancelCommand { get; }
        public RelayCommand ToggleDetailsCommand { get; }

        internal void RefreshCommands()
        {
            RunCommand.Refresh();
            CancelCommand.Refresh();
        }

        public ObservableCollection<ChoiceVM> Drives { get; } = new();
        public ObservableCollection<TileVM> Tiles { get; } = new();
        public ObservableCollection<DiskRowVM> Rows { get; } = new();
        public CompareVM SeqCompare { get; } = new();
        public CompareVM RndCompare { get; } = new();
        public ChoiceVM? SelectedDrive => Drives.FirstOrDefault(d => d.IsSelected);

        public int SizeMB
        {
            get => _s.DiskTestMB;
            set
            {
                if (value is not (256 or 1024 or 4096) || value == _s.DiskTestMB || IsRunning) return;
                _s.DiskTestMB = value;
                _s.Save();
                Raise(nameof(SizeMB));
            }
        }

        private bool _isRunning, _hasResult, _showDetails;
        private double _progress;
        private string _status = "";

        public bool IsRunning
        {
            get => _isRunning;
            private set
            {
                if (!Set(ref _isRunning, value)) return;
                Raise(nameof(IsIdle));
                _owner.RunningChanged();
            }
        }
        public bool IsIdle => !_isRunning;
        public bool HasResult { get => _hasResult; private set => Set(ref _hasResult, value); }
        public bool ShowDetails { get => _showDetails; set => Set(ref _showDetails, value); }
        public double Progress { get => _progress; private set => Set(ref _progress, value); }
        public string StatusText { get => _status; private set { if (Set(ref _status, value)) Raise(nameof(HasStatus)); } }
        public bool HasStatus => _status.Length > 0;

        private static string ClassName(References.DiskClass c) => Loc.T("TsClass" + c);

        private bool _drivesBusy;

        /// <summary>Lista dysków - w tle: uśpiony dysk talerzowy albo czytnik kart potrafi odpowiadać kilka sekund.</summary>
        public async void RefreshDrives()
        {
            if (IsRunning || _drivesBusy) return;
            _drivesBusy = true;
            List<DiskBench.Drive> list;
            try { list = await Task.Run(DiskBench.Drives); }
            catch (Exception ex) { Log.Write("Drives", ex); return; }
            finally { _drivesBusy = false; }
            if (IsRunning) return;
            string? keep = SelectedDrive?.Id ?? (_s.DiskTestDrive.Length > 0 ? _s.DiskTestDrive : null);
            Drives.Clear();
            foreach (var d in list)
            {
                var item = new ChoiceVM(d.Root, "", "", OnDriveSelected) { Tag = d, Icon = "IcoDisk" };
                Describe(item, d);
                Drives.Add(item);
            }
            var pick = Drives.FirstOrDefault(x => x.Id == keep) ?? Drives.FirstOrDefault(x => x.Tag is DiskBench.Drive { IsSystem: true }) ?? Drives.FirstOrDefault();
            if (pick != null)
            {
                pick.Select(true);
                OnDriveSelected(pick);
            }
            RefreshCommands();
        }

        private static void Describe(ChoiceVM item, DiskBench.Drive d)
        {
            string root = d.Root.TrimEnd('\\');
            item.Title = string.IsNullOrWhiteSpace(d.Label) ? root : $"{root}  {d.Label}";
            item.Sub = d.Model.Length > 0 ? d.Model : Loc.T("TsDiskUnknownModel");
            string kind = d.IsHdd == true ? "HDD" : d.IsNvme ? "NVMe SSD" : d.IsHdd == false ? (d.Bus.Length > 0 ? d.Bus + " SSD" : "SSD") : d.Bus;
            string free = Loc.F("TsDriveFree", TFmt.Size(d.Free), TFmt.Size(d.Total));
            item.Detail = kind.Length > 0 ? kind + " · " + free : free;
        }

        private void OnDriveSelected(ChoiceVM c)
        {
            foreach (var d in Drives) if (!ReferenceEquals(d, c)) d.Select(false);
            if (_s.DiskTestDrive != c.Id)
            {
                _s.DiskTestDrive = c.Id;
                _s.Save();
            }
            RefreshCommands();
            if (!IsRunning) LoadPrevious();
        }

        private static string KeyBase(DiskBench.Drive d) => "disk." + BenchHistory.KeyPart(d.Model.Length > 0 ? d.Model : d.Root) + ".";

        /// <summary>Poprzednie wyniki wybranego dysku.</summary>
        private void LoadPrevious()
        {
            if (SelectedDrive?.Tag is not DiskBench.Drive d) return;
            string kb = KeyBase(d);
            var keys = new[] { "seqr", "seqw", "rndr", "rndw" };
            bool any = false;
            for (int i = 0; i < 4; i++)
            {
                Tiles[i].Clear();
                Tiles[i].Sub = TileSubDefault(i);
                if (BenchHistory.Get(kb + keys[i]).Last is { } v)
                {
                    Tiles[i].Value = TFmt.Speed(v);
                    any = true;
                }
            }
            foreach (var r in Rows) r.Clear();
            HasResult = any;
            StatusText = any ? Loc.T("TsLastRun") : "";
            UpdateCompare(any ? BenchHistory.Get(kb + "seqr").Last ?? 0 : 0, any ? BenchHistory.Get(kb + "rndr").Last ?? 0 : 0);
        }

        private static string TileSubDefault(int i) => i switch
        {
            0 or 1 => Loc.T("TsDiskSeqSub"),
            _ => Loc.T("TsDiskRndSub"),
        };

        private void UpdateCompare(double seq, double rnd)
        {
            var seqItems = References.Disks.Select(x => (ClassName(x.Class), x.SeqReadMBs, false)).ToList();
            var rndItems = References.Disks.Select(x => (ClassName(x.Class), x.Rnd4kReadMBs, false)).ToList();
            if (seq > 0) seqItems.Add((Loc.T("TsYourDisk"), seq, true));
            if (rnd > 0) rndItems.Add((Loc.T("TsYourDisk"), rnd, true));
            SeqCompare.Title = Loc.T("TsDiskCmpSeq");
            RndCompare.Title = Loc.T("TsDiskCmpRnd");
            SeqCompare.Note = RndCompare.Note = "";
            SeqCompare.Set(seqItems, TFmt.Speed);
            RndCompare.Set(rndItems, TFmt.Speed);
        }

        private async void Run()
        {
            if (_owner.AnyRunning || SelectedDrive?.Tag is not DiskBench.Drive drive) return;
            long size = SizeMB * (1L << 20);
            // świeży odczyt wolnego miejsca (mogło się zmienić od otwarcia zakładki)
            long free = drive.Free;
            try { free = new System.IO.DriveInfo(drive.Root).AvailableFreeSpace; } catch { }
            if (free < size + (512L << 20))
            {
                StatusText = Loc.F("TsDiskNoSpace", TFmt.Size(size + (512L << 20)));
                return;
            }
            _cts = new CancellationTokenSource();
            IsRunning = true;
            HasResult = true;
            Progress = 0;
            for (int i = 0; i < 4; i++)
            {
                Tiles[i].Clear();
                Tiles[i].Value = "…";
                Tiles[i].Sub = TileSubDefault(i);
            }
            foreach (var r in Rows) r.Clear();
            string path = DiskBench.TestFilePath(drive);
            string kb = KeyBase(drive);
            try
            {
                var rows = await DiskBench.RunAsync(path, size, SecondsPerTest,
                    (p, kind, write) => _owner.Ui.BeginInvoke(new Action(() =>
                    {
                        Progress = p * 100;
                        StatusText = kind is { } k
                            ? Loc.F(write ? "TsDiskWriting" : "TsDiskReading", Loc.T("TsDiskKind" + k))
                            : Loc.F("TsDiskPrepare", TFmt.Size(size));
                    })),
                    row => _owner.Ui.BeginInvoke(new Action(() => ShowRow(row, kb))),
                    _cts.Token);

                var seq = rows.FirstOrDefault(r => r.Kind == DiskBench.Kind.Seq1MQ8);
                var rnd = rows.FirstOrDefault(r => r.Kind == DiskBench.Kind.Rnd4KQ1);
                var record = new Dictionary<string, double>();
                if (seq != null) { record[kb + "seqr"] = seq.ReadMBs; record[kb + "seqw"] = seq.WriteMBs; }
                if (rnd != null) { record[kb + "rndr"] = rnd.ReadMBs; record[kb + "rndw"] = rnd.WriteMBs; }
                BenchHistory.Record(record);
                UpdateCompare(seq?.ReadMBs ?? 0, rnd?.ReadMBs ?? 0);
                StatusText = Loc.F("TsDiskDone", drive.Root.TrimEnd('\\'), TFmt.Size(size));
                if (seq != null)
                    _owner.AddEvent(Loc.F("EvBenchDisk", drive.Root.TrimEnd('\\'), TFmt.Speed(seq.ReadMBs), TFmt.Speed(seq.WriteMBs)));
            }
            catch (OperationCanceledException)
            {
                StatusText = Loc.T("TsCancelled");
                ClearPending();
            }
            catch (Exception ex)
            {
                Log.Write("Disk bench", ex);
                StatusText = ex is UnauthorizedAccessException ? Loc.T("TsDiskDenied") : ex.Message;
                ClearPending();
            }
            finally
            {
                Progress = 0;
                IsRunning = false;
                // odświeżenie wolnego miejsca bez gubienia wyników
                foreach (var d in Drives)
                    if (d.Tag is DiskBench.Drive dr)
                    {
                        try { Describe(d, new DiskBench.Drive { Root = dr.Root, Label = dr.Label, Total = dr.Total, Free = new System.IO.DriveInfo(dr.Root).AvailableFreeSpace, IsSystem = dr.IsSystem, Model = dr.Model, Bus = dr.Bus, IsHdd = dr.IsHdd }); }
                        catch { }
                    }
            }
        }

        private void ClearPending()
        {
            foreach (var t in Tiles) if (t.Value == "…") t.Value = "—";
        }

        private void ShowRow(DiskBench.Row r, string kb)
        {
            var c = Loc.Culture;
            var row = Rows.ElementAtOrDefault(Array.IndexOf(DiskBench.All, r.Kind));
            if (row != null)
            {
                row.Read = TFmt.Speed(r.ReadMBs);
                row.Write = TFmt.Speed(r.WriteMBs);
                row.ReadSub = Loc.F("TsDiskIops", r.ReadIops.ToString("N0", c), r.ReadLatencyUs.ToString("N0", c));
                row.WriteSub = Loc.F("TsDiskIops", r.WriteIops.ToString("N0", c), r.WriteLatencyUs.ToString("N0", c));
            }
            if (r.Kind == DiskBench.Kind.Seq1MQ8)
            {
                SetTile(0, r.ReadMBs, null, kb + "seqr");
                SetTile(1, r.WriteMBs, null, kb + "seqw");
            }
            else if (r.Kind == DiskBench.Kind.Rnd4KQ1)
            {
                SetTile(2, r.ReadMBs, Loc.F("TsDiskLatency", r.ReadLatencyUs.ToString("N0", c)), kb + "rndr");
                SetTile(3, r.WriteMBs, Loc.F("TsDiskLatency", r.WriteLatencyUs.ToString("N0", c)), kb + "rndw");
            }
        }

        private void SetTile(int i, double mbs, string? sub, string key)
        {
            Tiles[i].Value = TFmt.Speed(mbs);
            if (sub != null) Tiles[i].Sub = sub;
            History.SetDelta(Tiles[i], mbs, key);
        }

        public void Cancel()
        {
            try { _cts?.Cancel(); } catch { }
        }

        public void Relocalize()
        {
            Tiles[0].Title = Loc.T("TsDiskSeqRead");
            Tiles[1].Title = Loc.T("TsDiskSeqWrite");
            Tiles[2].Title = Loc.T("TsDiskRndRead");
            Tiles[3].Title = Loc.T("TsDiskRndWrite");
            foreach (var d in Drives) if (d.Tag is DiskBench.Drive dr) Describe(d, dr);
            if (!IsRunning && SelectedDrive != null) LoadPrevious();
            else for (int i = 0; i < 4; i++) if (Tiles[i].Sub.Length == 0) Tiles[i].Sub = TileSubDefault(i);
        }
    }

    /// <summary>Wiersz szczegółów testu dysku (jak w CrystalDiskMark).</summary>
    public sealed class DiskRowVM : ObservableObject
    {
        private string _read = "—", _write = "—", _readSub = "", _writeSub = "";
        public string Name { get; init; } = "";
        public string Read { get => _read; set => Set(ref _read, value); }
        public string Write { get => _write; set => Set(ref _write, value); }
        public string ReadSub { get => _readSub; set => Set(ref _readSub, value); }
        public string WriteSub { get => _writeSub; set => Set(ref _writeSub, value); }

        public void Clear()
        {
            Read = Write = "—";
            ReadSub = WriteSub = "";
        }
    }
}
