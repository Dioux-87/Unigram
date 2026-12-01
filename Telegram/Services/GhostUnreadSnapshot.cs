// Experimental display-only local bookkeeping.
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

        // A cache eviction makes data less accessible but does not change which
        // messages are unread on Telegram. Real deletions must invalidate.
        public void OnMessagesDeleted(bool fromCache)
        {
            if (!fromCache) Invalidate();
        }

        // Clear both unread and viewed IDs when a Ghost session is reset. Keep
        // the revision monotonic so scans from before the reset cannot commit.
        public void Reset()
        {
            lock (_gate)
            {
                _unread.Clear();
                _seen.Clear();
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
                // Build separately: a failing or interrupted enumeration must not
                // leave a partial set marked complete as if it were authoritative.
                var replacement = new HashSet<long>();
                foreach (var id in ids)
                {
                    if (id > 0) replacement.Add(id);
                }
                _unread.Clear();
                _unread.UnionWith(replacement);
                // Do not discard observed IDs absent from this snapshot. A visible
                // message can be observed before its unread-count update arrives.
                // Intersect only while calculating, so that such a message remains
                // seen if it appears in a later authoritative snapshot.
                _complete = true;
                // Accept only one scan per revision: another scan that began at
                // the same revision may describe a different point in time.
                _revision++;
                return true;
            }
        }

        public bool MarkViewed(IEnumerable<long> ids)
        {
            lock (_gate)
            {
                var changed = false;
                // Retain visible IDs even before an unread snapshot has been built.
                // Pruning may overcount, but must not hide an unseen message.
                foreach (var id in ids)
                {
                    if (id > 0) changed |= _seen.Add(id);
                }
                if (_seen.Count > 10000)
                {
                    _seen.Clear();
                    _complete = false;
                    _revision++;
                    changed = true;
                }
                return changed;
            }
        }

        public bool HasViewed(long id)
        {
            lock (_gate) return id > 0 && _seen.Contains(id);
        }

        public long[] GetViewedIds()
        {
            lock (_gate)
            {
                var result = new long[_seen.Count];
                _seen.CopyTo(result);
                return result;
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
