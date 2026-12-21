using System.IO;
using static TaskChoir.Words;

namespace TaskChoir.Tests;

internal static partial class Checks
{
    private static async Task TestCollaborationControls()
    {
        Zh = false;
        var catalog = AssignmentPlanner.Catalog();
        var bug = AssignmentPlanner.Classify(catalog, "Fix the page 2 bug\nsample file");
        var group = new List<Agent>
        {
            A("qa") with { Name = "Test engineer" },
            A("dev") with { Name = "Backend developer" },
            A("review") with { Name = "Reviewer" }
        };
        var roles = AssignmentPlanner.Suggest(bug, group);
        Check(bug.Name == "Bug fix" && roles.Select(x => x.Order).SequenceEqual([2, 0, 1]), "specialists get distinct duties independent of seat order");
        Check(AssignmentPlanner.Suggest(bug, group.Take(2).ToList()).Select(x => x.Order).SequenceEqual([2, 0]),
            "two-person plan includes a fix and dedicated tests");
        Check(AssignmentPlanner.Suggest(bug, [group[0] with { Role = "developer" }, group[1] with { Role = "test" }])[0].Order == 0,
            "default assignment takes priority over an ambiguous display name");
        var six = Enumerable.Range(1, 6).Select(n => A("member-" + n)).ToList();
        Check(catalog.All(s => AssignmentPlanner.Suggest(s, six).Select(x => x.Seat.Instruction).Distinct().Count() == 6),
            "all role scenarios cover six seats without repeated duties");
        Check(AssignmentPlanner.Classify(catalog, "an unrelated request").Name == "General" &&
            AssignmentPlanner.Suggest(bug, [group[0]])[0].Seat.Instruction.Contains("entire brief"), "generic fallback and single-member coverage");
        Zh = true;
        var zh = AssignmentPlanner.Catalog();
        Check(AssignmentPlanner.Classify(zh, "开发新功能，实现商品查询").Name == "功能开发" &&
            AssignmentPlanner.Classify(zh, "修复分页重复错误").Name == "缺陷修复", "Chinese classification");
        Zh = false;
        string secret = "sk-" + Guid.NewGuid().ToString("N");
        Check(SensitiveText.Detected(secret) && SensitiveText.Detected("API_KEY=" + Guid.NewGuid().ToString("N")) &&
            SensitiveText.Detected("Authorization: Bearer " + Guid.NewGuid().ToString("N")) &&
            !SensitiveText.Detected("Obtain an API key from the provider. " + new string('a', 64000)), "local credential warning and long ordinary input");

        var store = new Store(Path.Combine(sandbox, "handoffs"));
        var seats = roles.Select(s => s.Seat).ToList();
        Session Make(Flow mode, bool temp = false, bool pause = true) =>
            Conductor.Create("Test the task", store.Workspace, mode, 2, seats, "dev", group, true,
                temp ? HistoryMode.Temporary : HistoryMode.Plain, pause);
        static Conductor Runner(IRunner fixture) => new(fixture, TimeSpan.FromSeconds(5));
        static Task Approve(Session session, Conductor engine, List<Agent> members) =>
            engine.Execute(session, members, approved: Conductor.ReadyHandoffs(session));
        static async Task Disallow(Task attempt, string name)
        {
            try { await attempt; }
            catch (InvalidOperationException) { Check(true, name); return; }
            throw new Exception("Unexpected approval: " + name);
        }
        var fake = new Fixture();
        var engine = Runner(fake);
        var review = Make(Flow.Review);
        await engine.Execute(review, group);
        Check(review.Count == 3 && !review.Active && Conductor.ReadyHandoffs(review).Count == 3 &&
            fake.Calls.Count == 3 && review.Status == "On hold", "peer review pauses after the independent round");
        store.Write(review);
        review = store.Load().Single();
        Check(review.ConfirmHandoffs && Conductor.ReadyHandoffs(review).Count == 3, "waiting survives app restart without resending");
        var first = Conductor.ReadyHandoffs(review)[0];
        await Disallow(engine.Execute(review, group, approved: [first, first]), "duplicate approvals rejected");
        await Disallow(engine.Execute(review, group, approved: [review.Parts.Last()]), "synthesis cannot bypass incomplete reviews");
        Check(fake.Calls.Count == 3 && !review.Active, "invalid approvals do not send or mutate a session");
        await engine.Execute(review, group, approved: [first]);
        Check(review.Count == 4 && fake.Calls.Count == 4 && fake.Calls.Last().Agent.Id == first.AgentId &&
            Conductor.ReadyHandoffs(review).Count == 2, "single approval sends to exactly one reviewer");
        await Disallow(engine.Execute(review, group, approved: [first]), "completed approvals cannot be reused");
        await Approve(review, engine, group);
        Check(review.Count == 6 && Conductor.ReadyHandoffs(review).Single().Phase == Phase.Synthesis, "synthesis has a separate checkpoint");
        await Approve(review, engine, group);
        Check(review.Done && fake.Calls.Count == 7, "all approved peer steps run exactly once");
        var relay = Make(Flow.Relay);
        await engine.Execute(relay, group);
        for (int done = 1; done <= 3; done++)
        {
            Check(relay.Count == done && Conductor.ReadyHandoffs(relay).Single() == relay.Parts[done], "only the next relay recipient is available " + done);
            await Approve(relay, engine, group);
        }
        Check(relay.Done && fake.Calls.Count == 11, "approved relay and final synthesis complete");
        var temp = Make(Flow.Parallel, true, false);
        var flagged = new Fixture((req, ct) => Task.FromResult(new Output(req.Agent.Id == "qa" ? secret : "normal")));
        var privateRunner = Runner(flagged);
        privateRunner.Changed += () => store.Write(temp);
        await privateRunner.Execute(temp, group);
        Check(flagged.Calls.Count == 3 && Conductor.ReadyHandoffs(temp).Single().Phase == Phase.Synthesis &&
            !flagged.Calls.Any(c => c.Prompt.Contains(secret)), "suspected secret pauses automatic forwarding");
        await Approve(temp, privateRunner, group);
        Check(temp.Done && flagged.Calls.Count == 4 && store.Load().Single().Id == review.Id &&
            !Directory.EnumerateFiles(store.History).Any(x => x.Contains(temp.Id)), "temporary runs never write task history");
        string destination = Directory.CreateDirectory(Path.Combine(sandbox, "copy-handoffs")).FullName;
        var copied = store.ChangeHistoryFolder(new Settings { Agents = group }, destination, [temp, review], true);
        Check(copied.Single().Id == review.Id && Directory.EnumerateFiles(destination).Count() == 1, "history copy excludes temporary sessions");
        var failed = Make(Flow.Review);
        int failures = 0;
        var failsOnce = new Fixture((req, ct) => req.Agent.Id == "qa" && ++failures == 1
            ? Task.FromException<Output>(new InvalidDataException("Fixture failure")) : Task.FromResult(new Output("ok")));
        var repair = Runner(failsOnce);
        await repair.Execute(failed, group);
        var broken = failed.Parts.Single(p => p.Status == Step.Failed);
        await repair.Execute(failed, group, broken);
        Check(failsOnce.Calls.Count == 4 && Conductor.ReadyHandoffs(failed).Count == 3 && failed.Count == 3,
            "retrying a failed first round never bypasses handoff approval");
        await Approve(failed, repair, group);
        await Approve(failed, repair, group);
        Check(failed.Done && failsOnce.Calls.Count == 8, "retry, review and synthesis recover without duplicate work");

        string marker = "case-" + Guid.NewGuid().ToString("N");
        var protectedRun = Conductor.Create(marker, store.Workspace, Flow.Review, 2, seats, "dev", group, true,
            HistoryMode.Encrypted, true);
        var secureRunner = Runner(new Fixture());
        secureRunner.Changed += () => store.Write(protectedRun);
        await secureRunner.Execute(protectedRun, group);
        string file = Path.Combine(store.History, protectedRun.Id + ".json");
        string raw = File.ReadAllText(file);
        Check(raw.Contains("ProtectedV1") && !raw.Contains(marker) && !raw.Contains("reply-") &&
            !raw.Contains("Workspace") && !raw.Contains(group[0].Label) && !Directory.EnumerateFiles(store.History, "*.tmp").Any(),
            "Windows-protected history has no plaintext inputs, answers, paths or names");
        var opened = store.Load().Single(s => s.Id == protectedRun.Id);
        Check(opened.Storage == HistoryMode.Encrypted && opened.Text == marker && opened.Count == 3 && opened.ConfirmHandoffs,
            "encrypted sessions and handoff preferences survive reload");
        await Approve(opened, Runner(new Fixture()), group);
        store.Write(opened);
        Check(!File.ReadAllText(file).Contains(marker) && store.Load().Single(s => s.Id == opened.Id).Count == 6,
            "continuing a protected run cannot downgrade its saved format");
        string moved = Directory.CreateDirectory(Path.Combine(sandbox, "protected-copy")).FullName;
        var prefs = new Settings { Agents = group, DefaultHistoryMode = HistoryMode.Encrypted };
        store.ChangeHistoryFolder(prefs, moved, store.Load(), true);
        var fresh = new Store(store.Root);
        var restored = fresh.ReadSettings();
        string copy = Path.Combine(moved, Path.GetFileName(file));
        Check(restored.DefaultHistoryMode == HistoryMode.Encrypted && fresh.Load().Count == 2 &&
            !File.ReadAllText(copy).Contains(marker) && File.Exists(file), "copy preserves protected and plain history without changing originals");
        string wrong = Path.Combine(moved, Guid.NewGuid().ToString("N") + ".json");
        File.Copy(copy, wrong);
        Check(fresh.Load().Count == 2 && fresh.Unreadable == 1 && File.Exists(wrong) &&
            !File.ReadAllText(wrong).Contains(marker), "foreign protected envelope remains unreadable and is never rewritten");
        string damaged = Path.Combine(moved, Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(damaged, "{\"ProtectedV1\":\"!\"}");
        Check(fresh.Load().Count == 2 && fresh.Unreadable == 2 && File.Exists(damaged), "corrupt envelopes do not break other history");
        string output = Store.Report(opened, new HashSet<string> { opened.Parts[0].Id });
        Check(output.Contains("reply-qa") && !output.Contains(marker) && !output.Contains("reply-dev") &&
            !output.Contains(opened.Parts[0].Role) && !output.Contains(group[0].Name) && !output.Contains(store.Workspace),
            "selected export excludes the brief, other answers and connection metadata");
    }
}
