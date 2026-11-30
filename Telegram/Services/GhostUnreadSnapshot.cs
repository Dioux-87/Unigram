// Experimental local bookkeeping. Not connected to the UI or TDLib yet.
// Completeness must be established by the caller, not inferred from a matching count.
using System.Collections.Generic;

namespace Telegram.Services
{
    internal sealed class GhostUnreadSnapshot
    {
        private readonly object _gate = new();
        private readonly HashSet<long> _unread = new();
        private readonly HashSet<long> _seen = new();
        private long _revision;
        private bool _complete;

        public long Revision { get { lock (_gate) return _revision; } }

        // Called on a new message, deletion, server read, reconnect, or other relevant update.
        // A scan started before that update must not overwrite a newer snapshot.
        public void Invalidate()
        {
            lock (_gate)
            {
                _complete = false;
                _revision++;
            }
        }

        public bool TryReplaceUnread(long startRevision, IEnumerable<long> ids, bool complete)
        {
            lock (_gate)
            {
                // A stale scan must not invalidate a newer successfully installed snapshot.
                if (startRevision != _revision) return false;
                if (!complete)
                {
                    _complete = false;
                    return false;
                }
                _unread.Clear();
                foreach (var id in ids)
                {
                    if (id > 0) _unread.Add(id);
                }
                _seen.IntersectWith(_unread);
                _complete = true;
                // Accept only one scan per revision: another scan that began at
                // the same revision may describe a different point in time.
                _revision++;
                return true;
            }
        }

        public void MarkViewed(IEnumerable<long> ids)
        {
            lock (_gate)
            {
                // Retain visible IDs even before an unread snapshot has been built.
                // Pruning can leave an already-viewed message counted as unread, but
                // must never make an unseen message disappear from the count.
                foreach (var id in ids)
                {
                    if (id > 0) _seen.Add(id);
                }
                if (_seen.Count > 10000)
                {
                    _seen.Clear();
                    _complete = false;
                    _revision++;
                }
            }
        }

        // False means the caller must display TDLib's original count.
        public bool TryGetCount(int serverUnreadCount, out int count)
        {
            lock (_gate)
            {
                count = serverUnreadCount;
                if (!_complete || serverUnreadCount < 0 || _unread.Count != serverUnreadCount)
                {
                    return false;
                }
                // Viewed history can include outgoing or already server-read messages.
                // Subtract only IDs that are also in the verified unread snapshot.
                var seenUnread = 0;
                foreach (var id in _seen)
                {
                    if (_unread.Contains(id)) seenUnread++;
                }
                count = _unread.Count - seenUnread;
                return true;
            }
        }
    }
}
