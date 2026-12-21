using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using static TaskChoir.Words;

namespace TaskChoir.Tests;

internal static partial class Checks
{
    private const string SplitFiles = """{"jobs":[{"slot":2,"files":["page.txt"],"task":"Page total"},{"slot":1,"files":["data/order.json"],"task":"Invoice amount"}]}""";
    private static string Piece(bool order, bool complete = true)
    {
        using var document = JsonDocument.Parse(ProjectPatches(complete));
        var edits = document.RootElement.GetProperty("edits").EnumerateArray()
            .Where(e => (e.GetProperty("path").GetString() == "page.txt") != order).ToArray();
        return JsonSerializer.Serialize(new { edits }, Store.Compact);
    }
    private static bool Planning(Request req) => req.Prompt.Contains("\"jobs\"");
    private static string LedAnswer(Request req) => Planning(req) ? SplitFiles :
        req.Agent.Id == "lead" ? ProjectPatches(!req.Prompt.Contains("\"contributions\"")) :
        Piece(req.Agent.Id == "order", !req.Prompt.Contains("\"previous\":null"));
    private static async Task TestProjectLeader()
    {
        Zh = true;
        var store = new Store(Path.Combine(sandbox, "led-records"));
        var (folder, files, rules) = ProjectExample("led-invoice");
        var members = new[] { A("order"), A("page"), A("lead") };
        Session Example(bool automatic = true, bool repair = true, HistoryMode mode = HistoryMode.Encrypted) =>
            ProjectRun.Create("免邮后订单页面和价格同步。", folder, files, rules, members, 2, 60, repair, mode,
                lead: "lead", automatic: automatic);
        var run = Example();
        var plan = run.Project!;
        Check(plan.Led && plan.Cap == 7 && plan.Team.Select(m => m.Id).SequenceEqual(["lead", "order", "page"]) &&
            run.Parts.Single().Phase == Phase.Planning && run.AutoDispatch && ProjectRun.Valid(run),
            "lead promotes an existing member without adding another identity or authorizing writes");
        Reject(() => ProjectRun.Create("task", folder, files, rules, [members[0]], 1, 60, false, HistoryMode.Temporary,
            lead: "order"), "a single member cannot supervise itself");
        Reject(() => ProjectRun.Create("task", folder, files, rules, members, 1, 60, false, HistoryMode.Temporary,
            lead: "missing"), "leader must be an explicitly selected participant");
        var parsed = ProjectLeader.Parse(plan, SplitFiles)!;
        Check(parsed.Length == 2 && parsed[0].Task == "Invoice amount" && parsed[1].Slot == 2 &&
            ProjectLeader.Covers(plan, [new(2, ["page.txt", "data/order.json"], "Both")]),
            "planning permits unused candidates and normalizes the assigned slots");
        foreach (string bad in new[] { "{}", """{"jobs":null}""", """{"jobs":[]}""",
            SplitFiles.Replace("\"jobs\"", "\"jobs\":[],\"jobs\""), SplitFiles.Replace("\"jobs\"", "\"cmd\":\"run\",\"jobs\""),
            SplitFiles.Replace("2,", "1,"), SplitFiles.Replace("2,", "0,"), SplitFiles.Replace("2,", "3,"),
            SplitFiles.Replace("\"page.txt\"", "\"page.txt\",\"page.txt\""), SplitFiles.Replace("page.txt", "note.md"),
            SplitFiles.Replace("page.txt", "data/order.json"), SplitFiles.Replace("page.txt", "../page.txt"),
            SplitFiles.Replace("page.txt", "PAGE.txt"), SplitFiles.Replace("Page total", " "),
            SplitFiles.Replace("Page total", new string('a', 1001)), SplitFiles.Replace("\"task\"", "\"cmd\"") })
            Check(ProjectLeader.Parse(plan, bad) == null, "incomplete, ambiguous or unauthorized assignment is held");
        var runner = ProjectRunner(LedAnswer);
        async Task<SessionQueue> Submit(Session session, Fixture fixture, IReadOnlyList<Part>? approved = null)
        {
            var q = new SessionQueue(store, fixture);
            ProjectRun.Authorize(session, approved ?? session.Parts, approved == null);
            q.Submit(session, members, session.Project!.Budget, approved: approved);
            await q.Completion.WaitAsync(TimeSpan.FromSeconds(10));
            return q;
        }
        Reject(() => new SessionQueue(store, runner).Submit(run, members, plan.Budget), "automatic planning needs one-time live consent");
        ProjectRun.Authorize(run, run.Parts, true);
        Reject(() => new SessionQueue(store, runner).Submit(run, [members[0], members[1] with { Model = "other" }, members[2]],
            plan.Budget), "automatic consent binds every candidate connection including downstream workers");
        await Submit(run, runner);
        var calls = runner.Calls.ToArray();
        Check(run.Done && ProjectRun.Valid(run) && calls.Length == 6 && run.Parts.Select(p => p.Phase)
            .SequenceEqual([Phase.Planning, Phase.Work, Phase.Work, Phase.Refinement, Phase.Synthesis, Phase.Refinement]),
            "lead plans, two workers run, only the failing page retries, then the lead integrates and repairs once");
        Check(!run.AutoDispatch && run.ProjectGrant == null && !run.SaveFailed && run.Parts[0].Proof == null &&
            run.Parts.All(p => RequirementVersion.Evidence(run, p)) && run.Parts.Skip(1).All(p => ProjectRun.Audit(run, p)),
            "every answer has matching prompt evidence and each scoped check can be reproduced");
        Check(calls[0].Agent.Id == "lead" && Planning(calls[0]) && calls[0].Prompt.Contains("ORDER") &&
            calls.All(c => !c.Prompt.Contains("PRIVATE-OFFLINE") && !c.Prompt.Contains("/meta/a~1b") &&
                !c.Prompt.Contains(folder) && !Directory.Exists(c.Folder)) && calls.Select(c => c.Folder).Distinct().Count() == 6,
            "a clean temporary copy per call includes no unselected file, root path or private expectations");
        var order = run.Parts[1];
        var page = run.Parts[2];
        Check(ProjectLeader.Scope(run, order).Files.Select(f => f.Editable).SequenceEqual([true, false, false]) &&
            ProjectLeader.Scope(run, page).Files.Select(f => f.Editable).SequenceEqual([false, false, true]) &&
            order.Proof?.Checks == "1111" && page.Proof?.Checks == "10" && run.Parts[3].Proof?.Checks == "11" &&
            ProjectJudge.Patch(ProjectLeader.Scope(run, order).Files, ProjectPatches()).Issue == ProjectIssue.Scope,
            "scoped jobs validate only their files and cannot patch another worker's path");
        Check(calls.Where(r => r.Agent.Id == "order").All(r => !r.Prompt.Contains("Page total") && r.Prompt.Contains("Invoice amount")) &&
            calls.Where(r => r.Agent.Id == "page").All(r => !r.Prompt.Contains("Invoice amount") && r.Prompt.Contains("Page total")) &&
            calls[3].Prompt.Contains("\"failed\":1") && calls[4].Prompt.Contains("\"contributions\"") &&
            calls[4].Prompt.Contains("Page total") && !calls[5].Prompt.Contains("\"contributions\"") &&
            ProjectLeader.Contributions(run).SequenceEqual([order, run.Parts[3]]),
            "workers see only their own assignment and the lead integrates each latest revision exactly once");
        var final = run.Parts[^1];
        Check(run.Parts[4].Proof?.Score == 6 && final.Proof?.Score == 7 &&
            run.Parts.Where(p => ProjectRun.Passed(run, p)).SequenceEqual([final]) &&
            ProjectRun.Summary(run).Contains("7/7") && ProjectRun.Summary(run).Contains("分项"),
            "partial successes never count as a full solution or a passing independent vote");
        Reject(() => ProjectArena.Read(run), "different assignments never enter an apples-to-apples arena");
        Reject(() => ProjectWrite.Preview(store, run, order, false), "a fully passing worker can never write a partial patch");
        Reject(() => ProjectLeader.Assign(run, parsed, true), "a dispatched map is immutable");
        ProjectFiles.Verify(folder, files);
        ProjectWrite.Commit(store, run, ProjectWrite.Preview(store, run, final, false));
        Check(File.ReadAllText(Path.Combine(folder, "page.txt")) == FixedPage &&
            File.ReadAllText(Path.Combine(folder, "data/order.json")) == FixedInvoice,
            "one explicit approval applies exactly the integrated patch");
        var reopened = Store.ReadSession(store.History, run.Id);
        Check(reopened.Done && ProjectRun.Valid(reopened) && !reopened.AutoDispatch && reopened.ProjectGrant == null &&
            reopened.Routing?.Binding == run.Routing?.Binding, "encrypted history reopens the integrated file lineage without resuming it");
        ProjectWrite.Commit(store, reopened, ProjectWrite.Preview(store, reopened, reopened.Parts[^1], true));
        ProjectFiles.Verify(folder, files);
        reopened.Routing!.Jobs[0] = reopened.Routing.Jobs[0] with { Task = "substitute" };
        Check(!ProjectRun.Valid(reopened), "a changed worker assignment invalidates the project history");
        reopened = Store.ReadSession(store.History, run.Id);
        reopened.Parts[1].Answer = ProjectPatches();
        Check(!ProjectRun.Valid(reopened), "replacing the worker reply invalidates the integration");
        reopened = Store.ReadSession(store.History, run.Id);
        reopened.Parts[1].Proof = reopened.Parts[^1].Proof;
        Check(!ProjectRun.Valid(reopened), "a global receipt cannot stand in for a scoped worker proof");
        reopened = Store.ReadSession(store.History, run.Id);
        reopened.Parts[1].Judgement = reopened.Parts[2].Judgement;
        Check(!ProjectRun.Valid(reopened), "a changed judgement cannot be copied between members");

        var takeover = Example(true, false);
        var delayed = ProjectRunner(req => Planning(req) ? SplitFiles : req.Agent.Id == "lead" ?
            ProjectPatches() : Piece(req.Agent.Id == "order"));
        var paused = new SessionQueue(store, delayed);
        paused.Changed += (current, _) =>
        {
            if (paused.Engine is { PauseRequested: false } engine &&
                current.Parts.Any(p => p.Phase == Phase.Work && p.Status == Step.Running)) engine.TakeOver();
        };
        ProjectRun.Authorize(takeover, takeover.Parts, true);
        paused.Submit(takeover, members, takeover.Project!.Budget);
        await paused.Completion.WaitAsync(TimeSpan.FromSeconds(10));
        takeover = Store.ReadSession(store.History, takeover.Id);
        Check(delayed.Calls.Count == 2 && takeover.Parts[1].Proof?.Passed == true && !takeover.AutoDispatch &&
            Conductor.ReadyHandoffs(takeover).Single() == takeover.Parts[2], "takeover keeps a running worker and holds the next unsent step");
        await Submit(takeover, delayed, Conductor.ReadyHandoffs(takeover));
        Check(delayed.Calls.Count == 3 && takeover.Parts[^1].Phase == Phase.Synthesis &&
            takeover.Parts[^1].Status == Step.Waiting, "resuming the last owner cannot restore automatic dispatch");
        takeover.Parts.RemoveAt(3);
        store.Write(takeover);
        takeover = Store.ReadSession(store.History, takeover.Id);
        Check(takeover.Status == "待继续" && ProjectLeader.CanPrepare(takeover) &&
            ProjectLeader.Advance(takeover).Single().Phase == Phase.Synthesis && ProjectLeader.Advance(takeover).Count == 0 &&
            delayed.Calls.Count == 3, "a checkpoint after worker validation can prepare integration exactly once, with no new call");
        store.Write(takeover);
        await Submit(takeover, delayed, Conductor.ReadyHandoffs(takeover));
        Check(takeover.Done && delayed.Calls.Count == 4, "the recovered proposal can finish after new approval");

        var manual = Example(false, false);
        var review = ProjectRunner(req => Planning(req) ? "{}" : req.Agent.Id == "lead" ? ProjectPatches() : Piece(req.Agent.Id == "order"));
        await Submit(manual, review);
        manual = Store.ReadSession(store.History, manual.Id);
        Check(ProjectLeader.CanEdit(manual) && manual.Routing == null && manual.Status == "待分工" && !manual.Done &&
            review.Calls.Count == 1, "malformed planning response pauses at manual file assignment");
        Reject(() => ProjectLeader.Assign(manual, parsed, false), "manual assignments cannot impersonate the lead");
        Reject(() => ProjectLeader.Assign(manual, [parsed[0]], true), "manual mapping must cover all editable files");
        var stale = Store.ReadSession(store.History, manual.Id);
        ProjectLeader.Assign(manual, parsed, true);
        store.Write(manual);
        Reject(() => ProjectRun.CheckCurrent(store, stale), "a stale editor cannot replace a newer manual assignment");
        manual = Store.ReadSession(store.History, manual.Id);
        var pending = Conductor.ReadyHandoffs(manual);
        Check(pending.Count == 2 && manual.Routing!.Edited && ProjectLeader.CanEdit(manual), "a saved correction is reviewable without a call");
        await Submit(manual, review, [pending[0]]);
        Check(!manual.Done && review.Calls.Count == 2 && !ProjectLeader.CanEdit(manual) && Conductor.ReadyHandoffs(manual).Single() == pending[1],
            "approval for one file owner cannot release the other owner or integrate");
        await Submit(manual, review, [pending[1]]);
        Check(!manual.Done && review.Calls.Count == 3 && Conductor.ReadyHandoffs(manual).Single().Phase == Phase.Synthesis,
            "successful workers still wait for a separate integration approval");
        await Submit(manual, review, Conductor.ReadyHandoffs(manual));
        Check(manual.Done && review.Calls.Count == 4 && ProjectRun.Valid(manual), "manually approved synthesis passes all seven checks");
        var sensitive = Example();
        var privateTask = ProjectRunner(_ => SplitFiles.Replace("Page total", "password=synthetic-example"));
        await Submit(sensitive, privateTask);
        Check(privateTask.Calls.Count == 1 && Conductor.ReadyHandoffs(sensitive).Count == 2 &&
            ProjectLeader.Sensitive(sensitive, sensitive.Parts[2]), "possible credentials in a new assignment hold the whole wave");
        var invalid = Example(true, false);
        var invalidPatch = ProjectRunner(req => Planning(req) ? SplitFiles : ProjectPatches());
        await Submit(invalid, invalidPatch);
        Check(invalidPatch.Calls.Count == 3 && invalid.Parts[1].Proof?.Issue == ProjectIssue.Scope &&
            !ProjectLeader.SafeToRelease(invalid, Conductor.ReadyHandoffs(invalid).Single()),
            "out-of-scope proposals are rejected and cannot automatically reach synthesis");
        var one = Example(true, false, HistoryMode.Temporary);
        var solo = ProjectRunner(req => Planning(req) ? """{"jobs":[{"slot":1,"files":["page.txt","data/order.json"],"task":"Both"}]}""" : ProjectPatches());
        await Submit(one, solo);
        Check(one.Done && solo.Calls.Count == 3 && solo.Calls.All(c => c.Agent.Id != "page") && !store.Load().Any(s => s.Id == one.Id),
            "unused candidates are never called and temporary planning leaves no durable session");
        await TestMaximumLedger(store);
    }

    private static async Task TestMaximumLedger(Store store)
    {
        string folder = Directory.CreateDirectory(Path.Combine(sandbox, "five-owners")).FullName;
        var team = Enumerable.Range(1, 5).Select(n => A("w" + n)).Append(A("lead")).ToArray();
        var names = Enumerable.Range(1, 5).Select(n => n + ".txt").ToArray();
        foreach (var name in names) File.WriteAllText(Path.Combine(folder, name), "old");
        var files = ProjectFiles.Capture(folder, names.Select(n => (Path.Combine(folder, n), true)));
        var rules = names.Select(n => new FileRule(n, FileTest.Exact, "good")).ToArray();
        var run = ProjectRun.Create("change each file", folder, files, rules, team, 3, 60, true, HistoryMode.Encrypted,
            lead: "lead", automatic: true);
        string Map() => JsonSerializer.Serialize(new { jobs = names.Select((n, i) => new { slot = i + 1, files = new[] { n }, task = "change" }) });
        string Patch(IEnumerable<string> selected, bool good) => JsonSerializer.Serialize(new
        {
            edits = selected.Select(path => new { path, old = "old", @new = good ? "good" : "bad" })
        });
        var runner = ProjectRunner(req => Planning(req) ? Map() : req.Agent.Id == "lead" ?
            Patch(names, !req.Prompt.Contains("\"contributions\"")) :
            Patch([req.Agent.Id[1] + ".txt"], !req.Prompt.Contains("\"previous\":null")));
        var queue = new SessionQueue(store, runner);
        ProjectRun.Authorize(run, run.Parts, true);
        queue.Submit(run, team, run.Project!.Budget);
        await queue.Completion.WaitAsync(TimeSpan.FromSeconds(10));
        Check(run.Done && runner.Calls.Count == 13 && run.Parts.Count == run.Project.Cap && runner.Peak <= 3 &&
            run.Parts.Count(p => p.Phase == Phase.Refinement) == 6 && !ProjectLeader.CanPrepare(run) &&
            ProjectRun.Valid(Store.ReadSession(store.History, run.Id)), "five worker revisions plus one integration revision stop at the cap of thirteen");
    }

    private static async Task TestLeaderViews()
    {
        Zh = true;
        var store = new Store(Path.Combine(sandbox, "leader-ui"));
        var (folder, files, _) = ProjectExample(store.Workspace);
        var settings = new Settings { Chinese = true, Agents = [A("order") with { Name = "Birch Lab" },
            A("page") with { Name = "Iris Works" }, A("lead") with { Name = "Atlas" }] };
        var runner = ProjectRunner(req => Planning(req) ? "{}" : req.Agent.Id == "lead" ? ProjectPatches() : Piece(req.Agent.Id == "order"));
        var shell = new Workbench(store, settings, runner);
        var ui = new DesktopView(() => shell);
        bool Has(string title) => ui.Buttons().Any(b => AutomationProperties.GetName(b) == title);
        TElement Field<TElement>(string name) where TElement : FrameworkElement =>
            Walk<TElement>(shell).Single(e => e.Name == name);
        async Task Setup()
        {
            await ui.Layout();
            Walk<TextBox>(shell).First(c => c.AcceptsReturn && !c.IsReadOnly).Text = "订单免邮，请将订单和页面同步改为 120 元。";
            await ui.Press("项目验收");
            await ui.Press("按路径添加");
            Field<TextBox>("ProjectPaths").Text = "page.txt\r\ndata/order.json";
            Field<CheckBox>("AllowEdits").IsChecked = true;
            await ui.Press("读取所选文件");
            await ui.Press("设置验收条件");
            Field<ComboBox>("ProjectCondition").SelectedIndex = (int)FileTest.JsonValue;
            Field<TextBox>("ProjectPointer").Text = "/fee";
            Field<TextBox>("ProjectExpected").Text = "0";
            await ui.Press("添加条件");
            Field<ComboBox>("ProjectTarget").SelectedIndex = 1;
            Field<ComboBox>("ProjectCondition").SelectedIndex = (int)FileTest.Absent;
            Field<TextBox>("ProjectExpected").Text = "含运费";
            await ui.Press("添加条件");
        }
        await Setup();
        var lead = Field<ComboBox>("ProjectLeader");
        var auto = Field<CheckBox>("ProjectDispatch");
        Check(lead.SelectedIndex == 0 && !auto.IsEnabled && Has("按历史选队"), "project setup defaults to independent candidates");
        lead.SelectedIndex = 3;
        await ui.Layout();
        Check(auto.IsEnabled && auto.IsChecked == false && !Has("按历史选队") && ui.Text("最多 4 次调用"),
            "choosing a lead starts in manual mode and excludes historical ranking");
        auto.IsChecked = true;
        lead.SelectedIndex = 2;
        Check(auto.IsChecked == false, "changing the lead clears the automatic permission");
        lead.SelectedIndex = 3;
        await ui.Press("核对发送范围");
        Check(ui.Text("本次只授权主控规划") && ui.Text("Atlas") && ui.Text("Birch Lab") && runner.Calls.IsEmpty,
            "planning consent distinguishes the immediate recipient from candidates");
        await ui.Press("发送并验收");
        await ui.Until(() => Has("调整分工"));
        Check(Has("调整分工") && runner.Calls.Count == 1 && !Has("检查并转交") && !Has("竞技场对比"),
            "invalid plan offers a local fix with no automatic fallback or arena");
        await ui.Press("调整分工");
        await ui.Press("保存分工");
        Check(Has("保存分工") && runner.Calls.Count == 1, "an incomplete map cannot be accepted");
        Field<ComboBox>("FileOwner0").SelectedIndex = 0;
        Field<ComboBox>("FileOwner1").SelectedIndex = 1;
        Field<TextBox>("FileRole1").Text = "调整免邮订单金额和运费。";
        Field<TextBox>("FileRole2").Text = "核对页面价格和运费说明。";
        await ui.Shot("file-leader-map-zh", 1050, 795);
        await ui.Press("保存分工");
        Check(Has("检查并转交") && ui.Text("人工分工") && runner.Calls.Count == 1, "saving a manual map prepares, but never dispatches, a batch");
        await ui.Press("检查并转交");
        Check(Has("确认转交") && ui.Text("可修改  data/order.json") && ui.Text("可修改  page.txt") && ui.Text("核对页面价格"),
            "the review lists each exact assigned path and instruction");
        await ui.Press("确认转交");
        await ui.Until(() => Has("检查并转交") && runner.Calls.Count == 3);
        Check(!Has("调整分工") && ui.Text("分项通过") && ui.Text("通过方案 0 份"), "worker checks do not inflate the count of completed solutions");
        await ui.Press("核对方案");
        Check(!Has("检查写回") && ui.Text("本次只核对分工范围") && ui.Text(FixedInvoice), "a local worker review has no write action");
        await ui.Press("返回任务");
        await ui.Press("检查并转交");
        await ui.Press("确认转交");
        await ui.Until(() => Has("核对方案") && runner.Calls.Count == 4 && ui.Text("通过方案 1 份"));
        await ui.Shot("file-leader-zh", 1140, 955);
        Check(!Has("竞技场对比") && !Has("准备下一步") && ui.Text("通过方案 1 份") && store.Load().Single().Done,
            "manual handoffs finish in one independently verified integration");
        ui.Buttons().Last(b => AutomationProperties.GetName(b) == "核对方案").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await ui.Layout();
        var comparison = Walk<Expander>(shell).Single(e => Equals(e.Header, "对比分项与整合结果"));
        comparison.IsExpanded = true;
        await ui.Layout();
        Check(ui.Text("保留分项修改") && Has("检查写回") && !Has("确认写回"), "the lead view compares contributions and keeps write approval separate");
        await ui.Press("返回任务");
        ProjectFiles.Verify(folder, files);

        runner = ProjectRunner(LedAnswer);
        shell = new Workbench(store, settings, runner);
        await Setup();
        Field<ComboBox>("ProjectLeader").SelectedIndex = 3;
        Field<CheckBox>("ProjectDispatch").IsChecked = true;
        var repair = Field<CheckBox>("ProjectRepair");
        repair.IsChecked = true;
        repair.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        await ui.Shot("file-leader-setup-zh", 1080, 940);
        await ui.Press("核对发送范围");
        Check(ui.Text("最多 7 次调用") && ui.Text("本次授权包含以下全部候选") && runner.Calls.IsEmpty, "automatic consent shows the full cap and roster");
        await ui.Press("发送并验收");
        await ui.Until(() => Has("核对方案") && ui.Text("通过方案 1 份"));
        await ui.Shot("file-leader-auto-zh", 1180, 1020);
        Check(runner.Calls.Count == 6 && ui.Text("返工 2 次") && ui.Text("通过方案 1 份") && !Has("检查并转交") &&
            store.Load().Count(s => s.Done) == 2, "automatic UI path handles worker and integration retries without applying changes");
        ProjectFiles.Verify(folder, files);
    }
}
