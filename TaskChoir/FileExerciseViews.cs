using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using static TaskChoir.Ui;
using static TaskChoir.Words;

namespace TaskChoir;

internal sealed partial class Workbench
{
    private CancellationTokenSource? exerciseStop;

    private UIElement ExerciseEntry() => Box(Spread(Col(
        Txt(T("订单和页面一起改", "Update an order and its page"), 14, Ink, true, true), Space(4),
        Txt(T("看主控怎样分工、返工和验收。", "Try assignments, revisions and checks."), 12.5, Muted, false, true)),
        Btn(T("文件协作演练", "File exercise"), () => Safe(() => ExerciseSetup()), "\uE768", "soft", true)), White, 10, 13);

    private void ExerciseSetup(int amount = 120, FileExercise.Fault problem = FileExercise.Fault.StalePage, bool repair = true)
    {
        var items = new[] { 99, 100, 120 };
        var scenario = new FileExercise(amount, problem);
        var tests = Col();
        var description = Txt("", 13.5, Ink, true, true);
        var predicted = Txt("", 13, Violet, true, true);
        var source = Col();
        var allow = new CheckBox { Name = "ExerciseRepair", IsChecked = repair,
            Content = T("允许未通过的分项或整合各返工一次", "Allow one revision for a failed assignment or integration") };
        void Refresh()
        {
            scenario = new FileExercise(amount, problem);
            description.Text = scenario.Brief;
            predicted.Text = T($"应付 {scenario.Total} 元   ·   运费 {scenario.Fee} 元",
                $"Total {scenario.Total} CNY   ·   Shipping {scenario.Fee} CNY");
            source.Children.Clear();
            source.Children.Add(ProjectFileList(scenario.Files));
            tests.Children.Clear();
            foreach (var rule in scenario.Rules)
            {
                tests.Children.Add(Txt(rule.Description(), 12.5, Ink, false, true));
                tests.Children.Add(Space(5));
            }
        }
        var value = Pick(items.Select(i => i + T(" 元", " CNY")), Array.IndexOf(items, amount), i =>
        {
            amount = items[i]; Refresh();
        }, T("商品小计", "Subtotal"));
        value.Name = "ExerciseAmount";
        var issue = Pick([T("页面漏改运费", "Stale shipping fee"), T("主控漏合并页面", "Lead omits page")],
            (int)problem, i => { problem = (FileExercise.Fault)i; Refresh(); }, T("模拟错误", "Simulated error"));
        issue.Name = "ExerciseProblem";
        Refresh();
        var body = Col(Txt(T("只用内置模拟成员和临时样例。无需账号，不联网，不读取草稿，不写入任务记录。",
            "Built-in participants and temporary sample files only. No account, network, draft access or history entry."), 13, Muted, false, true),
            Space(13), Columns([Labeled(T("商品小计", "Subtotal"), value), Labeled(T("模拟错误", "Simulated error"), issue)]),
            Space(14), Box(Col(description, Space(9), predicted), Light, 10, 14, Clear), Space(13),
            Txt(T("主控分给两位成员，整合后检查全部 7 项。", "The lead assigns two workers and checks all seven rules after integration."), 13, Ink, true, true),
            Space(8), source,
            new Expander { Header = T("预先设定的 7 项条件", "Seven predefined checks"), Content = tests },
            Space(14), allow);
        Modal(T("文件协作演练", "File exercise"), body, Buttons(Btn(T("取消", "Cancel"), CancelDialog, style: "quiet"),
            Btn(T("运行演练", "Run exercise"), () => RunExercise(scenario, allow.IsChecked == true), style: "main")), 640);
    }

    private async void RunExercise(FileExercise scenario, bool repair)
    {
        if (exerciseStop != null) return;
        using var source = exerciseStop = new CancellationTokenSource();
        Modal(T("正在演练", "Running exercise"), Txt(T("核对模拟成员的文件修改…", "Checking simulated edits…"), 13, Ink, true, true),
            Buttons(Btn(T("取消", "Cancel"), CancelDialog, style: "quiet")));
        var owner = layer.Child;
        try
        {
            var run = await scenario.Run(repair, source.Token);
            if (!source.IsCancellationRequested && owner == layer.Child) ExerciseResult(scenario, run, repair);
        }
        catch (OperationCanceledException) when (source.IsCancellationRequested) { }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            if (!source.IsCancellationRequested && owner == layer.Child)
                Modal(T("演练未完成", "Exercise incomplete"),
                    Txt(T("无法完成本地文件核对。请确认临时目录可用后重试。", "Local checks could not finish. Check temporary storage and retry."),
                        13, Red, false, true), Buttons(Btn(T("返回示例", "Back to demo"), CancelDialog, style: "plain"),
                        Btn(T("重新设置", "Change options"), () => ExerciseSetup(scenario.Subtotal, scenario.Problem, repair), style: "main")));
        }
        finally { exerciseStop = null; }
    }

    private void ExerciseResult(FileExercise scenario, Session run, bool repair)
    {
        var plan = run.Project!;
        var final = run.Parts[^1];
        var proof = final.Proof!;
        var integrated = ProjectJudge.Patch(plan.Files, final.Answer);
        int reworks = run.Parts.Count(p => p.Phase == Phase.Refinement);
        string state = run.Done ? T("整体验收通过", "Integration passed") : T("整体验收未通过", "Integration failed");
        var score = T($"原版 {plan.Initial.Score}/7   →   整合 {proof.Score}/7   ·   返工 {reworks} 次",
            $"Baseline {plan.Initial.Score}/7   →   Integrated {proof.Score}/7   ·   Revisions {reworks}");
        var headline = Box(Col(Spread(Txt(state, 15, Ink, true, true),
                Txt(T("本地模拟", "Local simulation"), 12.5, Muted, true)), Space(5),
            Txt(score, 14, run.Done ? Mint : "#985116", true, true)), run.Done ? "#E4F7F0" : "#FFF1E5", 10, 14, Clear);
        var steps = Col();
        foreach (var p in run.Parts.Skip(1))
        {
            bool worker = ProjectLeader.Worker(run, p);
            var scope = ProjectLeader.Scope(run, p);
            string name = (worker ? p.Name + "  ·  " + ProjectLeader.Paths(run, p)[0] : T("主控整合", "Integration")) +
                (p.Phase == Phase.Refinement ? T("  ·  返工", "  ·  Revision") : "");
            var reason = ProjectLeader.Score(run, p) + ProjectLeader.Outcome(run, p);
            var details = new Expander
            {
                Header = Txt(name + "    " + reason, 13, p.Proof!.Passed ? Ink : Red, true, true),
                Content = Col(Space(6), CheckList(scope, p.Proof), Delta(scope.Files, ProjectJudge.Patch(scope.Files, p.Answer).Files))
            };
            steps.Children.Add(details); steps.Children.Add(Space(7));
        }
        string why = scenario.Problem == FileExercise.Fault.StalePage ?
            T("页面成员改了应付金额，却沿用了原运费。分项检查发现错误。", "The page showed the new total with the old fee. The worker check caught it.") :
            T("两份分项都通过了，主控首次整合漏掉页面。整体验收发现了两处不一致。", "Both workers passed. The lead omitted the page, causing two failures at integration.");
        string follow = reworks == 0 ? T("本次未开启返工，保留失败结果。", " Revisions were off. The failure is retained.") :
            T("仅未通过的成员返工，保留首次结果。", " Only the failing member revised. The first result is retained.");
        using var invoice = JsonDocument.Parse(integrated.Files.Single(f => f.Path == "order.json").Text);
        int total = invoice.RootElement.GetProperty("total").GetInt32();
        int fee = invoice.RootElement.GetProperty("fee").GetInt32();
        string order = T($"应付 {total} 元   ·   运费 {fee} 元", $"Total {total} CNY   ·   Shipping {fee} CNY");
        string page = integrated.Files.Single(f => f.Path == "page.txt").Text.Replace("\r\n", "   ·   ");
        var actual = Columns([Box(Col(Txt(T("整合后的订单", "Integrated order"), 12.5, Muted), Space(4),
                Txt(order, 13, Ink, true, true)), Light, 9, 12, Clear),
            Box(Col(Txt(T("整合后的页面", "Integrated page"), 12.5, Muted), Space(4),
                Txt(page, 13, order == page ? Ink : Red, true, true)), Light, 9, 12, Clear)]);
        var body = Col(headline, Space(10), actual, Space(12), Txt(why + follow, 13, Ink, false, true), Space(11),
            Txt(T($"模拟步骤 {run.Parts.Count} 次，含主控规划 1 次。展开可对照条件和文件。",
                $"{run.Parts.Count} simulated steps including one plan. Expand to inspect checks and changes."), 12.5, Muted, false, true),
            Space(10), steps, Rule(), Space(9), CompareContributions(run, integrated.Files), Space(7),
            new Expander { Header = T("逐项核对最终结果", "Check final result"), Content = CheckList(plan, proof) },
            Space(7), new Expander { Header = T("原版和整合文件差异", "Original and integrated files"), Content = Delta(plan.Files, integrated.Files) },
            Space(13), Txt(T("仅演示文字和 JSON 验收。未运行项目代码或调用外部服务，样例不会写回。",
                "Text and JSON checks only. No project code, external calls or writeback."), 12, Muted, false, true));
        void Again() => ExerciseSetup(scenario.Subtotal, scenario.Problem, repair);
        Modal(T("订单与页面", "Order and page"), body, Buttons(Btn(T("返回示例", "Back to demo"), CancelDialog, style: "quiet"),
            Btn(T("重新设置", "Change options"), Again, style: "plain"),
            Btn(repair ? T("对比不返工", "Try without revisions") : T("对比返工", "Try with revisions"),
                () => RunExercise(scenario, !repair), style: "main")), 660);
    }
}
