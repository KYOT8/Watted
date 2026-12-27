using System;
using System.Windows;
using Watted.Core;
using Watted.Core.Modules;
using Watted.Module.Tests.Bench;

[assembly: WattedModule(typeof(Watted.Module.Tests.TestsModule))]

namespace Watted.Module.Tests
{
    /// <summary>Moduł "Testy": test stabilności, procesor, pamięć, karta graficzna i dyski.</summary>
    public sealed class TestsModule : IWattedModule, IWorkerModule
    {
        private TestsVM? _vm;

        public string Id => "tests";

        public FrameworkElement CreateView(IModuleHost host)
        {
            // widok znika, gdy okno jest schowane (mniej pamięci) - wyniki testów zostają w modelu
            if (_vm == null)
            {
                _vm = new TestsVM(host.Settings, () => host.Specs);
                _vm.Event += host.AddEvent;
                // test stabilności: czujniki co sekundę (wykresy i bezpiecznik temperatury), potem jak w ustawieniach
                _vm.FastSensors += on => host.RequestFastSensors(Id, on);
            }
            return new TestsView(_vm, host);
        }

        public void OnShown() => _vm?.EnsureLoaded();

        public void OnSnapshot(Snapshot snapshot) => _vm?.OnSnapshot(snapshot);

        public void Relocalize() => _vm?.Relocalize();

        public bool IsBusy => _vm?.AnyActive == true;

        public void Shutdown()
        {
            try { _vm?.StopAll(); } catch (Exception ex) { Log.Write("Tests shutdown", ex); }
        }

        // osobny proces testu karty graficznej: Watted.exe --gpu-worker (błąd sterownika nie zamyka okna programu)
        public bool IsWorker(string[] args) => GpuWorker.IsWorker(args);

        public int RunWorker(string[] args) => GpuWorker.Run(args);
    }
}
