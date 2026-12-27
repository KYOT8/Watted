using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;

namespace Watted.Core
{
    /// <summary>
    /// Czasy kolejnych etapów startu (od uruchomienia procesu), zapisywane do logu jednym wierszem,
    /// gdy okno jest już widoczne i przyszedł pierwszy odczyt czujników. Pozwala sprawdzić, co spowalnia start.
    /// </summary>
    internal static class StartupTrace
    {
        private static readonly object Gate = new();
        private static readonly List<string> Marks = new();
        private static readonly DateTime ProcessStart = GetProcessStart();
        private static bool _window, _read, _written;

        private static DateTime GetProcessStart()
        {
            try { using var p = Process.GetCurrentProcess(); return p.StartTime; }
            catch { return DateTime.Now; }
        }

        public static double Elapsed => (DateTime.Now - ProcessStart).TotalMilliseconds;

        /// <summary>Etap startu: zapisuje czas od uruchomienia procesu.</summary>
        public static void Mark(string what)
        {
            lock (Gate)
            {
                if (_written) return;
                Marks.Add(what + " " + Elapsed.ToString("0", CultureInfo.InvariantCulture));
            }
        }

        /// <summary>Okno pokazane (albo start schowany w zasobniku).</summary>
        public static void WindowReady(string what)
        {
            Mark(what);
            lock (Gate) _window = true;
            TryWrite();
        }

        /// <summary>Pierwszy pełny odczyt czujników gotowy.</summary>
        public static void FirstRead(string what)
        {
            Mark(what);
            lock (Gate) _read = true;
            TryWrite();
        }

        private static void TryWrite()
        {
            string line;
            lock (Gate)
            {
                if (_written || !_window || !_read) return;
                _written = true;
                line = "perf start fazy (ms od uruchomienia): " + string.Join(", ", Marks);
            }
            Log.Write(line + " | " + RuntimeStats());
        }

        /// <summary>Krótko o pracy środowiska .NET: kompilacja JIT i odśmiecanie pamięci.</summary>
        public static string RuntimeStats()
        {
            try
            {
                var c = CultureInfo.InvariantCulture;
                return string.Format(c, "JIT {0} metod / {1:0} ms, GC {2}/{3}/{4}, sterta {5} MB",
                    System.Runtime.JitInfo.GetCompiledMethodCount(),
                    System.Runtime.JitInfo.GetCompilationTime().TotalMilliseconds,
                    GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2),
                    GC.GetTotalMemory(false) / 1048576);
            }
            catch { return ""; }
        }
    }
}
