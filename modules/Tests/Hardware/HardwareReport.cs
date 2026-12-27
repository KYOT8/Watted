using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Printing;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Watted.Core;
using Watted.UI;

namespace Watted.Module.Tests.Hardware
{
    /// <summary>Sekcja raportu: tytuł i wiersze "nazwa - wartość".</summary>
    internal sealed class ReportSection
    {
        public ReportSection(string title) { Title = title; }
        public string Title { get; }
        public List<(string Label, string Value)> Rows { get; } = new();
        public string? Note { get; set; }

        public void Add(string label, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value)) Rows.Add((label, value.Trim()));
        }
    }

    /// <summary>Wybór sekcji do raportu.</summary>
    public sealed class ReportPartVM : ObservableObject
    {
        public ReportPartVM(string key) { Key = key; }
        public string Key { get; }
        private string _title = "";
        private bool _on = true;
        public string Title { get => _title; set => Set(ref _title, value); }
        public bool IsOn { get => _on; set => Set(ref _on, value); }
    }

    /// <summary>
    /// Raport sprzętu: specyfikacja, odczyty czujników, dyski (SMART), bateria i wyniki testów.
    /// Zapis jako strona HTML (jeden plik), jako PDF (drukarka "Microsoft Print to PDF") albo tekst do schowka.
    /// Raport nie zawiera nazwy użytkownika ani numerów seryjnych.
    /// </summary>
    public sealed class ReportVM : ObservableObject
    {
        private readonly TestsVM _owner;
        private Snapshot? _snap;

        public ReportVM(TestsVM owner)
        {
            _owner = owner;
            Parts = new[] { new ReportPartVM("specs"), new ReportPartVM("sensors"), new ReportPartVM("drives"), new ReportPartVM("battery"), new ReportPartVM("tests") };
            SaveHtml = new RelayCommand(() => Run("html"), () => !IsBusy);
            SavePdf = new RelayCommand(() => Run("pdf"), () => !IsBusy);
            CopyText = new RelayCommand(() => Run("text"), () => !IsBusy);
            Relocalize();
        }

        public IReadOnlyList<ReportPartVM> Parts { get; }
        public RelayCommand SaveHtml { get; }
        public RelayCommand SavePdf { get; }
        public RelayCommand CopyText { get; }

        private bool _busy;
        private string _status = "";
        public bool IsBusy
        {
            get => _busy;
            private set
            {
                if (!Set(ref _busy, value)) return;
                SaveHtml.Refresh();
                SavePdf.Refresh();
                CopyText.Refresh();
            }
        }
        public string Status { get => _status; private set { if (Set(ref _status, value)) Raise(nameof(HasStatus)); } }
        public bool HasStatus => _status.Length > 0;

        public void OnSnapshot(Snapshot snap)
        {
            if (!snap.Initializing) _snap = snap;
        }

        private bool On(string key) => Parts.First(p => p.Key == key).IsOn;

        private async void Run(string kind)
        {
            IsBusy = true;
            Status = Loc.T("RpBuilding");
            try
            {
                List<DriveHealthInfo>? drives = null;
                if (On("drives"))
                {
                    try { drives = await Task.Run(() => DriveHealth.Read()); }
                    catch (Exception ex) { Log.Write("Report drives", ex); }
                }
                var sections = Build(drives);
                string title = Loc.F("RpTitle", _owner.Specs()?.ComputerName is { Length: > 0 } n ? n : Environment.MachineName);
                switch (kind)
                {
                    case "html": SaveAsHtml(title, sections); break;
                    case "pdf": PrintPdf(title, sections); break;
                    default:
                        Clipboard.SetText(AsText(title, sections));
                        Status = Loc.T("RpCopied");
                        break;
                }
                _owner.AddEvent(Loc.T("EvReport"));
            }
            catch (Exception ex)
            {
                Log.Write("Report", ex);
                Status = Loc.F("RpError", ex.Message);
            }
            finally { IsBusy = false; }
        }

        // ------------------------------------------------------------------ zawartość

        private List<ReportSection> Build(List<DriveHealthInfo>? drives)
        {
            var list = new List<ReportSection>();
            var c = Loc.Culture;
            var d = _owner.Specs();

            var head = new ReportSection(Loc.T("RpGeneral"));
            head.Add(Loc.T("RpDate"), DateTime.Now.ToString("f", c));
            head.Add(Loc.T("RpComputer"), d?.ComputerName);
            head.Add(Loc.T("RpKind"), d == null ? null : Loc.T(d.IsLaptop ? "RpLaptop" : "RpDesktop"));
            head.Add("Windows", d == null ? null : $"{d.OsName} {d.OsVersion}".Trim());
            head.Add(Loc.T("RpApp"), "Watted " + UpdateChecker.Current.ToString(3));
            list.Add(head);

            if (On("specs") && d != null)
            {
                var cpu = new ReportSection(Loc.T("RpCpu"));
                cpu.Add(Loc.T("RpModel"), d.CpuName);
                if (d.CpuCores > 0) cpu.Add(Loc.T("RpCores"), $"{d.CpuCores} / {d.CpuThreads}");
                if (d.CpuMaxMhz > 0) cpu.Add(Loc.T("RpBaseClock"), (d.CpuMaxMhz / 1000.0).ToString("0.00", c) + " GHz");
                if (d.CpuL3Kb > 0) cpu.Add("L2 / L3", $"{d.CpuL2Kb / 1024.0:0.#} MB / {d.CpuL3Kb / 1024.0:0.#} MB");
                list.Add(cpu);

                var mem = new ReportSection(Loc.T("RpRam"));
                mem.Add(Loc.T("RpTotal"), d.RamTotalText);
                mem.Add(Loc.T("RpType"), string.Join(" ", new[] { d.RamType, d.RamSpeedText }.Where(x => x.Length > 0)));
                if (d.RamSlots > 0) mem.Add(Loc.T("RpSlots"), $"{d.RamModules.Count} / {d.RamSlots}");
                foreach (var m in d.RamModules)
                    mem.Add(m.Slot.Length > 0 ? m.Slot : Loc.T("RpModule"),
                            string.Join(" · ", new[] { SpecFmt.Bytes(m.Size), m.Speed > 0 ? m.Speed + " MT/s" : "", m.Maker, m.Part }.Where(x => x.Length > 0)));
                list.Add(mem);

                var gpu = new ReportSection(Loc.T("RpGpu"));
                foreach (var g in d.Gpus)
                    gpu.Add(g.Name, string.Join(" · ", new[] { g.MemoryText, g.Driver.Length > 0 ? Loc.F("SpDriver", g.Driver) : "" }.Where(x => x.Length > 0)));
                if (gpu.Rows.Count > 0) list.Add(gpu);

                var board = new ReportSection(Loc.T("RpBoard"));
                board.Add(Loc.T("RpBoardModel"), d.Board);
                board.Add("BIOS", d.Bios);
                if (board.Rows.Count > 0) list.Add(board);

                var disp = new ReportSection(Loc.T("RpDisplays"));
                foreach (var s in d.Displays)
                    disp.Add(s.Name.Length > 0 ? s.Name : Loc.T("RpDisplay"),
                             $"{s.Width} × {s.Height}" + (s.Hz > 0 ? $" · {s.Hz} Hz" : "") + (s.ScalePercent > 0 ? $" · {s.ScalePercent} %" : ""));
                if (disp.Rows.Count > 0) list.Add(disp);
            }

            if (On("sensors") && _snap != null)
            {
                var sen = new ReportSection(Loc.T("RpSensors"));
                foreach (var r in _snap.Components)
                {
                    var parts = new List<string>();
                    if (r.Watts is { } w) parts.Add(TFmt.Watts(w));
                    if (r.TemperatureC is { } t) parts.Add(TFmt.Temp(t));
                    if (r.LoadPercent is { } l) parts.Add(TFmt.Percent(l));
                    if (r.ClockMHz is { } mhz) parts.Add(TFmt.Ghz(mhz));
                    sen.Add(r.Name.Length > 0 ? r.Name : r.TypeLabel, string.Join(" · ", parts));
                }
                if (_snap.TotalWatts is { } total) sen.Add(Loc.T("RpTotalPower"), TFmt.Watts(total));
                foreach (var f in _snap.Fans) sen.Add(f.Name, f.Rpm.ToString("N0", c) + " " + Loc.T("BdRpm"));
                foreach (var b in _snap.BoardTemps) sen.Add(b.Name, TFmt.Temp(b.Celsius));
                sen.Note = Loc.T("RpSensorsNote");
                list.Add(sen);
            }

            if (On("drives") && drives is { Count: > 0 })
            {
                var dr = new ReportSection(Loc.T("RpDrives"));
                foreach (var x in drives)
                {
                    var parts = new List<string> { x.Type, x.SizeBytes > 0 ? SpecFmt.DiskSize(x.SizeBytes) : "",
                        Loc.T(x.State switch { DriveState.Good => "DrGood", DriveState.Warning => "DrWarn", DriveState.Bad => "DrBad", _ => "DrUnknown" }) };
                    if (x.TempC is { } t) parts.Add($"{t:0} °C");
                    if (x.LifePercent is { } lf) parts.Add(Loc.F("RpLife", lf));
                    if (x.WrittenTB is { } wt && wt > 0) parts.Add(Loc.F("RpWritten", wt.ToString("0.0", c)));
                    if (x.PowerOnHours is { } h) parts.Add(Loc.F("DrHoursValue", h.ToString("N0", c)));
                    if (x.BadSectors is { } bs) parts.Add(Loc.F("RpBadSectors", bs.ToString("N0", c)));
                    if (x.IsNvme && x.MediaErrors is { } me) parts.Add(Loc.F("RpMediaErrors", me.ToString("N0", c)));
                    dr.Add(x.Name, string.Join(" · ", parts.Where(p => p.Length > 0)));
                    if (x.Problems.Count > 0) dr.Add("   ↳", string.Join(", ", x.Problems.Select(Loc.T)));
                }
                list.Add(dr);
            }

            if (On("battery") && _snap?.Battery is { } bat)
            {
                var b = new ReportSection(Loc.T("RpBattery"));
                b.Add(Loc.T("RpModel"), bat.Name);
                if (bat.DesignWh is { } dw) b.Add(Loc.T("RpDesign"), dw.ToString("0.0", c) + " Wh");
                if (bat.FullChargeWh is { } fw) b.Add(Loc.T("RpFullNow"), fw.ToString("0.0", c) + " Wh");
                if (bat.HealthPercent is { } hp) b.Add(Loc.T("RpHealth"), hp.ToString("0", c) + " %");
                if (bat.CycleCount is { } cc) b.Add(Loc.T("RpCycles"), cc.ToString(c));
                if (bat.ChargePercent is { } cp) b.Add(Loc.T("RpCharge"), cp.ToString("0", c) + " %");
                if (_owner.Battery.HasResult) AddTiles(b, _owner.Battery.Tiles);
                list.Add(b);
            }

            if (On("tests"))
            {
                var t = new ReportSection(Loc.T("RpTests"));
                if (_owner.Stability.HasResult) AddTiles(t, _owner.Stability.Tiles, Loc.T("TsSecStability"));
                if (_owner.Cpu.HasResult) AddTiles(t, _owner.Cpu.Tiles, Loc.T("TsSecCpu"));
                if (_owner.Ram.HasResult) AddTiles(t, _owner.Ram.Tiles, Loc.T("TsSecRam"));
                if (_owner.Gpu.HasResult) AddTiles(t, _owner.Gpu.Tiles, Loc.T("TsSecGpu"));
                if (_owner.Disk.HasResult) AddTiles(t, _owner.Disk.Tiles, Loc.T("TsSecDisk"));
                if (_owner.Monitor.HasResult) AddTiles(t, _owner.Monitor.Tiles, Loc.T("TsSecMonitor"));
                if (t.Rows.Count == 0) t.Note = Loc.T("RpNoTests");
                list.Add(t);
            }
            return list;
        }

        private static void AddTiles(ReportSection s, IEnumerable<TileVM> tiles, string? prefix = null)
        {
            foreach (var tile in tiles)
            {
                if (tile.Value is "—" or "…" or "") continue;
                string label = prefix != null ? $"{prefix} · {tile.Title}" : tile.Title;
                s.Add(label, tile.Sub.Length > 0 ? $"{tile.Value} ({tile.Sub})" : tile.Value);
            }
        }

        // ------------------------------------------------------------------ HTML

        private void SaveAsHtml(string title, List<ReportSection> sections)
        {
            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                FileName = SafeName(title) + ".html",
                Filter = "HTML (*.html)|*.html",
                DefaultExt = ".html",
            };
            if (dlg.ShowDialog() != true) { Status = ""; return; }
            File.WriteAllText(dlg.FileName, AsHtml(title, sections), new UTF8Encoding(false));
            Status = Loc.F("RpSaved", Path.GetFileName(dlg.FileName));
            try { Process.Start(new ProcessStartInfo(dlg.FileName) { UseShellExecute = true }); } catch { }
        }

        private static string SafeName(string s) =>
            string.Concat(s.Select(ch => char.IsLetterOrDigit(ch) || ch is ' ' or '-' or '_' ? ch : '_')).Trim();

        private static string E(string s) => WebUtility.HtmlEncode(s);

        internal static string AsHtml(string title, List<ReportSection> sections)
        {
            var sb = new StringBuilder();
            sb.Append("<!DOCTYPE html><html lang=\"").Append(Loc.Culture.TwoLetterISOLanguageName).Append("\"><head><meta charset=\"utf-8\">");
            sb.Append("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\"><title>").Append(E(title)).Append("</title><style>");
            sb.Append(":root{color-scheme:light dark;--bg:#f6f7f9;--card:#fff;--text:#14161a;--muted:#6b7280;--line:#e6e8ec;--accent:#d97706}");
            sb.Append("@media (prefers-color-scheme:dark){:root{--bg:#0e1014;--card:#171a20;--text:#e8eaee;--muted:#9aa0ac;--line:#262a33;--accent:#f59e0b}}");
            sb.Append("*{box-sizing:border-box}body{margin:0;background:var(--bg);color:var(--text);font:15px/1.5 'Segoe UI Variable Text','Segoe UI',system-ui,sans-serif}");
            sb.Append("main{max-width:900px;margin:0 auto;padding:40px 24px 60px}h1{font-size:28px;margin:0 0 4px;font-weight:650}");
            sb.Append(".sub{color:var(--muted);margin:0 0 28px}section{background:var(--card);border:1px solid var(--line);border-radius:14px;padding:18px 22px;margin:0 0 16px;break-inside:avoid}");
            sb.Append("h2{font-size:13px;letter-spacing:.06em;text-transform:uppercase;color:var(--accent);margin:0 0 10px}");
            sb.Append("table{width:100%;border-collapse:collapse}td{padding:7px 0;border-top:1px solid var(--line);vertical-align:top}tr:first-child td{border-top:0}");
            sb.Append("td:first-child{color:var(--muted);width:38%;padding-right:16px}td:last-child{font-variant-numeric:tabular-nums}");
            sb.Append(".note{color:var(--muted);font-size:13px;margin:10px 0 0}footer{color:var(--muted);font-size:12px;text-align:center;margin-top:28px}");
            sb.Append("@media print{body{background:#fff;color:#000}section{border-color:#ccc}}</style></head><body><main>");
            sb.Append("<h1>").Append(E(title)).Append("</h1><p class=\"sub\">").Append(E(Loc.T("RpSubtitle"))).Append("</p>");
            foreach (var s in sections)
            {
                sb.Append("<section><h2>").Append(E(s.Title)).Append("</h2>");
                if (s.Rows.Count > 0)
                {
                    sb.Append("<table>");
                    foreach (var (l, v) in s.Rows) sb.Append("<tr><td>").Append(E(l)).Append("</td><td>").Append(E(v)).Append("</td></tr>");
                    sb.Append("</table>");
                }
                if (s.Note != null) sb.Append("<p class=\"note\">").Append(E(s.Note)).Append("</p>");
                sb.Append("</section>");
            }
            sb.Append("<footer>").Append(E(Loc.T("RpFooter"))).Append("</footer></main></body></html>");
            return sb.ToString();
        }

        // ------------------------------------------------------------------ tekst

        internal static string AsText(string title, List<ReportSection> sections)
        {
            var sb = new StringBuilder();
            sb.AppendLine(title);
            sb.AppendLine(new string('=', Math.Min(60, title.Length)));
            foreach (var s in sections)
            {
                sb.AppendLine();
                sb.AppendLine(s.Title.ToUpper(Loc.Culture));
                foreach (var (l, v) in s.Rows) sb.Append("  ").Append(l).Append(": ").AppendLine(v);
                if (s.Note != null) sb.Append("  (").Append(s.Note).AppendLine(")");
            }
            sb.AppendLine();
            sb.AppendLine(Loc.T("RpFooter"));
            return sb.ToString();
        }

        // ------------------------------------------------------------------ PDF (drukarka Windows "Microsoft Print to PDF")

        private void PrintPdf(string title, List<ReportSection> sections)
        {
            PrintQueue? queue = null;
            try
            {
                using var server = new LocalPrintServer();
                queue = server.GetPrintQueues().FirstOrDefault(q => q.Name.Contains("PDF", StringComparison.OrdinalIgnoreCase) &&
                                                                     q.Name.Contains("Microsoft", StringComparison.OrdinalIgnoreCase));
            }
            catch (Exception ex) { Log.Write("Report PDF printer", ex); }

            var dlg = new PrintDialog();
            if (queue != null) dlg.PrintQueue = queue;
            // bez drukarki PDF - zwykłe okno drukowania (można wybrać inną drukarkę PDF)
            if (queue == null && dlg.ShowDialog() != true) { Status = ""; return; }

            var doc = AsFlowDocument(title, sections);
            doc.PageWidth = dlg.PrintableAreaWidth > 0 ? dlg.PrintableAreaWidth : 793;
            doc.PageHeight = dlg.PrintableAreaHeight > 0 ? dlg.PrintableAreaHeight : 1122;
            doc.ColumnWidth = double.PositiveInfinity;
            doc.PagePadding = new Thickness(56);
            // "Microsoft Print to PDF" sam zapyta o nazwę i miejsce pliku
            dlg.PrintDocument(((IDocumentPaginatorSource)doc).DocumentPaginator, title);
            Status = Loc.T(queue != null ? "RpPdfDone" : "RpPrinted");
        }

        private static FlowDocument AsFlowDocument(string title, List<ReportSection> sections)
        {
            var accent = new SolidColorBrush(Color.FromRgb(0xB4, 0x5A, 0x00));
            var muted = new SolidColorBrush(Color.FromRgb(0x5B, 0x61, 0x6E));
            var line = new SolidColorBrush(Color.FromRgb(0xE2, 0xE4, 0xE8));
            var doc = new FlowDocument
            {
                FontFamily = new FontFamily("Segoe UI"),
                FontSize = 11,
                Foreground = Brushes.Black,
                Background = Brushes.White,
            };
            doc.Blocks.Add(new Paragraph(new Run(title)) { FontSize = 22, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 2) });
            doc.Blocks.Add(new Paragraph(new Run(Loc.T("RpSubtitle"))) { Foreground = muted, Margin = new Thickness(0, 0, 0, 14) });
            foreach (var s in sections)
            {
                doc.Blocks.Add(new Paragraph(new Run(s.Title.ToUpper(Loc.Culture)))
                {
                    FontSize = 10, FontWeight = FontWeights.SemiBold, Foreground = accent, Margin = new Thickness(0, 14, 0, 4),
                    KeepWithNext = true,
                });
                if (s.Rows.Count > 0)
                {
                    var table = new Table { CellSpacing = 0 };
                    table.Columns.Add(new TableColumn { Width = new GridLength(0.38, GridUnitType.Star) });
                    table.Columns.Add(new TableColumn { Width = new GridLength(0.62, GridUnitType.Star) });
                    var group = new TableRowGroup();
                    foreach (var (l, v) in s.Rows)
                    {
                        var row = new TableRow();
                        row.Cells.Add(new TableCell(new Paragraph(new Run(l)) { Foreground = muted, Margin = new Thickness(0) })
                            { BorderBrush = line, BorderThickness = new Thickness(0, 0, 0, 0.5), Padding = new Thickness(0, 3, 10, 3) });
                        row.Cells.Add(new TableCell(new Paragraph(new Run(v)) { Margin = new Thickness(0) })
                            { BorderBrush = line, BorderThickness = new Thickness(0, 0, 0, 0.5), Padding = new Thickness(0, 3, 0, 3) });
                        group.Rows.Add(row);
                    }
                    table.RowGroups.Add(group);
                    doc.Blocks.Add(table);
                }
                if (s.Note != null)
                    doc.Blocks.Add(new Paragraph(new Run(s.Note)) { Foreground = muted, FontSize = 9.5, Margin = new Thickness(0, 4, 0, 0) });
            }
            doc.Blocks.Add(new Paragraph(new Run(Loc.T("RpFooter"))) { Foreground = muted, FontSize = 9, Margin = new Thickness(0, 20, 0, 0), TextAlignment = TextAlignment.Center });
            return doc;
        }

        public void Relocalize()
        {
            string[] keys = { "RpPartSpecs", "RpPartSensors", "RpPartDrives", "RpPartBattery", "RpPartTests" };
            for (int i = 0; i < Parts.Count; i++) Parts[i].Title = Loc.T(keys[i]);
        }
    }
}
