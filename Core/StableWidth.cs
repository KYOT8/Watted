using System;

namespace Watted.Core
{
    /// <summary>
    /// Szerokość, która nie skacze co sekundę razem z liczbami: rośnie od razu, a maleje dopiero, gdy przez dłuższą chwilę
    /// potrzeba mniej miejsca.
    /// </summary>
    public sealed class StableWidth
    {
        private const int Tolerance = 3;
        private readonly TimeSpan _after;
        private DateTime? _since;
        private int _max;

        public StableWidth(TimeSpan shrinkAfter) => _after = shrinkAfter;

        public int Value { get; private set; }

        public int Of(int width, DateTime now)
        {
            if (width >= Value - Tolerance)
            {
                Value = Math.Max(Value, width);
                _since = null;
            }
            else if (_since == null) (_since, _max) = (now, width);
            else
            {
                _max = Math.Max(_max, width);
                if (now - _since >= _after) (Value, _since) = (_max, null);
            }
            return Value;
        }

        /// <summary>Inna treść: liczy się od nowa.</summary>
        public void Reset() => (Value, _since) = (0, null);
    }
}
