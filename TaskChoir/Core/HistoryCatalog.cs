using System.IO;
using static TaskChoir.Words;

namespace TaskChoir;

internal sealed partial class HistoryCatalog
{
    // Queued work and failed saves are user data. Keep them alive until
    // persisted. No completed bodies or ordering arrays live in indexed mode.
    private readonly Dictionary<string, Session> pinned = new(StringComparer.OrdinalIgnoreCase);
    private readonly string folder;
    private bool noIndex;
    internal bool UsingIndex { get; private set; }
    internal int Count { get; private set; }
    internal int RecordsRead { get; private set; }
    internal bool HasUnsaved => pinned.Values.Any(r => r.SaveFailed);
    internal Session[] Unsaved() => pinned.Values.Where(r => r.SaveFailed).ToArray();
    internal string IndexPath => HistoryIndex.FilePath(folder);

    private static bool CacheError(Exception e) => Store.UnreadableRecord(e) ||
        e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException or OverflowException;

    internal HistoryCatalog(Store store, int keyLimit = MaxCachedKeys)
    {
        if (keyLimit is < 0 or > MaxCachedKeys) throw new ArgumentOutOfRangeException(nameof(keyLimit));
        this.keyLimit = keyLimit;
        folder = store.History;
        try
        {
            if (!Path.IsPathFullyQualified(folder)) throw new DirectoryNotFoundException();
            int unreadable = 0;
            if (Files().Any() || File.Exists(IndexPath))
            {
                try
                {
                    using var index = new HistoryIndex(IndexPath, write: true);
                    unreadable = Scan(index);
                    UsingIndex = true;
                }
                catch (Exception e) when (CacheError(e))
                {
                    unreadable = Fallback();
                }
            }
            store.SetHistoryStatus(false, unreadable);
        }
        catch (Exception e) when (Store.UnreadableRecord(e))
        {
            Count = 0;
            fallback = [];
            store.SetHistoryStatus(true, 0);
        }
    }

    private int Scan(HistoryIndex index)
    {
        int unreadable = 0, found = 0;
        index.Begin();
        bool upgrade = index.NeedsOutcomeUpgrade();
        foreach (var file in Files())
        {
            var id = Path.GetFileNameWithoutExtension(file.Name).ToLowerInvariant();
            var stamp = index.Stamp(id);
            if ((file.Attributes & FileAttributes.ReparsePoint) != 0 || file.Length > TextLimits.RecordBytes)
            {
                if (stamp != null) index.Remove(id);
                unreadable++;
                continue;
            }
            bool changed = stamp != (file.LastWriteTimeUtc.Ticks, file.Length);
            if (changed || upgrade && index.AmbiguousOutcome(id))
            {
                Session run;
                try { run = Read(id); }
                catch (Exception e) when (Store.UnreadableRecord(e))
                {
                    if (stamp != null) index.Remove(id);
                    unreadable++;
                    continue;
                }
                if (changed) index.Put(run, file.LastWriteTimeUtc.Ticks, file.Length, stamp != null);
                else index.UpdateOutcome(run);
            }
            found++;
        }
        if (index.CountIncluding([]) != found) index.RemoveMissing(folder);
        Count = index.CountIncluding([]);
        if (Count != found) throw new InvalidDataException();
        if (upgrade) index.FinishOutcomeUpgrade();
        index.Commit();
        return unreadable;
    }

    internal void Pin(Session run)
    {
        if (run.Temporary) return;
        bool added = !pinned.ContainsKey(run.Id);
        pinned[run.Id] = run;
        if (!added) return;
        if (!UsingIndex)
        {
            if (noIndex) DisableIndex();
            else Count = pinned.Count;
            return;
        }
        try
        {
            using var index = new HistoryIndex(IndexPath);
            if (index.Stamp(run.Id) == null) Count++;
        }
        catch (Exception e) when (CacheError(e)) { DisableIndex(); }
    }

    internal void Refresh(Session run)
    {
        if (run.Temporary) return;
        if (run.Active || run.SaveFailed) { Pin(run); return; }
        pinned.Remove(run.Id);
        UpdateIndex(index =>
        {
            var info = new FileInfo(Path.Combine(folder, run.Id + ".json"));
            index.Put(run, info.LastWriteTimeUtc.Ticks, info.Length);
        });
    }

    internal void Remove(Session run)
    {
        if (run.Temporary) return;
        pinned.Remove(run.Id);
        UpdateIndex(index => index.Remove(run.Id.ToLowerInvariant()));
    }

    private void UpdateIndex(Action<HistoryIndex> update)
    {
        if (noIndex) { DisableIndex(); return; }
        try
        {
            if (UsingIndex && !File.Exists(IndexPath)) { DisableIndex(); return; }
            using var index = new HistoryIndex(IndexPath, write: true);
            index.Begin();
            update(index);
            var count = index.CountIncluding(pinned.Keys);
            index.Commit();
            Count = count;
            UsingIndex = true;
            fallback = null;
        }
        catch (Exception e) when (CacheError(e)) { DisableIndex(); }
    }

    private void DisableIndex()
    {
        try { Fallback(); }
        catch (Exception e) when (Store.UnreadableRecord(e))
        {
            // A removable folder may disappear while jobs are still open.
            // Never drop unsaved results or try a different destination.
            Count = pinned.Count;
            fallback = pinned.Count <= keyLimit ? pinned.Values.Select(HistoryKey.From).Order().ToArray() : null;
        }
    }

    private Session Read(string id)
    {
        RecordsRead++;
        return Store.ReadSession(folder, id);
    }
    internal Session Open(string id)
    {
        if (pinned.TryGetValue(id, out var live)) return live;
        try { if (Guid.TryParseExact(id, "N", out _)) return Read(id); }
        catch (Exception e) when (Store.UnreadableRecord(e)) { }
        throw new InvalidOperationException(T("无法读取这条记录，请检查原文件和目录。", "Cannot read this session. Check the original file and folder."));
    }

    internal List<HistoryEntry> Page(int skip, int take)
    {
        if (skip < 0 || take is < 1 or > 100) throw new ArgumentOutOfRangeException();
        if (UsingIndex)
        {
            try
            {
                using var index = new HistoryIndex(IndexPath);
                if (pinned.Count == 0)
                {
                    var rows = index.Page(skip, take);
                    if (rows.Count != Math.Clamp(Count - skip, 0, take))
                        throw new InvalidDataException();
                    return rows;
                }
                // A retry can supersede a row in the middle of a saved page.
                // Fetch the neighborhood and place live jobs at their true ranks.
                int offset = Math.Max(0, skip - pinned.Count);
                var page = index.Page(offset, take + 2 * pinned.Count).Where(x => !pinned.ContainsKey(x.Id))
                    .Concat(pinned.Values.Select(HistoryEntry.From)).ToDictionary(x => x.Id, StringComparer.OrdinalIgnoreCase);
                return Ordered().Skip(skip).Take(take).Select(id => page[id]).ToList();
            }
            catch (Exception e) when (CacheError(e) || e is KeyNotFoundException) { DisableIndex(); }
        }
        var result = new List<HistoryEntry>();
        foreach (var id in Ordered().Skip(skip).Take(take))
        {
            try { result.Add(HistoryEntry.From(Open(id))); }
            catch (InvalidOperationException) { }
        }
        return result;
    }

    // Read bodies only on an explicit full-text search. The snapshot contains
    // IDs plus small live previews, never references to mutable running jobs.
    internal Func<CancellationToken, List<HistoryEntry>> Search(string text, int skip, int take,
        HistoryFilter filter = HistoryFilter.All, HistoryScope? scope = null)
    {
        var snapshot = SnapshotOrder();
        bool indexed = UsingIndex && (filter != HistoryFilter.All || scope != null);
        bool blank = string.IsNullOrWhiteSpace(text);
        bool Match(string value) => value.Contains(text, StringComparison.CurrentCultureIgnoreCase);
        bool LabelMatches(string id) => scope?.Marks.GetValueOrDefault(id)?.Alias is { Length: > 0 } alias && Match(alias);
        bool Matches(Session r) => blank || LabelMatches(r.Id) || (scope?.TitlesOnly == true ? Match(r.Title) :
            Match(r.Text) || r.Parts.Any(p => Match(p.Name) || Match(p.Role) || Match(p.Model) || Match(p.Answer)));
        bool Include(HistoryEntry row) => row.Summary.Included(filter) && (scope == null || scope.Includes(row));
        var live = pinned.ToDictionary(x => x.Key, x => Matches(x.Value) ? HistoryEntry.From(x.Value) : null, StringComparer.OrdinalIgnoreCase);
        return token =>
        {
            var result = new List<HistoryEntry>();
            int seen = 0;
            token.ThrowIfCancellationRequested();
            var keys = snapshot(token);
            if (scope?.Favorites == true) keys = keys.Where(k => scope.Includes(k.Id));
            foreach (var batch in keys.Chunk(128))
            {
                token.ThrowIfCancellationRequested();
                Dictionary<string, HistoryEntry>? metadata = null;
                if (indexed)
                {
                    // Release the SQLite cursor before a slow content search or
                    // directory fallback. Live changes supersede cached rows.
                    try
                    {
                        using var index = new HistoryIndex(IndexPath);
                        metadata = index.Summaries(batch, token);
                    }
                    catch (Exception e) when (CacheError(e)) { }
                }
                foreach (var key in batch)
                {
                    token.ThrowIfCancellationRequested();
                    var id = key.Id;
                    if (!live.TryGetValue(id, out var item))
                    {
                        if (metadata != null && metadata.TryGetValue(id, out var row))
                        {
                            if (!Include(row)) continue;
                            if (blank || LabelMatches(id)) item = row;
                            else if (scope?.TitlesOnly == true)
                            {
                                if (!Match(row.Title)) continue;
                                item = row;
                            }
                        }
                        if (item == null)
                        {
                            Session run;
                            try { run = Store.ReadSession(folder, id); }
                            catch (Exception e) when (Store.UnreadableRecord(e)) { continue; }
                            if (Matches(run)) item = HistoryEntry.From(run);
                        }
                    }
                    if (item == null || !Include(item) || seen++ < skip) continue;
                    result.Add(item);
                    if (result.Count == take) return result;
                }
            }
            return result;
        };
    }

    internal IEnumerable<Session> ForCopy() => Ordered().Select(Open);

    internal T ReadAttempts<T>(string? runId, Func<IEnumerable<AttemptEntry>, T> visit)
    {
        bool Wanted(string id) => runId == null || id == runId;
        var live = pinned.Values.Where(x => Wanted(x.Id)).SelectMany(AttemptEntry.From);
        if (UsingIndex)
        {
            try
            {
                using var index = new HistoryIndex(IndexPath);
                return visit(MergeCalls(live, index.Attempts(runId).Where(row => !pinned.ContainsKey(row.RunId))));
            }
            catch (Exception e) when (CacheError(e)) { DisableIndex(); }
        }
        IEnumerable<AttemptEntry> ScanCalls()
        {
            foreach (var id in Ordered().Where(Wanted))
            {
                Session session;
                try { session = Open(id); }
                catch (InvalidOperationException) { continue; }
                foreach (var attempt in AttemptEntry.From(session)) yield return attempt;
            }
        }
        return visit(ScanCalls());
    }
}
