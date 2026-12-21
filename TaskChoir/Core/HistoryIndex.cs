using System.IO;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;

namespace TaskChoir;

internal sealed record HistoryEntry(string Id, DateTimeOffset Created, string Title, string Members, HistoryMode Storage,
    bool Offline, Step? Status, bool Probe, int Matched, int Total)
{
    public SessionOutcome? Outcome { get; init; }
    internal SessionStatus Summary => new(Status, Outcome ?? SessionOutcome.General);
    internal static HistoryEntry From(Session run)
    {
        var summary = SessionStatus.From(run);
        return new(run.Id, run.Created, run.Title,
            string.Join("   ·   ", run.Parts.Where(p => p.Phase is Phase.Work or Phase.Planning).Select(p => Words.Short(p.Name, 80))),
            run.Storage, run.Offline, summary.StepStatus, run.Probe, run.Matched, run.Parts.Count) { Outcome = summary.Outcome };
    }
}

internal sealed record AttemptEntry(string RunId, string Title, bool Probe, string PartId, string Name,
    string AgentId, Phase Phase, CallFacts Facts)
{
    internal static IEnumerable<AttemptEntry> From(Session run)
    {
        string title = run.Title;
        foreach (var part in run.Parts)
            foreach (var call in part.Calls)
                yield return new(run.Id, title, run.Probe, part.Id, part.Name, part.AgentId, part.Phase, call.Data);
    }
}

internal sealed record AttemptStats(int Count = 0, int Replies = 0, int Missing = 0)
{
    internal AttemptStats Adjust(CallFacts f, int delta = 1) => new(
        Count + delta, Replies + (f.HasReply ? delta : 0), Missing + (f.ReportedModel == null ? delta : 0));
}

// This is a disposable, derived index. Session JSON and its DPAPI envelope
// remain authoritative. No brief body, answer, role text, path or partial is
// serialized into the index. A short title is sufficient for the list.
internal sealed class HistoryIndex : IDisposable
{
    private const int AppId = 0x54434831;
    private readonly HistoryDatabase db;
    private HistoryDatabase.Statement? insert, remove, removeCalls, addCall, stamp, legacy;
    private AttemptStats? dirty;
    internal int AttemptsRead { get; private set; }
    internal static string FilePath(string folder) => CachePath(folder, "history-v1", ".sqlite");
    internal static string CachePath(string folder, string prefix, string extension)
    {
        using var user = WindowsIdentity.GetCurrent();
        string suffix = CallFacts.Digest(user.User!.Value)[..16];
        return Path.Combine(folder, ".taskchoir-cache", prefix + "-" + suffix + extension);
    }

    internal static void CheckPath(string path, bool write)
    {
        var parent = new DirectoryInfo(Path.GetDirectoryName(path)!);
        if (!parent.Exists && write && parent.Parent?.Exists == true) parent.Create();
        if (!parent.Exists || (parent.Attributes & FileAttributes.ReparsePoint) != 0 ||
            new FileInfo(path).LinkTarget != null) throw new IOException("Index folder unavailable.");
    }

    internal HistoryIndex(string path, bool write = false)
    {
        CheckPath(path, write);
        bool create = write && !File.Exists(path);
        db = new HistoryDatabase(path, write);
        try
        {
            if (create)
            {
                db.Execute("BEGIN IMMEDIATE");
                db.Execute($"PRAGMA application_id={AppId}");
                db.Execute("PRAGMA user_version=1");
                db.Execute("CREATE TABLE sessions (id TEXT PRIMARY KEY, modified INTEGER, size INTEGER, created INTEGER, secure INTEGER, entry BLOB)");
                db.Execute("CREATE INDEX recent ON sessions(created DESC, id)");
                db.Execute("CREATE TABLE attempts (owner TEXT, started INTEGER, secure INTEGER, entry BLOB)");
                db.Execute("CREATE INDEX attempts_owner ON attempts(owner)");
                db.Execute("CREATE INDEX attempts_time ON attempts(started DESC,owner)");
                db.Execute("CREATE TABLE totals (id TEXT PRIMARY KEY, secure INTEGER, entry BLOB)");
                WriteStats(new());
                db.Execute("COMMIT");
            }
            using var tag = db.Prepare("PRAGMA application_id");
            if (!tag.Read() || tag.Number(0) != AppId) throw new InvalidDataException("Unexpected history cache type.");
        }
        catch { db.Dispose(); throw; }
    }

    internal void Begin() => db.Execute("BEGIN IMMEDIATE");

    // Upgrade the derived status inside the existing scan transaction. Old
    // complete plain sessions cannot be file projects. Do not reread them.
    internal bool NeedsOutcomeUpgrade()
    {
        using var query = db.Prepare("PRAGMA user_version");
        if (!query.Read()) throw new InvalidDataException();
        return query.Number(0) switch { 0 => true, 1 => false, _ => throw new InvalidDataException() };
    }

    internal bool AmbiguousOutcome(string id)
    {
        var query = legacy ??= db.Prepare("SELECT id,secure,entry FROM sessions WHERE id=?");
        query.Bind(id);
        if (!query.Read()) throw new InvalidDataException();
        var row = ReadSummary(query);
        if (query.Read()) throw new InvalidDataException();
        return row.Outcome == null && !row.Probe && (row.Status is null or Step.Cancelled ||
            row.Storage == HistoryMode.Encrypted && row.Status == Step.Done);
    }

    internal void UpdateOutcome(Session run)
    {
        var key = run.Id.ToLowerInvariant();
        bool secure = run.Storage == HistoryMode.Encrypted;
        db.Execute("UPDATE sessions SET entry=? WHERE id=? AND secure=?",
            Encode(HistoryEntry.From(run), key, secure), key, secure);
    }

    internal void FinishOutcomeUpgrade() => db.Execute("PRAGMA user_version=1");
    internal void Commit()
    {
        if (dirty != null) WriteStats(dirty);
        db.Execute("COMMIT");
        dirty = null;
    }

    // Aggregate counters include encrypted records. Keep them in a single
    // protected row, atomically updated with the sessions that they describe.
    private void WriteStats(AttemptStats value) =>
        db.Execute("INSERT OR REPLACE INTO totals VALUES('calls',1,?)", Encode(value, "calls", true));

    internal AttemptStats Stats()
    {
        if (dirty != null) return dirty;
        using var query = db.Prepare("SELECT id,secure,entry FROM totals WHERE id='calls'");
        if (!query.Read() || query.Number(1) != 1) throw new InvalidDataException();
        var stats = Decode<AttemptStats>(query);
        if (stats.Count < 0 || stats.Replies < 0 || stats.Missing < 0 ||
            stats.Replies > stats.Count || stats.Missing > stats.Count) throw new InvalidDataException();
        return stats;
    }

    private static byte[] Entropy(string id) => Encoding.UTF8.GetBytes("TaskChoir.Index.v1/" + id.ToLowerInvariant());

    private static byte[] Encode<T>(T entry, string id, bool secure)
    {
        var data = JsonSerializer.SerializeToUtf8Bytes(entry, Store.Compact);
        if (!secure) return data;
        try { return ProtectedData.Protect(data, Entropy(id), DataProtectionScope.CurrentUser); }
        finally { CryptographicOperations.ZeroMemory(data); }
    }
    private static T Decode<T>(HistoryDatabase.Statement row) where T : class
    {
        byte[] data = row.Bytes(2);
        bool secure = row.Number(1) == 1;
        if (secure) data = ProtectedData.Unprotect(data, Entropy(row.Text(0)), DataProtectionScope.CurrentUser);
        try { return JsonSerializer.Deserialize<T>(data, Store.Compact) ?? throw new InvalidDataException(); }
        finally { if (secure) CryptographicOperations.ZeroMemory(data); }
    }

    internal (long Modified, long Size)? Stamp(string id)
    {
        var query = stamp ??= db.Prepare("SELECT modified,size FROM sessions WHERE id=?");
        query.Bind(id.ToLowerInvariant());
        if (!query.Read()) return null;
        var row = (query.Number(0), query.Number(1));
        if (query.Read()) throw new InvalidDataException();
        return row;
    }

    internal int CountIncluding(IEnumerable<string> live)
    {
        using var query = db.Prepare("SELECT count(*) FROM sessions");
        if (!query.Read()) throw new InvalidDataException();
        return checked((int)query.Number(0) + live.Count(id => Stamp(id) == null));
    }

    // Compare paths in bounded batches. Close the cursor before deleting any
    // stale rows, as SQLite does not guarantee scan order across mutations.
    internal void RemoveMissing(string folder)
    {
        string cursor = "";
        while (true)
        {
            List<string> missing = [];
            int count = 0;
            using (var query = db.Prepare("SELECT id FROM sessions WHERE id>? ORDER BY id LIMIT 512"))
            {
                query.Bind(cursor);
                while (query.Read())
                {
                    cursor = query.Text(0);
                    if (!Guid.TryParseExact(cursor, "N", out _)) throw new InvalidDataException();
                    if (!File.Exists(Path.Combine(folder, cursor + ".json"))) missing.Add(cursor);
                    count++;
                }
            }
            foreach (var id in missing) Remove(id);
            if (count < 512) return;
        }
    }

    internal List<HistoryKey> KeysAfter(HistoryKey? after)
    {
        using var query = db.Prepare("SELECT id,created FROM sessions " +
            (after == null ? "" : "WHERE created<=? AND (created<? OR id>?) ") +
            "ORDER BY created DESC,id LIMIT 512");
        if (after is { } previous) query.Bind(previous.Created, previous.Created, previous.Id);
        List<HistoryKey> result = [];
        while (query.Read()) result.Add(new(Guid.ParseExact(query.Text(0), "N"), query.Number(1)));
        return result;
    }

    internal void Remove(string id)
    {
        foreach (var row in Attempts(id)) dirty = Stats().Adjust(row.Facts, -1);
        (remove ??= db.Prepare("DELETE FROM sessions WHERE id=?")).Execute(id);
        (removeCalls ??= db.Prepare("DELETE FROM attempts WHERE owner=?")).Execute(id);
    }

    internal void Put(Session run, long modified, long size, bool replace = true)
    {
        if (run.Temporary || run.Active) throw new InvalidOperationException("Only inactive persisted sessions are indexed.");
        string key = run.Id.ToLowerInvariant();
        bool secure = run.Storage == HistoryMode.Encrypted;
        if (replace) Remove(key);
        (insert ??= db.Prepare("INSERT INTO sessions VALUES(?,?,?,?,?,?)")).Execute(
            key, modified, size, run.Created.UtcTicks, secure, Encode(HistoryEntry.From(run), key, secure));
        foreach (var entry in AttemptEntry.From(run))
        {
            (addCall ??= db.Prepare("INSERT INTO attempts VALUES(?,?,?,?)")).Execute(
                key, entry.Facts.Started.UtcTicks, secure, Encode(entry, key, secure));
            dirty = Stats().Adjust(entry.Facts);
        }
    }

    private static HistoryEntry ReadSummary(HistoryDatabase.Statement query)
    {
        var entry = Decode<HistoryEntry>(query);
        if (entry.Title == null || entry.Members == null || entry.Storage == HistoryMode.Temporary ||
            !Enum.IsDefined(entry.Storage) || (entry.Storage == HistoryMode.Encrypted) != (query.Number(1) == 1) ||
            entry.Outcome is { } outcome && !Enum.IsDefined(outcome) ||
            entry.Status is { } step && !Enum.IsDefined(step) ||
            !Guid.TryParseExact(entry.Id, "N", out _) ||
            !string.Equals(entry.Id, query.Text(0), StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException();
        return entry;
    }

    internal Dictionary<string, HistoryEntry> Summaries(HistoryKey[] keys, CancellationToken token)
    {
        if (keys.Length is < 1 or > 256) throw new ArgumentOutOfRangeException(nameof(keys));
        // Bind a bounded batch so one page uses one SQLite read transaction.
        // The caller restores chronological order and overlays any live rows.
        string slots = string.Join(",", Enumerable.Repeat("?", keys.Length));
        using var query = db.Prepare("SELECT id,secure,entry FROM sessions WHERE id IN (" + slots + ")");
        query.Bind(keys.Select(k => (object)k.Id).ToArray());
        var result = new Dictionary<string, HistoryEntry>(StringComparer.OrdinalIgnoreCase);
        while (query.Read())
        {
            token.ThrowIfCancellationRequested();
            var row = ReadSummary(query);
            result.Add(row.Id, row);
        }
        return result;
    }

    internal List<HistoryEntry> Page(int skip, int take)
    {
        var rows = new List<HistoryEntry>();
        using var query = db.Prepare("SELECT id,secure,entry FROM sessions ORDER BY created DESC,id LIMIT ? OFFSET ?");
        query.Bind(take, skip);
        while (query.Read()) rows.Add(ReadSummary(query));
        return rows;
    }

    internal IEnumerable<AttemptEntry> Attempts(string? sessionId, int skip = 0, int take = -1)
    {
        using var query = db.Prepare("SELECT owner,secure,entry FROM attempts " +
            (sessionId != null ? "WHERE owner=? " : "") + "ORDER BY started DESC,owner,rowid LIMIT ? OFFSET ?");
        if (sessionId != null) query.Bind(sessionId.ToLowerInvariant(), take, skip);
        else query.Bind(take, skip);
        while (query.Read())
        {
            AttemptsRead++;
            var row = Decode<AttemptEntry>(query);
            if (row.Facts?.Valid != true || row.Name == null || row.Title == null || row.AgentId == null ||
                !string.Equals(row.RunId, query.Text(0), StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException();
            yield return row;
        }
    }
    public void Dispose()
    {
        stamp?.Dispose();
        insert?.Dispose();
        remove?.Dispose();
        legacy?.Dispose();
        removeCalls?.Dispose();
        addCall?.Dispose();
        db.Dispose();
    }
}
