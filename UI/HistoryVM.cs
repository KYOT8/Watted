using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Media;
using Watted.Core;

namespace Watted.UI
{
    /// <summary>Widok historii: dzień (linie) / tydzień / miesiąc (słupki zużycia energii).</summary>
    public sealed class HistoryVM : ObservableObject
    {
        public HistoryChart? Chart { get; set; }

        private string _mode = "day";
        private DateTime _anchor = DateTime.Today;
        private string _periodText = "", _energyText = "", _avgText = "", _maxText = "", _timeText = "", _chartTitle = "";
        private bool _isEmpty;

        /// <summary>"day", "week" albo "month".</summary>
        public string Mode
        {
            get => _mode;
            set
            {
                if (!Set(ref _mode, value)) return;
                Raise(nameof(ShowNav));
                Refresh();
            }
        }

        public string PeriodText { get => _periodText; private set => Set(ref _periodText, value); }
        public string EnergyText { get => _energyText; private set => Set(ref _energyText, value); }
        public string AvgText { get => _avgText; private set => Set(ref _avgText, value); }
        public string MaxText { get => _maxText; private set => Set(ref _maxText, value); }
        public string TimeText { get => _timeText; private set => Set(ref _timeText, value); }
        public string ChartTitle { get => _chartTitle; private set => Set(ref _chartTitle, value); }
        public bool IsEmpty { get => _isEmpty; private set { if (Set(ref _isEmpty, value)) Raise(nameof(HasData)); } }
        public bool HasData => !_isEmpty;

        // Podpisy kafelków zmieniają się w trybie "Bateria"
        private string _cap1 = "", _cap2 = "", _cap3 = "", _cap4 = "";
        public string Cap1 { get => _cap1; private set => Set(ref _cap1, value); }
        public string Cap2 { get => _cap2; private set => Set(ref _cap2, value); }
        public string Cap3 { get => _cap3; private set => Set(ref _cap3, value); }
        public string Cap4 { get => _cap4; private set => Set(ref _cap4, value); }

        /// <summary>Strzałki dzień/tydzień/miesiąc - w trybie baterii pokazujemy całą historię.</summary>
        public bool ShowNav => _mode != "battery";

        /// <summary>Tryb "Bateria" tylko na laptopie, gdy zapisano już kondycję baterii.</summary>
        private bool _hasBatteryLog;
        public bool HasBatteryLog { get => _hasBatteryLog; private set => Set(ref _hasBatteryLog, value); }

        public void Previous() => Move(-1);
        public void Next() => Move(1);
        public void Today() { _anchor = DateTime.Today; Refresh(); }

        private void Move(int dir)
        {
            _anchor = _mode switch
            {
                "week" => _anchor.AddDays(7 * dir),
                "month" => _anchor.AddMonths(dir),
                _ => _anchor.AddDays(dir),
            };
            if (_anchor > DateTime.Today) _anchor = DateTime.Today;
            Refresh();
        }

        /// <summary>Zakres dni aktualnego widoku (do eksportu).</summary>
        public (DateTime From, DateTime To) Range()
        {
            switch (_mode)
            {
                case "week":
                    int diff = ((int)_anchor.DayOfWeek + 6) % 7; // poniedziałek = początek tygodnia
                    var start = _anchor.Date.AddDays(-diff);
                    return (start, start.AddDays(6));
                case "month":
                    var m = new DateTime(_anchor.Year, _anchor.Month, 1);
                    return (m, m.AddMonths(1).AddDays(-1));
                default:
                    return (_anchor.Date, _anchor.Date);
            }
        }

        public void Refresh()
        {
            try
            {
                var c = Loc.Culture;
                var batteryLog = HistoryRecorder.LoadBattery();
                HasBatteryLog = batteryLog.Count > 0;

                if (_mode == "battery")
                {
                    RefreshBattery(batteryLog, c);
                    return;
                }

                Cap1 = Loc.T("HistEnergy");
                Cap2 = Loc.T("HistAvg");
                Cap3 = Loc.T("HistMax");
                Cap4 = Loc.T("HistTime");

                var (from, to) = Range();
                var summaries = new List<HistorySummary>();

                if (_mode == "day")
                {
                    PeriodText = from.ToString("d MMMM yyyy", c);
                    ChartTitle = Loc.T("HistChartDay");
                    var rows = HistoryRecorder.LoadDay(from);
                    summaries.Add(HistoryRecorder.Summarize(from, rows));

                    var total = new HistoryChart.Line { Name = Loc.T("ChartTotal"), Color = ThemeManager.TotalColor, Dashed = true };
                    var cpu = new HistoryChart.Line { Name = "CPU", Color = Color.FromRgb(0xFF, 0xB5, 0x47) };
                    var gpu = new HistoryChart.Line { Name = "GPU", Color = Color.FromRgb(0x4C, 0xC2, 0xFF) };
                    foreach (var r in rows)
                    {
                        int i = r.Time.Hour * 60 + r.Time.Minute;
                        total.Minutes[i] = r.Total;
                        cpu.Minutes[i] = r.Cpu;
                        gpu.Minutes[i] = r.Gpu;
                    }
                    var lines = new List<HistoryChart.Line> { cpu };
                    if (rows.Any(r => r.Gpu.HasValue)) lines.Add(gpu);
                    lines.Add(total);
                    Chart?.ShowDay(lines);
                }
                else
                {
                    PeriodText = _mode == "week"
                        ? $"{from.ToString("d MMM", c)} – {to.ToString("d MMM yyyy", c)}"
                        : Capitalize(from.ToString("MMMM yyyy", c), c);
                    ChartTitle = Loc.T("HistChartDays");

                    var bars = new List<HistoryChart.Bar>();
                    for (var d = from; d <= to; d = d.AddDays(1))
                    {
                        var s = d <= DateTime.Today ? HistoryRecorder.Summarize(d, HistoryRecorder.LoadDay(d)) : new HistorySummary { Day = d };
                        summaries.Add(s);
                        bars.Add(new HistoryChart.Bar
                        {
                            Label = _mode == "week" ? c.DateTimeFormat.AbbreviatedDayNames[(int)d.DayOfWeek] : d.Day.ToString(c),
                            Value = s.EnergyWh / 1000.0,
                        });
                    }
                    Chart?.ShowBars(bars, "kWh");
                }

                double energyWh = summaries.Sum(s => s.EnergyWh);
                int minutes = summaries.Sum(s => s.Minutes);
                var maxes = summaries.Where(s => s.MaxW.HasValue).Select(s => s.MaxW!.Value).ToList();

                IsEmpty = minutes == 0;
                EnergyText = energyWh >= 1000
                    ? (energyWh / 1000).ToString("0.00", c) + " kWh"
                    : energyWh.ToString("0", c) + " Wh";
                AvgText = minutes > 0 ? (energyWh * 60 / minutes).ToString("0.0", c) + " W" : "—";
                MaxText = maxes.Count > 0 ? maxes.Max().ToString("0.0", c) + " W" : "—";
                TimeText = minutes >= 60 ? $"{minutes / 60} h {minutes % 60:00} min" : $"{minutes} min";
            }
            catch (Exception ex) { Log.Write("History refresh", ex); }
        }

        private void RefreshBattery(List<BatteryDay> log, System.Globalization.CultureInfo c)
        {
            Cap1 = Loc.T("HistBatHealth");
            Cap2 = Loc.T("HistBatChange");
            Cap3 = Loc.T("HistBatFull");
            Cap4 = Loc.T("HistBatCycles");
            ChartTitle = Loc.T("HistBatChart");

            var rows = log.Where(r => r.Health.HasValue).OrderBy(r => r.Day).ToList();
            IsEmpty = rows.Count == 0;
            if (rows.Count == 0)
            {
                PeriodText = "";
                EnergyText = AvgText = MaxText = TimeText = "—";
                Chart?.ShowTrend(new List<HistoryChart.Bar>(), "%");
                return;
            }

            var first = rows[0];
            var last = rows[^1];
            PeriodText = Loc.F("HistBatSince", first.Day.ToString("d MMMM yyyy", c));
            EnergyText = last.Health!.Value.ToString("0.0", c) + " %";
            double diff = last.Health.Value - first.Health!.Value;
            AvgText = (diff >= 0 ? "+" : "−") + Math.Abs(diff).ToString("0.0", c) + " pp";
            MaxText = last.FullWh.HasValue ? last.FullWh.Value.ToString("0.0", c) + " Wh" : "—";
            TimeText = last.Cycles is > 0 ? last.Cycles.Value.ToString(c) : Loc.T("NotAvailable");

            var points = rows.Select(r => new HistoryChart.Bar { Label = r.Day.ToString("d.MM", c), Value = r.Health!.Value }).ToList();
            Chart?.ShowTrend(points, "%");
        }

        private static string Capitalize(string s, System.Globalization.CultureInfo c) =>
            string.IsNullOrEmpty(s) ? s : char.ToUpper(s[0], c) + s[1..];
    }
}
