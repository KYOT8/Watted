using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Xml;
using Microsoft.Win32;
using Watted.Core;
using Watted.UI;

namespace Watted.Module.Tools
{
    /// <summary>Polecenie z manifestu aplikacji ze sklepu (nowe menu Windows 11).</summary>
    public readonly record struct ManifestVerb(string Clsid, string Id, string ItemType);

    public static class ContextMenuLogic
    {
        /// <summary>Polecenia menu pod prawym przyciskiem z AppxManifest.xml (desktop4/desktop5: FileExplorerContextMenus).</summary>
        public static List<ManifestVerb> ParseManifest(TextReader reader)
        {
            var list = new List<ManifestVerb>();
            using var x = XmlReader.Create(reader, new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, IgnoreComments = true });
            bool inside = false;
            string type = "";
            while (x.Read())
            {
                if (x.LocalName == "FileExplorerContextMenus") { inside = x.NodeType == XmlNodeType.Element && !x.IsEmptyElement; continue; }
                if (!inside || x.NodeType != XmlNodeType.Element) continue;
                if (x.LocalName == "ItemType") type = x.GetAttribute("Type") ?? "";
                else if (x.LocalName == "Verb" && Clsid(x.GetAttribute("Clsid")) is { } id) list.Add(new ManifestVerb(id, x.GetAttribute("Id") ?? "", type));
            }
            return list;
        }

        /// <summary>Identyfikator w postaci {8-4-4-4-12} albo null.</summary>
        public static string? Clsid(string? s) => Guid.TryParse((s ?? "").Trim(), out var g) ? g.ToString("B").ToUpperInvariant() : null;
    }

    /// <summary>Jedna pozycja menu pod prawym przyciskiem (ten sam program w kilku miejscach to jedna pozycja).</summary>
    public sealed class MenuEntryVM : ObservableObject
    {
        private readonly ContextMenuVM _owner;
        private bool _on;
        private string _status = "";

        internal MenuEntryVM(ContextMenuVM owner, bool on) { _owner = owner; _on = on; }

        public string Title { get; init; } = "";
        public string Company { get; init; } = "";
        public ImageSource? Icon { get; init; }
        public bool HasIcon => Icon != null;
        public bool NoIcon => Icon == null;
        public bool IsWindows { get; init; }
        /// <summary>Miejsca: "file", "folder", "background", "drive".</summary>
        internal SortedSet<string> Places { get; } = new();
        internal List<Action<bool>> Writes { get; } = new();

        public string Sub
        {
            get
            {
                string where = string.Join(", ", new[] { "file", "folder", "background", "drive" }.Where(Places.Contains).Select(p => Loc.T("CmPlace_" + p)));
                return Company.Length > 0 && where.Length > 0 ? Company + " · " + where : Company + where;
            }
        }

        public bool IsOn
        {
            get => _on;
            set
            {
                if (_on == value) return;
                try
                {
                    foreach (var w in Writes) w(value);
                    Set(ref _on, value);
                    Status = "";
                    _owner.OnToggled(this);
                }
                catch (Exception ex)
                {
                    Log.Write("Context menu " + Title, ex);
                    Status = Loc.T("SuFailed");
                    Raise(nameof(IsOn));
                }
            }
        }

        public string Status { get => _status; private set { if (Set(ref _status, value)) Raise(nameof(HasStatus)); } }
        public bool HasStatus => _status.Length > 0;
        internal void Relocalize() => Raise(nameof(Sub));
    }

    /// <summary>
    /// Porządek w menu pod prawym przyciskiem: programy dodają tam swoje pozycje, a przełącznik je chowa.
    /// Rozszerzenia (także w nowym menu Windows 11) trafiają na listę "Blocked" tego konta, zwykłe polecenia dostają
    /// znacznik LegacyDisable. Nic nie jest usuwane. Składników, bez których Eksplorator nie działa poprawnie, nie ma na liście.
    /// </summary>
    public sealed class ContextMenuVM : ObservableObject
    {
        private const string BlockedKey = @"Software\Microsoft\Windows\CurrentVersion\Shell Extensions\Blocked";
        private static readonly (string Class, string Place)[] Classes =
        {
            ("*", "file"), ("AllFilesystemObjects", "file"), ("Directory", "folder"), ("Folder", "folder"),
            (@"Directory\Background", "background"), ("DesktopBackground", "background"), ("Drive", "drive"),
        };

        /// <summary>Pozycje samego Windows, które można bezpiecznie schować (reszta systemowych nie jest pokazywana).</summary>
        private static readonly Dictionary<string, string> WindowsKnown = new()
        {
            ["{7AD84985-87B4-4A16-BE58-8B72A5B390F7}"] = "CmCast",
            ["{F81E9010-6EA4-11CE-A7FF-00AA003CA9F6}"] = "CmAccess",
            ["{3DAD6C5D-2167-4CAE-9914-F99E41C12CFA}"] = "CmLibrary",
            ["{596AB062-B4D2-4215-9F74-E9109B0A8153}"] = "CmVersions",
            ["{09A47860-11B0-4DA5-AFA5-26D86198A780}"] = "CmDefender",
            ["{E2BF9676-5F8F-435C-97EB-11607A5BEDF7}"] = "CmShare",
        };

        private readonly ToolsVM _owner;
        private bool _busy, _loaded, _needsExplorer;

        public ContextMenuVM(ToolsVM owner)
        {
            _owner = owner;
            RefreshCommand = new RelayCommand(() => _ = Load(), () => !IsBusy);
            RestartExplorerCommand = new RelayCommand(() =>
            {
                try { WinTweaks.RestartExplorer(); NeedsExplorer = false; }
                catch (Exception ex) { Log.Write("Restart explorer", ex); }
            });
        }

        public ObservableCollection<MenuEntryVM> Programs { get; } = new();
        public ObservableCollection<MenuEntryVM> Builtin { get; } = new();
        public RelayCommand RefreshCommand { get; }
        public RelayCommand RestartExplorerCommand { get; }
        public bool IsBusy { get => _busy; private set { if (Set(ref _busy, value)) { RefreshCommand.Refresh(); _owner.RunningChanged(); RaiseHead(); } } }
        public bool HasPrograms => Programs.Count > 0;
        public bool HasSystem => Builtin.Count > 0;
        public bool NoPrograms => _loaded && Programs.Count == 0;
        /// <summary>Zmiany widać po ponownym uruchomieniu Eksploratora.</summary>
        public bool NeedsExplorer { get => _needsExplorer; private set => Set(ref _needsExplorer, value); }

        public string HeadText
        {
            get
            {
                if (!_loaded) return Loc.T("CmHeadIdle");
                int hidden = Programs.Concat(Builtin).Count(i => !i.IsOn);
                string t = Loc.F("CmHead", Programs.Count);
                return hidden > 0 ? t + " · " + Loc.F("CmHidden", hidden) : t;
            }
        }

        private void RaiseHead()
        {
            Raise(nameof(HeadText)); Raise(nameof(HasPrograms)); Raise(nameof(HasSystem)); Raise(nameof(NoPrograms));
        }

        public void EnsureLoaded() { if (!_loaded && !IsBusy) _ = Load(); }

        internal void OnToggled(MenuEntryVM item)
        {
            NeedsExplorer = true;
            RaiseHead();
            _owner.AddEvent(Loc.F(item.IsOn ? "EvMenuOn" : "EvMenuOff", item.Title));
        }

        internal void Relocalize()
        {
            foreach (var i in Programs.Concat(Builtin)) i.Relocalize();
            RaiseHead();
        }

        public async Task Load()
        {
            if (IsBusy) return;
            IsBusy = true;
            try
            {
                var list = await Task.Run(Collect);
                Programs.Clear();
                Builtin.Clear();
                foreach (var i in list.OrderBy(i => i.Title, StringComparer.CurrentCultureIgnoreCase)) (i.IsWindows ? Builtin : Programs).Add(i);
                _loaded = true;
            }
            catch (Exception ex) { Log.Write("Context menu list", ex); }
            finally { IsBusy = false; RaiseHead(); }
        }

        // ------------------------------------------------------------------ zbieranie (w tle)

        private List<MenuEntryVM> Collect()
        {
            var found = new Dictionary<string, MenuEntryVM>(StringComparer.OrdinalIgnoreCase);
            var blocked = Blocked();
            foreach (var (cls, place) in Classes)
            {
                Handlers(found, blocked, cls, place);
                Verbs(found, cls, place, Registry.CurrentUser);
                Verbs(found, cls, place, Registry.LocalMachine);
            }
            FromPackages(found, blocked);
            return found.Values.ToList();
        }

        private static HashSet<string> Blocked()
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
            {
                try
                {
                    using var k = hive.OpenSubKey(BlockedKey);
                    if (k == null) continue;
                    foreach (var n in k.GetValueNames()) if (ContextMenuLogic.Clsid(n) is { } id) set.Add(id);
                }
                catch { }
            }
            return set;
        }

        /// <summary>Lista "Blocked" jest wspólna dla starego i nowego menu; blokada dotyczy tylko tego konta.</summary>
        private static void Block(string clsid, bool show)
        {
            if (!show)
            {
                using var k = Registry.CurrentUser.CreateSubKey(BlockedKey, true);
                k.SetValue(clsid, "Watted", RegistryValueKind.String);
                return;
            }
            foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
            {
                using var k = hive.OpenSubKey(BlockedKey, true);
                if (k == null) continue;
                foreach (var n in k.GetValueNames())
                    if (ContextMenuLogic.Clsid(n) == clsid) k.DeleteValue(n, false);
            }
        }

        private static bool InWindows(string file) =>
            file.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Windows), StringComparison.OrdinalIgnoreCase);

        private void Handlers(Dictionary<string, MenuEntryVM> found, HashSet<string> blocked, string cls, string place)
        {
            try
            {
                using var root = Registry.ClassesRoot.OpenSubKey(cls + @"\shellex\ContextMenuHandlers");
                if (root == null) return;
                foreach (var name in root.GetSubKeyNames())
                {
                    using var h = root.OpenSubKey(name);
                    string? id = ContextMenuLogic.Clsid(h?.GetValue("") as string) ?? ContextMenuLogic.Clsid(name);
                    if (id == null) continue;
                    if (found.TryGetValue(id, out var old)) { old.Places.Add(place); continue; }

                    string title = "", dll = "", company = "";
                    bool windows = false;
                    if (WindowsKnown.TryGetValue(id, out var key)) { title = Loc.T(key); windows = true; company = "Windows"; }
                    else
                    {
                        using var c = Registry.ClassesRoot.OpenSubKey(@"CLSID\" + id);
                        if (c == null) continue;
                        using var srv = c.OpenSubKey("InprocServer32") ?? c.OpenSubKey("LocalServer32");
                        dll = ShellInfo.ExeFrom(srv?.GetValue("") as string ?? "");
                        // składnik Windows spoza listy: może być potrzebny Eksploratorowi, więc go nie pokazujemy
                        if (dll.Length == 0 || !Path.IsPathRooted(dll) || InWindows(dll)) continue;
                        var (desc, comp) = ShellInfo.Describe(dll);
                        company = comp;
                        title = Friendly(name, ShellInfo.NoAmp(ShellInfo.Resolve(c.GetValue("") as string)), desc, id);
                    }
                    var e = new MenuEntryVM(this, !blocked.Contains(id))
                    {
                        Title = title, Company = company, IsWindows = windows, Icon = dll.Length > 0 ? ShellInfo.Icon(IconFile(dll)) : null,
                    };
                    e.Places.Add(place);
                    e.Writes.Add(on => Block(id, on));
                    found[id] = e;
                }
            }
            catch (Exception ex) { Log.Write("Menu handlers " + cls, ex); }
        }

        /// <summary>Nazwa dla człowieka: opis pliku, chyba że to techniczny opis biblioteki - wtedy nazwa wpisu.</summary>
        private static string Friendly(string key, string clsName, string desc, string id)
        {
            static bool Bad(string s) => s.Length == 0 || s.StartsWith('{') || s.Length > 60;
            if (!Bad(key) && !key.Contains('.') && key.Length >= 3) return key;
            if (!Bad(desc)) return desc;
            if (!Bad(clsName)) return clsName;
            return Bad(key) ? id : key;
        }

        /// <summary>Biblioteka rozszerzenia zwykle nie ma ikony - bierzemy program z tego samego folderu.</summary>
        private static string IconFile(string dll)
        {
            try
            {
                string dir = Path.GetDirectoryName(dll) ?? "";
                string company = ShellInfo.Describe(dll).Company;
                string stem = Path.GetFileNameWithoutExtension(dll);
                var exes = Directory.GetFiles(dir, "*.exe").Take(40).ToList();
                if (exes.Count == 0 && Path.GetDirectoryName(dir) is { } up) exes = Directory.GetFiles(up, "*.exe").Take(40).ToList();
                return exes.Where(e => company.Length == 0 || ShellInfo.Describe(e).Company == company)
                    .Where(e => !Path.GetFileName(e).Contains("unins", StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(e => stem.StartsWith(Path.GetFileNameWithoutExtension(e)[..Math.Min(3, Path.GetFileNameWithoutExtension(e).Length)], StringComparison.OrdinalIgnoreCase))
                    .ThenByDescending(e => new FileInfo(e).Length).FirstOrDefault() ?? "";
            }
            catch { return ""; }
        }

        private void Verbs(Dictionary<string, MenuEntryVM> found, string cls, string place, RegistryKey hive)
        {
            try
            {
                string path = @"Software\Classes\" + cls + @"\shell";
                using var root = hive.OpenSubKey(path);
                if (root == null) return;
                foreach (var verb in root.GetSubKeyNames())
                {
                    using var v = root.OpenSubKey(verb);
                    if (v == null) continue;
                    var values = v.GetValueNames();
                    if (values.Contains("ProgrammaticAccessOnly", StringComparer.OrdinalIgnoreCase)) continue;   // nigdy niewidoczne w menu
                    using var cmd = v.OpenSubKey("command");
                    string line = cmd?.GetValue("") as string ?? "";
                    string exe = ShellInfo.ExeFrom(line);
                    string? handler = ContextMenuLogic.Clsid(cmd?.GetValue("DelegateExecute") as string) ?? ContextMenuLogic.Clsid(v.GetValue("ExplorerCommandHandler") as string);
                    if (exe.Length == 0 || !Path.IsPathRooted(exe))
                    {
                        // polecenia bez własnego programu to zwykle składniki Windows; podmenu programów mają SubCommands i ikonę
                        string icon = (v.GetValue("Icon") as string ?? "").Split(',')[0].Trim('"');
                        if (handler != null || icon.Length == 0 || !Path.IsPathRooted(Environment.ExpandEnvironmentVariables(icon))) continue;
                        exe = Environment.ExpandEnvironmentVariables(icon);
                    }
                    if (InWindows(exe)) continue;
                    var (desc, company) = ShellInfo.Describe(exe);
                    string title = ShellInfo.NoAmp(ShellInfo.Resolve(v.GetValue("MUIVerb") as string));
                    if (title.Length == 0) title = ShellInfo.NoAmp(ShellInfo.Resolve(v.GetValue("") as string));
                    if (title.Length == 0) title = desc.Length > 0 ? desc : verb;
                    bool on = !values.Contains("LegacyDisable", StringComparer.OrdinalIgnoreCase);
                    string full = path + "\\" + verb, id = "verb|" + title + "|" + exe;
                    void Write(bool show)
                    {
                        using var w = hive.OpenSubKey(full, true) ?? throw new IOException(full);
                        if (show) w.DeleteValue("LegacyDisable", false);
                        else w.SetValue("LegacyDisable", "", RegistryValueKind.String);
                    }
                    if (found.TryGetValue(id, out var old)) { old.Places.Add(place); old.Writes.Add(Write); continue; }
                    var e = new MenuEntryVM(this, on) { Title = title, Company = company, Icon = ShellInfo.Icon(exe) };
                    e.Places.Add(place);
                    e.Writes.Add(Write);
                    found[id] = e;
                }
            }
            catch (Exception ex) { Log.Write("Menu verbs " + cls, ex); }
        }

        private void FromPackages(Dictionary<string, MenuEntryVM> found, HashSet<string> blocked)
        {
            foreach (var p in ShellInfo.Packages())
            {
                try
                {
                    string manifest = Path.Combine(p.Folder, "AppxManifest.xml");
                    if (p.Folder.Length == 0 || !File.Exists(manifest)) continue;
                    List<ManifestVerb> verbs;
                    using (var r = new StreamReader(manifest)) verbs = ContextMenuLogic.ParseManifest(r);
                    foreach (var g in verbs.GroupBy(v => v.Clsid))
                    {
                        string place(string type) => type.Equals("Directory", StringComparison.OrdinalIgnoreCase) ? "folder"
                            : type.StartsWith(@"Directory\Background", StringComparison.OrdinalIgnoreCase) ? "background"
                            : type.Equals("Drive", StringComparison.OrdinalIgnoreCase) ? "drive" : "file";
                        if (!found.TryGetValue(g.Key, out var e))
                        {
                            bool ms = p.FullName.StartsWith("Microsoft", StringComparison.OrdinalIgnoreCase) || p.FullName.StartsWith("Clipchamp", StringComparison.OrdinalIgnoreCase);
                            string id = g.Key;
                            string exe = Directory.GetFiles(p.Folder, "*.exe").OrderByDescending(f => new FileInfo(f).Length).FirstOrDefault() ?? "";
                            e = new MenuEntryVM(this, !blocked.Contains(id))
                            {
                                Title = ShellInfo.TitleOf(p), Company = ms ? "Windows" : Loc.T("SuStore"), IsWindows = ms, Icon = ShellInfo.Icon(exe),
                            };
                            e.Writes.Add(on => Block(id, on));
                            found[id] = e;
                        }
                        foreach (var v in g) e.Places.Add(place(v.ItemType));
                    }
                }
                catch (Exception ex) { Log.Write("Menu package " + p.FullName, ex); }
            }
        }
    }
}
