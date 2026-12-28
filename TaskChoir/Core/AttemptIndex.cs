using System.IO;

namespace TaskChoir;

internal sealed partial class HistoryIndex
{
    // The UI can request the same page after each queue event. Always
    // re-read its SQLite rows. Reuse only immutable, still-live receipts
    // with byte-identical protected payloads and the same owner.
    internal sealed class ReceiptReuse
    {
        private readonly Lock gate = new();
        private readonly Dictionary<long, (byte[] Bytes, WeakReference<AttemptEntry> Item)> recent = [];
        private const int MaxBytes = 1024 * 1024;
        private int bytes;

        internal AttemptEntry? Find(long key, string owner, byte[] payload)
        {
            lock (gate)
                return recent.TryGetValue(key, out var row) && row.Item.TryGetTarget(out var item) &&
                    string.Equals(item.RunId, owner, StringComparison.OrdinalIgnoreCase) &&
                    payload.AsSpan().SequenceEqual(row.Bytes) ? item : null;
        }

        internal void Remember(long key, byte[] payload, AttemptEntry item)
        {
            if (payload.Length > MaxBytes) return;
            lock (gate)
            {
                if (recent.Remove(key, out var old)) bytes -= old.Bytes.Length;
                if (recent.Count >= 100 || bytes + payload.Length > MaxBytes)
                {
                    recent.Clear();
                    bytes = 0;
                }
                recent.Add(key, (payload, new(item)));
                bytes += payload.Length;
            }
        }
    }

    private sealed record EncodedCall(string Owner, bool Secure, byte[] Payload, long Started, long Row);

    // Keys match attempts_time, with rowid breaking ties within a single
    // session. Never hold a SQLite cursor across DPAPI, filtering or yield.
    private List<EncodedCall> ReadBatch(string? owner, IReadOnlyCollection<string>? exclude,
        EncodedCall? after, int offset, int limit, CancellationToken token, bool reverse)
    {
        List<object> args = [];
        List<string> clauses = [];
        if (owner != null)
        {
            clauses.Add("owner=?");
            args.Add(owner.ToLowerInvariant());
        }
        if (exclude is { Count: > 0 })
        {
            clauses.Add("owner NOT IN (" + string.Join(",", Enumerable.Repeat("?", exclude.Count)) + ")");
            args.AddRange(exclude.Select(id => id.ToLowerInvariant()));
        }
        if (after != null)
        {
            clauses.Add(reverse
                ? "started>=? AND (started>? OR owner<? OR (owner=? AND rowid<?))"
                : "started<=? AND (started<? OR owner>? OR (owner=? AND rowid>?))");
            args.AddRange([after.Started, after.Started, after.Owner, after.Owner, after.Row]);
        }
        string where = clauses.Count == 0 ? "" : "WHERE " + string.Join(" AND ", clauses);
        string order = reverse ? "started,owner DESC,rowid DESC" : "started DESC,owner,rowid";
        using var query = db.Prepare("SELECT owner,secure,entry,started,rowid FROM attempts " + where +
            " ORDER BY " + order + " LIMIT ? OFFSET ?");
        args.Add(limit);
        args.Add(offset);
        query.Bind(args.ToArray());
        var batch = new List<EncodedCall>(limit);
        int bytes = 0;
        while (query.Read())
        {
            token.ThrowIfCancellationRequested();
            var payload = query.Bytes(2);
            batch.Add(new(query.Text(0), query.Number(1) == 1, payload, query.Number(3), query.Number(4)));
            if ((bytes += payload.Length) >= 1024 * 1024) break;
        }
        return batch;
    }

    // Only reverse a bounded window. Global counts come from the protected
    // totals after subtracting superseded rows. Reverse every tie breaker,
    // then restore the public order before merging with live calls.
    internal IEnumerable<AttemptEntry> Window(int offset, int take, int saved, HashSet<string> replaced,
        CancellationToken token, ReceiptReuse reuse)
    {
        int length = Math.Min(take, saved - offset);
        if (length <= 0) return [];
        int fromEnd = saved - offset - length;
        if (fromEnd < offset && length <= 100 && replaced.Count <= 400)
            return Attempts(null, fromEnd, length, token, replaced, reverse: true, reuse: reuse).Reverse();
        return Attempts(null, offset, length, token, replaced, reuse: reuse);
    }

    internal IEnumerable<AttemptEntry> Attempts(string? sessionId, int skip = 0, int take = -1,
        CancellationToken token = default, HashSet<string>? exclude = null, bool reverse = false, ReceiptReuse? reuse = null)
    {
        // Exceptionally large queues must not exceed SQLite's parameter limit.
        bool filterHere = exclude?.Count > 400;
        int offset = filterHere ? 0 : skip;
        EncodedCall? after = null;
        while (take != 0)
        {
            token.ThrowIfCancellationRequested();
            int limit = take < 0 ? 64 : Math.Min(take, 64);
            var batch = ReadBatch(sessionId, filterHere ? null : exclude, after, offset, limit, token, reverse);
            if (batch.Count == 0) yield break;
            offset = 0;
            after = batch[^1];
            foreach (var raw in batch)
            {
                token.ThrowIfCancellationRequested();
                if (filterHere && (exclude!.Contains(raw.Owner) || skip-- > 0)) continue;
                var hit = raw.Secure ? reuse?.Find(raw.Row, raw.Owner, raw.Payload) : null;
                var row = hit;
                if (row == null)
                {
                    AttemptsRead++;
                    row = Decode<AttemptEntry>(raw.Owner, raw.Secure, raw.Payload);
                }
                if (row.Facts?.Valid != true || row.Name == null || row.Title == null || row.AgentId == null ||
                    raw.Started != row.Facts.Started.UtcTicks ||
                    !string.Equals(row.RunId, raw.Owner, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException();
                if (hit == null && raw.Secure) reuse?.Remember(raw.Row, raw.Payload, row);
                yield return row;
                if (take > 0 && --take == 0) yield break;
            }
        }
    }

    internal long DataVersion()
    {
        using var query = db.Prepare("PRAGMA data_version");
        return query.Read() ? query.Number(0) : throw new InvalidDataException();
    }
}
