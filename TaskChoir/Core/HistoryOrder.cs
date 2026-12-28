using System.IO;

namespace TaskChoir;

// Only used when a directory is read-only or its database is unavailable.
// A GUID and a UTC tick count occupy 24 bytes, with no per-row string objects.
internal readonly record struct HistoryKey(Guid Key, long Created) : IComparable<HistoryKey>
{
    internal string Id => Key.ToString("N");
    internal static HistoryKey From(Session run) => new(Guid.ParseExact(run.Id, "N"), run.Created.UtcTicks);
    public int CompareTo(HistoryKey other)
    {
        int byDate = other.Created.CompareTo(Created);
        return byDate != 0 ? byDate : Key.CompareTo(other.Key);
    }
}

internal sealed partial class HistoryCatalog
{
    internal const int MaxCachedKeys = 65_536;
    private readonly int keyLimit;
    private HistoryKey[]? fallback;
    internal int CachedKeys => fallback?.Length ?? 0;
    internal long CachedKeyBytes => (long)CachedKeys * System.Runtime.CompilerServices.Unsafe.SizeOf<HistoryKey>();

    private IEnumerable<FileInfo> Files() => new DirectoryInfo(folder).EnumerateFiles("*.json")
        .Where(file => Guid.TryParseExact(Path.GetFileNameWithoutExtension(file.Name), "N", out _));

    private IEnumerable<HistoryKey> SourceKeys(HashSet<Guid> live, CancellationToken token, Action? unreadable = null)
    {
        foreach (var file in Files())
        {
            token.ThrowIfCancellationRequested();
            var id = Guid.ParseExact(Path.GetFileNameWithoutExtension(file.Name), "N");
            if (live.Contains(id)) continue;
            HistoryKey key;
            try
            {
                if (unreadable != null) RecordsRead++;
                key = HistoryKey.From(Store.ReadSession(folder, id.ToString("N")));
            }
            catch (Exception e) when (Store.UnreadableRecord(e)) { unreadable?.Invoke(); continue; }
            yield return key;
        }
    }

    // Never cache a truncated directory. If it cannot fit, keep only the
    // count and serve bounded, ordered windows from the original files.
    private int Fallback()
    {
        UsingIndex = false;
        noIndex = true;
        int unreadable = 0;
        var items = new List<HistoryKey>();
        var active = pinned.Values.Select(HistoryKey.From).ToArray();
        int count = 0;
        foreach (var key in SourceKeys(active.Select(x => x.Key).ToHashSet(), default, () => unreadable++).Concat(active))
        {
            if (++count <= keyLimit) items.Add(key);
        }
        Count = count;
        fallback = count <= keyLimit ? items.ToArray() : null;
        if (fallback != null) Array.Sort(fallback);
        return unreadable;
    }

    private static readonly IComparer<HistoryKey> LatestLast = Comparer<HistoryKey>.Create((a, b) => b.CompareTo(a));

    private IEnumerable<HistoryKey> WindowsFromFiles(HashSet<Guid> live, HistoryKey? after, CancellationToken token)
    {
        // Keep only the next window, even on an arbitrarily large unindexed
        // share. Repeated scans trade speed for a bounded fallback.
        int size = Math.Max(512, keyLimit);
        while (true)
        {
            var window = new PriorityQueue<HistoryKey, HistoryKey>(LatestLast);
            foreach (var key in SourceKeys(live, token))
            {
                if (after is { } previous && key.CompareTo(previous) <= 0) continue;
                if (window.Count < size) window.Enqueue(key, key);
                else if (key.CompareTo(window.Peek()) < 0) window.DequeueEnqueue(key, key);
            }
            if (window.Count == 0) yield break;
            var page = new HistoryKey[window.Count];
            for (int i = page.Length - 1; i >= 0; i--) page[i] = window.Dequeue();
            foreach (var key in page) yield return key;
            if (page.Length < size) yield break;
            after = page[^1];
        }
    }

    private IEnumerable<HistoryKey> SavedKeys(bool indexed, HashSet<Guid> live, CancellationToken token)
    {
        HistoryKey? after = null;
        while (indexed)
        {
            token.ThrowIfCancellationRequested();
            List<HistoryKey> page;
            try
            {
                // Close each cursor before reading any bodies. A lengthy
                // content search must not hold the writer's SQLite lock.
                using var index = new HistoryIndex(IndexPath);
                page = index.KeysAfter(after);
                var previous = after;
                foreach (var entry in page)
                {
                    if (previous is { } prior && entry.CompareTo(prior) <= 0) throw new InvalidDataException();
                    previous = entry;
                }
            }
            catch (HistoryBusyException) { throw; }
            catch (Exception e) when (CacheError(e)) { break; }
            foreach (var entry in page)
                if (!live.Contains(entry.Key)) yield return entry;
            if (page.Count < 512) yield break;
            after = page[^1];
        }
        foreach (var entry in WindowsFromFiles(live, after, token)) yield return entry;
    }

    // No mutable job references leave the UI thread. A queued or failed save
    // supersedes its earlier disk version at the correct chronological rank.
    private Func<CancellationToken, IEnumerable<HistoryKey>> SnapshotOrder()
    {
        if (fallback is { } order) return _ => order;
        var active = pinned.Values.Select(HistoryKey.From).Order().ToArray();
        // Before the first job finishes there may be no database at all,
        // and the drive may be disconnected while that job is running.
        if (Count == active.Length && LastContention is not { Recovered: false }) return _ => active;
        var live = active.Select(entry => entry.Key).ToHashSet();
        foreach (var id in PendingRemovals) live.Add(Guid.ParseExact(id, "N"));
        bool indexed = UsingIndex;
        IEnumerable<HistoryKey> ReadOrder(CancellationToken token)
        {
            int next = 0;
            foreach (var key in SavedKeys(indexed, live, token))
            {
                while (next < active.Length && active[next].CompareTo(key) < 0) yield return active[next++];
                yield return key;
            }
            while (next < active.Length) yield return active[next++];
        }
        return ReadOrder;
    }

    private IEnumerable<string> Ordered() => SnapshotOrder()(default).Select(key => key.Id);
}
