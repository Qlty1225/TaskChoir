using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using static TaskChoir.Words;

namespace TaskChoir.Tests;

internal static partial class Checks
{
    private const string PageChangeGoal = "页面补充含税说明，保持订单金额和免邮条件不变。";
    private const string TaxPage = "总价 120 元\r\n已免运费，含税\r\n";
    private static string PagePatch(string path = "page.txt", string original = "已免运费", string next = "已免运费，含税") =>
        JsonSerializer.Serialize(new { edits = new[] { new { path, old = original, @new = next } } }, Store.Compact);
    private static async Task<(Session Parent, Store Store, List<Agent> Agents)> VersionedProject(string key)
    {
        var store = new Store(Path.Combine(sandbox, key));
        var (folder, files, tests) = ProjectExample(store.Workspace);
        var members = new List<Agent> { A("a") with { Name = "Birch Lab" }, A("b") with { Name = "Iris Works" } };
        var run = ProjectRun.Create("满百免邮并同步订单金额", folder, files, tests, members, 2, 60, false, HistoryMode.Encrypted);
        var queue = new SessionQueue(store, ProjectRunner(_ => ProjectPatches()));
        ProjectRun.Authorize(run, run.Parts, true);
        queue.Submit(run, members, run.Project!.Budget);
        await queue.Completion;
        ProjectWrite.Commit(store, run, ProjectWrite.Preview(store, run, run.Parts[0], false));
        return (run, store, members);
    }

    private static async Task TestProjectVersions()
    {
        Zh = true;
        var (parent, store, members) = await VersionedProject("versions-disk");
        string page = Path.Combine(store.Workspace, "page.txt");
        string invoice = Path.Combine(store.Workspace, "data/order.json");
        string note = Path.Combine(store.Workspace, "note.md");
        byte[] Bytes(Session r) => File.ReadAllBytes(Path.Combine(store.History, r.Id + ".json"));
        byte[] priorBytes = Bytes(parent);
        var fresh = ProjectVersions.Capture(store, parent);
        Check(fresh.Before[2].Text == FixedPage && !fresh.Changed(0) && !fresh.Changed(2) && fresh.Revision.Number == 2 &&
            fresh.Revision.AppliedPart == parent.Parts[0].Id, "version two uses the applied candidate as its comparison point");
        File.AppendAllText(page, "已由门店核对\r\n");
        File.WriteAllText(Path.Combine(store.Workspace, "unexpected.txt"), "do not capture");
        var source = ProjectVersions.Capture(store, parent);
        Check(source.Current.Length == 3 && source.Changed(2) && !source.Changed(1) && source.Current[2].Text.EndsWith("门店核对\r\n"),
            "a later manual edit appears in the scope while new sibling files stay private");
        Reject(() => source.Select(new HashSet<string> { "note.md" }), "a reference cannot become an editable file through a revision");
        Reject(() => source.Select(new HashSet<string>()), "file version scope must be explicit");
        var selected = source.Select(new HashSet<string> { "page.txt" });
        var earlierTests = parent.Project!.Rules;
        FileRule extra = new("page.txt", FileTest.Contains, "含税");
        FileRule[] current = [.. earlierTests, extra];
        Session Create(FileRule[] tests, HistoryMode mode = HistoryMode.Encrypted) =>
            ProjectRun.Create(PageChangeGoal, parent.Folder, selected, tests, [members[0]], 1, 60, false, mode, revision: source.Revision);
        Reject(() => Create([extra]), "old assertions on locked inputs cannot be removed");
        Reject(() => Create(current, HistoryMode.Temporary), "a persistent source cannot silently lose its version evidence");
        var changedSuite = Create([.. earlierTests.Where(t => t.Path != "page.txt"), extra]);
        Check(ProjectVersions.Summary(changedSuite).Contains("保留 5/7") && !changedSuite.Done,
            "the review counts replaced checks separately from retained tests");
        var version = Create(current);
        var fixture = ProjectRunner(_ => PagePatch());
        var queue = new SessionQueue(store, fixture);
        ProjectRun.Authorize(version, version.Parts, true);
        File.AppendAllText(note, "late");
        Reject(() => queue.Submit(version, members, version.Project!.Budget), "drift between preview and approval prevents file-version submission");
        File.WriteAllText(note, ReadmeLine);
        queue.Submit(version, members, version.Project!.Budget);
        await queue.Completion;
        var second = Store.ReadSession(store.History, version.Id);
        Check(second.Done && ProjectRun.Valid(second) && second.Title.StartsWith("v2") && second.Parts.Count == 1 &&
            second.Parts[0].Proof is { Passed: true, Score: 8, Files: 1 } && fixture.Calls.Count == 1 &&
            fixture.Calls.Single().Prompt.Contains("\"path\":\"data/order.json\",\"editable\":false") &&
            fixture.Calls.Single().Prompt.Contains("已由门店核对") && !fixture.Calls.Single().Prompt.Contains("do not capture"),
            "one new worker receives current context and proposes only an editable page while all eight checks run");
        Check(ProjectVersions.Audit(store, second, second.Parts[0]).Contains("2/2") && Bytes(parent).SequenceEqual(priorBytes) &&
            Store.Report(second).Contains("v1 → v2") && ProjectVersions.Parent(store, second).Id == parent.Id,
            "review verifies the source, locked bytes and all retained checks without rewriting the parent's record");
        var bad = Create(current);
        var attack = new SessionQueue(store, ProjectRunner(_ => PagePatch("data/order.json", "120", "121")));
        ProjectRun.Authorize(bad, bad.Parts, true);
        attack.Submit(bad, members, bad.Project!.Budget);
        await attack.Completion;
        Check(!bad.Done && bad.Parts[0].Proof?.Issue == ProjectIssue.Scope && File.ReadAllText(invoice) == FixedInvoice,
            "a contributor cannot change a now-locked file even if it was editable in v1");
        var altered = Store.ReadSession(store.History, second.Id);
        altered.Project = altered.Project! with { Revision = altered.Project.Revision! with { OldBrief = "substitute" } };
        Check(!ProjectRun.Valid(altered), "a relabeled parent requirement fails the child's binding");
        var commit = ProjectWrite.Preview(store, second, second.Parts[0], false);
        string priorRecord = Path.Combine(store.History, parent.Id + ".json");
        File.Move(priorRecord, priorRecord + ".offline");
        try { Reject(() => ProjectWrite.Commit(store, second, commit), "missing parent evidence prevents stale writeback"); }
        finally { File.Move(priorRecord + ".offline", priorRecord); }
        ProjectWrite.Commit(store, second, commit);
        Check(File.ReadAllText(invoice) == FixedInvoice && File.ReadAllText(page) == TaxPage + "已由门店核对\r\n" &&
            File.ReadAllText(note) == ReadmeLine && File.ReadAllText(Path.Combine(store.Workspace, "unexpected.txt")) == "do not capture",
            "v2 preserves the later manual note, original invoice and unselected sibling files byte-for-byte");
        Reject(() => ProjectWrite.Preview(store, parent, parent.Parts[0], true), "undoing an older version protects newer edits");
        var next = ProjectVersions.Capture(store, second);
        var v3 = ProjectRun.Create("订单增加已结算标记", parent.Folder, next.Select(new HashSet<string> { "data/order.json" }),
            [.. current, new("data/order.json", FileTest.JsonValue, "true", "/paid")], [members[1]], 1, 60, false,
            HistoryMode.Encrypted, revision: next.Revision);
        var another = new SessionQueue(store, ProjectRunner(_ => PagePatch("data/order.json", "\"fee\":0", "\"fee\":0,\"paid\":true")));
        ProjectRun.Authorize(v3, v3.Parts, true);
        another.Submit(v3, members, v3.Project!.Budget);
        await another.Completion;
        Check(v3.Done && v3.Project.Revision!.Number == 3 && v3.Parts[0].Proof?.Score == 9 &&
            ProjectVersions.Parent(store, v3).Id == second.Id && ProjectVersions.Audit(store, v3, v3.Parts[0]).Contains("2/2"),
            "v3 can reselect an originally writable file while locking v2's page and retaining all checks");
        ProjectWrite.Commit(store, v3, ProjectWrite.Preview(store, v3, v3.Parts[0], false));
        Check(File.ReadAllText(invoice).Contains("\"paid\":true") && File.ReadAllText(page) == TaxPage + "已由门店核对\r\n",
            "only the newly selected file is replaced in v3");
        ProjectWrite.Commit(store, v3, ProjectWrite.Preview(store, v3, v3.Parts[0], true));
        ProjectWrite.Commit(store, second, ProjectWrite.Preview(store, second, second.Parts[0], true));
        ProjectFiles.Verify(parent.Folder, selected);
        Check(Bytes(parent).SequenceEqual(priorBytes), "reversing child versions in order restores the exact previous disk snapshot and preserves v1 history");

        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var paused = new Fixture(async (_, token) => { entered.TrySetResult(); await release.Task.WaitAsync(token); return new Output("ready"); });
        var blocked = new SessionQueue(store, paused);
        var leading = Conductor.Create("hold", store.Workspace, Flow.Parallel, 1, [new("a")], "", members, true, HistoryMode.Temporary);
        var waiting = Create(current);
        blocked.Submit(leading, members, waiting.Project!.Budget);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(4));
        ProjectRun.Authorize(waiting, waiting.Parts, true);
        blocked.Submit(waiting, members, waiting.Project.Budget);
        File.AppendAllText(note, "after queuing");
        release.TrySetResult();
        await blocked.Completion;
        Check(waiting.Parts.Single() is { Status: Step.Cancelled, Calls.Count: 0 } && paused.Calls.Count == 1,
            "a changed file while queued cancels the version before any new provider call");
    }

    private static async Task TestProjectVersionViews()
    {
        Zh = true;
        var (parent, store, agents) = await VersionedProject("file-change-ui");
        File.AppendAllText(Path.Combine(store.Workspace, "page.txt"), "门店已核对\r\n");
        var runner = ProjectRunner(_ => PagePatch());
        var settings = new Settings { Chinese = true, Agents = agents };
        var shell = new Workbench(store, settings, runner);
        var ui = new DesktopView(() => shell);
        bool Has(string title) => ui.Buttons().Any(b => AutomationProperties.GetName(b) == title);
        TElement Field<TElement>(string name) where TElement : FrameworkElement =>
            Walk<TElement>(shell).Single(e => e.Name == name);
        await ui.Layout();
        Walk<TextBox>(shell).First(c => c.AcceptsReturn && !c.IsReadOnly).Text = "草稿仍待提交";
        await ui.Press(parent.Title);
        await ui.Press("变更文件需求");
        Check(ui.Text("page.txt") && ui.Text("note.md") && ui.Text("data/order.json") && runner.Calls.IsEmpty,
            "the user sees the exact manifest before comparing disk inputs");
        await ui.Press("检查文件变化");
        Field<TextBox>("FileVersionBrief").Text = PageChangeGoal;
        await ui.Shot("file-version-scope-zh", 1030, 790);
        Check(Field<CheckBox>("VersionEdit2").IsChecked == true && !Field<CheckBox>("VersionEdit1").IsEnabled &&
            Field<CheckBox>("VersionEdit0").IsChecked == false && ui.Text("仅调用所选 1 位成员"),
            "only a changed previously editable path and the applied solution's author are preselected");
        await ui.Press("沿用并核对检查");
        Field<ComboBox>("ProjectTarget").SelectedIndex = 2;
        Field<TextBox>("ProjectExpected").Text = "含税";
        await ui.Press("添加条件");
        await ui.Press("核对发送范围");
        Check(ui.Text("保留 7/7") && ui.Text("参评成员 2 → 1 人") && runner.Calls.IsEmpty,
            "the approval screen distinguishes all retained tests from a narrower submission");
        await ui.Press("取消"); await ui.Press("上一步");
        Check(Field<TextBox>("FileVersionBrief").Text == PageChangeGoal, "returning from review preserves the edited goal");
        await ui.Press("沿用并核对检查"); await ui.Press("核对发送范围"); await ui.Press("发送并验收");
        await ui.Until(() => Has("核对方案") && runner.Calls.Count == 1);
        await ui.Press("核对方案");
        await ui.Shot("file-version-audit-zh", 1050, 760);
        Check(ui.Text("锁定文件 2/2") && ui.Text("8/8") && Has("检查写回"), "a passing proposal shows source, fixed-file and regression evidence before applying");
        await ui.Press("返回任务"); await ui.Press("核对来源");
        Check(ui.Text("v1 → v2") && ui.Text("门店已核对") && Has("打开上一版"), "the user can inspect disk differences and navigate back to v1");
        await ui.Press("打开上一版");
        await ui.Press("协作台");
        Check(ui.Text("草稿仍待提交") && runner.Calls.Count == 1, "version work preserves an unrelated unsent draft");
        settings.Chinese = false;
        shell = new Workbench(store, settings, runner);
        await ui.Layout(); await ui.Press(parent.Title);
        await ui.Press("Revise project"); await ui.Press("Check file changes");
        await ui.Shot("file-version-en", 880, 570);
        Check(ui.Text("Changed on disk") && Has("Review retained checks"), "compact English version scope is usable without any calls");
        Zh = true;
    }
}
