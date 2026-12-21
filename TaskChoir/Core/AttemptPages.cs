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

    internal AttemptPage AllCalls(int skip, int take)
    {
        if (skip < 0 || take is < 1 or > 100) throw new ArgumentOutOfRangeException();
        if (UsingIndex)
        {
            try
            {
                using var index = new HistoryIndex(IndexPath);
                var stats = index.Stats();
                if (pinned.Count == 0)
                {
                    var rows = index.Attempts(null, skip, take).ToList();
                    if (rows.Count != Math.Clamp(stats.Count - skip, 0, take)) throw new System.IO.InvalidDataException();
                    return new(rows, stats);
                }
                var live = pinned.Values.SelectMany(AttemptEntry.From).ToArray();
                foreach (var key in pinned.Keys)
                    foreach (var old in index.Attempts(key)) stats = stats.Adjust(old.Facts, -1);
                foreach (var item in live) stats = stats.Adjust(item.Facts);
                var stored = index.Attempts(null).Where(row => !pinned.ContainsKey(row.RunId));
                return new(MergeCalls(live, stored).Skip(skip).Take(take).ToList(), stats);
            }
            catch (Exception e) when (CacheError(e)) { DisableIndex(); }
        }
        return FindCalls(new(), skip, take)(default);
    }

    internal Func<CancellationToken, AttemptPage> FindCalls(AttemptFilter filter, int skip, int take)
    {
        if (skip < 0 || take is < 1 or > 100) throw new ArgumentOutOfRangeException();
        bool indexed = UsingIndex;
        var snapshot = SnapshotOrder();
        var live = pinned.Values.Where(r => filter.RunId == null || r.Id == filter.RunId)
            .ToDictionary(r => r.Id, r => AttemptEntry.From(r).ToArray(), StringComparer.OrdinalIgnoreCase);
        return token =>
        {
            token.ThrowIfCancellationRequested();
            if (indexed)
            {
                try
                {
                    using var index = new HistoryIndex(IndexPath);
                    var stats = new AttemptStats();
                    var items = new List<AttemptEntry>(take);
                    var saved = index.Attempts(filter.RunId).Where(row => !live.ContainsKey(row.RunId));
                    foreach (var item in MergeCalls(live.Values.SelectMany(x => x), saved))
                    {
                        token.ThrowIfCancellationRequested();
                        if (!filter.Matches(item)) continue;
                        if (stats.Count >= skip && items.Count < take) items.Add(item);
                        stats = stats.Adjust(item.Facts);
                    }
                    return new(items, stats);
                }
                catch (Exception e) when (CacheError(e)) { /* Use the source files below. */ }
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
