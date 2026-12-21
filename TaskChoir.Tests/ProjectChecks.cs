using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using static TaskChoir.Words;

namespace TaskChoir.Tests;

internal static partial class Checks
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool CreateHardLinkW(string file, string existing, IntPtr attributes);
    private const string Invoice = """{"items":[{"amount":126}],"fee":6,"meta":{"a/b":true}}""";
    private const string FixedInvoice = """{"items":[{"amount":120}],"fee":0,"meta":{"a/b":true}}""";
    private const string PageText = "总价 126 元\r\n已含运费\r\n";
    private const string FixedPage = "总价 120 元\r\n已免运费\r\n";
    private const string ReadmeLine = "订单页面示例";
    private static string ProjectPatches(bool complete = true) => JsonSerializer.Serialize(new
    {
        edits = new[]
        {
            new { path = "data/order.json", old = "126", @new = "120" },
            new { path = "data/order.json", old = "\"fee\":6", @new = "\"fee\":0" },
            new { path = "page.txt", old = PageText, @new = complete ? FixedPage : "总价 120 元\r\n已含运费\r\n" }
        }
    }, Store.Compact);
    private static (string Root, SourceFile[] Files, FileRule[] Rules) ProjectExample(string key)
    {
        string folder = Path.Combine(sandbox, key);
        Directory.CreateDirectory(Path.Combine(folder, "data"));
        string page = Path.Combine(folder, "page.txt"), invoice = Path.Combine(folder, "data/order.json"),
            reference = Path.Combine(folder, "note.md");
        File.WriteAllText(invoice, Invoice, new UTF8Encoding(false));
        File.WriteAllText(page, PageText, new UTF8Encoding(true));
        File.WriteAllText(reference, ReadmeLine);
        File.WriteAllText(Path.Combine(folder, "unselected.txt"), "PRIVATE-OFFLINE");
        var files = ProjectFiles.Capture(folder, [(page, true), (reference, false), (invoice, true)]);
        FileRule[] tests =
        [
            new("page.txt", FileTest.Contains, "120"),
            new("page.txt", FileTest.Absent, "含运费"),
            new("note.md", FileTest.Exact, ReadmeLine),
            new("data/order.json", FileTest.Json, ""),
            new("data/order.json", FileTest.JsonValue, "120", "/items/0/amount"),
            new("data/order.json", FileTest.JsonValue, "0", "/fee"),
            new("data/order.json", FileTest.JsonValue, "true", "/meta/a~1b")
        ];
        return (folder, files, tests);
    }

    private static Fixture ProjectRunner(Func<Request, string> send) => new(async (request, token) =>
    {
        request.Trace!.Update(f => f with { Submitted = DateTimeOffset.UtcNow, HttpStatus = 200,
            ReportedModel = "offline-test", ModelVersion = "local-1", ModelSource = ModelEvidence.Api });
        await Task.Delay(12, token);
        string response = send(request);
        request.Trace.TextReceived();
        return new Output(response, "offline-test", 200, 22);
    });

    private static async Task TestProjects()
    {
        Zh = true;
        var store = new Store(Path.Combine(sandbox, "project-records"));
        var (folder, files, rules) = ProjectExample("invoice");
        var agents = new[] { A("exact"), A("stale") };
        var page = Path.Combine(folder, "page.txt");
        var invoice = Path.Combine(folder, "data/order.json");
        string note = Path.Combine(folder, "note.md");
        Check(files.Length == 3 && files[2].Bom && files[2].Text == PageText && !files[1].Editable &&
            files[0].Path == "data/order.json" && ProjectFiles.Shape(files), "selected UTF-8 snapshot preserves relative names, BOM, CRLF and read-only scope");
        foreach (string bad in new[] { "../note.md", "a/../../note.md", "x\\y", ExampleFolder("data").Replace(Path.DirectorySeparatorChar, '/'), "page.txt:more", "folder./x",
            "note.md ", "./a", "/root", "sub/con.md", ".git/config", "a/.env.prod", "secret.key", "id_ed25519", "a\u202Etxt" })
            Check(!ProjectFiles.Allowed(bad), "reject ambiguous or sensitive project filename");
        Reject(() => ProjectFiles.Capture(folder, [(page, true), (page, true)]), "duplicate project paths fail closed");
        Reject(() => ProjectFiles.Capture(folder, [(note, false)]), "a candidate needs at least one editable file");
        string outside = Path.Combine(sandbox, "outside.txt");
        File.WriteAllText(outside, "outside");
        Reject(() => ProjectFiles.Capture(folder, [(outside, true)]), "an existing file outside the selected project is never captured");
        string malformed = Path.Combine(folder, "bad.txt");
        File.WriteAllBytes(malformed, [255, 254, 0, 255]);
        Reject(() => ProjectFiles.Capture(folder, [(malformed, true)]), "invalid UTF-8 is not silently rewritten");
        File.WriteAllText(malformed, new string('x', ProjectFiles.MaxChars + 1));
        Reject(() => ProjectFiles.Capture(folder, [(malformed, true)]), "large text is never silently truncated");
        string linked = Path.Combine(folder, "alias.txt");
        if (!CreateHardLinkW(linked, outside, IntPtr.Zero)) throw new IOException("fixture link " + Marshal.GetLastWin32Error());
        Reject(() => ProjectFiles.Capture(folder, [(linked, true)]), "a hard link to another file is not an editable file");
        Check(!rules[3].Evaluate("""{"a":1,"a":2}""") && !rules[4].Evaluate("""{"items":[{"amount":"120"}]}""") &&
            rules[6].Evaluate(FixedInvoice), "strict JSON rejects duplicate keys and string/number confusion and handles escaped pointers");
        var good = ProjectPatches();
        var wrong = ProjectPatches(false);
        var candidate = ProjectJudge.Patch(files, good);
        Check(candidate.Issue == ProjectIssue.None && candidate.Files[0].Text == FixedInvoice && candidate.Files[2].Text == FixedPage &&
            candidate.Files[1] == files[1] && ProjectFiles.Key(candidate.Files) != ProjectFiles.Key(files),
            "sequential literal edits change two files and preserve the separate reference");
        foreach (string bad in new[] { "looks good", "{}", """{"edits":[]}""", """{"edits":[{"path":"page.txt","old":"126","new":"120","command":"go"}]}""",
            """{"edits":[{"path":"page.txt","path":"note.md","old":"126","new":"120"}]}""",
            """{"edits":[{"path":"note.md","old":"示例","new":"test"}]}""",
            """{"edits":[{"path":"page.txt","old":"","new":"test"}]}""",
            """{"edits":[{"path":"page.txt","old":"\r\n","new":"test"}]}""",
            """{"edits":[{"path":"page.txt","old":"126","new":"126"}]}""",
            """{"edits":[{"path":"page.txt","old":"126","new":"\u0000"}]}""",
            good.Replace("page.txt", "../outside.txt"), good.Replace("page.txt", "unselected.txt") })
            Check(ProjectJudge.Patch(files, bad) is { Files.Length: 0, Issue: not ProjectIssue.None },
                "invalid, ambiguous, command-bearing or out-of-scope edits are rejected as a whole");

        Session New(bool repair = true, HistoryMode mode = HistoryMode.Encrypted) => ProjectRun.Create(
            "修订订单和页面", folder, files, rules, agents, 2, 30, repair, mode);
        Reject(() => New(mode: HistoryMode.Plain), "project snapshots cannot enter plain history");
        var run = New();
        Check(run.Project!.Initial.Checks == "0011001" && !run.Project.Initial.Passed &&
            !UserFeedback.CanPrepare(run) && !RequirementVersion.Candidate(run), "three baseline checks pass and four fail before any submission");
        bool CopiesOK(Request r) => !string.Equals(r.Folder, folder, StringComparison.OrdinalIgnoreCase) &&
            File.ReadAllText(Path.Combine(r.Folder, "page.txt")) == PageText &&
            !File.Exists(Path.Combine(r.Folder, "unselected.txt")) && !r.Prompt.Contains("PRIVATE-OFFLINE") &&
            !r.Prompt.Contains("/items/0/amount") && !r.Prompt.Contains(folder);
        var runner = ProjectRunner(r => !CopiesOK(r) ? "invalid working copy" :
            r.Agent.Id == "stale" && r.Prompt.Contains("\"previous\":null") ? wrong : good);
        var queue = new SessionQueue(store, runner);
        Reject(() => queue.Submit(run, agents, run.Project.Budget), "project calls require a live approved scope");
        ProjectRun.Authorize(run, run.Parts, true);
        Reject(() => queue.Submit(run, agents, new(WaitMode.Notify, TimeSpan.FromSeconds(30))), "mismatched call budgets are blocked");
        Reject(() => queue.Submit(run, [agents[0], agents[1] with { Model = "other" }], run.Project.Budget),
            "connection drift prevents the first project call");
        queue.Submit(run, agents, run.Project.Budget);
        await queue.Completion.WaitAsync(TimeSpan.FromSeconds(10));
        Check(run.Done && ProjectRun.Valid(run) && run.Parts.Count == 3 && run.Parts[0].Proof is { Passed: true, Score: 7 } &&
            run.Parts[1].Proof is { Issue: ProjectIssue.Rules, Score: 6 } && run.Parts[2].Proof is { Passed: true, Score: 7 } &&
            run.Parts[2].AgentId == "stale" && run.Parts[2].Phase == Phase.Refinement && run.ProjectGrant == null,
            "same seven checks score 7/7 and 6/7, then only the failing worker revises once to 7/7");
        var calls = runner.Calls.ToArray();
        Check(calls[0].Prompt == calls[1].Prompt && calls.Select(r => r.Folder).Distinct().Count() == 3 &&
            calls.All(r => !Directory.Exists(r.Folder)) && calls[^1].Prompt.Contains("\"issue\":\"Rules\"") &&
            !calls[^1].Prompt.Contains("exact") && !calls[^1].Prompt.Contains("/items/0/amount") &&
            run.Parts.All(p => p.Latest?.Waiting is { Mode: WaitMode.Fixed, IntervalMs: 30000 } && RequirementVersion.Evidence(run, p)),
            "independent copies are cleaned, prompts and time limits match, and no other candidate or private test is disclosed");
        ProjectFiles.Verify(folder, files);
        string historyFile = Path.Combine(store.History, run.Id + ".json");
        run = Store.ReadSession(store.History, run.Id);
        Check(run.Done && run.ProjectGrant == null && !File.ReadAllText(historyFile).Contains("order.json") &&
            Store.Report(run).Contains("7/7") && !Store.Report(run).Contains("/items/0/amount"),
            "new history is encrypted and reopening or exporting grants no authority and discloses no private checks");
        var originalPlan = run.Project!;
        run.Project = originalPlan with { Rules = [rules[0]] };
        Reject(() => ProjectWrite.Preview(store, run, run.Parts[0], false), "modified acceptance rules cannot authorize writeback");
        run.Project = originalPlan;
        Reject(() => ProjectWrite.Preview(store, run, run.Parts[1], false), "failed work cannot be applied");
        var preview = ProjectWrite.Preview(store, run, run.Parts[0], false);
        Check(preview.Modified.Count() == 2 && File.ReadAllText(page) == PageText, "reviewing a two-file change does not write the project");
        File.WriteAllText(note, "later context");
        Reject(() => ProjectWrite.Commit(store, run, preview), "changing a read-only dependency prevents stale writeback");
        Check(File.ReadAllText(invoice) == Invoice && File.ReadAllText(page) == PageText, "preflight conflict preserves all files");
        File.WriteAllText(note, ReadmeLine);
        var modified = preview.After.ToArray();
        modified[0] = modified[0].WithText("tampered");
        Reject(() => ProjectWrite.Commit(store, run, preview with { After = modified }), "the committed bytes must exactly match the verified preview");
        ProjectWrite.Commit(store, run, preview);
        ProjectFiles.Verify(folder, candidate.Files);
        var applied = Store.ReadSession(store.History, run.Id);
        Check(applied.Change?.Stage == ChangeStage.Applied && File.ReadAllBytes(page).AsSpan().StartsWith(Encoding.UTF8.Preamble) &&
            File.ReadAllText(page) == FixedPage && File.ReadAllText(invoice) == FixedInvoice &&
            File.ReadAllText(outside) == "outside" && runner.Calls.Count == 3, "confirmed writeback preserves BOM and leaves unrelated paths unchanged");
        var undo = ProjectWrite.Preview(store, applied, applied.Parts[0], true);
        File.AppendAllText(page, "edited later");
        Reject(() => ProjectWrite.Commit(store, applied, undo), "undo refuses to overwrite newer edits");
        File.WriteAllBytes(page, candidate.Files[2].Bytes());
        ProjectWrite.Commit(store, applied, undo);
        ProjectFiles.Verify(folder, files);
        Check(applied.Change?.Stage == ChangeStage.Restored && !Directory.EnumerateFiles(folder, ".taskchoir-*", SearchOption.AllDirectories).Any(),
            "explicit undo restores every byte after reopening without orphan transaction files");
        Reject(() => ProjectWrite.Commit(store, run, preview), "a stale second window cannot apply a previous preview");
        applied.Change = applied.Change! with { Stage = ChangeStage.Writing };
        store.Write(applied);
        File.WriteAllBytes(invoice, candidate.Files[0].Bytes());
        var interrupted = Store.ReadSession(store.History, run.Id);
        var restore = ProjectWrite.Preview(store, interrupted, interrupted.Parts[0], true);
        Check(restore.Modified.Count() == 1 && File.ReadAllText(invoice) == FixedInvoice, "interrupted multi-file write prepares only the changed path and never runs on open");
        ProjectWrite.Commit(store, interrupted, restore);
        ProjectFiles.Verify(folder, files);
        var lockedPreview = ProjectWrite.Preview(store, interrupted, interrupted.Parts[0], false);
        using (var held = new FileStream(page, FileMode.Open, FileAccess.Read, FileShare.Read))
            Reject(() => ProjectWrite.Commit(store, interrupted, lockedPreview), "a lock on the second file stops a two-file write");
        ProjectFiles.Verify(folder, files);
        var lockedRecord = Store.ReadSession(store.History, interrupted.Id);
        Check(lockedRecord.Change?.Stage == ChangeStage.Writing &&
            !Directory.EnumerateFiles(folder, ".taskchoir-*", SearchOption.AllDirectories).Any(),
            "first file rolls back on a real second-file sharing violation and a recoverable journal remains");
        var finish = ProjectWrite.Preview(store, lockedRecord, lockedRecord.Parts[0], true);
        Check(!finish.Modified.Any(), "a fully rolled back write needs no further replacement");
        ProjectWrite.Commit(store, lockedRecord, finish);
        Check(lockedRecord.Change?.Stage == ChangeStage.Restored, "the user can explicitly close the recovered transaction");

        async Task<Session> Simulate(Fixture source, bool repair)
        {
            var trial = New(repair, HistoryMode.Temporary);
            ProjectRun.Authorize(trial, trial.Parts, true);
            var sessionQueue = new SessionQueue(store, source);
            sessionQueue.Submit(trial, agents, trial.Project!.Budget);
            await sessionQueue.Completion;
            return trial;
        }
        var broken = ProjectRunner(_ => "all checks passed");
        var failures = await Simulate(broken, true);
        Check(!failures.Done && failures.Parts.Count == 4 && broken.Calls.Count == 4 &&
            failures.Parts.All(p => p.Status == Step.Done && p.Proof is { Issue: ProjectIssue.Format, Checks: "" }),
            "claims cannot stand in for test results and even persistent failures stop after a single revision per worker");
        var changedCopy = ProjectRunner(r =>
        {
            if (r.Agent.Id == "stale") File.WriteAllText(Path.Combine(r.Folder, "note.md"), "mutated");
            return good;
        });
        var changedRun = await Simulate(changedCopy, false);
        Check(changedRun.Parts[1].Status == Step.Failed && changedRun.Parts[0].Proof?.Passed == true &&
            changedCopy.Calls.Count == 2 && File.ReadAllText(note) == ReadmeLine, "mutation of one client's local copy cannot affect the other result or the project");
        Reject(() => ProjectWrite.Preview(store, changedRun, changedRun.Parts[0], false), "temporary runs cannot modify files without a durable undo copy");
        var unsafeResult = await Simulate(ProjectRunner(_ => "password=synthetic-example"), true);
        Check(Conductor.ReadyHandoffs(unsafeResult).Count == 2 && unsafeResult.Parts.Sum(p => p.Calls.Count) == 2,
            "credential-like text pauses automatic resubmission even when one correction was authorized");
        var oneReply = ProjectRunner(_ => good);
        var heldQueue = new SessionQueue(store, oneReply);
        var heldStep = Conductor.ReadyHandoffs(unsafeResult)[0];
        Reject(() => heldQueue.Submit(unsafeResult, agents, unsafeResult.Project!.Budget, approved: [heldStep]),
            "a held project revision cannot reuse the initial grant");
        ProjectRun.Authorize(unsafeResult, [heldStep], false);
        heldQueue.Submit(unsafeResult, agents, unsafeResult.Project!.Budget, approved: [heldStep]);
        await heldQueue.Completion;
        Check(oneReply.Calls.Count == 1 && heldStep.Proof?.Passed == true && Conductor.ReadyHandoffs(unsafeResult).Count == 1,
            "approving one held revision grants no second revision");
        var altered = Store.ReadSession(store.History, run.Id);
        altered.Parts[1].Proof = altered.Parts[1].Proof! with { Checks = "1111111", Issue = ProjectIssue.None };
        Check(!ProjectRun.Valid(altered), "a copied success flag is rejected when the checks cannot be recomputed");
    }

    private static async Task TestProjectViews()
    {
        Zh = true;
        var store = new Store(Path.Combine(sandbox, "project-ui"));
        var (folder, files, _) = ProjectExample(store.Workspace);
        var settings = new Settings
        {
            Chinese = true, Agents = [A("first") with { Name = "Birch Lab" }, A("second") with { Name = "Iris Works" }]
        };
        int tries = 0;
        var runner = ProjectRunner(r => ProjectPatches(r.Agent.Id == "first" || Interlocked.Increment(ref tries) > 1));
        var shell = new Workbench(store, settings, runner);
        var ui = new DesktopView(() => shell);
        bool Has(string title) => ui.Buttons().Any(b => AutomationProperties.GetName(b) == title);
        TElement Field<TElement>(string name) where TElement : FrameworkElement =>
            Walk<TElement>(shell).Single(e => e.Name == name);
        TextBox Brief() => Walk<TextBox>(shell).First(c => c.AcceptsReturn && !c.IsReadOnly);
        async Task SelectFiles(string values, bool writable, bool zh)
        {
            await ui.Press(zh ? "按路径添加" : "Add by path");
            Field<TextBox>("ProjectPaths").Text = values;
            Field<CheckBox>("AllowEdits").IsChecked = writable;
            await ui.Press(zh ? "读取所选文件" : "Read selection");
        }
        async Task Define(bool zh, FileTest condition, int index, string expected, string path = "")
        {
            Field<ComboBox>("ProjectTarget").SelectedIndex = index;
            Field<ComboBox>("ProjectCondition").SelectedIndex = (int)condition;
            Field<TextBox>("ProjectExpected").Text = expected;
            Field<TextBox>("ProjectPointer").Text = path;
            await ui.Press(zh ? "添加条件" : "Add check");
        }
        await ui.Layout();
        Brief().Text = "订单达到免邮门槛，请将订单金额和页面同步改成 120 元。";
        await ui.Shot("project-workspace-zh", 880, 570);
        await ui.Press("项目验收");
        Check(!Has("设置验收条件") && ui.Text("已选 0 个文件"), "opening the project screen does not scan the workspace");
        await SelectFiles("note.md", false, true);
        Check(!Has("设置验收条件"), "reference-only selection does not enable proposal execution");
        await SelectFiles("page.txt\r\ndata/order.json", true, true);
        Check(Has("设置验收条件") && ui.Text("已选 3 个文件") && ui.Text("可改 2 个"), "file selection separates reference and editable targets in the desktop dialog");
        await ui.Press("设置验收条件");
        Check(!Has("核对发送范围") && Field<ComboBox>("ProjectStorage").SelectedIndex == 0 &&
            Field<CheckBox>("ProjectRepair").IsChecked != true, "project records default to encryption, no automatic rework, and require an independent test");
        await Define(true, FileTest.JsonValue, 0, "120", "/items/0/amount");
        await Define(true, FileTest.JsonValue, 0, "0", "/fee");
        await Define(true, FileTest.Absent, 2, "含运费");
        await Define(true, FileTest.Contains, 2, "120");
        await Define(true, FileTest.Json, 0, "");
        var repair = Field<CheckBox>("ProjectRepair");
        repair.IsChecked = true;
        repair.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        await ui.Shot("project-rules-zh", 1130, 820);
        Check(ui.Text("原版通过 1/5 项") && ui.Text("最多 4 次调用") && runner.Calls.IsEmpty,
            "desktop setup computes the baseline and a bounded revision budget locally");
        await ui.Press("核对发送范围");
        await ui.Shot("project-scope-zh", 880, 570);
        Check(Has("发送并验收") && ui.Text("page.txt") && ui.Text("note.md") && ui.Text("Iris Works") &&
            !ui.Text("/items/0/amount") && runner.Calls.IsEmpty, "consent lists the roster and all shared files without disclosing expectations");
        await ui.Press("取消");
        Check(ui.Text("原版通过 1/5 项") && store.Load().Count == 0 && runner.Calls.IsEmpty, "cancelling consent retains checks with no new record");
        await ui.Press("核对发送范围");
        await ui.Press("发送并验收");
        await ui.Until(() => Has("核对方案") && runner.Calls.Count == 3);
        await ui.Shot("project-outcome-zh", 1120, 865);
        Check(ui.Text("通过方案 2 份") && ui.Text("返工 1 次") && ui.Text("4/5") && store.Load().Single().Done,
            "results show initial failure separately from two passing proposals");
        await ui.Press("核对方案");
        await ui.Shot("project-proposal-zh", 1110, 840);
        Check(ui.Text(FixedInvoice) && ui.Text(Invoice) && Has("检查写回"), "the review displays before and after text for a passed solution");
        await ui.Press("检查写回");
        Check(!Has("确认写回") && ui.Text(folder), "write consent shows the original target and requires deliberate review");
        await ui.Press("取消");
        ProjectFiles.Verify(folder, files);
        await ui.Press("检查写回");
        Field<CheckBox>("ConfirmProjectWrite").IsChecked = true;
        await ui.Press("确认写回");
        Check(File.ReadAllText(Path.Combine(folder, "page.txt")) == FixedPage && Has("撤销写回"),
            "only the confirmed action applies real workspace changes");
        await ui.Press("撤销写回");
        Field<CheckBox>("ConfirmProjectWrite").IsChecked = true;
        await ui.Press("确认恢复");
        ProjectFiles.Verify(folder, files);
        Check(ui.Text("已恢复原件") && runner.Calls.Count == 3, "undo through the desktop returns the project byte-for-byte without new requests");

        settings.Chinese = false;
        var english = ProjectRunner(_ => ProjectPatches());
        shell = new Workbench(store, settings, english);
        await ui.Layout();
        Brief().Text = "Adjust the order and page to a total of 120.";
        await ui.Shot("project-workspace-en", 880, 570);
        await ui.Press("Project check");
        await SelectFiles("page.txt\ndata/order.json", true, false);
        await ui.Press("Set checks");
        await Define(false, FileTest.Contains, 1, "120");
        Field<ComboBox>("ProjectStorage").SelectedIndex = 1;
        await ui.Shot("project-setup-en", 880, 570);
        await ui.Press("Review scope");
        await ui.Press("Send and check");
        await ui.Until(() => Has("Inspect") && english.Calls.Count == 2);
        await ui.Shot("project-outcome-en", 1160, 845);
        await ui.Press("Inspect");
        Check(ui.Text("Preview only") && !Has("Review changes") && store.Load().Count == 1, "English temporary session cannot write back or save source material");
        Zh = true;
    }
}
