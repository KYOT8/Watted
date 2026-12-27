using System;
using System.Globalization;

namespace Watted.Core
{
    /// <summary>
    /// Harmonogram trybu ciemnego: od której do której godziny Windows ma być ciemny.
    /// Zakres może przechodzić przez północ (np. 20:00-07:00). Same obliczenia - bez rejestru, łatwe do testów.
    /// </summary>
    public static class DarkSchedule
    {
        /// <summary>Krok zmiany godziny w ustawieniach.</summary>
        public const int StepMinutes = 30;

        public static bool TryParse(string? s, out TimeSpan t)
        {
            t = default;
            if (string.IsNullOrWhiteSpace(s)) return false;
            if (!TimeSpan.TryParseExact(s.Trim(), new[] { @"h\:mm", @"hh\:mm" }, CultureInfo.InvariantCulture, out var v)) return false;
            if (v < TimeSpan.Zero || v >= TimeSpan.FromDays(1)) return false;
            t = v;
            return true;
        }

        public static string Format(TimeSpan t) => $"{(int)t.TotalHours:00}:{t.Minutes:00}";

        /// <summary>Godzina z ustawień albo wartość domyślna, gdy zapis jest zły.</summary>
        public static TimeSpan ParseOr(string? s, TimeSpan fallback) => TryParse(s, out var t) ? t : fallback;

        /// <summary>Czy o tej porze ma być ciemno. Ten sam początek i koniec = harmonogram wyłączony (zawsze jasno).</summary>
        public static bool IsDark(TimeSpan now, TimeSpan from, TimeSpan to)
        {
            now = Normalize(now);
            if (from == to) return false;
            return from < to ? now >= from && now < to : now >= from || now < to;
        }

        /// <summary>Przesuwa godzinę o kilka kroków (zawija przez północ).</summary>
        public static TimeSpan Step(TimeSpan t, int steps) => Normalize(t + TimeSpan.FromMinutes(StepMinutes * steps));

        private static TimeSpan Normalize(TimeSpan t)
        {
            long day = TimeSpan.TicksPerDay;
            long ticks = t.Ticks % day;
            if (ticks < 0) ticks += day;
            return new TimeSpan(ticks);
        }
    }
}
