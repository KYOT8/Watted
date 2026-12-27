using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Watted.Core
{
    /// <summary>Liczby do wyboru zapisane jednym tekstem: "0,4,8,40=PzRadiusFull" (po "=" klucz nazwy w tłumaczeniach).</summary>
    public static class NumberChoices
    {
        /// <summary>Wartości z tekstu i - gdy jej tam nie ma - obecna, w kolejności rosnącej.</summary>
        public static List<(int Value, string? Name)> Parse(string? values, int current)
        {
            var list = new List<(int Value, string? Name)>();
            foreach (var part in (values ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                int eq = part.IndexOf('=');
                if (int.TryParse(eq < 0 ? part : part[..eq], NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) && list.All(x => x.Value != v))
                    list.Add((v, eq < 0 ? null : part[(eq + 1)..]));
            }
            if (list.Count > 0 && current != int.MinValue && list.All(x => x.Value != current)) list.Add((current, null));
            return list.OrderBy(x => x.Value).ToList();
        }
    }
}
