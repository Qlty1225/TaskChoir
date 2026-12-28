using System.IO;

namespace TaskChoir.Tests;

internal static partial class Checks
{
    private static async Task TestSavedIndexWriter()
    {
        var store = new Store(Path.Combine(sandbox, "index-write"));
        var persisted = SimulatedHistory(store, 0, 12);
        store.Write(persisted);
        var catalog = new HistoryCatalog(store);
        var batch = new[] { SimulatedHistory(store, 1, 24), SimulatedHistory(store, 50, 24) };
        foreach (var job in batch) { store.Write(job); catalog.Pin(job); }
        using var blocking = new HistoryDatabase(catalog.IndexPath, true);
        blocking.Execute("BEGIN IMMEDIATE");
        var pending = catalog.RefreshSavedAsync(batch);
        bool returned = !pending.IsCompleted;
        await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Input);
        var next = SimulatedHistory(store, 2, 24);
        store.Write(next);
        catalog.Pin(next);
        bool visible = catalog.AllCalls(0, 25).Stats.Count == 4;
        blocking.Execute("ROLLBACK");
        await pending.WaitAsync(TimeSpan.FromSeconds(8));
        Check(returned && visible && catalog.UsingIndex && catalog.Count == 4 && catalog.RecordsRead == 1,
            "a busy cache writer yields to input while new sessions and completed receipts remain visible");
        await catalog.RefreshSavedAsync([next]);
        var reopened = new HistoryCatalog(store);
        Check(reopened.UsingIndex && reopened.Count == 4 && reopened.RecordsRead == 0 &&
            reopened.AllCalls(0, 25).Stats == new AttemptStats(4, 4, 0) &&
            catalog.Page(0, 25).Select(x => x.Id).SequenceEqual(reopened.Page(0, 25).Select(x => x.Id)),
            "overlapping saved batches preserve encrypted and plain counts on a warm reopen");
        var extra = SimulatedHistory(store, 11, 24);
        store.Write(extra);
        catalog.Pin(extra);
        using (var persistent = new HistoryDatabase(catalog.IndexPath, true))
        {
            persistent.Execute("BEGIN IMMEDIATE");
            await catalog.RefreshSavedAsync([extra]).WaitAsync(TimeSpan.FromSeconds(8));
            Check(catalog.LastContention is { Recovered: false } && catalog.UsingIndex && catalog.RecordsRead == 1 &&
                catalog.Open(extra.Id) == extra, "a sustained write conflict keeps the saved snapshot visible without a scan");
            persistent.Execute("ROLLBACK");
        }
        Check(catalog.AllCalls(0, 25).Stats.Count == 5 && catalog.LastContention is { Recovered: true } &&
            new HistoryCatalog(store).RecordsRead == 0, "a deferred queue write commits on the next read after unlock");
        var failed = SimulatedHistory(store, 3, 24);
        failed.SaveFailed = true;
        catalog.Pin(failed);
        await catalog.RefreshSavedAsync([failed]);
        Check(catalog.HasUnsaved && catalog.Unsaved().Single() == failed && new HistoryCatalog(store).Count == 5 &&
            !File.Exists(Path.Combine(store.History, failed.Id + ".json")),
            "a completed but unsaved run remains pinned and cannot create a cache row");
    }

    private static async Task TestReceiptContention()
    {
        var store = new Store(Path.Combine(sandbox, "receipt-locks"));
        var run = SimulatedHistory(store, 7, 10);
        store.Write(run);
        var catalog = new HistoryCatalog(store);
        int reads = catalog.RecordsRead;
        var query = catalog.FindCalls(new(Text: "response-00007"), 0, 25);
        // Hold the writer longer than one interactive SQLite timeout. Release
        // it independently of the dispatcher and the reader's thread pool.
        using var started = new ManualResetEventSlim();
        var locked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var writer = Task.Factory.StartNew(() =>
        {
            using var db = new HistoryDatabase(catalog.IndexPath, true);
            db.Execute("BEGIN EXCLUSIVE");
            locked.TrySetResult();
            if (!started.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException();
            Thread.Sleep(100);
            db.Execute("ROLLBACK");
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        await locked.Task.WaitAsync(TimeSpan.FromSeconds(8));
        var reader = Task.Run(() => { started.Set(); return query(default); });
        await writer;
        var result = await reader.WaitAsync(TimeSpan.FromSeconds(5));
        Check(result.Stats.Count == 1 && result.Items.Single().RunId == run.Id && catalog.UsingIndex && catalog.RecordsRead == reads,
            "a background receipt query survives a brief exclusive writer without scanning the source files");

        using var busy = new HistoryDatabase(catalog.IndexPath, true);
        busy.Execute("BEGIN EXCLUSIVE");
        using var stop = new CancellationTokenSource();
        var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancel = Task.Run(() => { waiting.TrySetResult(); return query(stop.Token); });
        await waiting.Task.WaitAsync(TimeSpan.FromSeconds(5));
        stop.Cancel();
        bool cancelled = false, deferred = false;
        try { await cancel.WaitAsync(TimeSpan.FromSeconds(5)); }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { cancelled = true; }
        try { await Task.Run(() => query(default)).WaitAsync(TimeSpan.FromSeconds(5)); }
        catch (HistoryBusyException e) when (e.Code is 5 or 6) { deferred = true; }
        busy.Execute("ROLLBACK");
        Check(cancelled && deferred && catalog.UsingIndex && catalog.RecordsRead == reads &&
            catalog.AllCalls(0, 25).Items.Single().RunId == run.Id,
            "cancelled lookups stop and sustained locks remain visible and recoverable");
    }

    private static async Task TestIndexVerification()
    {
        await TestSavedIndexWriter();
        await TestReceiptContention();
        await TestConnectionLookup();
        var store = new Store(Path.Combine(sandbox, "verify-index"));
        var run = SimulatedHistory(store, 7, 10);
        store.Write(run);
        var catalog = new HistoryCatalog(store);
        var settings = new Settings { Chinese = false, Agents = [A("one")] };
        var runner = new Fixture();
        var shell = new Workbench(store, settings, new SessionQueue(store, runner), catalog);
        var ui = new DesktopView(() => shell);
        await ui.Layout();
        await ui.Press("Settings");
        string file = Path.Combine(store.History, run.Id + ".json");
        var modified = File.GetLastWriteTimeUtc(file);
        string restored = File.ReadAllText(file).Replace("response-00007", "restored-00007");
        File.WriteAllText(file, restored);
        File.SetLastWriteTimeUtc(file, modified);
        await ui.Press("Verify history index");
        await ui.Until(() => ui.Text("History verified"));
        var fresh = new HistoryCatalog(store);
        Check(ui.Text("History verified") && fresh.RecordsRead == 0 &&
            fresh.AllCalls(0, 1).Items.Single().Facts.RequestId == "restored-00007" &&
            File.ReadAllText(file) == restored && File.GetLastWriteTimeUtc(file) == modified && runner.Calls.IsEmpty,
            "manual verification repairs a receipt-only restoration without rewriting or resending");
    }

    private static async Task TestConnectionLookup()
    {
        var store = new Store(Path.Combine(sandbox, "connections-index-lock"));
        for (int i = 0; i < 105; i++) store.Write(SimulatedHistory(store, i, 20));
        var catalog = new HistoryCatalog(store);
        int before = catalog.RecordsRead;
        var runner = new Fixture();
        var shell = new Workbench(store, new Settings { Chinese = false, Agents = [A("benchmark")] },
            new SessionQueue(store, runner), catalog);
        var ui = new DesktopView(() => shell);
        await ui.Layout();
        using (var writer = new HistoryDatabase(catalog.IndexPath, true))
        {
            writer.Execute("BEGIN EXCLUSIVE");
            await ui.Press("Connections");
            await ui.Until(() => ui.Text("Reload recent calls"));
            Check(ui.Text("Reload recent calls") && !ui.Text("No calls recorded") && catalog.UsingIndex && catalog.RecordsRead == before,
                "a busy connection summary stays distinct from no history without blocking the member list");
            writer.Execute("ROLLBACK");
        }
        await ui.Press("Reload recent calls");
        await ui.Until(() => ui.Text("Last attempt"));
        Check(ui.Text("Last attempt") && catalog.RecordsRead == before && runner.Calls.IsEmpty,
            "the latest connection attempt loads after contention without hydrating bodies or sending a test call");
        await ui.Press("History");
        await ui.Press("Connections");
        await ui.Press("Workspace");
        await ui.Layout();
        Check(!ui.Text("Last attempt") && runner.Calls.IsEmpty,
            "leaving connections supersedes its outstanding lookup");
    }

    private static void TestIndexLocks()
    {
        var store = new Store(Path.Combine(sandbox, "index-locks"));
        var data = Enumerable.Range(1, 12).Select(i => SimulatedHistory(store, i, 20)).ToArray();
        foreach (var run in data) store.Write(run);
        var catalog = new HistoryCatalog(store);
        int before = catalog.RecordsRead;
        using (var writer = new HistoryDatabase(catalog.IndexPath, true))
        {
            writer.Execute("BEGIN IMMEDIATE");
            var removed = data[^1];
            store.Delete(removed);
            catalog.Remove(removed);
            Check(catalog.Page(0, 15).Select(x => x.Id).SequenceEqual(data.SkipLast(1).Reverse().Select(x => x.Id)) &&
                catalog.AllCalls(0, 15).Stats.Count == 11 && !catalog.ReadAttempts(removed.Id, rows => rows.Any()) &&
                catalog.Search("", 0, 15, scope: new HistoryScope(HistoryKind.All, false, new Dictionary<string, HistoryMark>(), true))
                    (default).All(row => row.Id != removed.Id) && catalog.UsingIndex && catalog.RecordsRead == before,
                "a blocked index write cannot bring a deleted session or its receipts back into view");
            writer.Execute("ROLLBACK");
        }
        Check(catalog.Page(0, 15).Count == 11 && catalog.Count == 11 && catalog.LastContention?.Recovered == true,
            "deferred deletion and protected totals converge on the next read");
        var next = SimulatedHistory(store, 13, 20);
        store.Write(next);
        using (var writer = new HistoryDatabase(catalog.IndexPath, true))
        {
            writer.Execute("BEGIN EXCLUSIVE");
            catalog.Pin(next);
            try { _ = catalog.Page(0, 1); }
            catch (HistoryBusyException) { }
            Check(catalog.UsingIndex && catalog.RecordsRead == before && catalog.Open(next.Id) == next &&
                catalog.LastContention is { Recovered: false, Code: 5 or 6 },
                "an exclusive cache lock cannot demote the catalog or force body reads on the UI thread");
            writer.Execute("ROLLBACK");
        }
        Check(catalog.Page(0, 15).Count == 12 && catalog.Count == 12 && catalog.LastContention?.Recovered == true &&
            catalog.RecordsRead == before, "a live pin refreshes the count after a busy read");
        catalog.Refresh(next);
        Check(new HistoryCatalog(store) is { UsingIndex: true, Count: 12, RecordsRead: 0 },
            "reopening after contention needs no refresh scan");
    }

    private static void TestLegacySummary()
    {
        var store = new Store(Path.Combine(sandbox, "legacy-mixed"));
        var run = SimulatedHistory(store, 12, 20);
        var first = run.Parts.Single();
        first.Status = Step.Running;
        first.Calls[0].Data = first.Latest! with { End = CallEnd.Running, Finished = null, AnswerDigest = null };
        first.Answer = "";
        run.Parts.Add(new Part { AgentId = "another", Name = "Other", Role = "", Phase = Phase.Work, Status = Step.Queued });
        store.Write(run);
        var catalog = new HistoryCatalog(store);
        var row = catalog.Page(0, 1).Single();
        using (var old = new HistoryDatabase(catalog.IndexPath, true))
        {
            old.Execute("PRAGMA user_version=2");
            var legacy = row with { Outcome = SessionOutcome.Interrupted };
            old.Execute("UPDATE sessions SET entry=? WHERE id=?", System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(legacy, Store.Compact), row.Id);
        }
        var upgraded = new HistoryCatalog(store);
        Check(upgraded.Page(0, 1).Single().Summary.Outcome == SessionOutcome.Uncertain &&
            upgraded.RecordsRead == 1 && new HistoryCatalog(store).RecordsRead == 0,
            "a version-2 interrupted summary also checks for siblings without pre-send evidence");
    }

    private static void TestTiedReceipts()
    {
        var store = new Store(Path.Combine(sandbox, "receipt-ties"));
        var run = SimulatedHistory(store, 0, 20);
        Directory.CreateDirectory(store.History);
        var first = AttemptEntry.From(run).Single();
        var many = Enumerable.Range(0, 215).Select(i => first with
        {
            Title = new string('a', 18000),
            Facts = first.Facts with { Id = new Guid(i + 1, 0, 0, new byte[8]).ToString("N") }
        }).ToList();
        using var index = new HistoryIndex(HistoryIndex.FilePath(store.History), write: true);
        index.Begin();
        index.Put(HistoryEntry.From(run), many, 1, 1, replace: false);
        index.Commit();
        var reuse = new HistoryIndex.ReceiptReuse();
        var page = index.Window(109, 92, many.Count, [], default, reuse).ToList();
        Check(page.SequenceEqual(many.Skip(109).Take(92)) && index.AttemptsRead == 92,
            "a reverse window preserves rowid ties and stops at the requested bounds across large batches");
        var second = index.Window(109, 92, many.Count, [], default, reuse).ToList();
        Check(second.SequenceEqual(page) && index.AttemptsRead > 92,
            "oversized pages remain complete when protected receipt reuse reaches its byte limit");
    }

    private static void TestReceiptWindows()
    {
        var store = new Store(Path.Combine(sandbox, "receipt-windows"));
        var runs = Enumerable.Range(0, 231).Select(i => SimulatedHistory(store, i, 20)).ToArray();
        foreach (var run in runs)
        {
            run.Storage = HistoryMode.Encrypted;
            store.Write(run);
        }
        var h = new HistoryCatalog(store);
        var original = h.AllCalls(206, 25);
        var repeated = h.AllCalls(206, 25);
        Check(original.Items.Count == 25 && repeated.Items.Zip(original.Items).All(x => ReferenceEquals(x.First, x.Second)) &&
              repeated.Items.Count == 25 && repeated.Stats == new AttemptStats(231, 231, 0),
            "refreshing an unchanged protected page reuses immutable receipts while the reader holds them");

        // A second catalog updates the same session. An old page can remain
        // visible but its request metadata must never shadow the new bytes.
        var other = new HistoryCatalog(store);
        var separate = other.AllCalls(206, 25);
        Check(separate.Items.SequenceEqual(original.Items) && !ReferenceEquals(separate.Items[0], original.Items[0]),
            "receipt reuse belongs to a single open history catalog");
        var changed = runs[3];
        byte[] saved;
        using (var db = new HistoryDatabase(h.IndexPath))
        using (var query = db.Prepare("SELECT entry FROM attempts WHERE owner=?"))
        {
            query.Bind(changed.Id);
            if (!query.Read()) throw new InvalidDataException();
            saved = query.Bytes(0);
        }
        var call = changed.Parts[0].Calls[0];
        call.Data = call.Data with { RequestId = "replaced-00003" };
        store.Write(changed);
        other.Refresh(changed);
        var after = h.AllCalls(206, 25);
        Check(after.Items[^4].Facts.RequestId == "replaced-00003" &&
              original.Items[^4].Facts.RequestId == "response-00003" &&
              !ReferenceEquals(after.Items[^4], original.Items[^4]) &&
              ReferenceEquals(after.Items[0], original.Items[0]),
            "an external writer invalidates changed receipt bytes without contaminating the open page");

        // Keep the rowid fixed. This also models a restored SQLite index.
        using (var db = new HistoryDatabase(h.IndexPath, true))
        {
            db.Execute("UPDATE attempts SET entry=? WHERE owner=?", saved, changed.Id);
        }
        var restored = h.AllCalls(206, 25);
        Check(restored.Items[^4].Facts.RequestId == "response-00003" && !ReferenceEquals(restored.Items[^4], after.Items[^4]),
            "a restored row at the same SQLite position uses its current encrypted bytes");
        other.Refresh(changed);

        var expected = runs.Reverse().Select(r => r.Id).ToArray();
        bool Same(int skip, int take)
        {
            var page = h.AllCalls(skip, take);
            return page.Stats.Count == expected.Length && page.Items.Select(r => r.RunId).SequenceEqual(expected.Skip(skip).Take(take));
        }
        Check(Same(0, 100) && Same(16, 100) && Same(95, 100) && Same(122, 100) && Same(131, 100) &&
              Same(190, 64) && Same(230, 100) && Same(231, 25) && Same(int.MaxValue, 1),
            "receipt windows preserve order across both ends, the 64 row boundary and out-of-range offsets");
        foreach (var pin in new[] { runs[1], runs[70], runs[223] }) h.Pin(pin);
        var inserted = SimulatedHistory(store, 300, 20);
        h.Pin(inserted);
        expected = [inserted.Id, .. expected];
        Check(Same(108, 75) && Same(153, 72) && Same(171, 25) && Same(206, 25) && Same(228, 25) &&
              h.UsingIndex && h.RecordsRead == runs.Length,
            "receipt windows merge earlier and later pins, excluding every superseded session only once");
        var pending = h.FindCalls(new(), 207, 25);
        var tasks = Enumerable.Range(0, 4).Select(i => Task.Run(() => pending(default))).ToArray();
        Task.WaitAll(tasks);
        Check(tasks.All(t => t.Result.Items.Select(x => x.RunId).SequenceEqual(expected.Skip(207))) &&
              tasks.All(t => t.Result.Stats == new AttemptStats(232, 232, 0)),
            "overlapping readers return the same live page and protected totals");
        var cancelled = new CancellationToken(true);
        bool stopped = false;
        try { _ = pending(cancelled); }
        catch (OperationCanceledException) { stopped = true; }
        Check(stopped, "a repeated receipt request still observes cancellation");
        GC.KeepAlive(original);
    }

    private static void TestHistoryIsolation()
    {
        TestReceiptWindows();
        TestTiedReceipts();
        TestIndexLocks();
        TestLegacySummary();
        var store = new Store(Path.Combine(sandbox, "history-isolation"));
        var samples = Enumerable.Range(1, 137).Select(i => SimulatedHistory(store, i, 20)).ToArray();
        foreach (var sample in samples) store.Write(sample);
        var catalog = new HistoryCatalog(store);
        var next = SimulatedHistory(store, 138, 20);
        store.Write(next);
        int before = catalog.RecordsRead;
        using (var index = new HistoryIndex(catalog.IndexPath))
        using (var scan = index.Attempts(null).GetEnumerator())
        {
            if (!scan.MoveNext()) throw new Exception("Empty fixture");
            catalog.Refresh(next);
            Check(catalog.UsingIndex && catalog.Count == 138 && catalog.RecordsRead == before &&
                new HistoryCatalog(store).RecordsRead == 0,
                "a paused receipt enumerator holds no SQLite reader while the user saves a session");
        }

        var second = SimulatedHistory(store, 139, 20);
        store.Write(second);
        using (var writer = new HistoryDatabase(catalog.IndexPath, true))
        {
            writer.Execute("BEGIN IMMEDIATE");
            catalog.Refresh(second);
            Check(catalog.UsingIndex && catalog.RecordsRead == before && catalog.LastContention is { Code: 5 or 6, Recovered: false }, "a busy database does not trigger a directory-wide fallback");
            writer.Execute("ROLLBACK");
        }
        Check(catalog.Page(0, 1).Single().Id == second.Id && catalog.Count == 139 && catalog.LastContention?.Recovered == true && new HistoryCatalog(store).RecordsRead == 0,
            "the next read retries a deferred index update after a transient writer lock");

        var subject = samples[5];
        var file = Path.Combine(store.History, subject.Id + ".json");
        DateTime modified = File.GetLastWriteTimeUtc(file);
        long size = new FileInfo(file).Length;
        string changed = File.ReadAllText(file).Replace("Project 00006", "Rebuilt 00006").Replace("response-00006", "restored-00006");
        File.WriteAllText(file, changed);
        File.SetLastWriteTimeUtc(file, modified);
        var warm = new HistoryCatalog(store);
        Check(new FileInfo(file).Length == size && warm.RecordsRead == 0 && warm.Open(subject.Id).Title.StartsWith("Rebuilt") &&
            warm.Search("Rebuilt 00006", 0, 1, scope: new HistoryScope(HistoryKind.All, false,
                new Dictionary<string, HistoryMark>(), true))(default).SingleOrDefault()?.Id == subject.Id &&
            warm.FindCalls(new(Text: "restored-00006"), 0, 1)(default).Stats.Count == 1 &&
            warm.FindCalls(new(Text: "response-00006"), 0, 1)(default).Stats.Count == 0 &&
            File.ReadAllText(file) == changed && File.GetLastWriteTimeUtc(file) == modified,
            "opening a same-size, same-time restored record repairs its title and requests without touching the source");

        // A malformed payload far above this page proves that skipping a row
        // never decrypts or deserializes its blob, even with a live overlay.
        using (var db = new HistoryDatabase(warm.IndexPath, true))
            db.Execute("UPDATE attempts SET entry=? WHERE owner=?", new byte[] { 0 }, samples[116].Id);
        using var sourceLock = File.Open(Path.Combine(store.History, samples[116].Id + ".json"),
            FileMode.Open, FileAccess.Read, FileShare.None);
        var replies = warm.FindCalls(new(State: 1), 114, 25)(default);
        Check(replies.Stats.Count == 139 && replies.Items.Count == 25 && replies.Items[^1].RunId == samples[0].Id,
            "all-replies filter can page through homogeneous results using protected totals");
        foreach (var sample in samples.Take(6)) warm.Pin(sample);
        var extra = SimulatedHistory(store, 140, 20);
        extra.Parts[0].Status = Step.Running;
        warm.Pin(extra);
        var page = warm.AllCalls(115, 25);
        Check(warm.UsingIndex && page.Stats.Count == 140 &&
            page.Items.Select(x => x.RunId).SequenceEqual(samples.Take(25).Reverse().Select(x => x.Id)),
            "a deep receipt page excludes persisted duplicates and decodes only the requested neighborhood");
    }
}
