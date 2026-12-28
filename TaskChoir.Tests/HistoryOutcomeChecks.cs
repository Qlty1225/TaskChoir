using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows.Automation;
using System.Windows.Controls;
using static TaskChoir.Words;

namespace TaskChoir.Tests;

internal static partial class Checks
{
    // Emulate the v1.2 through v1.16 summary shape. Only the generated
    // metadata is downgraded. Preserve all original records and call rows.
    private static void LegacyEntries(string path, IEnumerable<HistoryEntry> entries)
    {
        using var db = new HistoryDatabase(path, true);
        db.Execute("BEGIN IMMEDIATE");
        db.Execute("PRAGMA user_version=0");
        foreach (var row in entries)
        {
            var data = JsonSerializer.SerializeToUtf8Bytes(new
            {
                row.Id, row.Created, row.Title, row.Members, row.Storage, row.Offline, row.Status, row.Probe, row.Matched, row.Total
            }, Store.Compact);
            var encoded = row.Storage == HistoryMode.Encrypted ? ProtectedData.Protect(data,
                Encoding.UTF8.GetBytes("TaskChoir.Index.v1/" + row.Id), DataProtectionScope.CurrentUser) : data;
            db.Execute("UPDATE sessions SET entry=? WHERE id=?", encoded, row.Id);
        }
        db.Execute("COMMIT");
    }

    private static async Task TestHistoryOutcomes()
    {
        Zh = true;
        await TestImageIndexUpgrade();
        var store = new Store(Path.Combine(sandbox, "history-outcomes"));
        var (folder, files, tests) = ProjectExample("outcome-files");
        Agent[] agents = [A("controller"), A("owner")];
        var client = ProjectRunner(r => r.Original switch
        {
            "等候主控接管" or "人工分配文件" => "{}",
            "审批后再发" => """{"jobs":[{"slot":1,"files":["data/order.json","page.txt"],"task":"only-synthetic-task"}]}""",
            "金额检查失败" => ProjectPatches(false),
            _ => ProjectPatches()
        });
        var queue = new SessionQueue(store, client);
        async Task<Session> Project(string name, bool led = false)
        {
            var run = ProjectRun.Create(name, folder, files, tests, led ? agents : [agents[1]], 1, 60, false,
                HistoryMode.Encrypted, lead: led ? "controller" : null);
            ProjectRun.Authorize(run, run.Parts, true);
            queue.Submit(run, agents, run.Project!.Budget);
            await queue.Completion.WaitAsync(TimeSpan.FromSeconds(8));
            return run;
        }
        var approved = await Project("金额与页面通过");
        var rejected = await Project("金额检查失败");
        var hold = await Project("审批后再发", true);
        var map = await Project("人工分配文件", true);
        var pending = await Project("等待本机检查");
        pending.Parts[0].Proof = null;
        pending.Parts[0].Judgement = null;
        store.Write(pending);
        var rollback = await Project("核查中断的写回");
        rollback.Change = new(rollback.Parts[0].Id, rollback.Parts[0].Proof!.Snapshot, ChangeStage.Writing, DateTimeOffset.UtcNow);
        store.Write(rollback);
        var restored = await Project("已撤销的订单");
        ProjectWrite.Commit(store, restored, ProjectWrite.Preview(store, restored, restored.Parts[0], false));
        ProjectWrite.Commit(store, restored, ProjectWrite.Preview(store, restored, restored.Parts[0], true));
        var applied = await Project("写回成功的订单");
        ProjectWrite.Commit(store, applied, ProjectWrite.Preview(store, applied, applied.Parts[0], false));
        var takeover = Director.Create("等候主控接管", folder, 1, agents.Select(a => new Seat(a.Id)).ToList(),
            "controller", agents, HistoryMode.Plain, 0, false);
        queue.Submit(takeover, agents, new WaitPolicy(WaitMode.Fixed, TimeSpan.FromSeconds(60)));
        await queue.Completion.WaitAsync(TimeSpan.FromSeconds(8));
        var queued = Conductor.Create("退出时等待执行",folder, Flow.Parallel,1,[new Seat("owner")],"",agents,true);
        queued.CheckpointBeforeSend = true; // a queue created with the pre-send persistence protocol
        store.Write(queued);
        var interrupted = SimulatedHistory(store, 550, 20);
        interrupted.Parts[0].Status = Step.Running;
        var step = interrupted.Parts[0];
        step.Calls[0].Data = step.Latest! with { End = CallEnd.Running, Finished = null, AnswerDigest = null };
        step.Answer = "";
        store.Write(interrupted);
        for (int i = 1; i <= 17; i++) store.Write(SimulatedHistory(store, i, 20));
        var expected = new Dictionary<string,SessionOutcome>
        {
            [approved.Id] = SessionOutcome.Accepted, [rejected.Id] = SessionOutcome.Rejected,
            [map.Id] = SessionOutcome.Assign, [hold.Id] = SessionOutcome.General,
            [pending.Id] = SessionOutcome.Unchecked, [rollback.Id] = SessionOutcome.Recovery,
            [applied.Id] = SessionOutcome.Applied, [restored.Id] = SessionOutcome.Restored,
            [takeover.Id] = SessionOutcome.TakeOver, [queued.Id] = SessionOutcome.NotSent, [interrupted.Id] = SessionOutcome.Interrupted
        };
        var initial = new HistoryCatalog(store);
        Check(initial.UsingIndex && initial.Count == 28 && store.Unreadable == 0 && initial.Page(0, 30).All(row =>
            row.Outcome == expected.GetValueOrDefault(row.Id) && row.Summary.Caption == initial.Open(row.Id).Status),
            "history and detail use identical outcomes for interruptions, pending approvals, acceptance and recovery");
        var stats = initial.AllCalls(0,25).Stats;
        var originals = Directory.GetFiles(store.History, "*.json").ToDictionary(f => f, f => SHA256.HashData(File.ReadAllBytes(f)));
        LegacyEntries(initial.IndexPath, initial.Page(0, 30));
        var upgraded = new HistoryCatalog(store);
        Check(upgraded.UsingIndex && upgraded.Count == 28 && store.Unreadable == 0 && upgraded.RecordsRead == 10 &&
            upgraded.AllCalls(0,25).Stats == stats && originals.All(f => SHA256.HashData(File.ReadAllBytes(f.Key)).SequenceEqual(f.Value)),
            "a legacy index refreshes only ambiguous rows, preserving every JSON byte and receipt aggregate");
        var warm = new HistoryCatalog(store);
        Check(warm.RecordsRead == 0 && warm.Page(0, 30).All(row => row.Summary.Outcome == expected.GetValueOrDefault(row.Id)) &&
            !Encoding.UTF8.GetString(File.ReadAllBytes(warm.IndexPath)).Contains("人工分配文件"),
            "a reopened upgraded cache needs no bodies and preserves protected metadata");
        Check(warm.Search("",0,25, HistoryFilter.Action)(default).Count == 7 &&
            warm.Search("", 0, 25, HistoryFilter.Passed)(default).Count == 3 &&
            warm.Search("", 0, 25, HistoryFilter.Rejected)(default).Single().Id == rejected.Id &&
            warm.Search("", 0, 25, HistoryFilter.Applied)(default).Single().Id == applied.Id &&
            warm.Search("", 0, 25, HistoryFilter.Restored)(default).Single().Id == restored.Id,
            "outcome filtering keeps failed checks distinct from unverified, pending, accepted and reverted work");
        using (File.Open(Path.Combine(store.History, hold.Id + ".json"), FileMode.Open, FileAccess.Read, FileShare.None))
            Check(warm.Search("",0,25,HistoryFilter.Action)(default).Any(row => row.Id == hold.Id),
                "a status-only search reads indexed metadata even when a source is locked");
        Check(warm.Search("only-SYNTHETIC-task",0,25,HistoryFilter.Action)(default).Single().Id == hold.Id &&
            warm.Search("only-SYNTHETIC-task",0,25,HistoryFilter.Rejected)(default).Count == 0,
            "text search and status filtering intersect without leaking other matching categories");
        var saved = warm.Open(hold.Id);
        saved.Parts[1].Status = Step.Running;
        warm.Pin(saved);
        Check(warm.Search("",0,25,HistoryFilter.Action)(default).Count == 6, "a live worker supersedes the prior on-hold row");
        saved.Parts[1].Status = Step.Waiting;
        warm.Refresh(saved);
        var before = client.Calls.Count;
        var shell = new Workbench(store, new Settings { Chinese = true, Agents = agents.ToList() }, queue, warm);
        var ui = new DesktopView(() => shell);
        int Items() => ui.Buttons().Count(b => AutomationProperties.GetAutomationId(b).StartsWith("Session."));
        await ui.Layout();
        await ui.Press("任务记录");
        var choice = Walk<ComboBox>(shell).Single(c => c.Name == "HistoryOutcome");
        choice.SelectedIndex = (int)HistoryFilter.Rejected;
        choice.SelectedIndex = (int)HistoryFilter.Action;
        await ui.Until(() => Items() == 7);
        await ui.Shot("history-action-zh", 1120, 825);
        Check(Items() == 7 && ui.Text("待接管") && ui.Text("待分工") && ui.Text("待核对恢复") &&
            ui.Text("排队未发送") && ui.Text("调用中断") && client.Calls.Count == before,
            "only the latest state filter is displayed and inspecting pending history sends nothing");
        var search = Walk<TextBox>(shell).Single(t => AutomationProperties.GetName(t) == "搜索记录");
        search.Text = "only-synthetic-task";
        await ui.Until(() => Items() == 1);
        Check(Items() == 1 && ui.Text("审批后再发"), "the history page combines a role query with pending work");
        search.Clear();
        choice.SelectedIndex = (int)HistoryFilter.Passed;
        await ui.Until(() => Items() == 3);
        await ui.Shot("history-passed-zh", 880, 570);
        Check(Items() == 3 && ui.Text("有通过方案") && ui.Text("已写回") && ui.Text("已恢复原件"),
            "the compact history view labels applied and undone proposals individually");
        Zh = false;
        Check(warm.Page(0, 30).Single(r => r.Id == map.Id).Summary.Caption == "Needs assignments" && warm.Open(map.Id).Status == "Needs assignments",
            "cached state labels follow the current language");
        File.WriteAllBytes(warm.IndexPath, [0,1,2,3]);
        var fallback = new HistoryCatalog(store);
        Check(!fallback.UsingIndex && fallback.Search("", 0, 25, HistoryFilter.Action)(default).Count == 7 &&
            fallback.Search("", 0, 25, HistoryFilter.Passed)(default).Count == 3 && new FileInfo(warm.IndexPath).Length == 4,
            "a damaged cache falls back to the same filters and remains untouched");
        var large = new Store(Path.Combine(sandbox, "history-mixed-pending"));
        var ordered = new List<string>();
        for (int n = 0; n < 530; n++)
        {
            var session = SimulatedHistory(large, n, 40);
            if (n % 9 == 0)
            {
                session.Parts[0].Calls.Clear();
                session.Parts[0].Status = Step.Queued;
                session.Parts[0].Answer = "";
                ordered.Insert(0, session.Id);
            }
            large.Write(session);
        }
        var mixed = new HistoryCatalog(large);
        var reader = new HistoryCatalog(large);
        var pages = new List<string>();
        for (int i = 0; i < ordered.Count; i += 25)
            pages.AddRange(reader.Search("", i, 25, HistoryFilter.Action)(default).Select(e => e.Id));
        Check(mixed.UsingIndex && reader.RecordsRead == 0 && pages.SequenceEqual(ordered) &&
            reader.Search("Project", 25, 25, HistoryFilter.Action)(default).Select(e => e.Id).SequenceEqual(ordered.Skip(25).Take(25)),
            "state pages preserve chronological order across 128-row batches and a 512-key cursor boundary");
        bool cancelled = false;
        try { reader.Search("", 25, 25, HistoryFilter.Action)(new CancellationToken(true)); }
        catch (OperationCanceledException) { cancelled = true; }
        Check(cancelled, "a cancelled state filter stops before the first batch");
    }

    private static async Task TestImageIndexUpgrade()
    {
        var store = new Store(Path.Combine(sandbox, "art-cache"));
        var team = new[] { A("chart"), A("other") };
        const string label = "<svg viewBox='0 0 240 90'><text x='12' y='41' letter-spacing='1.5'>Rank 1</text></svg>";
        var queue = new SessionQueue(store, new Fixture((_, _) => Task.FromResult(new Output(label))));
        foreach (var storage in new[] { HistoryMode.Encrypted, HistoryMode.Plain })
        {
            var run = Conductor.Create("画一张排行图", store.Workspace, Flow.Parallel, 1, [new("chart")], "", team, true, storage);
            queue.Submit(run, team, new WaitPolicy(WaitMode.Fixed, TimeSpan.FromSeconds(10)));
            await queue.Completion.WaitAsync(TimeSpan.FromSeconds(10));
            Check(run.Done && AgentArtwork.CountImages(run) == (1, 1), "fresh spaced-label images are visible");
        }
        store.Write(SimulatedHistory(store, 9, 5));
        var current = new HistoryCatalog(store);
        var originals = Directory.GetFiles(store.History, "*.json").ToDictionary(f => f, File.ReadAllBytes);
        var stats = current.AllCalls(0, 10).Stats;
        var images = current.Page(0, 10).Where(x => x.Outcome == SessionOutcome.ImageReady).ToArray();
        using (var db = new HistoryDatabase(current.IndexPath, true))
        {
            db.Execute("BEGIN IMMEDIATE");
            db.Execute("PRAGMA user_version=1");
            for (int i = 0; i < images.Length; i++)
            {
                var old = images[i] with { Status = null, Outcome = i == 0 ? SessionOutcome.ImageMissing : SessionOutcome.ImagePartial };
                var bytes = JsonSerializer.SerializeToUtf8Bytes(old, Store.Compact);
                if (old.Storage == HistoryMode.Encrypted)
                    bytes = ProtectedData.Protect(bytes, Encoding.UTF8.GetBytes("TaskChoir.Index.v1/" + old.Id), DataProtectionScope.CurrentUser);
                db.Execute("UPDATE sessions SET entry=? WHERE id=?", bytes, old.Id);
            }
            db.Execute("COMMIT");
        }
        var reopened = new HistoryCatalog(store);
        Check(images.Length == 2 && reopened.UsingIndex && reopened.RecordsRead == 2 &&
            reopened.Page(0, 10).Count(x => x.Outcome == SessionOutcome.ImageReady) == 2 &&
            reopened.AllCalls(0, 10).Stats == stats && originals.All(p => File.ReadAllBytes(p.Key).SequenceEqual(p.Value)) &&
            new HistoryCatalog(store).RecordsRead == 0,
            "upgrade only previously missing and partial image summaries once, leaving history and receipts untouched");
    }
}
