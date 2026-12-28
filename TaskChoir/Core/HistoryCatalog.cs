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

    internal HistoryCatalog(Store store, int keyLimit = MaxCachedKeys, bool verifyContents = false,
        CancellationToken token = default)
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
                    unreadable = Scan(index, verifyContents, token);
                    UsingIndex = true;
                }
                catch (Exception e) when (!verifyContents && CacheError(e))
                {
                    unreadable = Fallback();
                }
            }
            store.SetHistoryStatus(false, unreadable);
        }
        catch (Exception e) when (!verifyContents && Store.UnreadableRecord(e))
        {
            Count = 0;
            fallback = [];
            store.SetHistoryStatus(true, 0);
        }
    }

    private int Scan(HistoryIndex index, bool verifyContents, CancellationToken token)
    {
        int unreadable = 0, found = 0;
        index.Begin();
        bool upgrade = index.NeedsOutcomeUpgrade();
        // The immediate transaction excludes other writers. An empty index
        // has no stamps to look up when building it for the first time.
        bool empty = index.CountIncluding([]) == 0;
        foreach (var file in Files())
        {
            token.ThrowIfCancellationRequested();
            var id = Path.GetFileNameWithoutExtension(file.Name).ToLowerInvariant();
            var stamp = empty ? null : index.Stamp(id);
            if ((file.Attributes & FileAttributes.ReparsePoint) != 0 || file.Length > TextLimits.RecordBytes)
            {
                if (stamp != null) index.Remove(id);
                unreadable++;
                continue;
            }
            bool changed = stamp != (file.LastWriteTimeUtc.Ticks, file.Length);
            if (verifyContents || changed || upgrade && index.AmbiguousOutcome(id))
            {
                Session run;
                try { run = Read(id); }
                catch (Exception e) when (Store.UnreadableRecord(e))
                {
                    if (stamp != null) index.Remove(id);
                    unreadable++;
                    continue;
                }
                if (changed || verifyContents && !index.Matches(run))
                    index.Put(run, file.LastWriteTimeUtc.Ticks, file.Length, stamp != null);
                else if (!verifyContents) index.UpdateOutcome(run);
            }
            found++;
        }
        Count = index.CountIncluding([]);
        if (Count != found)
        {
            index.RemoveMissing(folder);
            Count = index.CountIncluding([]);
            if (Count != found) throw new InvalidDataException();
        }
        token.ThrowIfCancellationRequested();
        if (upgrade) index.FinishOutcomeUpgrade();
        index.Commit();
        return unreadable;
    }

    internal void Pin(Session run)
    {
        if (run.Temporary) return;
        pendingIndex.Remove(run.Id);
        bool added = !pinned.ContainsKey(run.Id);
        pinned[run.Id] = run;
        if (!added) return;
        if (!UsingIndex)
        {
            if (noIndex) DisableIndex();
            else Count = pinned.Count;
            return;
        }
        long started = Environment.TickCount64;
        try
        {
            using var index = new HistoryIndex(IndexPath, interactive: true);
            if (index.Stamp(run.Id) == null) Count++;
        }
        catch (HistoryBusyException e) { Contention(e, started); }
        catch (Exception e) when (CacheError(e)) { DisableIndex(); }
    }

    internal void Refresh(Session run) => RefreshBatch([run]);

    // Serialize queue completions with batch withdrawal. The owner keeps
    // saved runs pinned until the commit so navigation sees their latest
    // receipts throughout. Only immutable summaries cross to the worker.
    private readonly SemaphoreSlim queueWriter = new(1, 1);

    internal async Task RefreshSavedAsync(IReadOnlyList<Session> batch)
    {
        await queueWriter.WaitAsync();
        try
        {
            if (!UsingIndex || batch.Any(r => !r.Temporary && pinned.GetValueOrDefault(r.Id) != r))
            {
                RefreshBatch(batch);
                return;
            }
            var ready = batch.Where(r => !r.Temporary && !r.Active && !r.SaveFailed).ToArray();
            if (ready.Length == 0) return;
            var entries = ready.Select(r => (Summary: HistoryEntry.From(r), Calls: AttemptEntry.From(r).ToArray())).ToArray();
            var started = Environment.TickCount64;
            try
            {
                await Task.Run(() =>
                {
                    string path = IndexPath;
                    if (!File.Exists(path)) throw new FileNotFoundException();
                    // This connection runs entirely off the owner. A reader
                    // may still be releasing its short cursor after cancellation.
                    using var index = new HistoryIndex(path, write: true);
                    index.Begin();
                    foreach (var (summary, calls) in entries)
                    {
                        var info = new FileInfo(Path.Combine(folder, summary.Id + ".json"));
                        index.Put(summary, calls, info.LastWriteTimeUtc.Ticks, info.Length);
                    }
                    index.Commit();
                });
                // Pin already counted these sessions. A newer job may have
                // been added during I/O, so never replace Count with a snapshot.
                foreach (var r in ready)
                    if (pinned.GetValueOrDefault(r.Id) == r && !r.Active && !r.SaveFailed && !pendingIndex.ContainsKey(r.Id))
                        pinned.Remove(r.Id);
            }
            catch (HistoryBusyException e)
            {
                Contention(e, started);
                foreach (var r in ready)
                    if (pinned.GetValueOrDefault(r.Id) == r && !r.Active && !r.SaveFailed)
                        pendingIndex.TryAdd(r.Id, r);
            }
            catch (Exception e) when (CacheError(e))
            {
                // Preserve the normal missing-file and cache-repair path.
                RefreshBatch(ready.Where(r => pinned.GetValueOrDefault(r.Id) == r).ToArray());
            }
        }
        finally { queueWriter.Release(); }
    }

    internal void RefreshBatch(IReadOnlyList<Session> batch)
    {
        foreach (var run in batch)
        {
            if (run.Temporary) continue;
            if (run.Active || run.SaveFailed) { Pin(run); continue; }
            pendingIndex[run.Id] = run;
        }
        FlushIndex();
    }

    internal void Remove(Session run)
    {
        if (run.Temporary) return;
        pinned.Remove(run.Id);
        pendingIndex[run.Id] = null;
        FlushIndex();
    }

    // A locked derived cache is not a damaged one. Keep the latest change
    // per session and retry on the owner before the next read or update.
    private readonly Dictionary<string, Session?> pendingIndex = new(StringComparer.OrdinalIgnoreCase);
    internal (int Code, long WaitMs, bool Recovered)? LastContention { get; private set; }

    // Deleted originals stay absent from every view while their index
    // rows await a write lock. Never expose a stale title or receipt.
    private IEnumerable<string> PendingRemovals => pendingIndex.Where(kv => kv.Value == null).Select(kv => kv.Key);

    private void Contention(HistoryBusyException error, long started)
    {
        long elapsed = Environment.TickCount64 - started;
        LastContention = (error.Code, elapsed, false);
        System.Diagnostics.Trace.WriteLine($"History index deferred after SQLite {error.Code}, waited {elapsed} ms.");
    }

    private void Recovered()
    {
        if (LastContention is not { Recovered: false } busy || pendingIndex.Count != 0) return;
        LastContention = (busy.Code, busy.WaitMs, true);
        System.Diagnostics.Trace.WriteLine($"History index recovered after SQLite {busy.Code}, waited {busy.WaitMs} ms.");
    }

    private void FlushIndex()
    {
        if (pendingIndex.Count == 0) return;
        foreach (string id in pendingIndex.Keys) pinned.Remove(id);
        if (noIndex) { DisableIndex(); return; }
        var started = Environment.TickCount64;
        try
        {
            if (UsingIndex && !File.Exists(IndexPath)) { DisableIndex(); return; }
            using var index = new HistoryIndex(IndexPath, write: true, interactive: true);
            index.Begin();
            foreach (var (id, run) in pendingIndex)
            {
                if (run == null) { index.Remove(id.ToLowerInvariant()); continue; }
                var info = new FileInfo(Path.Combine(folder, id + ".json"));
                index.Put(run, info.LastWriteTimeUtc.Ticks, info.Length);
            }
            var count = index.CountIncluding(pinned.Keys);
            index.Commit();
            pendingIndex.Clear();
            Count = count;
            UsingIndex = true;
            fallback = null;
            Recovered();
        }
        catch (HistoryBusyException e)
        {
            Contention(e, started);
            foreach (var (id, run) in pendingIndex)
                if (run != null) pinned[id] = run;
        }
        catch (Exception e) when (CacheError(e)) { DisableIndex(); }
    }

    private void DisableIndex()
    {
        pendingIndex.Clear();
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
        try
        {
            if (Guid.TryParseExact(id, "N", out _))
            {
                var run = Read(id);
                // Restoring a backup can preserve both length and mtime.
                // Compare only the opened body, never rewrite its source.
                if (UsingIndex)
                {
                    try
                    {
                        bool matches;
                        using (var index = new HistoryIndex(IndexPath, interactive: true))
                            matches = index.Matches(run);
                        if (!matches) Refresh(run);
                    }
                    catch (Exception e) when (CacheError(e)) { /* Source remains authoritative. */ }
                }
                return run;
            }
        }
        catch (Exception e) when (Store.UnreadableRecord(e)) { }
        throw new InvalidOperationException(T("无法读取这条记录，请检查原文件和目录。", "Cannot read this session. Check the original file and folder."));
    }

    internal List<HistoryEntry> Recent()
    {
        try { return Page(0, 15); }
        catch (HistoryBusyException)
        {
            // The sidebar remains usable during an exclusive lock. The
            // history browser can show the retry prompt for missing rows.
            return pinned.Values.OrderByDescending(r => r.Created).Take(15).Select(HistoryEntry.From).ToList();
        }
    }

    internal List<HistoryEntry> Page(int skip, int take)
    {
        if (skip < 0 || take is < 1 or > 100) throw new ArgumentOutOfRangeException();
        FlushIndex();
        if (UsingIndex)
        {
            long started = Environment.TickCount64;
            try
            {
                using var index = new HistoryIndex(IndexPath, interactive: true);
                var removed = PendingRemovals.ToHashSet(StringComparer.OrdinalIgnoreCase);
                if (LastContention is { Recovered: false })
                {
                    Count = index.CountIncluding(pinned.Keys) - removed.Count(id => index.Stamp(id) != null);
                    Recovered();
                }
                if (pinned.Count == 0 && removed.Count == 0)
                {
                    var rows = index.Page(skip, take);
                    if (rows.Count != Math.Clamp(Count - skip, 0, take))
                        throw new InvalidDataException();
                    return rows;
                }
                // A retry can supersede a row in the middle of a saved page.
                // Fetch the neighborhood and place live jobs at their true ranks.
                int offset = Math.Max(0, skip - pinned.Count);
                var page = index.Page(offset, take + 2 * pinned.Count + removed.Count)
                    .Where(x => !pinned.ContainsKey(x.Id) && !removed.Contains(x.Id))
                    .Concat(pinned.Values.Select(HistoryEntry.From)).ToDictionary(x => x.Id, StringComparer.OrdinalIgnoreCase);
                return Ordered().Skip(skip).Take(take).Select(id => page[id]).ToList();
            }
            catch (HistoryBusyException e) { Contention(e, started); throw; }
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
        FlushIndex();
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
                    catch (HistoryBusyException) { throw; }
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

    internal T ReadAttempts<T>(string? runId, Func<IEnumerable<AttemptEntry>, T> visit) =>
        QueryAttempts(runId, (rows, _) => visit(rows))(default);

    // Capture immutable receipts on the owner. A worker can now resolve member
    // summaries without enumerating mutable agents or active jobs.
    internal Func<CancellationToken, T> QueryAttempts<T>(string? runId, Func<IEnumerable<AttemptEntry>, bool, T> visit)
    {
        FlushIndex();
        bool indexed = UsingIndex;
        bool Wanted(string id) => runId == null || id == runId;
        var order = SnapshotOrder();
        var live = pinned.Values.Where(s => Wanted(s.Id))
            .ToDictionary(r => r.Id, r => AttemptEntry.From(r).ToArray(), StringComparer.OrdinalIgnoreCase);
        var hidden = live.Keys.Concat(PendingRemovals).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return token =>
        {
            token.ThrowIfCancellationRequested();
            if (indexed)
            {
                try
                {
                    using var index = new HistoryIndex(IndexPath, interactive: true);
                    var rows = index.Attempts(runId, token: token).Where(row => !hidden.Contains(row.RunId));
                    return visit(MergeCalls(live.Values.SelectMany(calls => calls), rows), true);
                }
                catch (HistoryBusyException) { throw; }
                catch (Exception e) when (CacheError(e)) { /* Fall back to the source sessions for this read only. */ }
            }
            return visit(ScanCalls(token), false);
        };

        IEnumerable<AttemptEntry> ScanCalls(CancellationToken token)
        {
            foreach (var id in order(token).Select(k => k.Id).Where(Wanted))
            {
                token.ThrowIfCancellationRequested();
                if (live.TryGetValue(id, out var calls))
                {
                    foreach (var attempt in calls) yield return attempt;
                    continue;
                }
                Session session;
                try { session = Store.ReadSession(folder, id); }
                catch (Exception e) when (Store.UnreadableRecord(e)) { continue; }
                foreach (var attempt in AttemptEntry.From(session)) yield return attempt;
            }
        }
    }
}
