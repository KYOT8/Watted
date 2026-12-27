using System;
using System.Windows;
using Watted.Core;
using Watted.Core.Modules;

[assembly: WattedModule(typeof(Watted.Module.Tools.ToolsModule))]

namespace Watted.Module.Tools
{
    /// <summary>Moduł "Narzędzia": sprzątanie z podglądem, analiza miejsca, prywatność, aplikacje preinstalowane i sieć.</summary>
    public sealed class ToolsModule : IWattedModule
    {
        private ToolsVM? _vm;

        public string Id => "tools";

        public FrameworkElement CreateView(IModuleHost host)
        {
            _vm ??= new ToolsVM(host);   // widok bywa zwalniany (schowane okno), wyniki zostają
            return new ToolsView(_vm);
        }

        public void OnShown() => _vm?.OnShown();

        public void OnSnapshot(Snapshot snapshot) { }

        public void Relocalize() => _vm?.Relocalize();

        public bool IsBusy => _vm?.AnyRunning == true;

        public void Shutdown()
        {
            try { _vm?.StopAll(); } catch (Exception ex) { Log.Write("Tools shutdown", ex); }
        }
    }
}
