using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Watted.Core;
using Watted.UI;

namespace Watted.Module.Tools
{
    /// <summary>Program z nowszą wersją na liście winget.</summary>
    public readonly record struct UpgradeRow(string Name, string Id, string Version, string Available)
    {
        /// <summary>winget obcina długie kolumny ("Vendor.LongNam…").</summary>
        public bool IsCut => Id.EndsWith('…');
        public string CleanId => Id.TrimEnd('…');
    }

    /// <summary>
    /// winget nie ma wydruku dla programów, więc czytamy tabelę po położeniu kolumn - bez zgadywania nazw nagłówków,
    /// które zależą od języka Windows.
    /// </summary>
    public static class WingetTable
    {
        public static List<UpgradeRow> Parse(string output)
        {
            // pasek postępu nadpisuje wiersz znakiem CR - liczy się to, co zostało na końcu
            var lines = (output ?? "").Split('\n').Select(l =>
            {
                l = l.TrimEnd('\r');
                int cr = l.LastIndexOf('\r');
                return cr >= 0 ? l[(cr + 1)..] : l;
            }).ToList();
            var rows = new List<UpgradeRow>();
            for (int i = 1; i < lines.Count; i++)
            {
                string sep = lines[i].Trim();
                if (sep.Length < 20 || sep.Any(c => c != '-')) continue;
                var cols = Columns(lines[i - 1]);
                if (cols.Count < 4) continue;
                for (int k = i + 1; k < lines.Count; k++)
                {
                    if (Row(lines[k], cols) is not { } r) break;   // koniec tabeli: podsumowanie albo pusty wiersz
                    if (rows.All(x => x.Id != r.Id)) rows.Add(r);
                }
            }
            return rows;
        }

        /// <summary>Początki kolumn: każde słowo nagłówka to jedna kolumna.</summary>
        private static List<int> Columns(string header)
        {
            var list = new List<int>();
            for (int i = 0; i < header.Length; i++)
                if (header[i] != ' ' && (i == 0 || header[i - 1] == ' ')) list.Add(i);
            return list;
        }

        private static UpgradeRow? Row(string line, List<int> c)
        {
            if (line.Length <= c[3]) return null;
            for (int i = 1; i < 4; i++) if (line[c[i] - 1] != ' ') return null;
            string Cell(int i) => (i + 1 < c.Count && line.Length > c[i + 1] ? line[c[i]..c[i + 1]] : line[c[i]..]).Trim();
            var r = new UpgradeRow(Cell(0), Cell(1), Cell(2), Cell(3));
            if (r.Name.Length == 0 || r.Id.Length < 2 || r.Id.Contains(' ') || !r.Available.Any(char.IsDigit)) return null;
            return r;
        }
    }

    public sealed class UpdateItemVM : ObservableObject
    {
        private readonly UpdatesVM _owner;
        private bool _on = true, _busy, _done;
        private string _status = "";
        public UpdateItemVM(UpdatesVM owner, UpgradeRow row) { _owner = owner; Row = row; }
        internal UpgradeRow Row { get; }
        public string Title => Row.Name.TrimEnd('…', ' ');
        public string Sub => Row.Version + "  →  " + Row.Available;
        public bool IsOn { get => _on; set { if (Set(ref _on, value)) _owner.SelectionChanged(); } }
        public bool IsBusy { get => _busy; internal set => Set(ref _busy, value); }
        public bool IsDone { get => _done; internal set { if (Set(ref _done, value)) Raise(nameof(IsPending)); } }
        public bool IsPending => !_done;
        public string Status { get => _status; internal set { if (Set(ref _status, value)) Raise(nameof(HasStatus)); } }
        public bool HasStatus => _status.Length > 0;
    }

    /// <summary>
    /// Aktualizacje programów przez winget (menedżer pakietów Windows). Sprawdzanie tylko na życzenie, instalowane jest
    /// wyłącznie to, co zaznaczone, po kolei.
    /// </summary>
    public sealed class UpdatesVM : ObservableObject
    {
        private readonly ToolsVM _owner;
        private CancellationTokenSource? _cts;
        private bool _busy, _checked, _installing;
        private string _status = "";

        public UpdatesVM(ToolsVM owner)
        {
            _owner = owner;
            CheckCommand = new RelayCommand(() => _ = Check(), () => !IsBusy);
            InstallCommand = new RelayCommand(() => _ = Install(), () => !IsBusy && Items.Any(i => i.IsOn && !i.IsDone));
            CancelCommand = new RelayCommand(Cancel);
            SelectAllCommand = new RelayCommand(() =>
            {
                bool on = Items.Any(i => !i.IsOn && !i.IsDone);
                foreach (var i in Items) i.IsOn = on;
            });
        }

        public ObservableCollection<UpdateItemVM> Items { get; } = new();
        public RelayCommand CheckCommand { get; }
        public RelayCommand InstallCommand { get; }
        public RelayCommand CancelCommand { get; }
        public RelayCommand SelectAllCommand { get; }

        public bool IsBusy
        {
            get => _busy;
            private set
            {
                if (!Set(ref _busy, value)) return;
                Raise(nameof(IsIdle)); Raise(nameof(HideCard)); Raise(nameof(ShowInstall)); Raise(nameof(ShowCheck));
                CheckCommand.Refresh();
                InstallCommand.Refresh();
                _owner.RunningChanged();
                RaiseHead();
            }
        }
        public bool IsIdle => !_busy;
        public bool HasItems => Items.Count > 0;
        /// <summary>Nic do pokazania pod nagłówkiem - bez pustej karty.</summary>
        public bool HideCard => !_busy && Items.Count == 0;
        public bool ShowInstall => !_busy && Items.Any(i => !i.IsDone);
        public bool ShowCheck => !_busy && !ShowInstall;
        public string InstallText => Loc.F("UdInstall", Items.Count(i => i.IsOn && !i.IsDone));

        public string HeadText
        {
            get
            {
                if (_status.Length > 0) return _status;
                if (!_checked) return Loc.T("UdHeadIdle");
                int left = Items.Count(i => !i.IsDone);
                return left == 0 ? Loc.T("UdNone") : Loc.F("UdHead", left);
            }
        }

        private void RaiseHead() { Raise(nameof(HeadText)); Raise(nameof(HasItems)); Raise(nameof(HideCard)); Raise(nameof(ShowInstall)); Raise(nameof(ShowCheck)); SelectionChanged(); }
        internal void SelectionChanged() { Raise(nameof(InstallText)); InstallCommand.Refresh(); }
        private void Say(string text) { _status = text; Raise(nameof(HeadText)); }
        public void Cancel() => _cts?.Cancel();
        internal void Relocalize() => RaiseHead();

        private static string? Winget()
        {
            string alias = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\WindowsApps\winget.exe");
            // alias to punkt ponownej analizy o rozmiarze 0 - File.Exists bywa dla niego fałszywe, więc sprawdzamy atrybuty
            try { _ = File.GetAttributes(alias); return alias; }
            catch { }
            foreach (var p in ShellInfo.Packages().Where(p => p.Family.StartsWith("Microsoft.DesktopAppInstaller_", StringComparison.OrdinalIgnoreCase)))
            {
                string f = Path.Combine(p.Folder, "winget.exe");
                if (File.Exists(f)) return f;
            }
            return null;
        }

        public async Task Check()
        {
            if (IsBusy) return;
            string? exe = Winget();
            if (exe == null) { Say(Loc.T("UdNoWinget")); return; }
            var cts = _cts = new CancellationTokenSource();
            Items.Clear();
            Say(Loc.T("UdChecking"));
            IsBusy = true;
            string done = "";
            try
            {
                var (code, output) = await Run(exe, "upgrade --source winget --accept-source-agreements --disable-interactivity", 180, cts.Token);
                var rows = WingetTable.Parse(output);
                foreach (var r in rows.OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase)) Items.Add(new UpdateItemVM(this, r));
                // 0x8A15002B: "nie ma nic do aktualizacji"
                if (rows.Count == 0 && code != 0 && code != unchecked((int)0x8A15002B))
                {
                    Log.Write($"winget upgrade: 0x{code:X8} {output.Trim()}");
                    done = Loc.F("UdFailed", "0x" + code.ToString("X8"));
                }
                _checked = true;
            }
            catch (OperationCanceledException) { done = Loc.T("ClCancelled"); }
            catch (Exception ex) { Log.Write("winget check", ex); done = Loc.F("ApError", ex.Message); }
            finally { _status = done; IsBusy = false; RaiseHead(); }
        }

        private async Task Install()
        {
            var chosen = Items.Where(i => i.IsOn && !i.IsDone).ToList();
            string? exe = Winget();
            if (chosen.Count == 0 || exe == null || IsBusy) return;
            var cts = _cts = new CancellationTokenSource();
            _installing = true;
            IsBusy = true;
            int ok = 0, n = 0;
            string end = "";
            try
            {
                foreach (var i in chosen)
                {
                    cts.Token.ThrowIfCancellationRequested();
                    Say(Loc.F("UdInstalling", ++n, chosen.Count, i.Title));
                    i.IsBusy = true;
                    i.Status = "";
                    // obcięty identyfikator szukamy jako początek (bez --exact)
                    string id = i.Row.CleanId.Replace("\"", "");
                    string args = $"upgrade --id \"{id}\"{(i.Row.IsCut ? "" : " --exact")} --source winget --silent --accept-package-agreements --accept-source-agreements --disable-interactivity";
                    var (code, output) = await Run(exe, args, 1800, cts.Token);
                    i.IsBusy = false;
                    // 0x8A150109: zainstalowane, dokończy się po ponownym uruchomieniu komputera
                    bool reboot = code == unchecked((int)0x8A150109);
                    if (reboot) i.Status = Loc.T("UdErrReboot");
                    if (code == 0 || reboot) { ok++; i.IsDone = true; _owner.AddEvent(Loc.F("EvUpdated", i.Title, i.Row.Available)); }
                    else
                    {
                        Log.Write($"winget {i.Row.Id}: 0x{code:X8} {Tail(output)}");
                        i.Status = Explain(code);
                    }
                    RaiseHead();
                }
                end = ok == chosen.Count ? "" : Loc.F("UdPartly", ok, chosen.Count);
            }
            catch (OperationCanceledException) { end = Loc.T("ClCancelled"); }
            catch (Exception ex) { Log.Write("winget install", ex); end = Loc.F("ApError", ex.Message); }
            finally
            {
                foreach (var i in chosen) i.IsBusy = false;
                _installing = false;
                _status = end;
                IsBusy = false;
                RaiseHead();
            }
        }

        private static string Explain(int code) => unchecked((uint)code) switch
        {
            0x8A150056 => Loc.T("UdErrAdmin"),       // instalator nie działa z uprawnieniami administratora
            0x8A150101 or 0x8A150102 or 0x8A150103 or 0x8A150111 => Loc.T("UdErrRunning"),
            0x8A15010A => Loc.T("UdErrReboot"),
            0x8A150105 => Loc.T("UdErrDisk"),
            0x8A150107 => Loc.T("UdErrNet"),
            0x8A15010C => Loc.T("UdErrCancelled"),
            0x8A15002B => Loc.T("UdErrNone"),
            _ => Loc.F("UdErrOther", "0x" + code.ToString("X8")),
        };

        private static string Tail(string s) { s = s.Trim(); return s.Length > 400 ? s[^400..] : s; }

        private async Task<(int Code, string Output)> Run(string exe, string args, int seconds, CancellationToken ct)
        {
            var psi = new ProcessStartInfo(exe, args)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
            };
            using var p = Process.Start(psi) ?? throw new InvalidOperationException("winget");
            var o = p.StandardOutput.ReadToEndAsync(CancellationToken.None);
            var e = p.StandardError.ReadToEndAsync(CancellationToken.None);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromSeconds(seconds));
            try { await p.WaitForExitAsync(limit.Token); }
            catch (OperationCanceledException)
            {
                // trwającej instalacji nie przerywamy w połowie - kończy się bieżący program, a następne już nie ruszą
                if (_installing && ct.IsCancellationRequested) { Say(Loc.T("UdStopping")); await p.WaitForExitAsync(CancellationToken.None); }
                else { try { p.Kill(true); } catch { } }
                ct.ThrowIfCancellationRequested();
                throw new TimeoutException("winget");
            }
            string text = await o;
            string err = await e;
            return (p.ExitCode, err.Length > 0 ? text + "\n" + err : text);
        }
    }
}
