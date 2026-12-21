using System.IO;
using System.Text.Json;
using static TaskChoir.Words;

namespace TaskChoir.Tests;

internal static partial class Checks
{
    private static string VersionFolder => ExampleFolder("Checkout");
    private static List<Agent> OrderAgents() => [
        A("goods") with { Name = "订单核算" }, A("post") with { Name = "物流核算" }, A("total") with { Name = "结算复核" }
    ];
    private static Session Checkout(List<Agent> agents, int shipping = 6) => Conductor.Create(
        "核算三件商品的应付总额", VersionFolder, Flow.Parallel, 2, [new("goods", "单价 40"), new("post", "运费 " + shipping)],
        "total", agents, true, HistoryMode.Encrypted);

    // No provider or executable. Compute from the actual issued prompts. The
    // final member receives no prices except the two forwarded subtotals.
    private static Fixture VersionRunner() => new((r, _) =>
    {
        r.Trace!.Update(f => f with { Submitted = DateTimeOffset.UtcNow, HttpStatus = 200 });
        r.Trace.TextReceived();
        using var doc = JsonDocument.Parse(r.Prompt.Split('\n')[^1]);
        var data = doc.RootElement;
        string role = data.GetProperty("assignment").GetString()!;
        static int Number(string line) => int.Parse(line.Split(' ')[1]);
        var reply = r.Agent.Id switch
        {
            "goods" => "商品小计 " + Number(role) * 3 + " 元",
            "post" => "运费 " + Number(role) + " 元",
            "total" => "应付 " + data.GetProperty("contributions").EnumerateArray()
                .Sum(v => Number(v.GetProperty("text").GetString()!)) + " 元",
            _ => "fixture-" + r.Agent.Id + " " + CallFacts.Digest(r.Prompt)
        };
        return Task.FromResult(new Output(reply));
    });

    private static async Task TestRequirementVersions(bool emitReport = false)
    {
        Zh = true;
        var store = new Store(Path.Combine(sandbox, "change-plan"));
        var agents = OrderAgents();
        var runner = VersionRunner();
        var queue = new SessionQueue(store, runner);
        var policy = new WaitPolicy(WaitMode.Fixed, TimeSpan.FromSeconds(15));
        async Task Start(Session run, List<Agent>? current = null, IReadOnlyList<Part>? approve = null, AnswerSlice[]? selection = null)
        {
            queue.Submit(run, current ?? agents, policy, approved: approve, selection: selection);
            await queue.Completion.WaitAsync(TimeSpan.FromSeconds(10));
        }
        Session Open(Session r) => Store.ReadSession(store.History, r.Id);
        string FileOf(Session r) => Path.Combine(store.History, r.Id + ".json");
        var first = Checkout(agents);
        await Start(first);
        UserFeedback.Rate(first, first.Parts[0], Decision.Adopted);
        store.Write(first);
        var original = File.ReadAllBytes(FileOf(first));
        Check(first.Done && first.Parts[2].Answer == "应付 126 元" && runner.Calls.Count == 3, "v1 computes three items plus the original delivery charge");
        var edits = RequirementVersion.Edits(first);
        Reject(() => RequirementVersion.Fork(first, first.Text, edits, agents), "an unchanged version cannot trigger duplicate billing");
        Reject(() => RequirementVersion.Fork(first, " ", edits, agents), "a revision requires the shared brief");
        Reject(() => RequirementVersion.Fork(first, first.Text, edits[..1], agents), "a partial edit list cannot drop other results");
        edits[1] = new("运费 0", Test: RuleTest.Require, Literal: "运费 0 元");
        edits[0] = edits[0] with { Test = RuleTest.Require, Literal = "商品小计 120 元" };
        edits[2] = edits[2] with { Test = RuleTest.Avoid, Literal = "应付 126 元" };
        Session Fork() => RequirementVersion.Fork(first, first.Text, edits, agents);
        var next = Fork();
        var plan = RequirementVersion.Read(next)!;
        Check(plan is { Number: 2, Reused: 1 } && plan.ParentId == first.Id && next.Id != first.Id && next.ConfirmHandoffs &&
            plan.Steps.Select(s => s.Cause).SequenceEqual([ChangeCause.Reuse, ChangeCause.Role, ChangeCause.Dependency]) &&
            plan.Steps[2].Used.SequenceEqual([0, 1]) && runner.Calls.Count == 3 && store.Load().Count == 1,
            "preview identifies one independent reuse, one role edit and its dependent without saving or calling");
        Check(next.Parts[0].Answer == first.Parts[0].Answer && next.Parts[0].Id != first.Parts[0].Id &&
            next.Parts[0].Calls.Count == 0 && next.Parts[0].Evaluation == null && !UserFeedback.Rateable(next, next.Parts[0]) &&
            plan.Steps[0].Origin.CallId == first.Parts[0].Latest!.Id && next.Storage == HistoryMode.Encrypted,
            "reused text carries a source reference with no copied charge, rating or reply receipt");
        Check(RequirementVersion.Audit(next, plan) is { Passed: 1, Pending: 2, Unchecked: 2, EvidenceComplete: false },
            "new assertions check reused text and leave unsent work pending");
        Reject(() => RequirementVersion.Fork(first, first.Text, edits, [agents[0], agents[2]]), "a missing required connection blocks the preview");
        Reject(() => RequirementVersion.Fork(first, first.Text, edits, [agents[1] with { Kind = Adapter.Actions }, agents[2]]),
            "switching a required connection to offline never bypasses confirmation");
        var moved = Fork();
        moved.Parts[0].Answer += " altered";
        Reject(() => queue.Submit(moved, agents, policy), "reused answer changes are rejected before queue storage");
        var broken = Fork();
        broken.Parts[1].Status = Step.Done; broken.Parts[1].Answer = "forged";
        Reject(() => queue.Submit(broken, agents, policy), "a changed step cannot masquerade as completed");
        var unsupported = Fork();
        unsupported.Revision = JsonSerializer.SerializeToElement(new { Format = 7, Number = 2 });
        Reject(() => queue.Submit(unsupported, agents, policy), "unrecognized version metadata cannot enter the queue");
        var collision = Fork();
        store.Write(collision);
        var preserved = File.ReadAllBytes(FileOf(collision));
        Reject(() => queue.Submit(collision, agents, policy), "saving a new version refuses a pre-existing destination");
        Check(preserved.SequenceEqual(File.ReadAllBytes(FileOf(collision))), "a duplicate version ID cannot replace a record");
        File.Delete(FileOf(collision));
        var changed = Open(first);
        changed.Parts[1].Answer += "!";
        store.Write(changed);
        Reject(() => queue.Submit(next, agents, policy), "changing the persisted parent after preview invalidates the pending version");
        Check(!File.Exists(FileOf(next)) && runner.Calls.Count == 3, "all invalid plans preserve a zero-call boundary");
        File.WriteAllBytes(FileOf(first), original);
        await Start(next, [agents[1], agents[2]]);
        Check(runner.Calls.Count == 4 && runner.Calls.Last().Agent.Id == "post" &&
            !runner.Calls.Last().Prompt.Contains("商品小计") && !runner.Calls.Last().Prompt.Contains("应付 126") &&
            next.Parts[2].Status == Step.Waiting, "only the shipping member runs, with neither inherited answers nor local checks");
        next = Open(next);
        Check(next.Title.StartsWith("v2") && next.Storage == HistoryMode.Encrypted &&
            !File.ReadAllText(FileOf(next)).Contains("商品小计") && RequirementVersion.Read(next)!.Reused == 1,
            "a partially completed encrypted version reopens with its copied answer and waiting handoff");
        await Start(next, [agents[2]], Conductor.ReadyHandoffs(next));
        next = Open(next);
        Check(next.Done && runner.Calls.Count == 5 && runner.Calls.Last().Agent.Id == "total" &&
            runner.Calls.Last().Prompt.Contains("商品小计 120 元") && runner.Calls.Last().Prompt.Contains("运费 0 元") &&
            !runner.Calls.Last().Prompt.Contains("应付 126 元"), "the approved synthesis receives exactly the reused subtotal and revised charge");
        var result = RequirementVersion.Audit(next, RequirementVersion.Read(next)!);
        Check(result is { EvidenceComplete: true, Reused: 1, Receipts: 2, Passed: 3, Failed: 0, Invalid: 0, NoTest: 0 } &&
            next.Parts.Select(p => p.Answer).SequenceEqual(["商品小计 120 元", "运费 0 元", "应付 120 元"]),
            "all three independently expected amounts and local checks pass after exactly two new calls");
        var full = Checkout(agents, 0);
        var control = VersionRunner();
        await new Conductor(control, policy).Execute(full, agents);
        Check(control.Calls.Count == 3 && full.Parts.Select(p => p.Answer).SequenceEqual(next.Parts.Select(p => p.Answer)) &&
            original.SequenceEqual(File.ReadAllBytes(FileOf(first))), "incremental outputs match a fresh three-call control byte for byte with the v1 file unchanged");
        if (emitReport)
        {
            static string FileHash(byte[] bytes) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes));
            static object[] EvidenceRows(Session run) => run.Parts.Select((p, i) => (object)new
            {
                Index = i, p.AgentId, p.Role, p.Phase, p.Answer, Digest = CallFacts.Digest(p.Answer),
                Calls = p.Calls.Select(c => new { c.Data.Id, c.Data.PromptDigest, c.Data.AnswerDigest }).ToArray()
            }).ToArray();
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                Schema = 1, Exercise = "TC-VERSION-ORDER-1", Application = App.ProductVersion, Simulated = true,
                ProviderCalls = 0, ProviderCost = (decimal?)null, Units = 3, UnitPrice = 40, OldShipping = 6, NewShipping = 0,
                Before = FileHash(original), After = FileHash(File.ReadAllBytes(FileOf(first))),
                Parent = EvidenceRows(first), Revised = EvidenceRows(next), Control = EvidenceRows(full),
                Steps = plan.Steps.Select(s => new { s.Cause, s.Used, s.OldAnswer, s.Origin.CallId, s.Test, s.Literal }),
                Audit = result
            }, Store.Compact));
        }
        var archive = new HistoryCatalog(store);
        var profile = archive.Profiles()(default);
        Check(archive.Count == 2 && archive.AllCalls(0, 25).Stats.Count == 5 && profile.Calls == 5 && profile.Rated == 1,
            "index and profile count three original plus two new attempts and only the original assessment");
        Check(Store.Report(next).Contains("沿用原答复，未调用") && Store.Report(next).Contains("文字检查通过 3") &&
            !Store.Report(next, new HashSet<string> { next.Parts[2].Id }).Contains(first.Id) &&
            !Store.Report(next, new HashSet<string> { next.Parts[2].Id }).Contains("应付 126 元"),
            "a full report distinguishes provenance, while selected exports omit the parent and local expectations");
        var follow = RequirementVersion.Edits(next);
        follow[2] = follow[2] with { Rerun = true, Test = RuleTest.Require, Literal = "应付 126 元" };
        var last = RequirementVersion.Fork(next, next.Text, follow, [agents[2]]);
        await Start(last, [agents[2]]);
        Check(runner.Calls.Count == 5 && Conductor.ReadyHandoffs(last).Count == 1 && RequirementVersion.Read(last) is { Number: 3, Reused: 2 } chained &&
            chained.Steps[0].Origin.SessionId == first.Id && chained.Steps[1].Origin.SessionId == next.Id,
            "a synthesis-only v3 starts no call and keeps the actual v1 and v2 origins");
        await Start(last, [agents[2]], Conductor.ReadyHandoffs(last));
        var wrong = RequirementVersion.Audit(last, RequirementVersion.Read(last)!);
        Check(last.Done && wrong is { EvidenceComplete: true, Failed: 1, Passed: 2 } && !UserFeedback.CanPrepare(last),
            "successful transport does not erase a failing predeclared text check or create a new blind vote");
        var invalid = Open(last);
        invalid.Parts[2].Answer += " changed";
        Check(RequirementVersion.Audit(invalid, RequirementVersion.Read(invalid)!) is { Invalid: 1, Unchecked: 1, EvidenceComplete: false },
            "a modified new answer loses proof and its check remains pending");
        Reject(() => RequirementVersion.Edits(invalid), "a modified answer cannot be used as a new baseline");
        var badSource = Open(first);
        badSource.Parts[0].Calls[0].Data = badSource.Parts[0].Latest! with { PromptDigest = new string('0', 64) };
        Reject(() => RequirementVersion.Edits(badSource), "a mismatched original prompt prevents incremental reuse");
        var removed = Open(next);
        store.Delete(removed);
        Reject(() => RequirementVersion.Parent(store, last, RequirementVersion.Read(last)!), "an unavailable parent is reported explicitly");
        Check(RequirementVersion.Read(Open(last)) is { Reused: 2 } && Open(last).Parts[1].Answer == "运费 0 元",
            "deleting a parent leaves the current encrypted snapshot intact");
        await CheckVersionDependencies();
        await CheckVersionFailures();
    }

    private static async Task CheckVersionDependencies()
    {
        Zh = false;
        var store = new Store(Path.Combine(sandbox, "version-edges"));
        var members = new List<Agent> { A("a"), A("b"), A("c") };
        var policy = new WaitPolicy(WaitMode.Fixed, TimeSpan.FromSeconds(12));
        var f = VersionRunner();
        var queue = new SessionQueue(store, f);
        Session New(Flow flow, bool confirm = false) => Conductor.Create("Check\nall work", VersionFolder, flow, 3,
            [new("a", "one"), new("b", "two"), new("c", "three")], "c", members, true, HistoryMode.Plain, confirm);
        async Task Execute(Session r, bool approve = false, AnswerSlice[]? selection = null)
        {
            queue.Submit(r, members, policy, approved: approve ? Conductor.ReadyHandoffs(r) : null, selection: selection);
            await queue.Completion.WaitAsync(TimeSpan.FromSeconds(10));
        }
        Session Revise(Session parent, int which)
        {
            var changes = RequirementVersion.Edits(parent);
            changes[which] = changes[which] with { Role = "amended" };
            return RequirementVersion.Fork(parent, parent.Text.ReplaceLineEndings("\r\n"), changes, members);
        }
        var relay = New(Flow.Relay);
        await Execute(relay);
        var relay2 = Revise(relay, 1);
        Check(RequirementVersion.Read(relay2)!.Steps.Select(s => s.Cause).SequenceEqual(
            [ChangeCause.Reuse, ChangeCause.Role, ChangeCause.Dependency, ChangeCause.Dependency]) &&
            relay2.Text == relay.Text && relay2.Limit == 1, "relay changes propagate downstream and WPF line endings do not invalidate the whole brief");
        int was = f.Calls.Count;
        await Execute(relay2);
        for (int i = 1; i < 4; i++)
        {
            Check(Conductor.ReadyHandoffs(relay2).Single() == relay2.Parts[i] && f.Calls.Count == was + i - 1,
                "relay confirms only the next required recipient");
            await Execute(relay2, true);
        }
        Check(relay2.Done && f.Calls.Count == was + 3, "a relay skips exactly its unchanged prefix");
        var peer = New(Flow.Review);
        await Execute(peer);
        var peer2 = Revise(peer, 1);
        var peer3 = Revise(peer, 4);
        Check(RequirementVersion.Read(peer2)!.Reused == 2 && RequirementVersion.Read(peer3)!.Reused == 5 &&
            peer3.Parts[6].Status == Step.Queued, "a work change affects every review while one review change affects synthesis alone");
        var common = RequirementVersion.Fork(peer, "New common requirement", RequirementVersion.Edits(peer), members);
        Check(RequirementVersion.Read(common)!.Steps.All(s => s.Cause == ChangeCause.Brief) && common.Parts.All(p => p.Active),
            "a changed common brief invalidates every prior step");
        was = f.Calls.Count;
        await Execute(peer2); await Execute(peer2, true); await Execute(peer2, true);
        Check(peer2.Done && f.Calls.Count == was + 5 && RequirementVersion.Audit(peer2, RequirementVersion.Read(peer2)!).EvidenceComplete,
            "three reviewers and one synthesizer run only after their own approvals");
        var excerpts = New(Flow.Parallel, true);
        await Execute(excerpts);
        var chosen = excerpts.Parts[0];
        await Execute(excerpts, true, [AnswerSlice.From(chosen, 0, 12)]);
        var limited = Revise(excerpts, 1);
        var linked = Revise(excerpts, 0);
        Check(RequirementVersion.Read(limited)!.Steps[^1] is { Cause: ChangeCause.Reuse, Used: [0] } &&
            RequirementVersion.Read(linked)!.Steps[^1].Cause == ChangeCause.Dependency,
            "an excerpt depends on the source actually shared, excluding other independent answers");
        was = f.Calls.Count;
        await Execute(limited);
        Check(limited.Done && limited.Parts[^1].Answer == excerpts.Parts[^1].Answer && f.Calls.Count == was + 1 &&
            RequirementVersion.Read(Revise(limited, 0))!.Steps[^1].Cause == ChangeCause.Dependency,
            "an inherited excerpt retains its dependency in a third generation");
        var waiting = Revise(peer, 5);
        await Execute(waiting);
        var external = Store.ReadSession(store.History, waiting.Id);
        external.Parts[5].Error = "another editor";
        store.Write(external);
        Reject(() => queue.Submit(waiting, members, policy, approved: Conductor.ReadyHandoffs(waiting)),
            "a saved version changed outside the preview cannot be overwritten by a stale handoff");
        Check(Store.ReadSession(store.History, waiting.Id).Parts[5].Error == "another editor",
            "stale approval keeps the external edit and the held state intact");
        store.Write(waiting);
        waiting.Parts[1].Answer += "changed";
        Reject(() => queue.Submit(waiting, members, policy, approved: Conductor.ReadyHandoffs(waiting)),
            "changed reused text blocks approval even after the initial queue check");
        var pending = Conductor.Create("blind", VersionFolder, Flow.Parallel, 2, [new("a"), new("b")], "", members, true);
        UserFeedback.Prepare(pending);
        await Execute(pending);
        Reject(() => RequirementVersion.Edits(pending), "a pending blind ballot cannot disclose identities through revision");
        pending.Storage = HistoryMode.Temporary;
        UserFeedback.Reveal(pending);
        Reject(() => RequirementVersion.Edits(pending), "temporary outputs cannot become persistent revisions");
        Zh = true;
    }

    private static async Task CheckVersionFailures()
    {
        var store = new Store(Path.Combine(sandbox, "change-failures"));
        var agents = new List<Agent> { A("a"), A("b"), A("c") };
        var policy = new WaitPolicy(WaitMode.Fixed, TimeSpan.FromSeconds(12));
        var parent = Conductor.Create("trace changes", store.Workspace, Flow.Parallel, 2,
            [new("a", "keep"), new("b", "initial")], "c", agents, true);
        await new Conductor(VersionRunner(), policy).Execute(parent, agents);
        store.Write(parent);
        var changes = RequirementVersion.Edits(parent);
        changes[1] = new("new role");
        var retry = RequirementVersion.Fork(parent, parent.Text, changes, agents);
        int attempts = 0;
        var ok = VersionRunner();
        var flaky = new Fixture((r, token) => ++attempts == 1
            ? Task.FromException<Output>(new IOException("fixture failure")) : ok.Run(r, token));
        var queue = new SessionQueue(store, flaky);
        queue.Submit(retry, agents, policy);
        await queue.Completion;
        Check(retry.Parts[1].Status == Step.Failed && retry.Parts[2].Status == Step.Skipped &&
            retry.Parts[0].Answer == parent.Parts[0].Answer && attempts == 1,
            "a failed changed member preserves the independent answer and skips its dependent");
        retry = Store.ReadSession(store.History, retry.Id);
        queue.Submit(retry, agents, policy, retry: retry.Parts[1]);
        await queue.Completion;
        Check(retry.Parts[1].Calls.Count == 2 && retry.Parts[2].Status == Step.Waiting && attempts == 2 &&
            retry.Parts[0].Calls.Count == 0, "after restart, one explicit retry preserves the original failure and waits for handoff");
        queue.Submit(retry, agents, policy, approved: Conductor.ReadyHandoffs(retry));
        await queue.Completion;
        Check(retry.Done && attempts == 3 && RequirementVersion.Audit(retry, RequirementVersion.Read(retry)!) is
            { Reused: 1, Receipts: 2, Pending: 0, Invalid: 0 }, "a revised retry never counts two successful answers for one step");

        var gate = new TaskCompletionSource<Output>(TaskCreationOptions.RunContinuationsAsynchronously);
        var blocked = new Fixture((r, token) => gate.Task.WaitAsync(token));
        var backlog = new SessionQueue(store, blocked);
        var preceding = Conductor.Create("hold", store.Workspace, Flow.Parallel, 1, [new("a")], "", agents, true, HistoryMode.Temporary);
        var withdrawn = RequirementVersion.Fork(parent, parent.Text, changes, agents);
        backlog.Submit(preceding, agents, policy);
        try
        {
            backlog.Submit(withdrawn, agents, policy);
            Check(backlog.Withdraw(withdrawn) && withdrawn.Parts[0].Status == Step.Done &&
                withdrawn.Parts.Skip(1).All(p => p.Status == Step.Cancelled) && withdrawn.Parts.All(p => p.Calls.Count == 0),
                "withdrawing a queued revision cancels only new work and retains inherited proof");
        }
        finally { gate.TrySetResult(new Output("released")); await backlog.Completion; }
        Check(blocked.Calls.Count == 1 && RequirementVersion.Read(Store.ReadSession(store.History, withdrawn.Id))?.Reused == 1,
            "no withdrawn step reaches its fixture after the preceding job completes");

        var cli = agents[1] with { Kind = Adapter.Codex, Location = Path.Combine(AppContext.BaseDirectory, "TaskChoir.Tests.exe") };
        var native = new List<Agent> { agents[0], cli, agents[2] };
        var recovered = RequirementVersion.Fork(parent, parent.Text, changes, native);
        recovered.KeepClientHistory = true;
        var interrupted = new Fixture((r, _) =>
        {
            r.Trace!.Update(f => f with { Submitted = DateTimeOffset.UtcNow, SessionId = Guid.NewGuid().ToString("D"), TurnId = "fixture-turn" });
            return Task.FromException<Output>(new IOException("fixture stop"));
        });
        var nativeQueue = new SessionQueue(store, interrupted);
        nativeQueue.Submit(recovered, native, policy);
        await nativeQueue.Completion;
        var failed = recovered.Parts[1];
        var receipt = failed.Latest!;
        NativeRecovery.Accept(recovered, failed, new(receipt.Id, receipt.PromptDigest!, "fixture-turn", "recovered output"));
        store.Write(recovered);
        var resume = new SessionQueue(store, ok);
        resume.Submit(recovered, native, policy, approved: Conductor.ReadyHandoffs(recovered));
        await resume.Completion;
        Check(recovered.Done && failed.Latest!.End == CallEnd.Failed &&
            RequirementVersion.Audit(recovered, RequirementVersion.Read(recovered)!) is { Receipts: 1, Recovered: 1, Reused: 1, Invalid: 0 } &&
            !RequirementVersion.Candidate(recovered) && ok.Calls.Last().Prompt.Contains("recovered output"),
            "a matching native recovery can be shared manually without turning into a new success receipt or reuse source");
    }
}
