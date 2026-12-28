using System.IO;
using System.Text;
using System.Windows.Automation;
using System.Windows.Controls;

namespace TaskChoir.Tests;

internal static partial class Checks
{
    private static async Task TestHistoryIndex()
    {
        var store = new Store(Path.Combine(sandbox, "索引 和分页"));
        var empty = new HistoryCatalog(store);
        var ephemeral = SimulatedHistory(store, 100);
        ephemeral.Storage = HistoryMode.Temporary;
        store.Write(ephemeral);
        empty.Pin(ephemeral);
        empty.Refresh(ephemeral);
        Check(empty.Count == 0 && !Directory.EnumerateFileSystemEntries(store.History).Any(), "a temporary-only workspace has no history, index, or cached preview");
        var samples = Enumerable.Range(0, 63).Select(i => SimulatedHistory(store, i, 800)).ToArray();
        foreach (var s in samples) store.Write(s);
        var ids = samples.Reverse().Select(s => s.Id).ToArray();
        string PathFor(Session s) => Path.Combine(store.History, s.Id + ".json");
        var initial = samples.ToDictionary(s => s.Id, s => File.ReadAllBytes(PathFor(s)));
        var cold = new HistoryCatalog(store);
        Check(cold.UsingIndex && cold.Count == 63 && cold.RecordsRead == 63 &&
            samples.All(s => File.ReadAllBytes(PathFor(s)).SequenceEqual(initial[s.Id])),
            "building the Windows SQLite catalog retains byte-identical original history files");
        Check(File.ReadAllBytes(cold.IndexPath).AsSpan(0, 15).SequenceEqual("SQLite format 3"u8),
            "the catalog is an actual SQLite database in the chosen folder");
        string encoded = Encoding.UTF8.GetString(File.ReadAllBytes(cold.IndexPath));
        Check(encoded.Contains("Project 00062") && !encoded.Contains("Project 00050") && !encoded.Contains("response-00050") &&
            !encoded.Contains("Result-000") && !encoded.Contains("Inspect pagination") && !encoded.Contains(new string('a', 160)) &&
            !encoded.Contains("end of response."), "encrypted headers and receipts stay protected and the index excludes bodies and assignments");
        var catalog = new HistoryCatalog(store);
        var all = catalog.Page(0, 25).Concat(catalog.Page(25, 25)).Concat(catalog.Page(50, 25)).ToArray();
        Check(catalog.UsingIndex && catalog.RecordsRead == 0 && all.Select(x => x.Id).SequenceEqual(ids) &&
            all.Single(s => s.Id == samples[50].Id).Storage == HistoryMode.Encrypted && all.All(x => x.Status == Step.Done),
            "warm startup and all three metadata pages read zero session bodies without lost or duplicated IDs");
        var attempts = catalog.ReadAttempts(null, rows => rows.Select(r => r.Facts.RequestId).ToArray());
        Check(attempts.Length == 63 && attempts.First() == "response-00062" && attempts.Last() == "response-00000" &&
            catalog.ReadAttempts(ids[4], rows => rows.Single().RunId) == ids[4] && catalog.RecordsRead == 0,
            "receipt metadata is searchable and scoped without hydrating any session");
        using (var index = new HistoryIndex(catalog.IndexPath))
        {
            var oldest = index.Attempts(null, 50, 25).ToArray();
            Check(index.Stats() == new AttemptStats(63, 63, 0) && oldest.Length == 13 && index.AttemptsRead == 13 &&
                oldest.Last().Facts.RequestId == "response-00000", "SQLite skips earlier pages before decoding any receipts and stores exact protected totals");
        }
        Check(catalog.FindCalls(new(Text: "response-00050"), 0, 25)(default).Items.Single().RunId == samples[50].Id &&
              catalog.FindCalls(new(State: 3), 0, 25)(default).Stats.Count == 0, "filters include protected receipts and distinguish missing model evidence");
        try
        {
            catalog.FindCalls(new(Text: "x"), 0, 25)(new CancellationToken(true));
            throw new Exception("cancelled receipt search continued");
        }
        catch (OperationCanceledException) { Check(true, "superseded receipt searches cancel before a scan"); }
        Check(catalog.Open(samples[50].Id).Parts.Single().Answer == samples[50].Parts[0].Answer && catalog.RecordsRead == 1,
            "opening one encrypted item loads exactly one full record");
        Check(catalog.Search("result-00050", 0, 25)(default).Single().Id == samples[50].Id &&
            catalog.Search("inspect PAGINATION", 50, 25)(default).Count == 13, "full-text search covers encrypted answers and earlier assignments across pages");
        try
        {
            catalog.Search("unmatched", 0, 25)(new CancellationToken(true));
            throw new Exception("cancelled search continued");
        }
        catch (OperationCanceledException) { Check(true, "a superseded search cancels before reading a body"); }
        var added = SimulatedHistory(store, 63, 20);
        added.Parts[0].Status = Step.Running;
        catalog.Pin(added);
        catalog.Pin(samples[1]);
        var head = catalog.AllCalls(0, 25);
        var tail = catalog.AllCalls(50, 25);
        Check(head.Stats == new AttemptStats(64, 64, 0) && head.Items[0].RunId == added.Id &&
            tail.Items.Count == 14 && tail.Items[^2].RunId == samples[1].Id &&
            catalog.ReadAttempts(null, r => r.Select(x => x.RunId).SequenceEqual(ids.Prepend(added.Id))),
            "new calls and older pinned sessions retain chronological order across pages without duplicate counts");
        catalog.Refresh(samples[1]);
        Check(catalog.Page(0, 25)[0].Status == Step.Running && catalog.Page(25, 25)[0].Id == ids[24] &&
            catalog.Open(added.Id) == added, "live jobs merge into ordered metadata pages and reopen by reference");
        added.Parts[0].Status = Step.Done;
        store.Write(added); catalog.Refresh(added);
        Check(catalog.UsingIndex && catalog.Count == 64 && new HistoryCatalog(store).RecordsRead == 0,
            "finishing a live job updates the index without a directory rescan");
        store.Delete(added); catalog.Remove(added);
        Check(catalog.Count == 63 && catalog.Page(0, 1)[0].Id == ids[0] &&
            catalog.AllCalls(0, 25).Stats == new AttemptStats(63, 63, 0) &&
            !catalog.ReadAttempts(added.Id, rows => rows.Any()), "deleting a session also clears its cached receipts and derived counts");
        samples[2].Parts[0].Status = Step.Failed;
        store.Write(samples[2]);
        store.Delete(samples[4]);
        File.WriteAllText(PathFor(samples[3]), "bad JSON");
        var edited = new HistoryCatalog(store);
        Check(edited.UsingIndex && edited.Count == 61 && edited.RecordsRead == 2 && store.Unreadable == 1 &&
            edited.Page(50, 25).Any(x => x.Id == samples[2].Id && x.Status == Step.Failed) &&
            !edited.ReadAttempts(samples[3].Id, rows => rows.Any()),
            "only changed files are rescanned and corrupt or externally removed sources shed stale index rows");
        var damaged = File.ReadAllBytes(cold.IndexPath);
        File.WriteAllBytes(cold.IndexPath, [1, 2, 3, 4, 5]);
        var fallback = new HistoryCatalog(store);
        Check(!fallback.UsingIndex && fallback.Count == 61 && fallback.Page(0, 2)[0].Id == ids[0] &&
            fallback.Open(samples[50].Id).Storage == HistoryMode.Encrypted && new FileInfo(cold.IndexPath).Length == 5,
            "a damaged cache falls back to the original files without replacing unfamiliar data");
        var offline = fallback.AllCalls(50, 25);
        Check(offline.Stats == new AttemptStats(61, 61, 0) && offline.Items.Count == 11 &&
              offline.Items[^1].RunId == samples[0].Id, "damaged databases still allow ordered receipt paging and exact counts");
        File.Delete(cold.IndexPath);
        var rebuilt = new HistoryCatalog(store);
        Check(rebuilt.UsingIndex && rebuilt.Count == 61 && damaged.Length > 5 &&
            File.ReadAllBytes(PathFor(samples[50])).SequenceEqual(initial[samples[50].Id]),
            "removing the disposable cache is reversible and leaves Windows-protected history intact");

        var other = Directory.CreateDirectory(Path.Combine(sandbox, "indexed custom folder")).FullName;
        var settings = new Settings { Chinese = false, Agents = [A("benchmark")] };
        store.SwitchFolder(settings, other, rebuilt.ForCopy(), true);
        var copied = new HistoryCatalog(store);
        Check(copied.Count == 61 && copied.UsingIndex && copied.IndexPath.StartsWith(other) &&
            copied.Open(samples[50].Id).Storage == HistoryMode.Encrypted && File.Exists(Path.Combine(store.DefaultHistory, samples[50].Id + ".json")),
            "copying history streams into a separate folder, preserves protection and keeps the originals");
        var runner = new Fixture();
        var shell = new Workbench(store, settings, new SessionQueue(store, runner), copied);
        var ui = new DesktopView(() => shell);
        int Items() => ui.Buttons().Count(b => AutomationProperties.GetAutomationId(b).StartsWith("Session."));
        int Receipts() => ui.Buttons().Count(b => AutomationProperties.GetName(b).StartsWith("Call details · "));
        int opened = copied.RecordsRead;
        await ui.Layout();
        await ui.Press("History");
        await ui.Shot("history-pages-en", 880, 570);
        Check(Items() == 25 && ui.Text("Page 1") && copied.RecordsRead == opened, "native history renders 25 metadata rows without reading the body");
        await ui.Press("Next"); await ui.Press("Next");
        Check(Items() == 11 && ui.Text("Page 3") && copied.RecordsRead == opened, "last history page has a bounded set of rows");
        await ui.Press("Previous");
        var search = Walk<TextBox>(shell).Single(t => AutomationProperties.GetName(t) == "Find sessions");
        search.Text = "no result for this";
        search.Text = "Result-00050";
        await ui.Until(() => Items() == 1);
        Check(Items() == 1 && !ui.Text("No sessions found"), "only the most recent asynchronous answer search paints results");
        var match = ui.Buttons().Single(b => AutomationProperties.GetAutomationId(b).StartsWith("Session."));
        match.RaiseEvent(new System.Windows.RoutedEventArgs(Button.ClickEvent));
        await ui.Layout();
        Check(copied.RecordsRead == opened + 1 && ui.Text("Result-00050") && ui.Text("History encrypted"), "opening a search match decrypts just that selected job");
        await ui.Press("Call log");
        Check(Receipts() == 25 && ui.Text("1 / 3") && copied.RecordsRead == opened + 1, "the call log keeps only one page of receipt controls");
        await ui.Press("Next");
        await ui.Until(() => Receipts() == 25 && ui.Text("2 / 3"));
        Check(Receipts() == 25 && ui.Text("2 / 3"), "asynchronous receipt paging renders the requested middle page before navigating again");
        await ui.Press("Next");
        await ui.Until(() => Receipts() == 11 && ui.Text("3 / 3"));
        Check(Receipts() == 11 && ui.Text("3 / 3"), "call history can reach the oldest page");
        Walk<TextBox>(shell).Single(t => t.Name == "CallFilter").Text = "response-00050";
        await ui.Layout();
        await ui.Press("Call details · Example developer");
        Check(ui.Text("response-00050") && copied.RecordsRead == opened + 2 && runner.Calls.IsEmpty,
            "filtering across receipt pages opens the exact original attempt without a transport call");
    }
}
