using System;
using System.Diagnostics;
using System.Threading.Tasks;

namespace Watted.Core
{
    /// <summary>Jak często czytać czujniki: tyle, ile ktoś może zobaczyć.</summary>
    public static class SensorPace
    {
        /// <param name="setting">Odświeżanie z ustawień (s).</param>
        /// <param name="testing">Trwa test, który potrzebuje odczytu co sekundę.</param>
        /// <param name="busy">Moduł pracuje (np. test baterii) - tempo z ustawień także w tle.</param>
        /// <param name="screen">Ekran świeci i nie jest zablokowany.</param>
        /// <param name="open">Okno jest otwarte (nie zminimalizowane i nie w zasobniku) albo działa nakładka w grze.</param>
        /// <param name="widgets">Widżet na pasku albo pulpicie pokazuje odczyty.</param>
        /// <param name="tray">Ikona przy zegarze pokazuje wartość.</param>
        public static int Seconds(int setting, bool testing, bool busy, bool screen, bool open, bool widgets, bool tray)
        {
            if (testing) return 1;
            if (busy) return setting;
            if (!screen) return 30;
            if (open) return setting;
            if (widgets) return Math.Max(setting, 2);
            return tray ? Math.Max(setting, 5) : 10;
        }

        /// <summary>
        /// Kiedy zapytać źródło znowu. Szybkie (do 50 ms) - w swoim rytmie; wolne tak rzadko, żeby czekanie na nie
        /// zajmowało najwyżej 5 % czasu.
        /// </summary>
        public static TimeSpan Next(TimeSpan every, double ms)
        {
            if (ms <= 50) return every;
            var slow = TimeSpan.FromMilliseconds(Math.Min(ms * 20, 60_000));
            return slow > every ? slow : every;
        }
    }

    /// <summary>
    /// Źródło czytane obok głównej pętli (bateria, urządzenia Bluetooth). Gdy odpowiada długo, procesor i karta na nie
    /// nie czekają - pokazujemy ostatni wynik. Używać z jednego wątku.
    /// </summary>
    internal sealed class SideReader<T>
    {
        private readonly string _name;
        private readonly Func<T> _read;
        private Task<(T Value, bool Ok, double Ms)>? _task;
        private long _startedAt, _nextAt;
        private TimeSpan _every;

        public SideReader(string name, T initial, Func<T> read)
        {
            _name = name;
            _read = read;
            Value = initial;
        }

        /// <summary>Ostatni gotowy wynik.</summary>
        public T Value { get; private set; }

        /// <summary>Pierwszy odczyt dopiero za chwilę.</summary>
        public void Delay(TimeSpan by) => _nextAt = Environment.TickCount64 + (long)by.TotalMilliseconds;

        /// <summary>Następny odczyt od razu.</summary>
        public void Hurry() => _nextAt = 0;

        /// <summary>Zaczyna odczyt, jeśli już pora i poprzedni się skończył.</summary>
        public void Start(TimeSpan every, SensorTimes? times = null)
        {
            Collect(times);
            long now = Environment.TickCount64;
            if (_task != null || now < _nextAt) return;
            _every = every;
            _startedAt = now;
            _task = Task.Run(() =>
            {
                var sw = Stopwatch.StartNew();
                try { return (_read(), true, sw.Elapsed.TotalMilliseconds); }
                catch (Exception ex) { Log.Write(_name, ex); return (default(T)!, false, sw.Elapsed.TotalMilliseconds); }
            });
        }

        /// <summary>Bierze wynik, czekając na niego najwyżej podany czas.</summary>
        public T Take(int patienceMs, SensorTimes? times = null)
        {
            if (_task != null && patienceMs > 0) _task.Wait(patienceMs);
            Collect(times);
            return Value;
        }

        private void Collect(SensorTimes? times)
        {
            if (_task is not { IsCompleted: true } t) return;
            _task = null;
            var (value, ok, ms) = t.Result;
            if (ok) Value = value;
            times?.Add(_name, ms);
            // odrobinę wcześniej niż pełny odstęp - inaczej odczyt "co sekundę" wypadałby raz na dwie
            _nextAt = _startedAt + (long)(SensorPace.Next(_every, ms).TotalMilliseconds * 0.9);
        }
    }
}
