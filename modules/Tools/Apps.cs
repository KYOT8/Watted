using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Watted.Core;
using Watted.UI;

namespace Watted.Module.Tools
{
    /// <summary>Aplikacja ze sklepu zainstalowana razem z Windows (albo przez producenta komputera).</summary>
    public sealed class AppItemVM : ObservableObject
    {
        public AppItemVM(string name, string full, string family, string version, bool recommended)
        {
            Name = name;
            FullName = full;
            Family = family;
            Version = version;
            Recommended = recommended;
            _on = recommended;
        }

        public string Name { get; }
        public string FullName { get; }
        public string Family { get; }
        public string Version { get; }
        public bool Recommended { get; }
        private string _title = "", _desc = "", _status = "";
        private bool _on;
        public string Title { get => _title; set => Set(ref _title, value); }
        public string Description { get => _desc; set => Set(ref _desc, value); }
        public bool IsOn { get => _on; set => Set(ref _on, value); }
        public string Status { get => _status; set { if (Set(ref _status, value)) Raise(nameof(HasStatus)); } }
        public bool HasStatus => _status.Length > 0;
    }

    /// <summary>Aplikacja usunięta w Watted - do ponownej instalacji ze sklepu.</summary>
    public sealed class RemovedAppVM
    {
        public string Name { get; set; } = "";
        public string Title { get; set; } = "";
        public string Family { get; set; } = "";
        public DateTime When { get; set; }
        public string WhenText => When.ToString("d", Loc.Culture);
    }

    /// <summary>
    /// Usuwanie aplikacji preinstalowanych (Wiadomości, Pogoda, gry, aplikacje partnerów...). Pokazujemy tylko
    /// aplikacje dodane do Windows przy instalacji, z wyłączeniem składników potrzebnych systemowi (sklep, kodeki,
    /// biblioteki, narzędzia sterowników). Usunięcie dotyczy tego konta; każdą aplikację można zainstalować
    /// ponownie ze sklepu jednym kliknięciem z listy "Usunięte".
    /// </summary>
    public sealed class AppsVM : ObservableObject
    {
        private readonly ToolsVM _owner;
        private bool _loaded;

        public AppsVM(ToolsVM owner)
        {
            _owner = owner;
            LoadCommand = new RelayCommand(() => _ = Load(), () => !IsBusy);
            RemoveCommand = new RelayCommand(() => _ = RemoveSelected(), () => !IsBusy && Apps.Any(a => a.IsOn));
            SelectRecommended = new RelayCommand(() => { foreach (var a in Apps) a.IsOn = a.Recommended; });
            SelectNone = new RelayCommand(() => { foreach (var a in Apps) a.IsOn = false; });
            LoadRemoved();
        }

        public ObservableCollection<AppItemVM> Apps { get; } = new();
        public ObservableCollection<RemovedAppVM> Removed { get; } = new();
        public RelayCommand LoadCommand { get; }
        public RelayCommand RemoveCommand { get; }
        public RelayCommand SelectRecommended { get; }
        public RelayCommand SelectNone { get; }
        public bool HasApps => Apps.Count > 0;
        public bool HasRemoved => Removed.Count > 0;
        public bool HideCard => !HasApps && !HasRemoved && !IsBusy && !ShowSub;

        private bool _busy, _allUsers;
        private string _status = "";
        public bool IsBusy
        {
            get => _busy;
            private set
            {
                if (!Set(ref _busy, value)) return;
                Raise(nameof(IsIdle));
                LoadCommand.Refresh();
                RemoveCommand.Refresh();
                _owner.RunningChanged();
                RaiseSelected();
            }
        }
        public bool IsIdle => !_busy;
        /// <summary>Usuń też z obrazu systemu (nowe konta nie dostaną aplikacji).</summary>
        public bool AllUsers { get => _allUsers; set => Set(ref _allUsers, value); }
        public string Status { get => _status; private set { if (Set(ref _status, value)) { Raise(nameof(HasStatus)); RaiseSelected(); } } }
        public bool HasStatus => _status.Length > 0;

        public void EnsureLoaded()
        {
            if (!_loaded && !IsBusy) _ = Load();
        }

        // ------------------------------------------------------------------ znane aplikacje

        /// <summary>Nazwa pakietu → klucz tekstu (nazwa po polsku/angielsku) i czy zalecamy usunięcie.</summary>
        private static readonly Dictionary<string, (string Key, bool Recommended)> Known = new(StringComparer.OrdinalIgnoreCase)
        {
            ["Microsoft.BingNews"] = ("ApNews", true),
            ["Microsoft.BingWeather"] = ("ApWeather", true),
            ["Microsoft.BingSearch"] = ("ApBing", true),
            ["Microsoft.MicrosoftSolitaireCollection"] = ("ApSolitaire", true),
            ["Microsoft.GetHelp"] = ("ApGetHelp", true),
            ["Microsoft.Getstarted"] = ("ApTips", true),
            ["Microsoft.WindowsFeedbackHub"] = ("ApFeedback", true),
            ["Microsoft.WindowsMaps"] = ("ApMaps", true),
            ["Microsoft.MixedReality.Portal"] = ("ApMixedReality", true),
            ["Microsoft.People"] = ("ApPeople", true),
            ["Microsoft.SkypeApp"] = ("ApSkype", true),
            ["Microsoft.ZuneVideo"] = ("ApMovies", true),
            ["Clipchamp.Clipchamp"] = ("ApClipchamp", true),
            ["Microsoft.PowerAutomateDesktop"] = ("ApPowerAutomate", true),
            ["MicrosoftCorporationII.MicrosoftFamily"] = ("ApFamily", true),
            ["MicrosoftTeams"] = ("ApTeams", true),
            ["MSTeams"] = ("ApTeams", true),
            ["Microsoft.MicrosoftOfficeHub"] = ("ApOfficeHub", true),
            ["Microsoft.OneConnect"] = ("ApMobilePlans", true),
            ["Microsoft.Microsoft3DViewer"] = ("Ap3DViewer", true),
            ["Microsoft.Print3D"] = ("ApPrint3D", true),
            ["Microsoft.3DBuilder"] = ("Ap3DBuilder", true),
            ["Microsoft.MSPaint"] = ("ApPaint3D", true),
            ["Microsoft.549981C3F5F10"] = ("ApCortana", true),
            ["Microsoft.XboxApp"] = ("ApXboxCompanion", true),
            ["Microsoft.Messaging"] = ("ApMessaging", true),
            ["Microsoft.Wallet"] = ("ApWallet", true),
            ["Microsoft.Copilot"] = ("ApCopilot", false),
            ["Microsoft.OutlookForWindows"] = ("ApOutlook", false),
            ["microsoft.windowscommunicationsapps"] = ("ApMail", false),
            ["Microsoft.Office.OneNote"] = ("ApOneNote", false),
            ["Microsoft.Todos"] = ("ApTodo", false),
            ["Microsoft.GamingApp"] = ("ApXbox", false),
            ["Microsoft.XboxGamingOverlay"] = ("ApGameBar", false),
            ["Microsoft.YourPhone"] = ("ApPhoneLink", false),
            ["Microsoft.MicrosoftStickyNotes"] = ("ApStickyNotes", false),
            ["Microsoft.WindowsAlarms"] = ("ApClock", false),
            ["Microsoft.WindowsSoundRecorder"] = ("ApRecorder", false),
            ["Microsoft.MicrosoftJournal"] = ("ApJournal", false),
            ["Microsoft.Windows.DevHome"] = ("ApDevHome", true),
            ["SpotifyAB.SpotifyMusic"] = ("ApSpotify", true),
            ["Disney.37853FC22B2CE"] = ("ApDisney", true),
            ["BytedancePte.Ltd.TikTok"] = ("ApTikTok", true),
            ["Facebook.Facebook"] = ("ApFacebook", true),
            ["FACEBOOK.317180B0BB486"] = ("ApFacebook", true),
            ["Facebook.InstagramBeta"] = ("ApInstagram", true),
            ["Facebook.Instagram"] = ("ApInstagram", true),
            ["king.com.CandyCrushSaga"] = ("ApCandy", true),
            ["king.com.CandyCrushSodaSaga"] = ("ApCandy", true),
            ["AmazonVideo.PrimeVideo"] = ("ApPrimeVideo", true),
            ["5A894077.McAfeeSecurity"] = ("ApMcAfee", true),
        };

        /// <summary>Nigdy nie proponujemy: składniki systemu, sklep, kodeki, biblioteki, narzędzia sterowników.</summary>
        private static bool Protected(string name)
        {
            string[] exact =
            {
                "Microsoft.WindowsStore", "Microsoft.StorePurchaseApp", "Microsoft.DesktopAppInstaller", "Microsoft.WindowsTerminal",
                "Microsoft.WindowsCalculator", "Microsoft.WindowsNotepad", "Microsoft.Paint", "Microsoft.Windows.Photos",
                "Microsoft.ScreenSketch", "Microsoft.WindowsCamera", "Microsoft.SecHealthUI", "Microsoft.ZuneMusic",
                "Microsoft.Xbox.TCUI", "Microsoft.XboxIdentityProvider", "Microsoft.XboxSpeechToTextOverlay",
                "Microsoft.ApplicationCompatibilityEnhancements", "Microsoft.HEVCVideoExtension", "Microsoft.WindowsAppRuntime",
                "MicrosoftWindows.CrossDevice", "Microsoft.Winget.Source", "Microsoft.QuickAssist", "Microsoft.WidgetsPlatformRuntime",
            };
            if (exact.Any(e => name.Equals(e, StringComparison.OrdinalIgnoreCase))) return true;
            string[] parts = { "Extension", "VCLibs", "UI.Xaml", "NET.Native", "AppRuntime", "Framework", "NVIDIA", "AdvancedMicroDevices",
                               "Intel", "Realtek", "Dolby", "DTS", "Waves", "Synaptics", "ELAN", "MicrosoftWindows.Client", "Windows.Ai",
                               // pakiet języka Windows (np. polski interfejs), Quick Assist, Edge, OneDrive, menu Start
                               "LanguageExperiencePack", "QuickAssist", "MicrosoftEdge", "Microsoft.Edge.", "OneDrive", "StartExperiences" };
            return parts.Any(p => name.Contains(p, StringComparison.OrdinalIgnoreCase));
        }

        // ------------------------------------------------------------------ lista (PowerShell: Get-AppxPackage)

        private sealed class PkgJson
        {
            public string Name { get; set; } = "";
            public string Full { get; set; } = "";
            public string Family { get; set; } = "";
            public string Version { get; set; } = "";
            public bool Prov { get; set; }
        }

        public async Task Load()
        {
            if (IsBusy) return;
            IsBusy = true;
            Status = Loc.T("ApLoading");
            try
            {
                const string script =
                    "$ErrorActionPreference='SilentlyContinue';" +
                    "$p=@{}; Get-AppxProvisionedPackage -Online | ForEach-Object { $p[$_.DisplayName]=$true };" +
                    "Get-AppxPackage | Where-Object { -not $_.IsFramework -and -not $_.NonRemovable -and $_.SignatureKind -ne 'System' } | " +
                    "ForEach-Object { [pscustomobject]@{ Name=$_.Name; Full=$_.PackageFullName; Family=$_.PackageFamilyName; Version=[string]$_.Version; Prov=$p.ContainsKey($_.Name) } } | " +
                    "ConvertTo-Json -Compress";
                var (code, output, error) = await PowerShell(script, 120);
                if (code != 0 && output.Length == 0) throw new InvalidOperationException(error.Length > 0 ? error : "PowerShell " + code);
                var list = ParsePackages(output);
                Apps.Clear();
                foreach (var p in list
                    .Where(p => !Protected(p.Name))
                    // preinstalowane (w obrazie systemu) albo znane aplikacje partnerów dodane przez producenta
                    .Where(p => p.Prov || Known.ContainsKey(p.Name))
                    .GroupBy(p => p.Name).Select(g => g.First()))
                {
                    var (key, rec) = Known.TryGetValue(p.Name, out var k) ? k : ("", false);
                    var item = new AppItemVM(p.Name, p.Full, p.Family, p.Version, rec);
                    Describe(item, key);
                    Apps.Add(item);
                }
                var sorted = Apps.OrderByDescending(a => a.Recommended).ThenBy(a => a.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
                Apps.Clear();
                foreach (var a in sorted)
                {
                    a.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(AppItemVM.IsOn)) { RemoveCommand.Refresh(); RaiseSelected(); } };
                    Apps.Add(a);
                }
                _loaded = true;
                Status = Apps.Count == 0 ? Loc.T("ApNone") : "";
            }
            catch (Exception ex)
            {
                Log.Write("Apps load", ex);
                Status = Loc.F("ApError", ex.Message);
            }
            finally
            {
                IsBusy = false;
                Raise(nameof(HasApps));
                RaiseSelected();
            }
        }

        public string SelectedText => Loc.F("ApSelected", Apps.Count(a => a.IsOn), Apps.Count);
        /// <summary>Duży napis: postęp albo ile zaznaczono.</summary>
        public string HeadText => IsBusy ? Status : HasApps ? SelectedText : Status.Length > 0 ? Status : Loc.T("ApHeadIdle");
        public bool ShowSub => !IsBusy && HasStatus && HasApps;

        private void RaiseSelected()
        {
            Raise(nameof(SelectedText));
            Raise(nameof(HeadText));
            Raise(nameof(ShowSub));
            Raise(nameof(HideCard));
        }

        private static void Describe(AppItemVM item, string key)
        {
            if (key.Length > 0)
            {
                item.Title = Loc.T(key);
                item.Description = Loc.T(key + "Desc");
            }
            else
            {
                // nieznana: nazwa z pakietu ("Microsoft.WindowsMaps" → "Windows Maps")
                string n = item.Name.Contains('.') ? item.Name[(item.Name.IndexOf('.') + 1)..] : item.Name;
                item.Title = System.Text.RegularExpressions.Regex.Replace(n.Replace('.', ' '), "(?<=[a-z])(?=[A-Z])", " ");
                item.Description = item.Name;
            }
        }

        private static List<PkgJson> ParsePackages(string json)
        {
            json = json.Trim();
            if (json.Length == 0) return new();
            var opt = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
            // ConvertTo-Json daje obiekt (gdy jeden pakiet) albo tablicę
            return json.StartsWith('[')
                ? JsonSerializer.Deserialize<List<PkgJson>>(json, opt) ?? new()
                : new List<PkgJson> { JsonSerializer.Deserialize<PkgJson>(json, opt)! };
        }

        // ------------------------------------------------------------------ usuwanie

        private async Task RemoveSelected()
        {
            var chosen = Apps.Where(a => a.IsOn).ToList();
            if (chosen.Count == 0) return;
            IsBusy = true;
            int ok = 0, failed = 0;
            try
            {
                foreach (var a in chosen)
                {
                    Status = Loc.F("ApRemoving", a.Title);
                    a.Status = Loc.T("ApRemovingShort");
                    string full = a.FullName.Replace("'", "''");
                    string name = a.Name.Replace("'", "''");
                    var sb = new StringBuilder("$ErrorActionPreference='Stop';");
                    sb.Append($"Remove-AppxPackage -Package '{full}';");
                    if (AllUsers)
                        sb.Append($"Get-AppxProvisionedPackage -Online | Where-Object {{ $_.DisplayName -eq '{name}' }} | Remove-AppxProvisionedPackage -Online | Out-Null;");
                    var (code, _, error) = await PowerShell(sb.ToString(), 180);
                    if (code == 0)
                    {
                        ok++;
                        Apps.Remove(a);
                        Removed.Insert(0, new RemovedAppVM { Name = a.Name, Title = a.Title, Family = a.Family, When = DateTime.Now });
                        _owner.AddEvent(Loc.F("EvAppRemoved", a.Title));
                    }
                    else
                    {
                        failed++;
                        a.Status = Loc.T("ApFailed");
                        Log.Write($"Remove app {a.Name}: {error}");
                    }
                }
                SaveRemoved();
                Status = failed > 0 ? Loc.F("ApDoneFailed", ok, failed) : Loc.F("ApDone", ok);
            }
            catch (Exception ex)
            {
                Log.Write("Apps remove", ex);
                Status = Loc.F("ApError", ex.Message);
            }
            finally
            {
                IsBusy = false;
                Raise(nameof(HasApps));
                Raise(nameof(HasRemoved));
                RaiseSelected();
            }
        }

        /// <summary>Strona aplikacji w Microsoft Store (ponowna instalacja).</summary>
        public void Reinstall(RemovedAppVM r)
        {
            if (r.Family.Length == 0) return;
            try { Process.Start(new ProcessStartInfo("ms-windows-store://pdp/?PFN=" + Uri.EscapeDataString(r.Family)) { UseShellExecute = true }); }
            catch (Exception ex) { Log.Write("Store open", ex); }
        }

        public void Forget(RemovedAppVM r)
        {
            Removed.Remove(r);
            SaveRemoved();
            Raise(nameof(HasRemoved));
        }

        private static string RemovedPath => Path.Combine(Log.Folder, "removed-apps.json");

        private void LoadRemoved()
        {
            try
            {
                if (!File.Exists(RemovedPath)) return;
                foreach (var r in JsonSerializer.Deserialize<List<RemovedAppVM>>(File.ReadAllText(RemovedPath)) ?? new())
                    Removed.Add(r);
            }
            catch (Exception ex) { Log.Write("Removed apps load", ex); }
        }

        private void SaveRemoved()
        {
            try
            {
                Directory.CreateDirectory(Log.Folder);
                File.WriteAllText(RemovedPath, JsonSerializer.Serialize(Removed.Take(100).ToList(), new JsonSerializerOptions { WriteIndented = true }));
            }
            catch (Exception ex) { Log.Write("Removed apps save", ex); }
        }

        // ------------------------------------------------------------------ PowerShell

        internal static async Task<(int Code, string Output, string Error)> PowerShell(string script, int timeoutSeconds)
        {
            // wynik w UTF-8 (domyślnie PowerShell pisze w stronie kodowej konsoli)
            script = "[Console]::OutputEncoding=[System.Text.Encoding]::UTF8;" + script;
            // skrypt jako Base64 (UTF-16) - bez problemów z cudzysłowami
            string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
            var psi = new ProcessStartInfo("powershell.exe", "-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand " + encoded)
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            using var p = Process.Start(psi) ?? throw new InvalidOperationException("powershell");
            var outTask = p.StandardOutput.ReadToEndAsync();
            var errTask = p.StandardError.ReadToEndAsync();
            var exit = p.WaitForExitAsync();
            if (await Task.WhenAny(exit, Task.Delay(TimeSpan.FromSeconds(timeoutSeconds))) != exit)
            {
                try { p.Kill(true); } catch { }
                throw new TimeoutException("PowerShell");
            }
            return (p.ExitCode, await outTask, await errTask);
        }

        public void Relocalize()
        {
            foreach (var a in Apps)
                Describe(a, Known.TryGetValue(a.Name, out var k) ? k.Key : "");
            RaiseSelected();
        }
    }
}
