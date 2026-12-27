using System;
using System.Runtime;
using System.Runtime.InteropServices;

namespace Watted.Core
{
    /// <summary>
    /// Oddaje systemowi pamięć, której program w tej chwili nie potrzebuje (okno schowane w zasobniku
    /// albo zminimalizowane): jednorazowe uporządkowanie sterty .NET i zwolnienie nieużywanych stron.
    /// Strony, których program dalej używa (odczyt czujników, widżety), wracają same i od razu.
    /// </summary>
    internal static class MemoryTrim
    {
        public static void Now()
        {
            try
            {
                long before = Private();
                GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
                GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
                GC.WaitForPendingFinalizers();
                // drugi raz już po finalizatorach; "Aggressive" oddaje systemowi wszystkie wolne strony sterty
                GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
                SetProcessWorkingSetSize(GetCurrentProcess(), (IntPtr)(-1), (IntPtr)(-1));
                var gc = GC.GetGCMemoryInfo();
                Log.Write($"perf: praca w tle - pamięć prywatna {before / 1048576} MB -> {Private() / 1048576} MB, " +
                          $"sterta .NET {gc.TotalCommittedBytes / 1048576} MB, w RAM {Environment.WorkingSet / 1048576} MB");
            }
            catch (Exception ex) { Log.Write("Memory trim", ex); }
        }

        private static long Private()
        {
            using var p = System.Diagnostics.Process.GetCurrentProcess();
            return p.PrivateMemorySize64;
        }

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetCurrentProcess();

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetProcessWorkingSetSize(IntPtr process, IntPtr min, IntPtr max);
    }
}
