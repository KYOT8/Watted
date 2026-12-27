using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Media;
using Watted.Core;
using Watted.UI;

namespace Watted.Module.Tests.Hardware
{
    /// <summary>
    /// Test baterii laptopa: pomiar rzeczywistego czasu pracy przy obecnym użyciu (średni pobór
    /// z baterii i szacunek dla pełnego naładowania) oraz raport baterii Windows (powercfg).
    /// Zdrowie i cykle baterii są na stronie Start - tu ich nie powtarzamy.
    /// </summary>
    public sealed class BatteryTestVM : ObservableObject
    {
        private readonly TestsVM _owner;
        private DateTime _start;
        private double? _startPct, _startWh;
        private readonly List<double> _watts = new();
        private BatteryReading? _last;

        public BatteryTestVM(TestsVM owner)
        {
            _owner = owner;
            StartCommand = new RelayCommand(Start, () => HasBattery && !IsRunning && _owner.NoneRunning);
            StopCommand = new RelayCommand(() => Stop(finished: true), () => IsRunning);
            ReportCommand = new RelayCommand(OpenWindowsReport, () => !_reportBusy);
            Avg = new TileVM("bat.avg", "IcoBolt");
            Full = new TileVM("bat.full", "IcoClock");
            Used = new TileVM("bat.used", "IcoTrend");
            Elapsed = new TileVM("bat.time", "IcoGauge");
            Tiles = new[] { Avg, Full, Used, Elapsed };
            Relocalize();
        }

        public RelayCommand StartCommand { get; }
        public RelayCommand StopCommand { get; }
        public RelayCommand ReportCommand { get; }
        public TileVM Avg { get; }
        public TileVM Full { get; }
        public TileVM Used { get; }
        public TileVM Elapsed { get; }
        public IReadOnlyList<TileVM> Tiles { get; }
        public LiveChart? Chart { get; set; }

        private bool _hasBattery, _running, _hasResult, _reportBusy;
        private string _status = "";
        public bool HasBattery { get => _hasBattery; private set { if (Set(ref _hasBattery, value)) { Raise(nameof(NoBattery)); StartCommand.Refresh(); } } }
        public bool NoBattery => !_hasBattery;
        public bool IsRunning
        {
            get => _running;
            private set
            {
                if (!Set(ref _running, value)) return;
                Raise(nameof(NoRun));
                StartCommand.Refresh();
                StopCommand.Refresh();
                _owner.RunningChanged();
            }
        }
        public bool NoRun => !_running;
        public bool HasResult { get => _hasResult; private set => Set(ref _hasResult, value); }
        public string Status { get => _status; private set { if (Set(ref _status, value)) Raise(nameof(HasStatus)); } }
        public bool HasStatus => _status.Length > 0;

        public void RefreshCommands() => StartCommand.Refresh();

        public void OnSnapshot(Snapshot snap)
        {
            if (snap.Initializing) return;
            _last = snap.Battery;
            HasBattery = snap.Battery is { ChargePercent: not null };
            if (!IsRunning || snap.Battery is not { } b) return;

            if (b.OnAcPower)
            {
                // zasilacz podłączony w trakcie - pomiar przestaje mieć sens
                Stop(finished: false);
                Status = Loc.T("BtStoppedAc");
                return;
            }
            double secs = (DateTime.Now - _start).TotalSeconds;
            if (b.DischargeW is { } w and > 0)
            {
                _watts.Add(w);
                Chart?.Push(secs, w);
            }
            Show(b, secs);
        }

        private void Start()
        {
            if (_last is not { } b) return;
            if (b.OnAcPower)
            {
                Status = Loc.T("BtUnplug");
                return;
            }
            _start = DateTime.Now;
            _startPct = b.ChargePercent;
            _startWh = b.RemainingWh;
            _watts.Clear();
            if (Chart != null)
            {
                Chart.Unit = "W";
                Chart.Format = "0.0";
                Chart.MinTop = 10;
                Chart.Limit = null;
                Chart.Capacity = 3600;
                Chart.Reset((Loc.T("BtSeries"), Color.FromRgb(0x22, 0xC5, 0x5E)));
            }
            foreach (var t in Tiles) { t.Clear(); t.Value = "…"; }
            HasResult = true;
            Status = Loc.T("BtRunning");
            IsRunning = true;
            _owner.AddEvent(Loc.T("EvBatteryStart"));
        }

        public void Stop(bool finished)
        {
            if (!IsRunning) return;
            IsRunning = false;
            if (finished)
            {
                Status = EnoughData(_watts.Count, _startPct, _last?.ChargePercent) ? Loc.T("BtDone") : Loc.T("BtTooShort");
                _owner.AddEvent(Loc.F("EvBatteryDone", Avg.Value, Full.Value));
            }
        }

        private void Show(BatteryReading b, double secs)
        {
            Elapsed.Value = TFmt.Duration(TimeSpan.FromSeconds(secs));
            Elapsed.Sub = Loc.T("BtElapsedSub");
            var est = Estimate(_watts, secs, b, _startPct);
            if (est.AvgW is { } avg)
            {
                // średnia ze wszystkich pomiarów - tak liczy się realny czas pracy (skoki też zużywają baterię)
                Avg.Value = avg.ToString(avg < 10 ? "0.0" : "0", Loc.Culture) + " W";
                Avg.Sub = Loc.F("BtAvgSub", _watts.Min().ToString("0.0", Loc.Culture), _watts.Max().ToString("0.0", Loc.Culture));
            }
            else if (est.FullHours != null)
            {
                // laptop nie podaje mocy rozładowania - czas liczony z ubytku procentów
                Avg.Value = "—";
                Avg.Sub = Loc.T("BtNoRate");
            }
            if (est.FullHours is { } h)
            {
                Full.Value = TFmt.Duration(TimeSpan.FromHours(h));
                Full.Sub = est.LeftHours is { } left ? Loc.F("BtFullSub", TFmt.Duration(TimeSpan.FromHours(left))) : Loc.T("BtFullSubPlain");
                Full.State = h >= 6 ? "ok" : h >= 3 ? "" : "warn";
            }
            if (_startPct is { } s0 && b.ChargePercent is { } s1)
            {
                double used = Math.Max(0, s0 - s1);
                Used.Value = used.ToString("0", Loc.Culture) + " %";
                Used.Sub = _startWh is { } w0 && b.RemainingWh is { } w1 && w0 > w1
                    ? Loc.F("BtUsedSub", (w0 - w1).ToString("0.0", Loc.Culture))
                    : "";
            }
        }

        /// <summary>
        /// Szacowany czas pracy na pełnej baterii i na tym, co zostało. Z poboru (W), gdy laptop go podaje;
        /// bez niego - z tempa ubywania procentów (potrzebny ubytek co najmniej 1 %).
        /// </summary>
        internal static (double? AvgW, double? FullHours, double? LeftHours) Estimate(IReadOnlyList<double> watts, double secs, BatteryReading b, double? startPct)
        {
            double? avg = watts.Count > 0 ? watts.Average() : null;
            double? full = null, left = null;
            if (avg is { } a && a > 0)
            {
                if (b.FullChargeWh is { } cap && cap > 0) full = cap / a;
                if (b.RemainingWh is { } rem && rem > 0) left = rem / a;
            }
            if (full == null && startPct is { } p0 && b.ChargePercent is { } p1 && p0 - p1 >= 1 && secs > 0)
            {
                double hoursPerPercent = secs / 3600 / (p0 - p1);
                full = hoursPerPercent * 100;
                left ??= hoursPerPercent * p1;
            }
            if (full is not (> 0 and < 100)) full = null;
            if (left is not (>= 0 and < 100)) left = null;
            return (avg, full, left);
        }

        /// <summary>Wynik ma sens: dość pomiarów poboru albo wyraźny ubytek procentów.</summary>
        internal static bool EnoughData(int samples, double? startPct, double? nowPct) =>
            samples >= 30 || (startPct is { } a && nowPct is { } b && a - b >= 2);

        /// <summary>Raport baterii Windows (historia pojemności i użycia) - powercfg, otwierany w przeglądarce.</summary>
        private async void OpenWindowsReport()
        {
            _reportBusy = true;
            ReportCommand.Refresh();
            Status = Loc.T("BtReportBusy");
            try
            {
                string path = Path.Combine(Path.GetTempPath(), "Watted-battery-report.html");
                int code = await Task.Run(() =>
                {
                    using var p = Process.Start(new ProcessStartInfo("powercfg.exe", $"/batteryreport /output \"{path}\"")
                    {
                        CreateNoWindow = true,
                        UseShellExecute = false,
                    });
                    if (p == null) return -1;
                    p.WaitForExit(30000);
                    return p.HasExited ? p.ExitCode : -1;
                });
                if (code != 0 || !File.Exists(path)) throw new InvalidOperationException("powercfg " + code);
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
                Status = "";
            }
            catch (Exception ex)
            {
                Log.Write("Battery report", ex);
                Status = Loc.T("BtReportError");
            }
            finally
            {
                _reportBusy = false;
                ReportCommand.Refresh();
            }
        }

        public void Relocalize()
        {
            Avg.Title = Loc.T("BtTileAvg");
            Full.Title = Loc.T("BtTileFull");
            Used.Title = Loc.T("BtTileUsed");
            Elapsed.Title = Loc.T("BtTileTime");
            Chart?.Rename(0, Loc.T("BtSeries"));
        }
    }
}
