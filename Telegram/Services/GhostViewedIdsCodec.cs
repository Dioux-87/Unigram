// Portable bounded persistence format. Dropping IDs can only overcount unread.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
namespace Telegram.Services
{
    internal static class GhostViewedIdsCodec
    {
        public const int Limit = 256;
        public static string Encode(IEnumerable<long> ids)
        {
            return "1:" + string.Join(",", ids.Where(id => id > 0).Distinct().OrderByDescending(id => id).Take(Limit)
                .Select(id => id.ToString(CultureInfo.InvariantCulture)));
        }
        public static bool TryDecode(string data, out long[] ids)
        {
            ids = Array.Empty<long>();
            if (string.IsNullOrEmpty(data) || data.Length > 6000 || !data.StartsWith("1:", StringComparison.Ordinal)) return false;
            if (data.Length == 2) return true;
            var parts = data.Substring(2).Split(',');
            if (parts.Length > Limit) return false;
            var result = new long[parts.Length];
            var last = long.MaxValue;
            for (var i = 0; i < parts.Length; i++)
            {
                if (!long.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out var id)
                    || id <= 0 || id >= last) return false;
                result[i] = id;
                last = id;
            }
            ids = result;
            return true;
        }
    }
}
