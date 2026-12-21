using System.Windows.Controls;
using static TaskChoir.Ui;
using static TaskChoir.Words;

namespace TaskChoir;

internal sealed partial class Workbench
{
    private void ChooseByHistory(ProjectDraft work)
    {
        var trial = ProjectPreview(work);
        var pool = work.Members.Select(a => a with { }).ToArray();
        ProjectVersions.Guard(store, trial);
        void Back()
        {
            StopAdviceRead();
            ConfigureChecks(work);
        }
        if (!new ProjectSelection(trial, pool, 1).Supported || store.HistoryUnavailable)
        {
            Modal(T("按历史选队", "Team advice"), Txt(store.HistoryUnavailable ?
                T("记录目录不可用，未更改名单。", "History is unavailable. Roster unchanged.") :
                T("使用 2 至 6 个不同的模型或接口路径，需为同一协议的模型 API。原名单不变。",
                    "Choose 2–6 distinct models or endpoint paths using one model API protocol. Roster unchanged."), 14, Muted, false, true),
                Buttons(Btn(T("返回设置", "Back to checks"), Back, style: "plain")), 550, Back);
            return;
        }
        var baseline = Txt("", 13, Violet, true, true);
        void Display(int n) => baseline.Text = T("固定组   ", "Fixed team   ") +
            string.Join(" / ", pool.Take(n).Select(a => a.Label));
        var size = Pick(Enumerable.Range(1, pool.Length - 1).Select(n => T($"{n} 人", n == 1 ? "1 member" : $"{n} members")),
            0, i => Display(i + 1), T("计划派出人数", "Team size"));
        size.Name = "ProjectTeamSize";
        Display(1);
        var intro = Col(Txt(T("先确定人数。固定组取当前名单前几位，历史组在人数相同的组合中选择。目标是至少一份首轮方案通过全部检查。",
            "Choose the team size first. The fixed team uses the first seats. Historical selection compares teams of the same size for at least one full pass on the first attempt."), 14, Ink, true, true),
            Space(12), Labeled(T("计划派出人数", "Team size"), size), Space(9), baseline, Space(12),
            Txt(T("只读当前历史目录。匹配同一项目、类型、语言、名单顺序、文件路径和读写范围、固定时限、并发、返工选项及检查条件。仅纳入已验收、回报版本明确且一致的完整名单，排除当前指令、重复、后续版本和曾按建议缩减的名单。",
                "Reads the current history folder. Matches project, task type, language, roster order, file paths and scope, time limit, concurrency, repair option and tests. Requires complete rosters and stable, reported versions. Excludes this prompt, duplicates, revisions and previously reduced rosters."), 13, Muted, false, true),
            Space(10), Txt(T("至少需要 8 项较早任务和 8 项后续验证。不会发起成员调用、执行回归程序或自动修改名单。",
                "Requires at least 8 earlier trials and 8 later validation trials. This does not call members, run the verifier or change your roster."), 12.5, Muted, false, true));
        void Read()
        {
            var archive = records;
            var scan = archive.RecommendProject(trial, pool, size.SelectedIndex + 1);
            StopAdviceRead();
            var token = (adviceRead = new CancellationTokenSource()).Token;
            var message = Txt(T("正在逐条复核本机验收记录…", "Checking saved local evidence…"), 13, Muted, true, true);
            Modal(T("按历史选队", "Team advice"), message, Buttons(Btn(T("取消", "Cancel"), Back, style: "quiet")), 565, Back);
            async void Run()
            {
                try
                {
                    var report = await Task.Run(() => scan(token), token);
                    if (token.IsCancellationRequested || records != archive) return;
                    StopAdviceRead();
                    ShowProjectAdvice(work, trial, pool, report with { Unreadable = report.Unreadable + store.Unreadable }, Back);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { }
                catch (Exception)
                {
                    if (!token.IsCancellationRequested) message.Text = T("无法完成回测，原名单未变。请检查记录目录。",
                        "Cannot finish the comparison. Check history access. Roster unchanged.");
                }
            }
            Run();
        }
        Modal(T("按历史选队", "Team advice"), intro, Buttons(Btn(T("返回设置", "Back to checks"), Back, style: "quiet"),
            Btn(T("回测同人数方案", "Compare equal teams"), () => Safe(Read), style: "main")), 610, Back);
    }

    private void ShowProjectAdvice(ProjectDraft work, Session trial, Agent[] pool, TeamReport report, Action back)
    {
        bool available = report.Status == SelectionStatus.Available;
        string summary = report.Status switch
        {
            SelectionStatus.Available => T("历史组在后续任务中通过更多", "More later passes for the selected team"),
            SelectionStatus.Sparse => T("可用记录不足，保留原名单", "Insufficient history. Keep the original roster."),
            SelectionStatus.Uncertain => T("回报模型或版本缺失或无法区分，保留原名单", "Missing or indistinguishable versions. Keep the original roster."),
            SelectionStatus.Changed => T("同一路径的模型或版本有变化，保留原名单", "Model or version changed. Keep the original roster."),
            _ => T("后续任务未显示足够优势，保留原名单", "No clear advantage on later tasks. Keep the original roster.")
        };
        var body = Col(Txt(summary, 16, available ? Mint : Ink, true, true), Space(9),
            Txt(T($"匹配 {report.Unique} 个不同任务   ·   重复 {report.Repeated}   ·   时间重叠 {report.Overlap}   ·   其他排除 {report.Skipped}   ·   无法读取 {report.Unreadable}",
                $"{report.Unique} distinct tasks   ·   {report.Repeated} duplicates   ·   {report.Overlap} overlapping   ·   {report.Skipped} other exclusions   ·   {report.Unreadable} unreadable"), 12.5, Muted, false, true), Space(12));
        var footer = Buttons(Btn(T("返回设置", "Back to checks"), back, style: "quiet"));
        if (report.Status is SelectionStatus.Available or SelectionStatus.NoGain)
        {
            string Display(bool fixedTeam) => string.Join(" / ", pool.Where((_, i) =>
                fixedTeam ? i < report.Needed : report.Includes(i)).Select(m => m.Label));
            var names = Display(false);
            var labels = Columns([Txt(T("同人数方案", "Equal-sized teams"), 12, Muted, true),
                Txt(T("较早任务", "Earlier"), 12, Muted, true), Txt(T("后续验证", "Validation"), 12, Muted, true)]);
            body.Children.Add(labels);
            void RowOf(string caption, string namesOfTeam, int early, int later, bool mark)
            {
                body.Children.Add(Space(7));
                body.Children.Add(Box(Columns([
                    Col(Txt(caption, 13, Ink, true, true), Space(4), Txt(namesOfTeam, 12, Muted, false, true)),
                    Txt(ProfileRow.Rate(early, report.Earlier), 13, Ink, true, true),
                    Txt(ProfileRow.Rate(later, report.Later), 13, mark ? Violet : Ink, true, true)]), mark ? Tint : Light, 10, 12, Clear));
            }
            RowOf(T("固定组", "Fixed"), Display(true), report.TrainingFixed, report.Fixed, false);
            RowOf(T("历史组", "Selected"), names, report.TrainingHits, report.Hits, available);
            body.Children.Add(Space(12));
            body.Children.Add(Txt(T("只用较早且已完成验收的任务选人，按时间将后半段留作验证。比较每个任务是否至少一人首轮通过。验证通过数超过一半并超过固定组时可采用。仅供本项目参考，无法保证下次返回相同版本或结果。",
                "Only earlier completed checks select the team. The later half validates it. Success means at least one initial pass. Advice requires a majority and more passes than the fixed team. Future versions and results may differ."), 13, Muted, false, true));
            var sources = Col();
            foreach (var (id, i) in report.Members!.Select((v, i) => (v, i)))
                sources.Children.Add(Txt(pool[i].Label + "   ·   " + VersionLabel(id) + "\n" + SourceLabel(id), 12, Muted, false, true));
            sources.Children.Add(Space(7));
            sources.Children.Add(Txt("SHA-256  " + report.HistoryKey, 12, Muted, false, true));
            body.Children.Add(Space(10));
            body.Children.Add(new Expander { Header = T("回报版本和样本摘要", "Reported versions and sample hash"), Content = Box(sources, Light, 9, 12, Clear) });
            if (available)
            {
                void Apply()
                {
                    if (!pool.SequenceEqual(work.Members) || pool.Any(a => !byId.TryGetValue(a.Id, out var saved) ||
                            (a.ForTask ? DraftAgent(saved) : saved) != a) ||
                        ProjectDecision.Key(ProjectPreview(work)) != ProjectDecision.Key(trial))
                        throw new InvalidOperationException(T("名单或项目已变化，请重新核对。", "Roster or project changed. Review it again."));
                    work.Decision = report.Decision(trial);
                    back();
                }
                body.Children.Add(Space(10));
                body.Children.Add(Txt(T($"本次仅保留 {names}。可撤销，发送仍需确认。", $"Use only {names} for this trial. Reversible. Sending still requires confirmation."), 13, Violet, true, true));
                footer.Children.Add(Btn(T("本次采用历史组", "Use selected team"), () => Safe(Apply), style: "main"));
            }
        }
        else body.Children.Add(Txt(T("至少需要 8 项已完成的较早任务和 8 项不重叠的后续验证。未将缺失版本当作相同版本。",
            "Requires at least 8 completed earlier tasks and 8 later validation tasks. Missing versions cannot establish identity."), 13, Muted, false, true));
        Modal(T("项目选队回测", "Project team comparison"), body, footer, 675, back);
    }
}
