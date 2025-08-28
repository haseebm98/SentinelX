using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Globalization;

namespace CSDashboard.Utils
{
    public static class FeatureStringParser
    {
        public static List<(string feature, double value)> Parse(string s)
        {
            var result = new List<(string, double)>();
            if (string.IsNullOrWhiteSpace(s)) return result;

            var parts = s.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (var p in parts)
            {
                var pair = p.Trim();
                int colon = pair.IndexOf(':');
                if (colon <= 0) continue;
                var feat = pair.Substring(0, colon).Trim();
                var numStr = pair.Substring(colon + 1).Trim();
                if (double.TryParse(numStr, NumberStyles.Any, CultureInfo.InvariantCulture, out double v))
                    result.Add((feat, Math.Abs(v)));
            }
            return result;
        }
    }
}

