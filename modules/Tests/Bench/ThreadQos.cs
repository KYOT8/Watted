using System;
using System.Runtime.InteropServices;

namespace Watted.Module.Tests.Bench
{
    /// <summary>
    /// Procesory hybrydowe (rdzenie P i E, np. Intel Core Ultra, Core 12.–14. gen.): Windows przenosi "mniej ważne"
    /// wątki na wolniejsze rdzenie i obniża im taktowanie (EcoQoS). Wątki testów rezygnują z tego ograniczenia,
    /// żeby wynik był powtarzalny i pokazywał pełną moc. Na starszych Windows wywołanie po prostu nic nie robi.
    /// </summary>
    internal static class ThreadQos
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct PowerThrottlingState
        {
            public uint Version, ControlMask, StateMask;
        }

        private const int ThreadPowerThrottling = 3;               // THREAD_INFORMATION_CLASS
        private const uint CurrentVersion = 1;                     // THREAD_POWER_THROTTLING_CURRENT_VERSION
        private const uint ExecutionSpeed = 1;                     // THREAD_POWER_THROTTLING_EXECUTION_SPEED

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetCurrentThread();

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetThreadInformation(IntPtr thread, int infoClass, ref PowerThrottlingState info, uint size);

        /// <summary>Bieżący wątek: pełna szybkość (bez EcoQoS). Wywoływać na początku wątku testu.</summary>
        public static void FullSpeed()
        {
            if (!OperatingSystem.IsWindows()) return;
            try
            {
                var state = new PowerThrottlingState { Version = CurrentVersion, ControlMask = ExecutionSpeed, StateMask = 0 };
                SetThreadInformation(GetCurrentThread(), ThreadPowerThrottling, ref state, (uint)Marshal.SizeOf<PowerThrottlingState>());
            }
            catch { /* stary Windows - bez znaczenia */ }
        }
    }
}
