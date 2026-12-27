using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Watted.Core
{
    /// <summary>Ile trwa odczyt z każdego źródła - do dziennika, żeby było widać, które jest wolne.</summary>
    internal sealed class SensorTimes
    {
        private sealed class Entry { public double Sum, Max; public int Count; }
        private readonly Dictionary<string, Entry> _all = new();

        public void Add(string source, double ms)
        {
            // komputer spał w trakcie: taki pomiar nic nie mówi
            if (ms > 60_000) return;
            if (!_all.TryGetValue(source, out var e)) _all[source] = e = new Entry();
            e.Sum += ms;
            e.Count++;
            if (ms > e.Max) e.Max = ms;
        }

        /// <summary>Np. "grafika 320/410 ms ×12, bateria 2/5 ms ×60" (średnio/najdłużej, ile razy) - od najwolniejszego.</summary>
        public override string ToString() => string.Join(", ", _all.OrderByDescending(p => p.Value.Sum / p.Value.Count)
            .Select(p => string.Format(CultureInfo.InvariantCulture, "{0} {1:0}/{2:0} ms ×{3}", p.Key, p.Value.Sum / p.Value.Count, p.Value.Max, p.Value.Count)));

        public void Clear() => _all.Clear();
    }
}
