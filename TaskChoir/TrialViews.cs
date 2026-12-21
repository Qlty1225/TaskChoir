using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using static TaskChoir.Ui;
using static TaskChoir.Words;

namespace TaskChoir;

internal sealed partial class Workbench
{
    private static string CaseLabel(string id) => id switch
    {
        "first" => T("首页", "First page"),
        "second" => T("第二页", "Second page"),
        "last" => T("末页", "Last page"),
        "beyond" => T("超出末页", "Beyond last page"),
        "empty" => T("空列表", "Empty input"),
        "single" => T("单条记录", "Single record"),
        "full-last" => T("末页刚好填满", "Full last page"),
        "one-left" => T("末页只剩一条", "One row on the last page"),
        "changed-size" => T("更换每页条数", "Change page size"),
        "small-pages" => T("小分页", "Small pages"),
        "gapped-ids" => T("编号不连续", "Nonconsecutive IDs"),
        "deep-page" => T("连续翻到第八页", "Eighth page"),
        _ => id
    };
    private static string TestInput(PageCase c) => T($"{c.Count} 条  ·  每页 {c.Size} 条  ·  第 {c.Page} 页",
        $"{c.Count} rows  ·  {c.Size} per page  ·  page {c.Page}");
    private static string TrialScore(PageSubmission item) => $"{item.Passed}/{item.Results.Length}";

    private UIElement TrialEntry(Session run, int size)
    {
        if (run.Acceptance == null)
            return Box(Spread(Col(Txt(T("用同一套测试比较两份补丁", "Check two fixes against the same tests"), 14, Ink, true, true),
                Space(4), Txt(T("两个本地模拟成员独立提交，逐例核对结果。", "Two simulated workers submit independently for verification."), 12.5, Muted, false, true)),
                Btn(T("双人验收", "Compare fixes"), () => TrialSetup(run, size), "\uE9D2", "soft", true)), White, 10, 13);
        if (PageTrial.Read(run) is not { } trial)
            return Box(Txt(T("验收证据与当前任务或测试不符。原始记录已保留，无法确认通过。",
                "Evidence does not match this session or suite. The original record is preserved. Results are unverified."), 13, Red, true, true), "#FFF1E5", 10, 13, Clear);
        var score = T($"首轮   A  {TrialScore(trial.Attempts[1])}     B  {TrialScore(trial.Attempts[2])}     返工 {trial.Reworks} 次",
            $"First round   A  {TrialScore(trial.Attempts[1])}     B  {TrialScore(trial.Attempts[2])}     Reworks {trial.Reworks}");
        return Box(Spread(Col(Txt(trial.Passed ? T("双人验收 · 两份补丁最终均通过", "Both fixes passed after verification")
                : T("双人验收 · 仍有失败用例", "Some checks still fail"), 14, trial.Passed ? Mint : "#985116", true, true),
            Space(3), Txt(score, 12.5, Muted, false, true)), Btn(T("验收证据", "View evidence"), () => TrialDetail(trial), "\uE8A5", "soft", true)), White, 10, 13);
    }

    private void TrialSetup(Session run, int size)
    {
        var contract = new PageContract(size);
        var allow = new CheckBox
        {
            Name = "ReworkBudget", IsChecked = true, VerticalContentAlignment = VerticalAlignment.Center,
            Content = T("允许未通过的成员根据失败用例返工一次", "Allow one revision per failing worker using only failed case names")
        };
        var list = Col();
        foreach (var row in contract.Cases)
        {
            list.Children.Add(Space(8));
            list.Children.Add(Spread(Txt(CaseLabel(row.Id), 13, Ink, true), Txt(TestInput(row), 13, Muted)));
        }
        var content = Col(Txt(T("两位模拟成员分别处理相同的只读副本。独立检查器核对每一页的实际编号和预期编号。仅比较内置策略，不代表真实模型能力。",
                "Two simulated workers receive equivalent read-only inputs. A separate checker compares every ID. Results describe only these built-in strategies."), 14, Ink, false, true),
            Space(14), Box(Col(Txt(T($"分页样例   ·   每页 {size} 条", $"Pagination sample   ·   {size} per page"), 13, Violet, true),
                Space(6), Txt(contract.Patch(PageChange.Original), 14, Ink, true, true), Space(7),
                Txt($"SHA-256   {contract.SourceHash[..16]}…", 12, Muted)), Tint, 11, 14, Clear),
            Space(16), allow, Space(10), Txt(T("不发起外部调用，不执行粘贴的代码，不写入项目目录。证据跟随当前任务的记录方式。",
                "No provider calls, pasted code execution or project writes. Evidence follows the history mode of this session."), 13, Muted, false, true),
            Space(14), new Expander
            {
                Header = Txt(T("预先确定的 12 项检查", "12 checks fixed before either submission"), 14, Ink, true),
                Content = list, Foreground = Paint(Violet)
            });
        Modal(T("双人验收 · 分页修复", "Compare pagination fixes"), content, Buttons(
            Btn(T("取消", "Cancel"), CancelDialog, style: "quiet"),
            Btn(T("开始验收", "Run checks"), () => Safe(() =>
            {
                if (run.Acceptance != null || !run.Done || !run.Offline || run.Active || PaginationDemo.PageSize(run.Text) != size)
                    throw new InvalidOperationException(T("任务已更改，请重新打开。", "Session changed. Reopen it."));
                var trial = PageTrial.Run(contract, allow.IsChecked == true ? 1 : 0);
                run.Acceptance = trial.Seal();
                if (queue.Save(run)) records.Refresh(run);
                CloseDialog();
                Draw(true);
                TrialDetail(trial);
            }), style: "main")), 610);
    }

    private void TrialDetail(PageTrial trial)
    {
        var contract = new PageContract(trial.Size);
        Border Score(PageSubmission item)
        {
            string shade = item.Accepted ? Mint : "#985116";
            return Box(Col(Txt(PageTrial.Label(item), 12.5, Muted, true, true), Space(5),
                Txt(TrialScore(item), 23, shade, true)), item.Accepted ? "#EBF8F3" : "#FFF4E9", 11, 13, Clear);
        }
        var details = Col();
        void Show(int index)
        {
            var attempt = trial.Attempts[index];
            details.Children.Clear();
            var code = Txt(attempt.Patch, 13, Ink, false, true);
            code.FontFamily = new FontFamily("Consolas");
            details.Children.Add(Box(code, Light, 9, 11, Clear));
            string reason = attempt.Round switch
            {
                0 => T("原程序跳过的记录数只随页码变化，第二页会重复首页的记录。", "The original skips just one row on page two, repeating earlier IDs."),
                1 when !attempt.Accepted => T("补丁固定了示例中的每页条数。换用其他页长后，返回的编号出现偏差。",
                    "This fix hard-codes the sample size and returns the wrong IDs at other page sizes."),
                _ => T("每次按当前页长计算偏移量。全部返回值与独立计算的预期编号一致。",
                    "The offset uses the current page size. All returned IDs match the independent expectations.")
            };
            details.Children.Add(Space(10));
            details.Children.Add(Txt(reason, 13, attempt.Accepted ? Mint : "#985116", true, true));
            // List failures first while preserving the original check order within each group.
            foreach (var (row, test) in attempt.Results.Zip(contract.Cases).OrderBy(x => x.First.Passed))
            {
                string Ids(int[] items) => items.Length == 0 ? "∅" : string.Join(", ", items);
                var evidence = Col(Txt(T("预期   ", "Expected   ") + Ids(row.Expected), 12.5, Ink, false, true),
                    Space(4), Txt(T("实际   ", "Actual   ") + Ids(row.Actual), 12.5, row.Passed ? Muted : Red, false, true));
                var label = (row.Passed ? "✓   " : "×   ") + CaseLabel(row.Id) + "     ·     " + TestInput(test);
                details.Children.Add(Space(8));
                details.Children.Add(new Expander
                {
                    Header = label, Content = Box(evidence, Light, 8, 11, Clear),
                    Foreground = Paint(row.Passed ? Ink : Red), FontSize = 13, IsExpanded = !row.Passed
                });
            }
            details.Children.Add(Space(12));
            var info = $"Source SHA-256   {trial.SourceHash}\nSuite SHA-256    {trial.SuiteHash}\nPatch SHA-256    {attempt.ProgramHash}";
            if (attempt.Round > 0) info += "\n" + T($"本地计算耗时 {attempt.Microseconds} μs", $"Local calculation {attempt.Microseconds} μs");
            details.Children.Add(new Expander { Header = T("核对摘要和时间", "Check digests and timing"), Content = Readable(info, 12, 150) });
        }
        const int firstFailure = 2;
        var selector = Pick(trial.Attempts.Select(PageTrial.Label), firstFailure, Show, T("选择提交", "Submission"));
        selector.Name = "TrialSubmission"; selector.Width = 197;
        Show(firstFailure);
        var policy = T($"每人最多返工 {trial.Budget} 次，实际返工 {trial.Reworks} 次。模拟运行未调用外部服务。",
            $"Rework limit per worker {trial.Budget}. Reworks used {trial.Reworks}. No external calls.");
        var content = Col(Columns(trial.Attempts.Select(Score).ToList(), 8), Space(14),
            Spread(Txt(policy, 12.5, Muted, false, true), Row(X(12), selector)), Space(12), details);
        Modal(T("验收证据 · 本地模拟", "Verification evidence · Offline"), content, Buttons(
            Btn(T("查看记录", "View report"), () => Modal(T("分页验收记录", "Pagination report"), Readable(trial.Report(), 13, 490),
                Buttons(Btn(T("返回", "Back"), () => TrialDetail(trial), style: "main")), 720), style: "plain"),
            Btn(T("关闭", "Close"), CancelDialog, style: "main")), 748);
    }
}
