using System;
using System.Windows.Threading;
using Watted.Core.Modules;
using Watted.UI;

namespace Watted.Module.Tools
{
    /// <summary>
    /// Zakładka Narzędzia: lista z boku w grupach - Windows (autostart, menu pod prawym, prywatność), pliki (sprzątanie,
    /// miejsce, duplikaty), programy (aplikacje Windows, aktualizacje) i internet (szybkość z pingiem, DNS, połączenie).
    /// </summary>
    public sealed class ToolsVM : ObservableObject
    {
        private readonly IModuleHost _host;
        internal readonly Dispatcher Ui;

        public static readonly string[] Sections = 
        {
            "startup", "menu", "privacy", "cleanup", "space", "duplicates", "apps", "updates", "internet", "dns", "connection",
        };

        public ToolsVM(IModuleHost host)
        {
            _host = host;
            Ui = Dispatcher.CurrentDispatcher;
            Cleanup = new CleanupVM(this);
            Space = new SpaceVM(this);
            Privacy = new PrivacyVM(this);
            Apps = new AppsVM(this);
            Network = new NetworkVM(this);
            Speed = new SpeedVM(this);
            Startup = new StartupVM(this);
            Menu = new ContextMenuVM(this);
            Duplicates = new DuplicatesVM(this);
            Updates = new UpdatesVM(this);
        }

        public CleanupVM Cleanup { get; }
        public SpaceVM Space { get; }
        public PrivacyVM Privacy { get; }
        public AppsVM Apps { get; }
        public NetworkVM Network { get; }
        public SpeedVM Speed { get; }
        public StartupVM Startup { get; }
        public ContextMenuVM Menu { get; }
        public DuplicatesVM Duplicates { get; }
        public UpdatesVM Updates { get; }

        private string _section = Sections[0];
        /// <summary>Wybrane narzędzie (jedno z <see cref="Sections"/>).</summary>
        public string Section
        {
            get => _section;
            set
            {
                if (Array.IndexOf(Sections, value) < 0) value = Sections[0];
                string old = _section;
                if (!Set(ref _section, value)) return;
                if (old == "connection") Network.OnHidden();
                OnSectionShown();
            }
        }

        public void OnShown() => OnSectionShown();

        private void OnSectionShown()
        {
            switch (_section)
            {
                case "startup": Startup.EnsureLoaded(); break;
                case "menu": Menu.EnsureLoaded(); break;
                case "space": if (Space.Drives.Count == 0) Space.RefreshDrives(); break;
                case "privacy": Privacy.Refresh(); break;
                case "apps": Apps.EnsureLoaded(); break;
                case "internet":
                case "dns": Network.Refresh(); break;
                case "connection": Network.Refresh(); Network.StartWifi(); break;
            }
        }

        public bool AnyRunning => Cleanup.IsBusy || Space.IsBusy || Apps.IsBusy || Duplicates.IsBusy || Updates.IsBusy || Network.DnsBusy || Network.IsPinging || Speed.IsRunning;

        /// <summary>Pomiar łącza albo ping trwa (kropka na kafelku).</summary>
        public bool InternetBusy => Speed.IsRunning || Network.IsPinging;

        internal void RunningChanged()
        {
            Raise(nameof(AnyRunning));
            Raise(nameof(InternetBusy));
        }

        internal void AddEvent(string text) => _host.AddEvent(text);

        public void OnHidden() => Network.OnHidden();

        public void StopAll()
        {
            Cleanup.Cancel();
            Space.Cancel();
            Network.Stop();
            Speed.Stop();
            Duplicates.Cancel();
            Updates.Cancel();
        }

        public void Relocalize()
        {
            Cleanup.Relocalize();
            Space.Relocalize();
            Privacy.Relocalize();
            Apps.Relocalize();
            Network.Relocalize();
            Speed.Relocalize();
            Startup.Relocalize();
            Menu.Relocalize();
            Duplicates.Relocalize();
            Updates.Relocalize();
        }
    }
}
