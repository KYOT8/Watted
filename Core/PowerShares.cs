using System.Collections.Generic;
using System.Linq;

namespace Watted.Core
{
    /// <summary>Podział mocy między podzespoły (pierścień na stronie głównej).</summary>
    public static class PowerShares
    {
        /// <summary>Udziały 0..1 (podzespoły bez odczytu się nie liczą).</summary>
        public static Dictionary<string, double> Of(IEnumerable<(string Id, double Watts)> items)
        {
            var list = items.Where(i => i.Watts > 0 && double.IsFinite(i.Watts)).ToList();
            double sum = list.Sum(i => i.Watts);
            var r = new Dictionary<string, double>();
            if (sum <= 0) return r;
            foreach (var i in list) r[i.Id] = r.GetValueOrDefault(i.Id) + i.Watts / sum;
            return r;
        }
    }
}
