namespace TaskChoir;

internal sealed record AttemptFilter(string? RunId = null, string? AgentId = null, int State = 0, string Text = "")
{
    internal bool All => RunId == null && AgentId == null && State == 0 && Text.Length == 0;
    internal bool Matches(AttemptEntry row)
    {
        bool Includes(string? value) => value?.Contains(Text, StringComparison.OrdinalIgnoreCase) == true;
        var f = row.Facts;
        bool match = State switch
        {
            1 => f.HasReply,
            2 => f.End is CallEnd.Failed or CallEnd.Interrupted or CallEnd.Cancelled || f.ChallengeMatched == false,
            3 => f.ReportedModel == null,
            4 => f.DifferentModel,
            5 => row.Probe,
            _ => true
        };
        if (!match || AgentId != null && row.AgentId != AgentId || RunId != null && row.RunId != RunId) return false;
        return Text.Length == 0 || Includes(row.Name) || Includes(row.Title) ||
            Includes(f.ReportedModel) || Includes(f.RequestedModel) || Includes(f.ModelVersion) ||
            Includes(f.RequestedEffort) || Includes(f.ReportedEffort) || Includes(f.SessionEffort) ||
            Includes(f.Id) || Includes(f.ResponseId) || Includes(f.RequestId) || Includes(f.SessionId) ||
            Includes(f.TurnId) || Includes(f.Client) || Includes(f.Target) || Includes(f.ClientVersion);
    }
}

internal sealed record AttemptPage(List<AttemptEntry> Items, AttemptStats Stats);
internal sealed class HistoryChangedException() : InvalidOperationException("History changed repeatedly during a query.");

internal sealed partial class HistoryCatalog
{
    // Calls from a retried session can fall on either side of the saved rows.
    // Only live calls are sorted in memory. SQLite already orders the other stream.
    private static IEnumerable<AttemptEntry> MergeCalls(IEnumerable<AttemptEntry> live, IEnumerable<AttemptEntry> saved)
    {
        using var cursor = live.OrderByDescending(x => x.Facts.Started)
            .ThenBy(x => x.RunId, StringComparer.OrdinalIgnoreCase).GetEnumerator();
        bool hasLive = cursor.MoveNext();
        foreach (var row in saved)
        {
            while (hasLive && (cursor.Current.Facts.Started > row.Facts.Started ||
                   cursor.Current.Facts.Started == row.Facts.Started &&
                   StringComparer.OrdinalIgnoreCase.Compare(cursor.Current.RunId, row.RunId) < 0))
            {
                yield return cursor.Current;
                hasLive = cursor.MoveNext();
            }
            yield return row;
        }
        while (hasLive) { yield return cursor.Current; hasLive = cursor.MoveNext(); }
    }

    internal AttemptPage AllCalls(int skip, int take) => FindCalls(new(), skip, take, interactive: true)(default);

    private readonly HistoryIndex.ReceiptReuse recentCalls = new();

    private AttemptPage IndexedCalls(HistoryIndex index, AttemptFilter filter, int skip, int take,
        Dictionary<string, AttemptEntry[]> live, CancellationToken token)
    {
        var active = live.Values.SelectMany(rows => rows).ToArray();
        // The protected counters prove that some status filters are empty
        // or cover every row. Do not rescan thousands of encrypted entries
        // when the last running call has just completed.
        bool all = filter.All;
        AttemptStats? savedStats = null;
        if (!all && live.Count == 0 && filter is { RunId: null, AgentId: null, Text.Length: 0, State: 1 or 3 })
        {
            savedStats = index.Stats();
            int matches = filter.State == 1 ? savedStats.Replies : savedStats.Missing;
            if (matches == 0) return new([], new());
            all = matches == savedStats.Count;
        }
        if (all)
        {
            var totals = savedStats ?? index.Stats();
            var replaced = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var key in live.Keys)
            {
                foreach (var old in index.Attempts(key, token: token))
                {
                    replaced.Add(key);
                    totals = totals.Adjust(old.Facts, -1);
                }
            }
            int remaining = totals.Count;
            foreach (var item in active) totals = totals.Adjust(item.Facts);

            // Even if every live call precedes this page, the first saved
            // call needed is at most active.Length ranks earlier. SQLite
            // skips the prefix after excluding superseded session ids.
            int offset = Math.Max(0, skip - active.Length);
            int overlap = skip - offset;
            var window = index.Window(offset, take + overlap, remaining, replaced, token, recentCalls);
            var page = MergeCalls(active, window).Skip(overlap).Take(take).ToList();
            if (page.Count != Math.Clamp(totals.Count - skip, 0, take)) throw new System.IO.InvalidDataException();
            return new(page, totals);
        }
        var stats = new AttemptStats();
        var items = new List<AttemptEntry>(take);
        var saved = index.Attempts(filter.RunId, token: token).Where(r => !live.ContainsKey(r.RunId));
        foreach (var item in MergeCalls(active, saved))
        {
            token.ThrowIfCancellationRequested();
            if (!filter.Matches(item)) continue;
            if (stats.Count >= skip && items.Count < take) items.Add(item);
            stats = stats.Adjust(item.Facts);
        }
        return new(items, stats);
    }

    internal Func<CancellationToken, AttemptPage> FindCalls(AttemptFilter filter, int skip, int take, bool interactive = false)
    {
        if (skip < 0 || take is < 1 or > 100) throw new ArgumentOutOfRangeException();
        FlushIndex();
        bool indexed = UsingIndex;
        var snapshot = SnapshotOrder();
        var live = pinned.Values.Where(r => filter.RunId == null || r.Id == filter.RunId)
            .ToDictionary(r => r.Id, r => AttemptEntry.From(r).ToArray(), StringComparer.OrdinalIgnoreCase);
        foreach (string id in PendingRemovals)
            if (filter.RunId == null || id == filter.RunId) live[id] = [];
        return token =>
        {
            token.ThrowIfCancellationRequested();
            if (indexed)
            {
                // SQLite waits up to 40 ms per lock. Only background searches
                // may reopen and retry. Never keep a cursor between attempts.
                int retries = interactive ? 0 : 3, changes = 0;
                while (true)
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        using var index = new HistoryIndex(IndexPath, interactive: true);
                        long version = index.DataVersion();
                        try
                        {
                            var found = IndexedCalls(index, filter, skip, take, live, token);
                            if (version == index.DataVersion()) return found;
                        }
                        catch (System.IO.InvalidDataException) when (version != index.DataVersion()) { }
                        // A writer committed between batches. Discard the mixed
                        // page and totals. Continuous writes are not corruption.
                        if (++changes == 3) throw new HistoryChangedException();
                    }
                    catch (HistoryBusyException)
                    {
                        token.ThrowIfCancellationRequested();
                        if (retries-- == 0) throw;
                    }
                    catch (Exception e) when (CacheError(e)) { break; }
                }
            }
            // Without SQLite, sort small references. Only reopen the few files
            // on the requested page instead of retaining every session or call.
            IEnumerable<AttemptEntry> From(string id)
            {
                if (live.TryGetValue(id, out var active)) return active;
                try { return AttemptEntry.From(Store.ReadSession(folder, id)); }
                catch (Exception e) when (Store.UnreadableRecord(e)) { return []; }
            }
            var counts = new AttemptStats();
            var refs = new List<(long Started, string Run, string Call)>();
            foreach (var key in snapshot(token).Select(k => k.Id))
            {
                token.ThrowIfCancellationRequested();
                if (filter.RunId != null && !string.Equals(key, filter.RunId, StringComparison.OrdinalIgnoreCase)) continue;
                foreach (var row in From(key).Where(filter.Matches))
                {
                    counts = counts.Adjust(row.Facts);
                    refs.Add((row.Facts.Started.UtcTicks, row.RunId, row.Facts.Id));
                }
            }
            var page = new List<AttemptEntry>(take);
            foreach (var item in refs.OrderByDescending(x => x.Started).ThenBy(x => x.Run, StringComparer.OrdinalIgnoreCase).Skip(skip).Take(take))
            {
                token.ThrowIfCancellationRequested();
                if (From(item.Run).FirstOrDefault(row => row.Facts.Id == item.Call) is { } row) page.Add(row);
            }
            return new(page, counts);
        };
    }
}
