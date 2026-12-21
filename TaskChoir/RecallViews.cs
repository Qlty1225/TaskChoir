using System.Windows;
using System.Windows.Controls;
using static TaskChoir.Ui;
using static TaskChoir.Words;

namespace TaskChoir;

internal sealed partial class Workbench
{
    private CancellationTokenSource? recallRead;
    private void CancelRecall()
    {
        recallRead?.Cancel();
        recallRead?.Dispose();
        recallRead = null;
    }
    private CancellationToken RecallToken()
    {
        CancelRecall();
        return (recallRead = new CancellationTokenSource()).Token;
    }

    private void ConfigureRecall(RuleBook book, CorrectionRule rule)
    {
        var prior = rule.Recall ?? RecallPreferences.Default;
        var positive = Input(prior.Include, T("提示词", "Trigger phrases"), 824, true);
        var negative = Input(prior.Exclude, T("排除词", "Excluded phrases"), 824, true);
        positive.Height = negative.Height = 70;
        positive.Name = "RecallInclude";
        negative.Name = "RecallExclude";
        var suggest = new CheckBox { Name = "RecallOffer", IsChecked = prior.Suggest,
            Content = T("写任务时提示这条规则", "Suggest this rule while composing") };
        var scan = new CheckBox { Name = "RecallCheck", IsChecked = prior.Check, IsEnabled = rule.Test != RuleTest.Review,
            Content = T("打开结果时自动检查答复原文", "Check reply text on opening results") };
        void Back() => Safe(() => RuleMenu());
        var body = Col(Box(RuleDescription(rule), Light, 9, 11, Clear), Space(13), suggest, Space(8), scan, Space(10),
            Txt(rule.Test == RuleTest.Review
                ? T("此规则需人工核对。", "This rule needs manual review.")
                : T("自检会按当前设置复查规则创建后的适用答复。不会自动采纳、返工或计入确认复发。文件项目需在「设置验收条件」中单独选用。",
                    "Checks rescan applicable replies since creation. They never approve, trigger revisions or count as confirmed recurrences. Add file checks separately in Set checks."), 12.5, Muted, false, true),
            Space(11), Columns([Labeled(T("提示词，任一命中", "Trigger on any phrase"), positive),
                Labeled(T("排除词，优先排除", "Exclude on any phrase"), negative)], 12), Space(8),
            Txt(T("每行一条，每栏最多 8 条。按任务开头 4,096 字符匹配，不区分大小写。提示词留空时，草稿按相似概念和字词推荐，自检覆盖范围内所有未排除的答复。上述设置仅保存在本机。",
                "Up to 8 lines per list. Phrases match the first 4,096 characters without case sensitivity. With no triggers, drafts use similar concepts and terms, and checks cover every applicable reply except exclusions. Settings stay local."), 12.5, Muted, false, true));
        Modal(T("提示与自检", "Suggestions & checks"), body, Buttons(Btn(T("返回规则", "Back to rules"), Back, style: "quiet"),
            Btn(T("保存设置", "Save options"), () => Safe(() =>
            {
                book.Configure(rule, new(suggest.IsChecked == true, positive.Text.Trim(), negative.Text.Trim(), scan.IsChecked == true));
                Back();
            }), style: "main")), 625, Back);
    }

    private void ShowRecall(StackPanel block, TextBox editor)
    {
        var draftAtOpen = draft;
        bool available = RuleBook.Exists(store);
        var spot = Col();
        block.Children.Add(spot);
        Phase[] Stages() => ManagedDraft ? [Phase.Planning, Phase.Work, Phase.Review, Phase.Synthesis] :
            [Phase.Work, .. draft.Mode == Flow.Review ? new[] { Phase.Review } : [],
            .. draft.Lead.Length > 0 ? new[] { Phase.Synthesis } : []];
        async void Refresh()
        {
            if (composer != editor || draftAtOpen != draft || sample) return;
            var token = RecallToken();
            spot.Children.Clear();
            string brief = draft.Text, folder = draft.Folder;
            if (draft.RequirementEdit is { } edit && edit.After == brief)
            {
                spot.Children.Add(Spread(Txt(T("要求已加入，可继续编辑。", "Requirements added. You can edit them."), 12.5, Muted, false, true),
                    Btn(T("撤销加入", "Undo addition"), () =>
                    {
                        if (draftAtOpen != draft || draft.Text != edit.After || draft.Folder != folder) return;
                        draft.RequirementEdit = null;
                        editor.Text = edit.Before;
                    }, style: "link", small: true)));
            }
            else draft.RequirementEdit = null;
            if (string.IsNullOrWhiteSpace(brief) || !available) return;
            var stages = Stages();
            try
            {
                await Task.Delay(240, token);
                var (book, suggestions) = await Task.Run(() =>
                {
                    var saved = new RuleBook(store);
                    return (saved, RuleRecall.Find(saved.Items, folder, brief, stages, token));
                }, token);
                if (token.IsCancellationRequested || draftAtOpen != draft || draft.Text != brief || draft.Folder != folder ||
                    composer != editor || suggestions.Length == 0) return;
                var first = suggestions[0];
                var count = suggestions.Length;
                var label = Txt(T($"相关规则 {count}   ·   {first.Why}", $"Related rules {count}   ·   {first.Why}"), 12.5, Violet, true, true);
                spot.Children.Add(Space(7));
                spot.Children.Add(Box(Spread(label, Btn(T("查看建议", "Review hints"), () => Safe(() =>
                {
                    book.CheckUnchanged();
                    if (draftAtOpen != draft || draft.Text != brief || draft.Folder != folder || !Stages().SequenceEqual(stages))
                        throw new InvalidOperationException(T("任务已变，请重新核对。", "The brief changed. Review it again."));
                    PreviewRecall(book, suggestions);
                }), style: "plain", small: true)), Tint, 9, 8, Clear));
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception)
            {
                if (!token.IsCancellationRequested) spot.Children.Add(Txt(T("无法读取本机规则，草稿未变。",
                    "Local rules unavailable. Draft unchanged."), 12, Red, false, true));
            }
        }
        editor.TextChanged += (_, _) => Refresh();
        Refresh();
    }

    private void PreviewRecall(RuleBook book, RuleMatch[] suggestions)
    {
        var origin = draft;
        string before = draft.Text, folder = draft.Folder;
        var selected = new HashSet<string>();
        var panel = Col(Txt(T("本机按工作目录、任务类型和步骤筛选，最多显示 6 条。只把勾选的验收要求加入正文，确认发送后所有接收方都能看到。请先移除私人信息。",
            "Up to six local matches for this folder, task type and step. Only selected requirements enter the editable brief. All recipients will see them if sent. Remove private details first."), 13, Muted, false, true));
        var apply = Btn(T("加入选中要求", "Add selected"), () => Safe(() =>
        {
            book.CheckUnchanged();
            if (sample || origin != draft || draft.Text != before || draft.Folder != folder)
                throw new InvalidOperationException(T("草稿已变，请重新核对。", "Draft changed. Review it again."));
            var after = RuleRecall.Apply(before, folder, suggestions, selected.ToArray());
            draft.RequirementEdit = (before, after);
            draft.Text = after;
            CloseDialog();
            Draw(true);
        }), style: "main");
        apply.IsEnabled = false;
        foreach (var hint in suggestions)
        {
            var rule = hint.Rule;
            var choose = new CheckBox { Name = "SelectRecall", IsChecked = false,
                Content = T("验收要求", "Acceptance requirement") + " · " + rule.Stage.Caption() };
            choose.Checked += (_, _) => { selected.Add(rule.Id); apply.IsEnabled = true; };
            choose.Unchecked += (_, _) => { selected.Remove(rule.Id); apply.IsEnabled = selected.Count > 0; };
            panel.Children.Add(Space(11));
            panel.Children.Add(Box(Col(choose, Space(8), Txt(rule.Requirement, 14, Ink, true, true), Space(7),
                Txt(rule.TopicLabel + "   ·   " + hint.Why, 12.5, Violet, false, true)), Light, 10, 13, Clear));
        }
        Modal(T("本机纠错建议", "Local rule suggestions"), panel,
            Buttons(Btn(T("取消", "Cancel"), CancelDialog, style: "quiet"), apply), 610);
    }

    private void ImportFileRule(ProjectDraft work, SourceFile target)
    {
        var book = new RuleBook(store);
        var topic = CorrectionRule.TopicFor(work.Brief);
        string lead = RuleRecall.Lead(work.Brief);
        void Back() => ConfigureChecks(work);
        var choices = book.Items.Select(r => (Rule: r, Test: RuleRecall.FileCheck(r, work.Folder, topic, lead, target)))
            .Where(x => x.Test != null && !work.Checks.Contains(x.Test)).ToArray();
        var list = Col(Txt(target.Path, 14, Ink, true, true), Space(8),
            Txt(T("选用后只复制核对短语，检查原件和每份候选文件。短语随本次项目保留，后续删除规则也不会改动本次条件。请勿选用含隐私的短语。",
                "Only the phrase is copied. Checks run on the baseline and each resulting file. Deleting a rule later leaves the copied condition intact. Avoid private details."), 13, Muted, false, true));
        if (choices.Length == 0)
        {
            list.Children.Add(Space(12));
            list.Children.Add(Txt(T("请选择可修改文件。只列出适用且尚未添加的执行步骤文字规则。",
                "Select an editable file. Only applicable worker text checks not already added are shown."), 13, Violet, true, true));
        }
        int shown = 0;
        var more = Btn(T("显示更多", "Show more"), () => { }, style: "link", small: true);
        void More()
        {
            list.Children.Remove(more);
            foreach (var (rule, candidate) in choices.Skip(shown).Take(12))
            {
                var test = candidate!;
                var baseline = test.Evaluate(target.Text)
                    ? T("原版通过此项", "Baseline passes") : T("原版未通过此项", "Baseline fails");
                var apply = Btn(T("用于此文件", "Use for file"), () => Safe(() =>
                {
                    book.CheckUnchanged();
                    if (work.Checks.Count >= 24 || work.Checks.Contains(test) || !work.Files.Contains(target))
                        throw new InvalidOperationException(T("最多 24 项不同的检查，请核对当前文件。", "Check the selected file. Up to 24 unique conditions."));
                    work.Checks.Add(test);
                    work.Decision = null;
                    Back();
                }), style: "soft", small: true);
                list.Children.Add(Space(11));
                list.Children.Add(Box(Col(RuleDescription(rule), Space(6),
                    Spread(Txt(baseline, 13, Violet, true, true), apply)), Light, 9, 12, Clear));
                shown++;
            }
            if (shown < choices.Length) list.Children.Add(more);
        }
        more.Click += (_, _) => More();
        More();
        Modal(T("复用文字检查", "Reuse a text check"), list, Buttons(Btn(T("返回设置", "Back to checks"), Back, style: "quiet")), 600, Back);
    }

    private void ShowPhraseChecks(StackPanel page, Session run)
    {
        if (run.Active || run.InQueue || run.Project != null || run.Temporary || run.Offline || run.Probe ||
            run.SaveFailed || !RuleBook.Exists(store)) return;
        var spot = Col();
        page.Children.Add(spot);
        var token = RecallToken();
        string folder = store.History;
        async void Scan()
        {
            try
            {
                // Evaluate a detached snapshot. Never enumerate the mutable
                // UI session on a worker while a user may retry or rate it.
                var (book, checks) = await Task.Run(() =>
                {
                    var local = new RuleBook(store);
                    if (!local.Items.Any(r => r.Enabled && r.Recall is { Check: true }))
                        return (local, new List<PhraseCheck>());
                    var snapshot = Store.ReadSession(folder, run.Id);
                    if (snapshot.Text != run.Text || snapshot.Created != run.Created || snapshot.Folder != run.Folder ||
                        snapshot.Storage != run.Storage)
                        throw new InvalidOperationException();
                    return (local, RuleRecall.Inspect(local.Items, snapshot, token));
                }, token);
                if (token.IsCancellationRequested || store.History != folder || checks.Count == 0 || selected != run) return;
                var pages = run.Parts.Where(p => p.Latest != null).ToDictionary(UserFeedback.Receipt);
                if (checks.Any(c => !pages.ContainsKey(UserFeedback.Receipt(c.Reply)))) return;
                int flagged = checks.Count(c => c.Flagged);
                var summary = Txt(T($"本机文字自检   ·   {checks.Count} 项，提示 {flagged} 项",
                    $"Local text checks   ·   {flagged} flagged out of {checks.Count}"), 13, flagged > 0 ? "#965611" : Mint, true, true);
                spot.Children.Add(Box(Spread(summary, Btn(T("核对提示", "Inspect checks"), () => Safe(() =>
                {
                    book.CheckUnchanged();
                    var list = Col(Txt(T("根据现有规则复算。文字命中只供参考，请核对完整答复。仅人工确认的结论计入复发记录。",
                        "Recomputed with current rules. Read the full reply to assess text matches. Only your verdict enters confirmed recurrence."), 13, Muted, false, true));
                    var ordered = checks.OrderByDescending(c => c.Flagged).ThenBy(c => c.Human.HasValue).ToArray();
                    int shown = 0;
                    var more = Btn(T("显示更多", "Show more"), () => { }, style: "link", small: true);
                    void More()
                    {
                        list.Children.Remove(more);
                        foreach (var check in ordered.Skip(shown).Take(12))
                        {
                            var part = pages[UserFeedback.Receipt(check.Reply)];
                            string outcome = check.Flagged ? T("可能复发", "Flagged") : T("未触发", "Clear");
                            var state = Txt(part.Name + "   ·   " + outcome + "   ·   " +
                                (check.Human?.Caption() ?? T("未核对", "Unchecked")), 13, check.Flagged ? "#965611" : Mint, true, true);
                            list.Children.Add(Space(10));
                            list.Children.Add(Box(Col(RuleDescription(check.Rule), Space(7),
                                Spread(state, Btn(T("核对此项", "Review rule"), () => Safe(() =>
                                {
                                    book.CheckUnchanged();
                                    CheckRule(book, check.Rule, run, part);
                                }), style: "soft", small: true))), Light, 10, 12, Clear));
                            shown++;
                        }
                        if (shown < ordered.Length) list.Children.Add(more);
                    }
                    more.Click += (_, _) => More();
                    More();
                    Modal(T("文字自检", "Text checks"), list,
                        Buttons(Btn(T("关闭", "Close"), CancelDialog, style: "quiet")), 630);
                }), style: "plain", small: true)), flagged > 0 ? "#FFF4E7" : "#EAF8F3", 9, 10, Clear));
                spot.Children.Add(Space(10));
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception)
            {
                if (!token.IsCancellationRequested) spot.Children.Add(Txt(T("本机规则暂时无法复查。", "Local rule checks unavailable."), 12, Red, false, true));
            }
        }
        Scan();
    }
}
