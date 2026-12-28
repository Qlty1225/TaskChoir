using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Windows.Automation;
using System.Windows.Controls;
using static TaskChoir.Words;

namespace TaskChoir.Tests;

internal static partial class Checks
{
    private const string Routing = """
        {"summary":"先核算商品，再核算配送。","jobs":[{"slot":1,"task":"核算商品小计","after":[]},{"slot":2,"task":"依据小计核算配送金额","after":[1]}]}
        """;
    private const string RoutingFeedback = """
        {"summary":"运费门槛已满足，需要修订。","jobs":[{"slot":2,"task":"核对满百免邮条件","after":[]}]}
        """;
    private const string NoRevision = """{"summary":"已核对交付要求。","jobs":[]}""";
    private static List<Agent> CoordinatorTeam() =>
        [A("lead") with { Name = "Orchid Studio", Role = "计划、复核与汇总" },
         A("prices") with { Name = "Birch Lab", Role = "商品定价" },
         A("shipping") with { Name = "Iris Works", Role = "物流审核" }];

    private static Fixture CoordinatorRunner(string first = Routing, string decision = RoutingFeedback,
        Func<Request, CancellationToken, Task>? before = null, string price = "商品小计 120 元")
    {
        int turns = 0;
        int shipment = 0;
        return new(async (request, token) =>
        {
            request.Trace!.Update(f => f with { Submitted = DateTimeOffset.UtcNow, HttpStatus = 200,
                ReportedModel = request.Agent.Model, ModelVersion = "example", ModelSource = ModelEvidence.Api });
            if (before != null) await before(request, token);
            request.Trace.TextReceived();
            string reply = request.Agent.Id switch
            {
                "lead" => Interlocked.Increment(ref turns) switch { 1 => first, 2 => decision, _ => "最终应付金额 120 元" },
                "prices" => price,
                "shipping" => Interlocked.Increment(ref shipment) == 1 ? "配送 6 元" : "修订运费 0 元",
                _ => "another member"
            };
            return new Output(reply);
        });
    }

    private static async Task TestDirector()
    {
        Zh = true;
        var store = new Store(Path.Combine(sandbox, "director"));
        var members = CoordinatorTeam();
        var policy = new WaitPolicy(WaitMode.Fixed, TimeSpan.FromSeconds(12));
        var seats = members.Select(m => new Seat(m.Id, m.Role)).ToList();
        Session New(bool automatic = true, int rework = 1, HistoryMode storage = HistoryMode.Encrypted, int limit = 2) =>
            Director.Create("三件商品，满百免邮，核算总价。", store.Workspace, limit, seats, "lead", members, storage, rework, automatic);
        var f = CoordinatorRunner();
        var run = New();
        var queue = new SessionQueue(store, f);
        Check(Director.Valid(run) && run.Coordinator!.Maximum == 6 && run.Parts.Count == 1 && !UserFeedback.CanPrepare(run),
            "the frozen coordinator pool starts with a single planning step and a six-call upper bound");
        Reject(() => Director.Create("task", store.Workspace, 1, seats[..1], "lead", members, HistoryMode.Plain, 0, false),
            "one member cannot be both coordinator and the entire worker team");
        Reject(() => New(rework: 3), "revision budget cannot exceed the candidate count");
        Reject(() => Director.Create("task", store.Workspace, 1, seats, "outside", members, HistoryMode.Plain, 1, true),
            "unknown coordinator IDs cannot introduce a new recipient");
        var swapped = members.Select(m => m.Id == "prices" ? m with { Model = "replaced" } : m).ToList();
        Reject(() => queue.Submit(run, swapped, policy), "a modified candidate model after preview prevents the initial request");
        Check(f.Calls.IsEmpty && store.Load().Count == 0, "failed preflight makes no local record and no provider calls");
        queue.Submit(run, members, policy);
        await queue.Completion.WaitAsync(TimeSpan.FromSeconds(10));
        Check(run.Done && Director.Valid(run) && !run.AutoDispatch && f.Calls.Count == 6 &&
            run.Parts.Select(p => p.Phase).SequenceEqual([Phase.Planning, Phase.Work, Phase.Work, Phase.Review, Phase.Refinement, Phase.Synthesis]),
            "the selected coordinator plans, dispatches a dependency chain, reviews, revises once and synthesizes");
        var requests = f.Calls.ToArray();
        CheckCoordinatorExcerpts(run, requests);
        foreach (int version in new[] { 1, 2 })
            await CheckLegacyCoordinator(store, New(storage: HistoryMode.Temporary), members, policy, version);
        Check(requests.Select(r => r.Agent.Id).SequenceEqual(["lead", "prices", "shipping", "lead", "shipping", "lead"]) &&
            requests[0].Prompt.Contains("Birch Lab") && !requests[0].Prompt.Contains("127.0.0.1") &&
            !requests[1].Prompt.Contains("物流审核") && requests[2].Prompt.Contains("商品小计 120 元") &&
            requests[4].Prompt.Contains("配送 6 元") && !requests[4].Prompt.Contains("商品小计 120 元") &&
            requests[5].Prompt.Contains("修订运费 0 元"), "per-worker inputs contain only designated dependencies, with no roster endpoint leakage");
        Check(run.Parts.All(p => RequirementVersion.Evidence(run, p)) && run.Parts.All(p => p.Calls.Count == 1) &&
            !RequirementVersion.Candidate(run), "each dynamically materialized step has its own reproducible prompt and receipt");
        Zh = false;
        var restored = Store.ReadSession(store.History, run.Id);
        Check(!restored.AutoDispatch && restored.Done && restored.Parts.All(p => RequirementVersion.Evidence(restored, p)) &&
            !File.ReadAllText(Path.Combine(store.History, run.Id + ".json")).Contains("Birch Lab") &&
            Store.Report(restored).Contains("Revisions 1/1") && new HistoryCatalog(store).AllCalls(0, 25).Stats.Count == 6,
            "protected records reopen in a different language with the same routing, receipts and no live authorization");
        Zh = true;

        var manual = New(automatic: false);
        var manualRunner = CoordinatorRunner();
        var sessionQueue = new SessionQueue(store, manualRunner);
        sessionQueue.Submit(manual, members, policy);
        await sessionQueue.Completion;
        manual = Store.ReadSession(store.History, manual.Id);
        Check(manualRunner.Calls.Count == 1 && !manual.Done && Conductor.ReadyHandoffs(manual).Single().AgentId == "prices" &&
            manual.Parts[2].Status == Step.Waiting, "manual mode pauses after planning and only releases dependency-ready work");
        Reject(() => sessionQueue.Submit(manual, swapped, policy, approved: [manual.Parts[1]]), "connection drift prevents a later directed handoff");
        var old = manual.Parts[0];
        Reject(() => Director.ReplacePlan(manual, old, [new(1, "bad", [2])]), "manual assignment also rejects references to future slots");
        Director.ReplacePlan(manual, old, [new(1, "人工核算", []), new(2, "人工核对", [])]);
        store.Write(manual);
        Check(Conductor.ReadyHandoffs(manual).Count == 2 && manual.Parts[1].Dispatch!.Edited && manualRunner.Calls.Count == 1,
            "a manual plan edit preserves the original coordinator message and sends nothing");
        sessionQueue.Submit(manual, members, policy, approved: [manual.Parts[2]]);
        await sessionQueue.Completion;
        Check(Director.Editable(manual) == null && Conductor.ReadyHandoffs(manual).Single() == manual.Parts[1] &&
            manualRunner.Calls.Count == 2, "after one job starts, the original plan cannot be rewritten under its receipt");
        for (int step = 1; step <= 4; step++)
        {
            sessionQueue.Submit(manual, members, policy, approved: Conductor.ReadyHandoffs(manual));
            await sessionQueue.Completion;
            Check(manualRunner.Calls.Count == step + 2, "a manual approval never authorizes a subsequent stage");
        }
        Check(manual.Done && Director.Valid(manual), "manual execution reaches final synthesis without repeating a worker");

        var adversarial = new[]
        {
            "no JSON", "{}", """{"summary":"no jobs","jobs":[]}""",
            Routing.Replace("\"slot\":1", "\"slot\":4"), Routing.Replace("\"slot\":2", "\"slot\":1"),
            Routing.Replace("\"after\":[1]", "\"after\":[2]"), Routing.Replace("\"after\":[1]", "\"after\":[1,1]"),
            Routing.Replace("\"slot\":1", "\"slot\":0"), Routing.Replace("\"slot\":1", "\"slot\":1,\"url\":\"external\""),
            Routing.Replace("\"slot\":1", "\"slot\":2,\"slot\":1"), Routing.Replace("核算商品小计", new string('x', 2001))
        };
        var invalid = New(true, storage: HistoryMode.Temporary);
        foreach (var bad in adversarial)
        {
            invalid = New(true, storage: HistoryMode.Temporary);
            var badRunner = CoordinatorRunner(bad);
            await new Conductor(badRunner, policy).Execute(invalid, members);
            Check(invalid is { Done: false, Active: false } && Director.Editable(invalid) != null && badRunner.Calls.Count == 1,
                "unparseable, duplicate, over-limit or unauthorized plans stop before dispatch");
        }
        Director.ReplacePlan(invalid, invalid.Parts[0], [new(2, "recovered manually", [])]);
        Check(Conductor.ReadyHandoffs(invalid).Single().AgentId == "shipping", "a user can replace an invalid plan without repeating planning");
        var noBudget = New(rework: 0);
        var tooMany = CoordinatorRunner();
        await new Conductor(tooMany, policy).Execute(noBudget, members);
        Check(!noBudget.Done && tooMany.Calls.Count == 4 && Director.Editable(noBudget)?.Phase == Phase.Review,
            "an over-budget revision request never creates a worker call");
        Director.ReplacePlan(noBudget, noBudget.Parts[^1], []);
        Check(Conductor.ReadyHandoffs(noBudget).Single().Phase == Phase.Synthesis,
            "a human can decline revisions and review the synthesis request");
        var single = New(rework: 0);
        var subset = CoordinatorRunner("""{"summary":"one","jobs":[{"slot":1,"task":"only","after":[]}]}""", NoRevision);
        await new Conductor(subset, policy).Execute(single, members);
        Check(single.Done && subset.Calls.Count == 4 && subset.Calls.All(r => r.Agent.Id != "shipping"),
            "the coordinator can omit unnecessary candidates and skip revisions");
        var caution = New();
        var danger = CoordinatorRunner(Routing.Replace("核算商品小计", "password=synthetic-example"));
        await new Conductor(danger, policy).Execute(caution, members);
        Check(danger.Calls.Count == 1 && Conductor.ReadyHandoffs(caution).Count == 1, "suspected secrets in generated assignments force explicit review");
        var longRun = New();
        var huge = CoordinatorRunner(price: new string('x', TextLimits.AutoAnswer + 1));
        await new Conductor(huge, policy).Execute(longRun, members);
        Check(huge.Calls.Count == 2 && Conductor.ReviewSize(longRun, longRun.Parts[2]),
            "long upstream output never bypasses excerpt review in automatic mode");

        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var parallel = Routing.Replace("[1]", "[]");
        var paused = CoordinatorRunner(parallel, before: async (r, token) =>
        {
            if (r.Agent.Id != "prices") return;
            entered.TrySetResult();
            await release.Task.WaitAsync(token);
        });
        var pauseRun = New(limit: 1);
        var pauseQueue = new SessionQueue(store, paused);
        pauseQueue.Submit(pauseRun, members, policy);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
        pauseQueue.Engine!.TakeOver();
        release.TrySetResult();
        await pauseQueue.Completion;
        Check(paused.Calls.Count == 2 && pauseRun.Parts[1].Status == Step.Done && pauseRun.Parts[2].Status == Step.Waiting,
            "takeover permits an active reply to finish while holding a worker waiting for the concurrency slot");
        var copy = Store.ReadSession(store.History, pauseRun.Id);
        copy.Parts[1].Answer += "modified";
        Reject(() => pauseQueue.Submit(copy, members, policy, approved: [copy.Parts[2]]),
            "a stale or modified result cannot be shared by continuing a saved plan");
        var manualGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var manualStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var manualRun = New(automatic: false, limit: 1);
        var batch = CoordinatorRunner(parallel, before: async (r, token) =>
        {
            if (r.Agent.Id != "prices") return;
            manualStarted.TrySetResult();
            await manualGate.Task.WaitAsync(token);
        });
        var manualQueue = new SessionQueue(store, batch);
        manualQueue.Submit(manualRun, members, policy);
        await manualQueue.Completion;
        manualQueue.Submit(manualRun, members, policy, approved: Conductor.ReadyHandoffs(manualRun));
        await manualStarted.Task.WaitAsync(TimeSpan.FromSeconds(4));
        manualQueue.Engine!.TakeOver();
        manualGate.TrySetResult();
        await manualQueue.Completion;
        Check(batch.Calls.Count == 2 && manualRun.Parts[1].Status == Step.Done &&
            Director.HeldAssignments(manualRun).SequenceEqual([manualRun.Parts[2]]) && Director.Valid(manualRun),
            "takeover holds the unsent portion of a manually approved batch at the concurrency boundary");
        var failure = CoordinatorRunner(parallel, before: (r, _) => r.Agent.Id == "shipping"
            ? Task.FromException(new IOException("simulated interruption")) : Task.CompletedTask);
        var failedRun = New();
        var failureQueue = new SessionQueue(store, failure);
        failureQueue.Submit(failedRun, members, policy);
        await failureQueue.Completion;
        Check(failedRun.Parts[1].Status == Step.Done && failedRun.Parts[2].Status == Step.Failed && failure.Calls.Count == 3,
            "worker failure leaves its independent sibling intact and blocks the coordinator review");
        var recovery = CoordinatorRunner();
        var resume = new SessionQueue(store, recovery);
        resume.Submit(failedRun, members, policy, retry: failedRun.Parts[2]);
        await resume.Completion;
        Check(recovery.Calls.Count == 1 && failedRun.Parts[2].Calls.Count == 2 &&
            Conductor.ReadyHandoffs(failedRun).Single().Phase == Phase.Review,
            "an explicit retry cannot restore automatic permission");
        failedRun.Parts.RemoveAt(failedRun.Parts.Count - 1);
        store.Write(failedRun);
        var gap = Store.ReadSession(store.History, failedRun.Id);
        Director.CheckCurrent(store, gap);
        Director.Advance(gap);
        Check(!gap.Done && Director.Valid(gap) && Conductor.ReadyHandoffs(gap).Single().Phase == Phase.Review &&
            recovery.Calls.Count == 1 && !gap.AutoDispatch, "a crash between receipt and next step recovers to a review hold");
        gap.Parts[2].Status = Step.Failed;
        Check(!Director.Valid(gap), "a spliced review that omits a failed prerequisite is invalid");

        var six = members.Concat(new[] { A("tax"), A("ledger") with { Role = "lead-test" }, A("proof") }).ToList();
        var all = Director.Create("核对账单", store.Workspace, 3, six.Select(m => new Seat(m.Id, m.Role)).ToList(),
            "ledger", six, HistoryMode.Plain, 5, true);
        var plan = JsonSerializer.Serialize(new { summary = "all", jobs = Enumerable.Range(1, 5).Select(i =>
            new { slot = i, task = "Check " + i, after = Array.Empty<int>() }) });
        int leads = 0;
        using var client = new HttpClient(new MockHttp(async message =>
        {
            string packet = await message.Content!.ReadAsStringAsync();
            using var body = JsonDocument.Parse(packet);
            var input = body.RootElement.GetProperty("messages")[0].GetProperty("content").GetString()!;
            using var json = JsonDocument.Parse(input[(input.LastIndexOf('\n') + 1)..]);
            string reply = json.RootElement.Text("preference") == "lead-test"
                ? Interlocked.Increment(ref leads) < 3 ? plan : "final"
                : "checked item";
            var answer = new { model = "route-example", choices = new[] { new { message = new { content = reply }, finish_reason = "stop" } },
                usage = new { prompt_tokens = 7, completion_tokens = 3 } };
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(answer)) };
        }));
        var wire = new Fixture((request, token) => ApiAdapter.Run(request, token, client));
        var full = new SessionQueue(store, wire);
        full.Submit(all, six, policy);
        await full.Completion;
        var saved = Store.ReadSession(store.History, all.Id);
        Check(saved.Done && Director.Valid(saved) && saved.Parts.Count == 13 && wire.Calls.Count == 13 &&
            saved.Parts[0].AgentId == "ledger" && leads == 3 && saved.Parts[^1].Answer == "final" &&
            saved.Parts.All(p => p.InputTokens == 7 && p.OutputTokens == 3 && RequirementVersion.Evidence(saved, p)),
            "real API serialization with a mock HTTP handler reaches exactly 13 receipts with a non-first coordinator and five revisions");
        Check(wire.Calls.Where(x => x.Agent.Id != "ledger").All(x => !x.Prompt.Contains("lead-test")),
            "worker prompts contain no coordinator-only role text");
    }

    private static async Task TestDirectorViews()
    {
        Zh = true;
        var store = new Store(Path.Combine(sandbox, "directed-view"));
        // API fixtures never access this illustrative path shown in documentation.
        var settings = new Settings { Agents = CoordinatorTeam(), Chinese = true, DefaultHistoryMode = HistoryMode.Encrypted,
            WorkingFolder = ExampleFolder("Orders") };
        var runner = CoordinatorRunner();
        var shell = new Workbench(store, settings, runner);
        var ui = new DesktopView(() => shell);
        bool Has(string name) => ui.Buttons().Any(b => AutomationProperties.GetName(b) == name);
        TextBox Brief() => Walk<TextBox>(shell).First(c => c.AcceptsReturn && !c.IsReadOnly);
        await ui.Layout();
        Brief().Text = "三件商品，满百免邮，核算应付金额。";
        await ui.Shot("coordinator-default-zh", 1320, 884);
        await ui.Shot("coordinator-default-small-zh", 880, 570);
        Check(Has("主控协作") && Has("手动分工") && ui.Text("执行候选") && !ui.Text("最终汇总") &&
            Walk<TextBox>(shell).All(t=>!AutomationProperties.GetName(t).EndsWith(" 分工")),
            "a new multi-agent task starts in coordinator mode without fixed role fields");
        var dispatch = Walk<CheckBox>(shell).Single(b => b.Name == "DispatchAfterPlan");
        Check(dispatch.IsChecked == true && Has("交给主控"), "standard and quick start suggest the same automatic scope");
        dispatch.IsChecked = false;
        dispatch.RaiseEvent(new System.Windows.RoutedEventArgs(CheckBox.ClickEvent));
        await ui.Layout();
        Check(Has("先看计划") && !Has("交给主控"), "the draft can explicitly choose planning only");
        await ui.Press("开始协作");
        Check(Has("仅发送规划") && !Has("授权本次自动执行"), "planned holds reach a one-call approval from Start");
        await ui.Press("调整范围");
        await ui.Shot("coordinator-setup-zh", 880, 570);
        Check(ui.Text("最多 6 次调用") && ui.Text("先只调用主控规划") && runner.Calls.IsEmpty,
            "Chinese compact coordinator setup discloses the budget and respects manual release");
        await ui.Press("核对主控与范围");
        await ui.Press("取消"); await ui.Press("取消");
        Check(runner.Calls.IsEmpty && store.Load().Count == 0 && Brief().Text.StartsWith("三件商品"),
            "cancelling coordinator consent preserves the entire unsent draft");
        await ui.Press("手动分工");
        var original = Walk<TextBox>(shell).First(t=>AutomationProperties.GetName(t).EndsWith(" 分工"));
        original.Text = "private-manual-role";
        await ui.Press("主控协作");
        await ui.Press("开始协作"); await ui.Press("仅发送规划");
        await ui.Until(() => Has("手动分派"));
        await ui.Shot("coordinator-held-zh", 1080, 810);
        Check(Has("检查并转交") && runner.Calls.Count == 1, "manual WPF planning waits for a user before its first worker");
        Check(!runner.Calls.Single().Prompt.Contains("private-manual-role") && !runner.Calls.Single().Prompt.Contains("物流审核") &&
            store.Load().Single().Parts[1].Role == "核算商品小计", "unshared fixed roles stay private and the lead's actual plan supplies assignments");
        await ui.Press("手动分派");
        Walk<TextBox>(shell).Single(t => t.Name == "AssignTask1").Text = "再次核对订单中的数量";
        await ui.Shot("coordinator-edit-zh", 880, 570);
        await ui.Press("保存并等待确认");
        Check(store.Load().Single().Parts[1].Role == "再次核对订单中的数量" && runner.Calls.Count == 1,
            "the assignment editor stores a new plan without a second planning call");
        await ui.Press("检查并转交"); await ui.Press("确认转交");
        await ui.Until(() => runner.Calls.Count == 2 && Has("检查并转交"));
        Check(runner.Calls.Last().Prompt.Contains("再次核对订单中的数量") && runner.Calls.Count == 2,
            "only the edited assignment reaches the selected worker");
        settings.Chinese = false;
        runner = CoordinatorRunner();
        shell = new Workbench(store, settings, runner);
        await ui.Layout();
        Brief().Text = "Check delivery above the free shipping threshold.";
        await ui.Press("Start session");
        Check(!Has("Review team and scope") && Has("Adjust scope"), "standard Start needs only one consent dialog");
        await ui.Shot("coordinator-confirm-en", 880, 570);
        Check(Has("Authorize this run") && ui.Text("Orchid Studio") && ui.Text("Iris Works") && runner.Calls.IsEmpty,
            "English auto consent displays the actual candidate pool before sending");
        await ui.Press("Authorize this run");
        await ui.Until(() => ui.Text("Synthesis received"));
        await ui.Shot("coordinator-result-en", 1050, 840);
        Check(runner.Calls.Count == 6 && store.Load().Any(r => r.Done && r.Coordinator != null && !r.Chinese) &&
            ui.Text("Synthesis received"), "authorized coordinator workflow finishes in the desktop UI and is independently reopenable");
        Zh = true;
        var pair = new Settings { Agents = CoordinatorTeam().Take(2).ToList(), Chinese = true };
        var two = new Store(Path.Combine(sandbox, "directed-pair"));
        var pairRunner = new Fixture((request, token) =>
        {
            request.Trace!.Update(f=>f with { Submitted=DateTimeOffset.UtcNow });
            request.Trace.TextReceived();
            return Task.FromResult(new Output("""{"summary":"先查金额","jobs":[{"slot":1,"task":"单独核对税费","after":[]}]}"""));
        });
        shell = new Workbench(two, pair, pairRunner);
        await ui.Layout();
        Brief().Text = "先核对税费，再整理报告。";
        Walk<ComboBox>(shell).Single(b => AutomationProperties.GetAutomationId(b) == "DraftCoordinator").SelectedIndex = 1;
        await ui.Layout();
        Check(ui.Text("执行候选   Orchid Studio") && ui.Text("当前有一位执行者") && pairRunner.Calls.IsEmpty,
            "the compose selector can place the second member in charge and lists exactly one worker");
        var share = Walk<CheckBox>(shell).Single(b => AutomationProperties.GetAutomationId(b) == "CoordinatorShareRoles");
        share.IsChecked = true;
        share.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        await ui.Layout();
        Check(ui.Text("商品定价"), "the selected preferences are visible before sending");
        await ui.Press("开始协作");
        await ui.Press("调整范围");
        var automatic = Walk<CheckBox>(shell).Single(b => b.Name == "CoordinatorAutomatic");
        Check(Walk<ComboBox>(shell).Single(b=>b.Name=="CoordinatorChoice").SelectedIndex==1 &&
            automatic.IsChecked == true && pairRunner.Calls.IsEmpty, "opening the proposed automatic scope never grants permission");
        automatic.IsChecked = false;
        automatic.RaiseEvent(new System.Windows.RoutedEventArgs(CheckBox.ClickEvent));
        await ui.Layout();
        await ui.Press("核对主控与范围"); await ui.Press("仅发送规划");
        await ui.Until(()=>Has("手动分派"));
        Check(pairRunner.Calls.Count == 1 && pairRunner.Calls.Single().Agent.Id == "prices" && pairRunner.Calls.Single().Prompt.Contains("计划、复核与汇总") &&
            two.Load().Single().Parts[1] is { AgentId: "lead", Role: "单独核对税费", Status: Step.Waiting },
            "a second-seat lead receives authorized preferences and issues a task-specific assignment before any worker call");
    }
}
