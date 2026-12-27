using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Xml;
using Microsoft.Win32;
using Watted.Core;
using Watted.UI;

namespace Watted.Module.Tools
{
    public enum StartupImpact { Unknown, Low, Medium, High }

    /// <summary>Obciążenie zmierzone przez Windows przy ostatnim starcie.</summary>
    public readonly record struct StartupCost(double CpuMs, long DiskBytes)
    {
        /// <summary>Te same progi co w Menedżerze zadań.</summary>
        public StartupImpact Impact =>
            CpuMs > 1000 || DiskBytes > 3L * 1024 * 1024 ? StartupImpact.High :
            CpuMs > 300 || DiskBytes > 300L * 1024 ? StartupImpact.Medium : StartupImpact.Low;
    }

    /// <summary>Logika bez okna i bez zapisu: czytanie pomiarów Windows i wpisu "włączone / wyłączone".</summary>
    public static class StartupLogic
    {
        /// <summary>Wartość StartupApproved: pierwszy bajt nieparzysty = wyłączone; brak wartości = włączone.</summary>
        public static bool IsEnabled(byte[]? approved) => approved == null || approved.Length == 0 || (approved[0] & 1) == 0;

        /// <summary>Taki sam wpis, jaki robi Menedżer zadań (przy wyłączeniu razem z datą).</summary>
        public static byte[] Approved(bool on, DateTime now)
        {
            var b = new byte[12];
            b[0] = (byte)(on ? 2 : 3);
            if (!on) BitConverter.GetBytes(now.ToFileTimeUtc()).CopyTo(b, 4);
            return b;
        }

        /// <summary>
        /// Plik StartupInfo z Windows: procesor (µs) i dysk (bajty) każdego programu w czasie logowania.
        /// Kilka procesów tego samego pliku sumuje się.
        /// </summary>
        public static Dictionary<string, StartupCost> Parse(TextReader reader)
        {
            var map = new Dictionary<string, StartupCost>(StringComparer.OrdinalIgnoreCase);
            using var x = XmlReader.Create(reader, new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, IgnoreWhitespace = true, CheckCharacters = false });
            string name = "";
            double cpu = 0;
            long disk = 0;
            void Flush()
            {
                if (name.Length == 0) return;
                map.TryGetValue(name, out var old);
                map[name] = new StartupCost(old.CpuMs + cpu, old.DiskBytes + disk);
                name = ""; cpu = 0; disk = 0;
            }
            while (!x.EOF)
            {
                if (x.NodeType != XmlNodeType.Element) { x.Read(); continue; }
                switch (x.LocalName)
                {
                    case "Process":
                        Flush();
                        name = (x.GetAttribute("Name") ?? "").Trim().Trim('"');
                        x.Read();
                        break;
                    case "CpuUsage": cpu = Num(x.ReadElementContentAsString()) / 1000.0; break;
                    case "DiskUsage": disk = (long)Num(x.ReadElementContentAsString()); break;
                    default: x.Read(); break;
                }
            }
            Flush();
            return map;

            static double Num(string s) => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0;
        }

        /// <summary>Pomiar dla programu: po pełnej ścieżce, a gdy ścieżka jest inna (skrót, stara wersja) - po nazwie pliku.</summary>
        public static StartupCost? Find(IReadOnlyDictionary<string, StartupCost> map, string exe)
        {
            if (exe.Length == 0) return null;
            if (map.TryGetValue(exe, out var c)) return c;
            string file = Path.GetFileName(exe.Replace('/', '\\').Split('\\')[^1]);
            if (file.Length == 0) return null;
            StartupCost sum = default;
            bool any = false;
            foreach (var (k, v) in map)
            {
                if (!k.Split('\\')[^1].Equals(file, StringComparison.OrdinalIgnoreCase)) continue;
                sum = new StartupCost(sum.CpuMs + v.CpuMs, sum.DiskBytes + v.DiskBytes);
                any = true;
            }
            return any ? sum : null;
        }
    }

    /// <summary>Program uruchamiany razem z Windows.</summary>
    public sealed class StartupItemVM : ObservableObject
    {
        private readonly StartupVM _owner;
        private bool _on;
        private string _status = "";

        internal StartupItemVM(StartupVM owner, bool on) { _owner = owner; _on = on; }

        public string Title { get; init; } = "";
        public string Company { get; init; } = "";
        public string Exe { get; init; } = "";
        public string Command { get; init; } = "";
        public ImageSource? Icon { get; init; }
        public bool HasIcon => Icon != null;
        public bool NoIcon => Icon == null;
        public StartupCost? Cost { get; init; }
        public bool Missing { get; init; }
        internal Action<bool> Write { get; init; } = _ => { };

        public StartupImpact Impact => Cost?.Impact ?? StartupImpact.Unknown;

        public bool IsOn
        {
            get => _on;
            set
            {
                if (_on == value) return;
                try
                {
                    Write(value);
                    Set(ref _on, value);
                    Status = "";
                    _owner.OnToggled(this);
                }
                catch (Exception ex)
                {
                    Log.Write("Startup toggle " + Title, ex);
                    Status = Loc.T("SuFailed");
                    Raise(nameof(IsOn));
                }
            }
        }

        public string Status { get => _status; private set { if (Set(ref _status, value)) Raise(nameof(HasStatus)); } }
        public bool HasStatus => _status.Length > 0;

        /// <summary>"Discord Inc. · 1,8 s procesora, 120 MB z dysku"</summary>
        public string Sub
        {
            get
            {
                var parts = new List<string>();
                if (Company.Length > 0) parts.Add(Company);
                if (Missing) parts.Add(Loc.T("SuMissing"));
                else if (Cost is { } c) parts.Add(Loc.F("SuCost", (c.CpuMs / 1000).ToString("0.0", Loc.Culture), ToolFmt.Size(c.DiskBytes)));
                return string.Join(" · ", parts);
            }
        }

        public string ImpactText => Impact switch
        {
            StartupImpact.High => Loc.T("SuHigh"),
            StartupImpact.Medium => Loc.T("SuMedium"),
            StartupImpact.Low => Loc.T("SuLow"),
            _ => "",
        };
        /// <summary>"high", "medium" albo "low" - kolor podpisu.</summary>
        public string ImpactKey => Impact.ToString().ToLowerInvariant();

        internal void Relocalize() { Raise(nameof(Sub)); Raise(nameof(ImpactText)); }
    }

    /// <summary>
    /// Programy startujące razem z Windows: klucze Run, foldery Autostart i aplikacje ze sklepu. Przełącznik robi dokładnie to,
    /// co Menedżer zadań (StartupApproved) - wpis programu zostaje, Windows go tylko pomija. Nic nie jest usuwane.
    /// </summary>
    public sealed class StartupVM : ObservableObject
    {
        private const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string Run32 = @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run";
        private const string ApprovedRoot = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";
        private const string UwpRoot = @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\SystemAppData";

        private readonly ToolsVM _owner;
        private bool _busy, _loaded;

        public StartupVM(ToolsVM owner)
        {
            _owner = owner;
            RefreshCommand = new RelayCommand(() => _ = Load(), () => !IsBusy);
        }

        public ObservableCollection<StartupItemVM> Items { get; } = new();
        public RelayCommand RefreshCommand { get; }
        public bool IsBusy { get => _busy; private set { if (Set(ref _busy, value)) { RefreshCommand.Refresh(); _owner.RunningChanged(); RaiseHead(); } } }
        public bool HasItems => Items.Count > 0;
        public bool IsEmpty => _loaded && Items.Count == 0;

        /// <summary>"Włączone: 7 z 12 · 3 mocno spowalniają start"</summary>
        public string HeadText
        {
            get
            {
                if (!_loaded) return Loc.T("SuHeadIdle");
                if (Items.Count == 0) return Loc.T("SuNone");
                string t = Loc.F("SuHead", Items.Count(i => i.IsOn), Items.Count);
                int slow = Items.Count(i => i.IsOn && i.Impact == StartupImpact.High);
                return slow > 0 ? t + " · " + Loc.F(slow == 1 ? "SuSlow1" : "SuSlow", slow) : t;
            }
        }

        private void RaiseHead() { Raise(nameof(HeadText)); Raise(nameof(HasItems)); Raise(nameof(IsEmpty)); }

        public void EnsureLoaded() { if (!_loaded && !IsBusy) _ = Load(); }

        public async Task Load()
        {
            if (IsBusy) return;
            IsBusy = true;
            try
            {
                var list = await Task.Run(Collect);
                Items.Clear();
                foreach (var i in list
                    .OrderByDescending(i => i.IsOn).ThenByDescending(i => i.Impact)
                    .ThenByDescending(i => i.Cost?.CpuMs ?? 0).ThenBy(i => i.Title, StringComparer.CurrentCultureIgnoreCase))
                    Items.Add(i);
                _loaded = true;
            }
            catch (Exception ex) { Log.Write("Startup list", ex); }
            finally { IsBusy = false; RaiseHead(); }
        }

        internal void OnToggled(StartupItemVM item)
        {
            RaiseHead();
            _owner.AddEvent(Loc.F(item.IsOn ? "EvStartupOn" : "EvStartupOff", item.Title));
        }

        internal void Relocalize()
        {
            foreach (var i in Items) i.Relocalize();
            RaiseHead();
        }

        // ------------------------------------------------------------------ zbieranie (w tle)

        private List<StartupItemVM> Collect()
        {
            var cost = Costs();
            var list = new List<StartupItemVM>();
            FromRun(list, cost, Registry.CurrentUser, Run, "Run");
            FromRun(list, cost, Registry.LocalMachine, Run, "Run");
            FromRun(list, cost, Registry.LocalMachine, Run32, "Run32");
            FromFolder(list, cost, Environment.GetFolderPath(Environment.SpecialFolder.Startup), Registry.CurrentUser);
            FromFolder(list, cost, Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), Registry.LocalMachine);
            FromPackages(list, cost);
            return list;
        }

        private static Dictionary<string, StartupCost> Costs()
        {
            try
            {
                string dir = Path.Combine(Environment.SystemDirectory, @"WDI\LogFiles\StartupInfo");
                if (!Directory.Exists(dir)) return new();
                string sid = WindowsIdentity.GetCurrent().User?.Value ?? "";
                var file = new DirectoryInfo(dir).GetFiles("*.xml")
                    .Where(f => sid.Length == 0 || f.Name.StartsWith(sid, StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault();
                if (file == null) return new();
                using var r = new StreamReader(file.FullName, detectEncodingFromByteOrderMarks: true);
                return StartupLogic.Parse(r);
            }
            catch (Exception ex) { Log.Write("StartupInfo", ex); return new(); }
        }

        private void FromRun(List<StartupItemVM> list, Dictionary<string, StartupCost> cost, RegistryKey hive, string path, string approved)
        {
            try
            {
                using var k = hive.OpenSubKey(path);
                if (k == null) return;
                foreach (var name in k.GetValueNames())
                {
                    if (name.Length == 0) continue;
                    string cmd = k.GetValue(name, "", RegistryValueOptions.DoNotExpandEnvironmentNames)?.ToString() ?? "";
                    if (cmd.Length == 0) continue;
                    list.Add(Make(cost, name, cmd, Read(hive, approved, name), on => Save(hive, approved, name, on)));
                }
            }
            catch (Exception ex) { Log.Write("Startup " + path, ex); }
        }

        private void FromFolder(List<StartupItemVM> list, Dictionary<string, StartupCost> cost, string dir, RegistryKey hive)
        {
            try
            {
                if (dir.Length == 0 || !Directory.Exists(dir)) return;
                foreach (var f in Directory.GetFiles(dir))
                {
                    string name = Path.GetFileName(f);
                    if (name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                    string target = name.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ? ShortcutTarget(f) : f;
                    if (target.Length == 0) target = f;
                    list.Add(Make(cost, Path.GetFileNameWithoutExtension(f), "\"" + target + "\"",
                        Read(hive, "StartupFolder", name), on => Save(hive, "StartupFolder", name, on)));
                }
            }
            catch (Exception ex) { Log.Write("Startup folder", ex); }
        }

        private StartupItemVM Make(Dictionary<string, StartupCost> cost, string name, string cmd, bool on, Action<bool> write)
        {
            string launcher = ShellInfo.ExeFrom(cmd);
            string exe = ShellInfo.RealTarget(cmd, launcher);
            // Squirrel podaje samą nazwę pliku - opis i ikona z programu startowego
            string file = File.Exists(exe) ? exe : launcher;
            var (title, company) = ShellInfo.Describe(file);
            return new StartupItemVM(this, on)
            {
                Title = title.Length > 0 && title.Length < 60 ? title : Pretty(name),
                Company = company,
                Command = cmd,
                Exe = file,
                Icon = ShellInfo.Icon(file),
                Cost = StartupLogic.Find(cost, exe) ?? StartupLogic.Find(cost, file),
                Missing = Path.IsPathRooted(file) && !File.Exists(file),
                Write = write,
            };
        }

        private static string Pretty(string name) => name.Replace('_', ' ').Trim();

        private void FromPackages(List<StartupItemVM> list, Dictionary<string, StartupCost> cost)
        {
            try
            {
                using var root = Registry.CurrentUser.OpenSubKey(UwpRoot);
                if (root == null) return;
                Dictionary<string, PackageInfo>? packages = null;
                foreach (var family in root.GetSubKeyNames())
                {
                    using var pk = root.OpenSubKey(family);
                    if (pk == null) continue;
                    foreach (var task in pk.GetSubKeyNames())
                    {
                        using var t = pk.OpenSubKey(task);
                        // 0/1 wyłączone, 2 włączone; 3 i 4 to decyzja administratora - bez przełącznika
                        if (t?.GetValue("State") is not int state || state is < 0 or > 2) continue;
                        packages ??= ShellInfo.Packages().GroupBy(p => p.Family, StringComparer.OrdinalIgnoreCase)
                            .ToDictionary(g => g.Key, g => g.Last(), StringComparer.OrdinalIgnoreCase);
                        if (!packages.TryGetValue(family, out var info)) continue;
                        string path = UwpRoot + "\\" + family + "\\" + task;
                        string exe = PackageExe(info.Folder);
                        list.Add(new StartupItemVM(this, state == 2)
                        {
                            Title = ShellInfo.TitleOf(info),
                            Company = Loc.T("SuStore"),
                            Exe = exe,
                            Icon = ShellInfo.Icon(exe),
                            Cost = StartupLogic.Find(cost, exe),
                            Write = on =>
                            {
                                using var w = Registry.CurrentUser.OpenSubKey(path, true) ?? throw new IOException(path);
                                w.SetValue("State", on ? 2 : 1, RegistryValueKind.DWord);
                                if (on) w.SetValue("UserEnabledStartupOnce", 1, RegistryValueKind.DWord);
                            },
                        });
                    }
                }
            }
            catch (Exception ex) { Log.Write("Startup packages", ex); }
        }

        /// <summary>Główny plik aplikacji ze sklepu (z manifestu).</summary>
        private static string PackageExe(string folder)
        {
            try
            {
                string m = Path.Combine(folder, "AppxManifest.xml");
                if (folder.Length == 0 || !File.Exists(m)) return "";
                using var x = XmlReader.Create(m, new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore });
                while (x.Read())
                    if (x.NodeType == XmlNodeType.Element && x.LocalName == "Application" && x.GetAttribute("Executable") is { Length: > 0 } e)
                        return Path.Combine(folder, e.Replace('/', '\\'));
            }
            catch { }
            return "";
        }

        private static bool Read(RegistryKey hive, string kind, string name)
        {
            try
            {
                using var k = hive.OpenSubKey(ApprovedRoot + kind);
                return StartupLogic.IsEnabled(k?.GetValue(name) as byte[]);
            }
            catch { return true; }
        }

        private static void Save(RegistryKey hive, string kind, string name, bool on)
        {
            using var k = hive.CreateSubKey(ApprovedRoot + kind, true);
            k.SetValue(name, StartupLogic.Approved(on, DateTime.UtcNow), RegistryValueKind.Binary);
        }

        private static string ShortcutTarget(string lnk)
        {
            object? shell = null, link = null;
            try
            {
                var type = Type.GetTypeFromProgID("WScript.Shell");
                if (type == null) return "";
                shell = Activator.CreateInstance(type);
                link = type.InvokeMember("CreateShortcut", System.Reflection.BindingFlags.InvokeMethod, null, shell, new object[] { lnk });
                return link?.GetType().InvokeMember("TargetPath", System.Reflection.BindingFlags.GetProperty, null, link, null) as string ?? "";
            }
            catch { return ""; }
            finally
            {
                if (link != null && Marshal.IsComObject(link)) Marshal.FinalReleaseComObject(link);
                if (shell != null && Marshal.IsComObject(shell)) Marshal.FinalReleaseComObject(shell);
            }
        }
    }
}
