using System;
using System.Windows;
using System.Windows.Threading;

namespace Watted.Core.Modules
{
    /// <summary>
    /// Wskazuje klasę modułu w bibliotece modułu: [assembly: WattedModule(typeof(MojModul))].
    /// </summary>
    [AttributeUsage(AttributeTargets.Assembly, AllowMultiple = false)]
    public sealed class WattedModuleAttribute : Attribute
    {
        public WattedModuleAttribute(Type moduleType) { ModuleType = moduleType; }
        public Type ModuleType { get; }
    }

    /// <summary>
    /// Moduł Watted (np. Testy, Narzędzia): osobna biblioteka w folderze modules\, instalowana opcjonalnie.
    /// Zakładka modułu jest zawsze w menu; bez modułu pokazuje kartę z propozycją pobrania.
    /// </summary>
    public interface IWattedModule
    {
        /// <summary>Identyfikator ("tests", "tools") - taki sam jak w <see cref="ModuleCatalog"/>.</summary>
        string Id { get; }

        /// <summary>Widok zakładki - tworzony raz, gdy moduł zostanie wczytany.</summary>
        FrameworkElement CreateView(IModuleHost host);

        /// <summary>Zakładka została otwarta.</summary>
        void OnShown();

        /// <summary>Nowy odczyt czujników (wątek okna).</summary>
        void OnSnapshot(Snapshot snapshot);

        /// <summary>Zmiana języka.</summary>
        void Relocalize();

        /// <summary>Czy coś trwa (test, sprzątanie...).</summary>
        bool IsBusy { get; }

        /// <summary>Zamykanie programu: wszystko musi się zatrzymać.</summary>
        void Shutdown();
    }

    /// <summary>Moduł, który obsługuje też osobny proces roboczy Watted.exe (np. test karty graficznej).</summary>
    public interface IWorkerModule
    {
        bool IsWorker(string[] args);
        int RunWorker(string[] args);
    }

    /// <summary>Usługi Watted dostępne dla modułów.</summary>
    public interface IModuleHost
    {
        AppSettings Settings { get; }

        /// <summary>Specyfikacja komputera (null, dopóki nie zostanie odczytana w tle).</summary>
        SystemSpecData? Specs { get; }

        Dispatcher Dispatcher { get; }

        /// <summary>Wpis w dzienniku zdarzeń.</summary>
        void AddEvent(string text);

        /// <summary>Czujniki co sekundę (np. w trakcie testu); "owner" pozwala kilku modułom prosić niezależnie.</summary>
        void RequestFastSensors(string owner, bool on);

        /// <summary>Instalacja sterownika PawnIO (ta sama co z banera na górze okna).</summary>
        void InstallPawnIo();

        /// <summary>Krótki komunikat na dole okna (jak po zapisaniu ustawień).</summary>
        void ShowToast(string text);
    }
}
