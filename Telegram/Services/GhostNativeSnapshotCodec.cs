// Research-only decoder for the proposed private TDLib option. This decoder
// never marks messages read and is not yet integrated into Unigram.
using System;
using System.Collections.Generic;
using System.Globalization;
namespace Telegram.Services
{
    internal static class GhostNativeSnapshotCodec
    {
        internal sealed class Snapshot
        {
            public long ServerCursor { get; set; }
            public long LastMessageId { get; set; }
            public long[] UnreadIds { get; set; }
        }
        public static bool TryParse(string value, out Snapshot snapshot)
        {
            snapshot = null;
            if (string.IsNullOrEmpty(value) || value.Length > 250000) return false;
            var parts = value.Split(':');
            if (parts.Length != 5 || parts[0] != "1"
                || !long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var cursor)
                || !long.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var last)
                || !int.TryParse(parts[3], NumberStyles.None, CultureInfo.InvariantCulture, out var count)
                || cursor <= 0 || last <= 0 || count < 0 || count > 10000) return false;
            var raw = parts[4].Length == 0 ? Array.Empty<string>() : parts[4].Split(',');
            if (raw.Length != count) return false;
            var ids = new List<long>(count);
            long previous = long.MaxValue;
            foreach (var part in raw)
            {
                if (!long.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var id)
                    || id <= cursor || id > last || id >= previous) return false;
                ids.Add(id); previous = id;
            }
            snapshot = new Snapshot { ServerCursor = cursor, LastMessageId = last, UnreadIds = ids.ToArray() };
            return true;
        }
    }
}
