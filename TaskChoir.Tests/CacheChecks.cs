using System.Diagnostics;
using System.IO;

namespace TaskChoir.Tests;

internal static partial class Checks
{
    private static void TestOrderCapacity(bool fullSize)
    {
        var timer = Stopwatch.StartNew();
        int capacity = fullSize ? HistoryCatalog.MaxCachedKeys : 512;
        int total = capacity + 17;
        var store = new Store(Path.Combine(sandbox, "cache-capacity"));
        var date = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        static string Id(int n) => new Guid(n, 0, 0, new byte[8]).ToString("N");
        Session Body(int n) => new()
        {
            Id = Id(n), Created = date, Text = "Archive " + n, Flow = Flow.Parallel, Limit = 1,
            Parts = [new Part { AgentId = "stub", Name = "Fixture", Role = "", Phase = Phase.Work,
                Answer = "reply " + n, Status = Step.Done }]
        };
        string path = HistoryIndex.FilePath(store.History);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, [1, 2, 3, 4, 5]);
        Reject(() => _ = new HistoryCatalog(store, HistoryCatalog.MaxCachedKeys + 1),
            "a caller cannot raise the history ordering cache above its limit");
        for (int n = capacity - 1; n >= 0; n--) store.Write(Body(n));
        if (fullSize) Console.WriteLine($"Created {capacity} synthetic entries in {timer.Elapsed.TotalSeconds:F1}s.");
        var exact = new HistoryCatalog(store, capacity);
        Check(!exact.UsingIndex && exact.Count == capacity && exact.CachedKeys == capacity &&
            exact.CachedKeyBytes == capacity * 24L && exact.CachedKeyBytes <= 1_572_864L,
            $"exactly {capacity} fallback keys use {exact.CachedKeyBytes} payload bytes");
        for (int n = capacity; n < total; n++) store.Write(Body(n));
        var large = new HistoryCatalog(store, capacity);
        Check(large.Count == total && large.CachedKeys == 0 && !large.UsingIndex &&
            File.ReadAllBytes(path).SequenceEqual(new byte[] { 1, 2, 3, 4, 5 }),
            $"all {total} rows remain counted beyond capacity with no partial cache or damaged-file replacement");
        var crossing = large.Page(capacity - 8, 25);
        Check(crossing.Select(r => r.Id).SequenceEqual(Enumerable.Range(capacity - 8, 25).Select(Id)) &&
            large.Open(crossing[^1].Id).Parts.Single().Answer == "reply " + (total - 1),
            "a page across the uncached boundary breaks equal timestamps by GUID and opens the final record");
        if (fullSize)
        {
            Console.WriteLine($"PASS   {total} sessions checked in {timer.Elapsed.TotalSeconds:F1}s without an index.");
            return;
        }
        var live = Body(capacity);
        live.Parts[0].Answer = "only in memory";
        live.SaveFailed = true;
        large.Pin(live);
        Check(large.Count == total && large.HasUnsaved && large.Open(live.Id) == live &&
            large.Search("only in memory", 0, 3)(default).Single().Id == live.Id &&
            large.ForCopy().Select(x => x.Id).SequenceEqual(Enumerable.Range(0, total).Select(Id)),
            "over-capacity fallback merges saved and unsaved versions without duplicates during search and copy");

        File.Delete(path);
        var indexed = new HistoryCatalog(store, 0);
        Check(indexed.UsingIndex && indexed.CachedKeyBytes == 0 && indexed.Count == total &&
            indexed.Search("Archive", capacity - 8, 25)(default).Select(x => x.Id).SequenceEqual(crossing.Select(x => x.Id)),
            "keyset queries keep every tied timestamp across the SQLite batch boundary");
        var foreign = Body(total);
        var earlier = Body(3);
        indexed.Pin(foreign);
        indexed.Pin(earlier);
        Check(indexed.Count == total + 1 && indexed.Page(capacity - 7, 25).Select(r => r.Id)
            .SequenceEqual(Enumerable.Range(capacity - 7, 25).Select(Id)),
            "a new pinned row and an older pinned row keep their precise ranks beyond the first SQLite window");
        var search = indexed.Search("Archive", total - 2, 3);
        File.Delete(path);
        Check(search(default).Select(x => x.Id).SequenceEqual(Enumerable.Range(total - 2, 3).Select(Id)) &&
            indexed.Page(0, 1).Single().Id == Id(0) && !indexed.UsingIndex && indexed.CachedKeyBytes == 0,
            "a lost database falls back during search and paging without losing live rows");
        var fresh = new HistoryCatalog(store);
        store.Delete(Body(0));
        store.Delete(Body(total - 1));
        var swept = new HistoryCatalog(store);
        Check(fresh.Count == total && swept.RecordsRead == 0 && swept.Count == total - 2 &&
            swept.Page(total - 3, 1).Single().Id == Id(total - 2),
            "stale-file removal spans multiple batches and leaves unchanged bodies unopened");
    }
}
