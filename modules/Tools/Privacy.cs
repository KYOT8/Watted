using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text.Json;
using Microsoft.Win32;
using Watted.Core;
using Watted.UI;

namespace Watted.Module.Tools
{
    /// <summary>Wartość w rejestrze: docelowa (prywatność) i domyślna Windows (null = brak wartości).</summary>
    internal sealed record RegValue(bool Machine, string Path, string Name, int Target, int? Default);

    /// <summary>Przełącznik prywatności. Włączony = ustawienie chroniące prywatność.</summary>
    public sealed class PrivacyItemVM : ObservableObject
    {
        private readonly PrivacyVM _owner;
        internal PrivacyItemVM(PrivacyVM owner, string id, string icon, bool recommended, string restart, params RegValue[] values)
        {
            _owner = owner;
            Id = id;
            Icon = icon;
            Recommended = recommended;
            Restart = restart;
            Values = values;
        }

        public string Id { get; }
        public string Icon { get; }
        public bool Recommended { get; }
        /// <summary>"" - od razu, "explorer" - po ponownym uruchomieniu Eksploratora, "signout" - po ponownym zalogowaniu.</summary>
        public string Restart { get; }
        internal RegValue[] Values { get; }

        private string _title = "", _desc = "";
        private bool _on, _changed;
        public string Title { get => _title; set => Set(ref _title, value); }
        public string Description { get => _desc; set => Set(ref _desc, value); }
        /// <summary>Zmienione przez Watted (jest kopia poprzednich wartości - można cofnąć).</summary>
        public bool ChangedByWatted { get => _changed; internal set => Set(ref _changed, value); }
        public string RestartText => Restart switch { "explorer" => Loc.T("PvAfterExplorer"), "signout" => Loc.T("PvAfterSignout"), _ => "" };
        public bool HasRestart => Restart.Length > 0;

        public bool IsOn
        {
            get => _on;
            set
            {
                if (_on == value) return;
                if (_owner.Apply(this, value)) Set(ref _on, value, nameof(IsOn));
                else Raise(nameof(IsOn));   // nie udało się - przełącznik wraca
            }
        }

        internal void Sync(bool on) => Set(ref _on, on, nameof(IsOn));
        internal void RaiseTexts() => Raise(nameof(RestartText));
    }

    /// <summary>
    /// Prywatność: wyłączanie reklam, sugestii i zbierania danych w Windows. Przed każdą zmianą Watted
    /// zapisuje poprzednie wartości (privacy-backup.json) - wyłączenie przełącznika przywraca dokładnie to,
    /// co było, a "Cofnij wszystko" wszystkie zmiany. Opcji z Personalizacji (np. polecane w Start) tu nie ma.
    /// </summary>
    public sealed class PrivacyVM : ObservableObject
    {
        private readonly ToolsVM _owner;
        private Dictionary<string, string> _backup = new();
        private const string Cdm = @"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager";
        private const string NoValue = "-";

        public PrivacyVM(ToolsVM owner)
        {
            _owner = owner;
            LoadBackup();
            Items = new ObservableCollection<PrivacyItemVM>
            {
                new(this, "adid", "IcoHash", true, "",
                    new RegValue(false, @"Software\Microsoft\Windows\CurrentVersion\AdvertisingInfo", "Enabled", 0, 1)),
                new(this, "tailored", "IcoChart", true, "",
                    new RegValue(false, @"Software\Microsoft\Windows\CurrentVersion\Privacy", "TailoredExperiencesWithDiagnosticDataEnabled", 0, 1)),
                new(this, "suggestions", "IcoSpark", true, "",
                    new RegValue(false, Cdm, "SubscribedContent-338393Enabled", 0, 1),
                    new RegValue(false, Cdm, "SubscribedContent-353694Enabled", 0, 1),
                    new RegValue(false, Cdm, "SubscribedContent-353696Enabled", 0, 1),
                    new RegValue(false, Cdm, "SystemPaneSuggestionsEnabled", 0, 1)),
                new(this, "tips", "IcoBell", true, "",
                    new RegValue(false, Cdm, "SubscribedContent-338389Enabled", 0, 1),
                    new RegValue(false, Cdm, "SoftLandingEnabled", 0, 1),
                    new RegValue(false, @"Software\Microsoft\Windows\CurrentVersion\UserProfileEngagement", "ScoobeSystemSettingEnabled", 0, 1)),
                new(this, "autoapps", "IcoDownload", true, "",
                    new RegValue(false, Cdm, "SilentInstalledAppsEnabled", 0, 1),
                    new RegValue(false, Cdm, "PreInstalledAppsEnabled", 0, 1),
                    new RegValue(false, Cdm, "OemPreInstalledAppsEnabled", 0, 1)),
                new(this, "lockscreen", "IcoLock", true, "",
                    new RegValue(false, Cdm, "RotatingLockScreenOverlayEnabled", 0, 1),
                    new RegValue(false, Cdm, "SubscribedContent-338387Enabled", 0, 1)),
                new(this, "syncads", "IcoFolder", true, "explorer",
                    new RegValue(false, @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "ShowSyncProviderNotifications", 0, 1)),
                new(this, "websearch", "IcoGlobe", true, "explorer",
                    new RegValue(false, @"Software\Policies\Microsoft\Windows\Explorer", "DisableSearchBoxSuggestions", 1, null),
                    new RegValue(false, @"Software\Microsoft\Windows\CurrentVersion\Search", "BingSearchEnabled", 0, null)),
                new(this, "activity", "IcoClock", true, "signout",
                    new RegValue(true, @"SOFTWARE\Policies\Microsoft\Windows\System", "PublishUserActivities", 0, null),
                    new RegValue(true, @"SOFTWARE\Policies\Microsoft\Windows\System", "UploadUserActivities", 0, null)),
                new(this, "feedback", "IcoChat", true, "",
                    new RegValue(false, @"Software\Microsoft\Siuf\Rules", "NumberOfSIUFInPeriod", 0, null)),
                new(this, "typing", "IcoKeyboard", true, "",
                    new RegValue(false, @"Software\Microsoft\InputPersonalization", "RestrictImplicitInkCollection", 1, 0),
                    new RegValue(false, @"Software\Microsoft\InputPersonalization", "RestrictImplicitTextCollection", 1, 0),
                    new RegValue(false, @"Software\Microsoft\InputPersonalization\TrainedDataStore", "HarvestContacts", 0, 1),
                    new RegValue(false, @"Software\Microsoft\Personalization\Settings", "AcceptedPrivacyPolicy", 0, 1)),
                new(this, "recall", "IcoShield", true, "signout",
                    new RegValue(false, @"Software\Policies\Microsoft\Windows\WindowsAI", "DisableAIDataAnalysis", 1, null),
                    new RegValue(true, @"SOFTWARE\Policies\Microsoft\Windows\WindowsAI", "DisableAIDataAnalysis", 1, null)),
                new(this, "copilot", "IcoSpark", false, "explorer",
                    new RegValue(false, @"Software\Policies\Microsoft\Windows\WindowsCopilot", "TurnOffWindowsCopilot", 1, null),
                    new RegValue(false, @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "ShowCopilotButton", 0, null)),
                new(this, "speech", "IcoMic", false, "",
                    new RegValue(false, @"Software\Microsoft\Speech_OneCore\Settings\OnlineSpeechPrivacy", "HasAccepted", 0, 1)),
                new(this, "languages", "IcoGlobe", false, "",
                    new RegValue(false, @"Control Panel\International\User Profile", "HttpAcceptLanguageOptOut", 1, null)),
                new(this, "telemetry", "IcoChart", false, "signout",
                    new RegValue(true, @"SOFTWARE\Policies\Microsoft\Windows\DataCollection", "AllowTelemetry", 1, null)),
            };
            RecommendedCommand = new RelayCommand(ApplyRecommended);
            UndoAllCommand = new RelayCommand(UndoAll, () => _backup.Count > 0);
            RestartExplorerCommand = new RelayCommand(() =>
            {
                try { WinTweaks.RestartExplorer(); NeedsExplorer = false; }
                catch (Exception ex) { Log.Write("Privacy explorer", ex); }
            });
            Refresh();
            Relocalize();
        }

        public ObservableCollection<PrivacyItemVM> Items { get; }
        public RelayCommand RecommendedCommand { get; }
        public RelayCommand UndoAllCommand { get; }
        public RelayCommand RestartExplorerCommand { get; }

        private bool _needsExplorer, _needsSignout;
        private string _status = "";
        public bool NeedsExplorer { get => _needsExplorer; private set => Set(ref _needsExplorer, value); }
        public bool NeedsSignout { get => _needsSignout; private set => Set(ref _needsSignout, value); }
        public string Status { get => _status; private set { if (Set(ref _status, value)) Raise(nameof(HasStatus)); } }
        public bool HasStatus => _status.Length > 0;
        public string Summary => Loc.F("PvSummary", Items.Count(i => i.IsOn), Items.Count);

        // ------------------------------------------------------------------ stan

        /// <summary>Odczyt z rejestru (np. po zmianie w Ustawieniach Windows).</summary>
        public void Refresh()
        {
            foreach (var item in Items)
            {
                item.Sync(item.Values.All(v => Read(v) == v.Target));
                item.ChangedByWatted = item.Values.Any(v => _backup.ContainsKey(Key(v)));
            }
            Raise(nameof(Summary));
            UndoAllCommand.Refresh();
        }

        private static RegistryKey Hive(RegValue v) =>
            RegistryKey.OpenBaseKey(v.Machine ? RegistryHive.LocalMachine : RegistryHive.CurrentUser, RegistryView.Registry64);

        private static string Key(RegValue v) => (v.Machine ? "HKLM\\" : "HKCU\\") + v.Path + "|" + v.Name;

        private static int? Read(RegValue v)
        {
            try
            {
                using var hive = Hive(v);
                using var k = hive.OpenSubKey(v.Path);
                return k?.GetValue(v.Name) is int i ? i : null;
            }
            catch { return null; }
        }

        private static void Write(RegValue v, int? value)
        {
            using var hive = Hive(v);
            if (value is { } x)
            {
                using var k = hive.CreateSubKey(v.Path, true);
                k.SetValue(v.Name, x, RegistryValueKind.DWord);
            }
            else
            {
                using var k = hive.OpenSubKey(v.Path, true);
                k?.DeleteValue(v.Name, false);
            }
        }

        internal bool Apply(PrivacyItemVM item, bool on)
        {
            try
            {
                foreach (var v in item.Values)
                {
                    string key = Key(v);
                    if (on)
                    {
                        // kopia stanu sprzed pierwszej zmiany
                        if (!_backup.ContainsKey(key))
                            _backup[key] = Read(v) is { } old ? "d:" + old : NoValue;
                        Write(v, v.Target);
                    }
                    else
                    {
                        // przywracamy dokładnie to, co było; bez kopii - domyślne Windows
                        if (_backup.TryGetValue(key, out var saved))
                        {
                            Write(v, saved == NoValue ? null : int.Parse(saved[2..]));
                            _backup.Remove(key);
                        }
                        else Write(v, v.Default);
                    }
                }
                SaveBackup();
                item.ChangedByWatted = item.Values.Any(v => _backup.ContainsKey(Key(v)));
                AfterChange(item);
                _owner.AddEvent(Loc.F(on ? "EvPrivacyOn" : "EvPrivacyOff", item.Title));
                return true;
            }
            catch (Exception ex)
            {
                Log.Write("Privacy " + item.Id, ex);
                Status = Loc.F("PvError", ex.Message);
                return false;
            }
        }

        private void AfterChange(PrivacyItemVM item)
        {
            if (item.Restart == "explorer") NeedsExplorer = true;
            if (item.Restart == "signout") NeedsSignout = true;
            WinTweaks.NotifyShell();
            Raise(nameof(Summary));
            UndoAllCommand.Refresh();
            Status = "";
        }

        private void ApplyRecommended()
        {
            int n = 0;
            foreach (var item in Items.Where(i => i.Recommended && !i.IsOn))
            {
                item.IsOn = true;
                if (item.IsOn) n++;
            }
            Status = n > 0 ? Loc.F("PvRecommendedDone", n) : Loc.T("PvRecommendedNone");
        }

        private void UndoAll()
        {
            foreach (var item in Items.Where(i => i.ChangedByWatted).ToList())
            {
                // wyłączenie przełącznika przywraca kopię
                if (item.IsOn) item.IsOn = false;
                else Apply(item, false);
            }
            // kopie wartości spoza listy (np. ze starszej wersji) też wracają
            foreach (var (key, saved) in _backup.ToList())
            {
                try
                {
                    int bar = key.LastIndexOf('|');
                    var v = new RegValue(key.StartsWith("HKLM\\"), key[5..bar], key[(bar + 1)..], 0, null);
                    Write(v, saved == NoValue ? null : int.Parse(saved[2..]));
                }
                catch (Exception ex) { Log.Write("Privacy undo " + key, ex); }
            }
            _backup.Clear();
            SaveBackup();
            Refresh();
            Status = Loc.T("PvUndone");
        }

        // ------------------------------------------------------------------ kopia wartości

        private static string BackupPath => Path.Combine(Log.Folder, "privacy-backup.json");

        private void LoadBackup()
        {
            try
            {
                if (File.Exists(BackupPath))
                    _backup = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(BackupPath)) ?? new();
            }
            catch (Exception ex) { Log.Write("Privacy backup load", ex); }
        }

        private void SaveBackup()
        {
            try
            {
                Directory.CreateDirectory(Log.Folder);
                if (_backup.Count == 0) { if (File.Exists(BackupPath)) File.Delete(BackupPath); return; }
                File.WriteAllText(BackupPath, JsonSerializer.Serialize(_backup, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch (Exception ex) { Log.Write("Privacy backup save", ex); }
        }

        public void Relocalize()
        {
            foreach (var i in Items)
            {
                string k = char.ToUpperInvariant(i.Id[0]) + i.Id[1..];
                i.Title = Loc.T("Pv" + k);
                i.Description = Loc.T("Pv" + k + "Desc");
                i.RaiseTexts();
            }
            Raise(nameof(Summary));
        }
    }
}
