using System;
using System.Runtime.CompilerServices;
using Watted.Core;
using W = Watted.Core.WinTweaks;

namespace Watted.UI
{
    /// <summary>
    /// Strona Personalizacja: wygląd i zachowanie Windows (pasek zadań, kolory, tapeta, Eksplorator, Start)
    /// oraz wygląd samej aplikacji. Wartości są czytane prosto z Windows przy każdym otwarciu strony,
    /// więc zawsze pokazują stan faktyczny (także po zmianach w Ustawieniach Windows).
    /// </summary>
    public sealed class PersonalizeVM : ObservableObject
    {
        public PersonalizeVM(SettingsVM settings)
        {
            Settings = settings;
            Start = new StartMenuVM(settings);
            Tray = new TrayVM(settings);
            settings.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(SettingsVM.DraftIsDock)) { Raise(nameof(CanAlign)); Raise(nameof(HasCorner)); } };
        }

        public SettingsVM Settings { get; }
        /// <summary>Edytor menu Start.</summary>
        public StartMenuVM Start { get; }
        public TrayVM Tray { get; }

        private string _status = "";
        public string Status { get => _status; set { if (Set(ref _status, value)) Raise(nameof(HasStatus)); } }
        public bool HasStatus => _status.Length > 0;

        private string _shapeNotice = "";
        public string ShapeNotice { get => _shapeNotice; set { if (Set(ref _shapeNotice, value)) Raise(nameof(HasShapeNotice)); } }
        public bool HasShapeNotice => _shapeNotice.Length > 0;

        public bool IsWin11 => W.IsWindows11;
        public bool CanStyleStart => StartMenuHost.Supported;

        /// <summary>Ikony paska wyrównane do lewej - wtedy środek paska jest wolny (widżet "na środku").</summary>
        public bool IconsLeft => !W.IsWindows11 || Alignment == "left";

        /// <summary>Ponowny odczyt wszystkiego z Windows.</summary>
        public void Refresh()
        {
            Status = "";
            _autoHide = _animations = _desktopIcons = null;
            _wallStyle = null;
            Raise("");
        }

        // ------------------------------------------------------------------ pomocnicze

        private static int Dw(string path, string name, int fallback) => W.GetDword(path, name) ?? fallback;

        /// <summary>
        /// Zapis do rejestru jest natychmiastowy; powiadomienie Windows idzie w tle (żeby przełącznik nie "zacinał się").
        /// live = pasek/Windows sam od razu pokazuje zmianę; inaczej podpowiadamy odświeżenie Eksploratora.
        /// </summary>
        private void SetDw(string path, string name, int value, bool live, bool colors = false, bool explorer = false,
            [CallerMemberName] string? prop = null)
        {
            bool ok = W.SetDword(path, name, value);
            if (colors) W.NotifyColors();
            else if (explorer) W.NotifyExplorer();
            else W.NotifyShell();
            Status = !ok ? Loc.T("PzBlocked") : live ? "" : Loc.T("PzNeedsRestart");
            Raise(prop!);
        }

        /// <summary>Wolne wywołanie systemu w tle; przełącznik od razu pokazuje nową wartość.</summary>
        private void InBackground(Action action, [CallerMemberName] string? prop = null)
        {
            Status = "";
            Raise(prop!);
            System.Threading.Tasks.Task.Run(() =>
            {
                try { action(); }
                catch (Exception ex) { Log.Write("Tweak " + prop, ex); }
            });
        }

        private bool? _autoHide, _animations, _desktopIcons;

        // ================================================================== pasek zadań

        /// <summary>"left" albo "center" (Windows 11).</summary>
        public string Alignment
        {
            get => Dw(W.Advanced, "TaskbarAl", 1) == 0 ? "left" : "center";
            set => SetDw(W.Advanced, "TaskbarAl", value == "left" ? 0 : 1, live: true);
        }

        /// <summary>0 ukryte, 1 ikona, 3 ikona z etykietą, 2 pole wyszukiwania.</summary>
        public int SearchMode
        {
            get => Dw(W.Search, "SearchboxTaskbarMode", 1);
            set => SetDw(W.Search, "SearchboxTaskbarMode", value, live: true);
        }

        public bool TaskView
        {
            get => Dw(W.Advanced, "ShowTaskViewButton", 1) == 1;
            set => SetDw(W.Advanced, "ShowTaskViewButton", value ? 1 : 0, live: true);
        }

        public bool Widgets
        {
            get => Dw(W.Advanced, "TaskbarDa", 1) == 1;
            set => SetDw(W.Advanced, "TaskbarDa", value ? 1 : 0, live: true);
        }

        public bool AutoHide
        {
            get => _autoHide ??= W.GetAutoHide();
            set
            {
                _autoHide = value;
                InBackground(() => W.SetAutoHide(value));
            }
        }

        public bool ClockSeconds
        {
            get => Dw(W.Advanced, "ShowSecondsInSystemClock", 0) == 1;
            set => SetDw(W.Advanced, "ShowSecondsInSystemClock", value ? 1 : 0, live: false);
        }

        public bool Badges
        {
            get => Dw(W.Advanced, "TaskbarBadges", 1) == 1;
            set => SetDw(W.Advanced, "TaskbarBadges", value ? 1 : 0, live: false);
        }

        /// <summary>Podpowiedź układów okien po najechaniu na przycisk "maksymalizuj" (Windows 11).</summary>
        public bool SnapFlyout
        {
            get => Dw(W.Advanced, "EnableSnapAssistFlyout", 1) == 1;
            set => SetDw(W.Advanced, "EnableSnapAssistFlyout", value ? 1 : 0, live: true);
        }

        /// <summary>Potrząśnięcie oknem za pasek tytułu minimalizuje pozostałe (w Windows 11 domyślnie wyłączone).</summary>
        public bool ShakeMinimize
        {
            get => Dw(W.Advanced, "DisallowShaking", W.IsWindows11 ? 1 : 0) == 0;
            set => SetDw(W.Advanced, "DisallowShaking", value ? 0 : 1, live: false);
        }

        public bool EndTask
        {
            get => Dw(W.DevSettings, "TaskbarEndTask", 0) == 1;
            set => SetDw(W.DevSettings, "TaskbarEndTask", value ? 1 : 0, live: true);
        }

        public bool AllDisplays
        {
            get => Dw(W.Advanced, "MMTaskbarEnabled", 1) == 1;
            set => SetDw(W.Advanced, "MMTaskbarEnabled", value ? 1 : 0, live: false);
        }

        public bool ShowDesktopCorner
        {
            get => Dw(W.Advanced, "TaskbarSd", 1) == 1;
            set => SetDw(W.Advanced, "TaskbarSd", value ? 1 : 0, live: false);
        }

        /// <summary>0 zawsze łącz, 1 gdy pasek pełny, 2 nigdy.</summary>
        public int Combine
        {
            get => Dw(W.Advanced, "TaskbarGlomLevel", 0);
            set => SetDw(W.Advanced, "TaskbarGlomLevel", value, live: false);
        }

        // ================================================================== kolory i tło

        public bool AppsLight
        {
            get => Dw(W.Personalize, "AppsUseLightTheme", 1) == 1;
            set => SetDw(W.Personalize, "AppsUseLightTheme", value ? 1 : 0, live: true, colors: true);
        }

        public bool SystemLight
        {
            get => Dw(W.Personalize, "SystemUsesLightTheme", 1) == 1;
            set
            {
                SetDw(W.Personalize, "SystemUsesLightTheme", value ? 1 : 0, live: true, colors: true);
                Raise(nameof(AccentOnTaskbarPossible));
            }
        }

        /// <summary>Szybki wybór: cały Windows jasny / ciemny.</summary>
        public string WindowsMode
        {
            get => AppsLight && SystemLight ? "light" : !AppsLight && !SystemLight ? "dark" : "mixed";
            set
            {
                if (value is not ("light" or "dark")) return;
                int v = value == "light" ? 1 : 0;
                bool ok = W.SetDword(W.Personalize, "AppsUseLightTheme", v) & W.SetDword(W.Personalize, "SystemUsesLightTheme", v);
                W.NotifyColors();
                Status = ok ? "" : Loc.T("PzBlocked");
                Raise(nameof(WindowsMode));
                Raise(nameof(AppsLight));
                Raise(nameof(SystemLight));
                Raise(nameof(AccentOnTaskbarPossible));
            }
        }

        public bool Transparency
        {
            get => Dw(W.Personalize, "EnableTransparency", 1) == 1;
            set
            {
                SetDw(W.Personalize, "EnableTransparency", value ? 1 : 0, live: true, colors: true);
            }
        }

        /// <summary>Kolor akcentu na pasku zadań i w menu Start (tylko przy ciemnym trybie Windows).</summary>
        public bool AccentOnTaskbar
        {
            get => Dw(W.Personalize, "ColorPrevalence", 0) == 1;
            set => SetDw(W.Personalize, "ColorPrevalence", value ? 1 : 0, live: true, colors: true);
        }

        public bool AccentOnTaskbarPossible => !SystemLight;

        /// <summary>Dok sam ustawia ikony na środku i nie ma rogu "Pokaż pulpit", więc te opcje nic by przy nim nie zmieniały.</summary>
        public bool CanAlign => W.IsWindows11 && !Settings.DraftIsDock;
        public bool HasCorner => CanAlign;

        public bool AccentOnTitleBars
        {
            get => Dw(W.Dwm, "ColorPrevalence", 0) == 1;
            set => SetDw(W.Dwm, "ColorPrevalence", value ? 1 : 0, live: true, colors: true);
        }

        public bool Animations
        {
            get => _animations ??= W.GetAnimations();
            set
            {
                _animations = value;
                InBackground(() => W.SetAnimations(value));
            }
        }

        public bool DesktopIcons
        {
            get => _desktopIcons ??= W.GetDesktopIcons();
            set
            {
                _desktopIcons = value;
                InBackground(() => W.SetDesktopIcons(value));
            }
        }

        public string WallpaperPath => W.GetWallpaper();
        public string WallpaperName
        {
            get
            {
                var p = W.GetWallpaper();
                return string.IsNullOrEmpty(p) ? Loc.T("PzNoWallpaper") : System.IO.Path.GetFileName(p);
            }
        }

        public string WallpaperStyle
        {
            get => _wallStyle ??= W.GetWallpaperStyle();
            set
            {
                var path = W.GetWallpaper();
                if (string.IsNullOrEmpty(path) || !System.IO.File.Exists(path))
                {
                    Status = Loc.T("PzPickWallpaperFirst");
                    Raise(nameof(WallpaperStyle));
                    return;
                }
                _wallStyle = value;
                InBackground(() => W.SetWallpaper(path, value));
            }
        }

        private string? _wallStyle;
        /// <summary>Tapeta właśnie ustawiana w tle ("ścieżka|styl") - liczy się już jako zmiana.</summary>
        private string? _wallTarget;

        /// <summary>Tapeta i jej styl jako jeden tekst (do porównania przy niezapisanych zmianach).</summary>
        public string WallpaperSignature => _wallTarget ?? W.GetWallpaper() + "|" + WallpaperStyle;

        public void SetWallpaper(string path) => SetWallpaper(path, WallpaperStyle);

        public void SetWallpaper(string path, string style)
        {
            Status = "";
            _wallTarget = path + "|" + style;
            _wallStyle = style;
            Raise(nameof(WallpaperSignature));
            System.Threading.Tasks.Task.Run(() => W.SetWallpaper(path, style)).ContinueWith(t =>
            {
                System.Windows.Application.Current?.Dispatcher.BeginInvoke(new Action(() =>
                {
                    _wallTarget = null;
                    if (t.IsFaulted || !t.Result) Status = Loc.T("PzWallpaperFailed");
                    Raise(nameof(WallpaperPath));
                    Raise(nameof(WallpaperName));
                    Raise(nameof(WallpaperStyle));
                    Raise(nameof(WallpaperSignature));
                }));
            });
        }

        /// <summary>Cofnięcie zmiany tapety (tekst z <see cref="WallpaperSignature"/>).</summary>
        public void RestoreWallpaper(string? signature)
        {
            if (string.IsNullOrEmpty(signature)) return;
            int i = signature.LastIndexOf('|');
            if (i < 0) return;
            string path = signature[..i], style = signature[(i + 1)..];
            if (string.IsNullOrEmpty(path) || !System.IO.File.Exists(path))
            {
                _wallStyle = style;
                if (path.Length == 0 && W.GetWallpaper().Length > 0) System.Threading.Tasks.Task.Run(W.ClearWallpaper);
                Raise(nameof(WallpaperStyle));
                return;
            }
            SetWallpaper(path, style);
        }

        // ================================================================== Eksplorator i Start

        public bool ClassicMenu
        {
            get => W.GetClassicMenu();
            set
            {
                bool ok = W.SetClassicMenu(value);
                Status = ok ? Loc.T("PzNeedsRestart") : Loc.T("PzBlocked");
                Raise(nameof(ClassicMenu));
            }
        }

        public bool FileExtensions
        {
            get => Dw(W.Advanced, "HideFileExt", 1) == 0;
            set => SetDw(W.Advanced, "HideFileExt", value ? 0 : 1, live: true, explorer: true);
        }

        public bool HiddenFiles
        {
            get => Dw(W.Advanced, "Hidden", 2) == 1;
            set => SetDw(W.Advanced, "Hidden", value ? 1 : 2, live: true, explorer: true);
        }

        public bool CompactView
        {
            get => Dw(W.Advanced, "UseCompactMode", 0) == 1;
            set => SetDw(W.Advanced, "UseCompactMode", value ? 1 : 0, live: true, explorer: true);
        }

        /// <summary>1 = Ten komputer, 2 = Strona główna / Szybki dostęp.</summary>
        public int LaunchTo
        {
            get => Dw(W.Advanced, "LaunchTo", 2) == 1 ? 1 : 2;
            set => SetDw(W.Advanced, "LaunchTo", value, live: true, explorer: true);
        }

        public bool RecentFiles
        {
            get => Dw(W.ExplorerKey, "ShowRecent", 1) == 1;
            set => SetDw(W.ExplorerKey, "ShowRecent", value ? 1 : 0, live: true, explorer: true);
        }

        /// <summary>Menu Start sprzed jesieni 2025 - tylko ono ma wybór między przypiętymi a polecanymi.</summary>
        public bool OldStart => !StartMenuHost.NewMenu;

        /// <summary>0 domyślny, 1 więcej przypiętych, 2 więcej polecanych.</summary>
        public int StartLayout
        {
            get => Dw(W.Advanced, "Start_Layout", 0);
            set => SetDw(W.Advanced, "Start_Layout", value, live: false);
        }

        public bool StartRecent
        {
            get => Dw(W.Advanced, "Start_TrackDocs", 1) == 1;
            set => SetDw(W.Advanced, "Start_TrackDocs", value ? 1 : 0, live: false);
        }

        public bool StartTips
        {
            get => Dw(W.Advanced, "Start_IrisRecommendations", 1) == 1;
            set => SetDw(W.Advanced, "Start_IrisRecommendations", value ? 1 : 0, live: false);
        }

        public bool HasBackup => W.HasBackup;
    }
}
