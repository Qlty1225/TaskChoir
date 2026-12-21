using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using static TaskChoir.Words;

namespace TaskChoir.Tests;

internal static partial class Checks
{
    private static async Task TestFileExercise()
    {
        Reject(() => new FileExercise(101, FileExercise.Fault.StalePage), "unlisted sales values are outside the offline demonstration");
        Reject(() => new FileExercise(99, (FileExercise.Fault)9), "unknown scenarios cannot run");
        foreach (bool language in new[] { false, true })
        {
            Zh = language;
            foreach (var fault in Enum.GetValues<FileExercise.Fault>())
            foreach (var (amount, total, fee) in new[] { (99, 105, 6), (100, 100, 0), (120, 120, 0) })
            {
                var trial = new FileExercise(amount, fault);
                var first = await trial.Run(false, default);
                var fixedRun = await trial.Run(true, default);
                Check(first.Project!.Initial.Score == 3 && first.Parts.Count == 4 && !first.Done &&
                    first.Parts[^1].Proof?.Score == (fault == FileExercise.Fault.StalePage ? 6 : 5) &&
                    first.Parts[2].Proof!.Passed == (fault == FileExercise.Fault.DroppedPage) &&
                    fixedRun.Parts.Count == 5 && fixedRun.Done && fixedRun.Parts[^1].Proof?.Score == 7 &&
                    fixedRun.Parts.Single(p => p.Phase == Phase.Refinement).AgentId ==
                        (fault == FileExercise.Fault.StalePage ? "demo-page" : "demo-lead"),
                    $"exercise runs both budgets at {amount} for {fault} in {(language ? "Chinese" : "English")}");
                var files = ProjectJudge.Patch(fixedRun.Project!.Files, fixedRun.Parts[^1].Answer).Files;
                using var invoice = JsonDocument.Parse(files[0].Text);
                var obj = invoice.RootElement;
                string expected = language ? $"应付 {total} 元\r\n运费 {fee} 元" : $"Total {total} CNY\r\nShipping {fee} CNY";
                Check(obj.GetProperty("subtotal").GetInt32() == amount && obj.GetProperty("fee").GetInt32() == fee &&
                    obj.GetProperty("total").GetInt32() == total && files[1].Text == expected &&
                    files[2] == trial.Files[2] && !files[2].Editable &&
                    new[] { first, fixedRun }.All(s => !Directory.Exists(s.Folder) && s.Temporary &&
                        s.Parts.All(p => RequirementVersion.Evidence(s, p) && p.Latest?.ProcessId == null && p.Latest?.HttpStatus == null) &&
                        s.Project!.Verifier == null && !ProjectVersions.CanRevise(s) && s.Change == null && s.ProjectGrant == null),
                    "independent price and exact page checks preserve references, close the temporary copy and expose no write or live grants");
            }
            await ExerciseDesktop(language);
        }
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        bool stopped = false;
        try { await new FileExercise(99, FileExercise.Fault.StalePage).Run(true, cancelled.Token); }
        catch (OperationCanceledException) { stopped = true; }
        Check(stopped, "a cancelled file demonstration cannot create a run");
    }

    private static async Task ExerciseDesktop(bool language)
    {
        Zh = language;
        var store = new Store(Path.Combine(sandbox, "exercise-view-" + language));
        var live = new Fixture();
        var settings = new Settings { Chinese = language };
        settings.Agents.Add(A("configured"));
        var shell = new Workbench(store, settings, live);
        var ui = new DesktopView(() => shell);
        bool Has(string name) => ui.Buttons().Any(b => AutomationProperties.GetName(b) == name);
        TElement Field<TElement>(string name) where TElement : FrameworkElement => Walk<TElement>(shell).Single(e => e.Name == name);
        await ui.Layout();
        Walk<TextBox>(shell).First(t => t.AcceptsReturn && !t.IsReadOnly).Text = "private draft stays here";
        await ui.Press(T("本地示例", "Offline demo"));
        await ui.Shot(language ? "exercise-entry-zh" : "exercise-entry-en", 930, 690);
        await ui.Press(T("文件协作演练", "File exercise"));
        Check(ui.Text(T("无需账号", "No account")) && Has(T("运行演练", "Run exercise")) && store.Load().Count == 0,
            "the exercise is available without starting a regular session");
        Field<ComboBox>("ExerciseAmount").SelectedIndex = 0;
        Check(ui.Text(T("应付 105 元", "Total 105 CNY")), "the under-threshold preview includes six in shipping");
        Field<ComboBox>("ExerciseAmount").SelectedIndex = 1;
        Field<ComboBox>("ExerciseProblem").SelectedIndex = 1;
        Field<CheckBox>("ExerciseRepair").IsChecked = false;
        await ui.Shot(language ? "file-exercise-setup-zh" : "file-exercise-setup-en", 1030, 760);
        Check(ui.Text(T("应付 100 元", "Total 100 CNY")) && ui.Text(T("运费 0 元", "Shipping 0 CNY")),
            "the threshold preview updates the aggregate and fee");
        await ui.Press(T("运行演练", "Run exercise"));
        await ui.Until(() => Has(T("对比返工", "Try with revisions")));
        await ui.Shot(language ? "file-exercise-stale-zh" : "file-exercise-stale-en", 880, 570);
        Check(ui.Text(T("应付 100 元   ·   运费 0 元", "Total 100 CNY   ·   Shipping 0 CNY")) &&
            ui.Text(T("应付 108 元   ·   运费 8 元", "Total 108 CNY   ·   Shipping 8 CNY")),
            "the two actual integrated files expose the mismatched total and shipping amount");
        Check(ui.Text(T("整体验收未通过", "Integration failed")) && ui.Text("5/7") &&
            !Has(T("检查写回", "Review changes")), "a dropped page fails visibly without offering a live action");
        await ui.Press(T("对比返工", "Try with revisions"));
        await ui.Until(() => Has(T("对比不返工", "Try without revisions")));
        await ui.Shot(language ? "file-exercise-zh" : "file-exercise-en", 1100, 790);
        Check(!ui.Text(T("应付 108 元   ·   运费 8 元", "Total 108 CNY   ·   Shipping 8 CNY")) &&
            Walk<TextBlock>(shell).Count(t => t.Text == T("应付 100 元   ·   运费 0 元", "Total 100 CNY   ·   Shipping 0 CNY")) == 2,
            "after rework both displayed amounts reflect the real integrated contents");
        Check(ui.Text(T("整体验收通过", "Integration passed")) && ui.Text("7/7") && ui.Text(T("返工 1 次", "Revisions 1")),
            "one-click comparison reruns the same fault with the other budget");
        await ui.Press(T("重新设置", "Change options"));
        Check(Field<ComboBox>("ExerciseAmount").SelectedIndex == 1 && Field<ComboBox>("ExerciseProblem").SelectedIndex == 1 &&
            Field<CheckBox>("ExerciseRepair").IsChecked == true, "exercise controls retain the last scenario");
        await ui.Press(T("取消", "Cancel"));
        await ui.Press(T("我的 Agent", "My agents"));
        Check(ui.Text("private draft stays here") && live.Calls.IsEmpty && store.Load().Count == 0 &&
            Directory.GetFiles(store.Workspace).Length == 0, "exercise leaves the draft, directory, live runner and history untouched");
    }
}
