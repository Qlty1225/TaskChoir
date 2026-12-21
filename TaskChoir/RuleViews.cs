using System.Windows;
using System.Windows.Controls;
using static TaskChoir.Ui;
using static TaskChoir.Words;

namespace TaskChoir;

internal sealed partial class Workbench
{
    private CancellationTokenSource? ruleRead;
    private void CancelRuleHistory()
    {
        ruleRead?.Cancel();
        ruleRead?.Dispose();
        ruleRead = null;
    }

    private static UIElement RuleDescription(CorrectionRule rule)
    {
        string detail = rule.Test.Caption() + (rule.Test == RuleTest.Review ? "" : "   ·   " + rule.Literal);
        return Col(Txt(rule.Requirement, 15, Ink, true, true), Space(7),
            Txt(rule.TopicLabel + "   ·   " + rule.Stage.Caption() + "   ·   " + detail, 12, Violet, false, true),
            Space(5), Txt(rule.Folder, 12, Muted, false, true));
    }

    private static UIElement RuleReplay(CorrectionRule rule)
    {
        string text = rule.Reproduced switch
        {
            true => T("原答复重现了这项文字问题。", "The original answer reproduced this text issue."),
            false => T("原答复未重现该文字问题，请核对短语。", "The original answer did not reproduce this text issue. Check the phrase."),
            _ => T("人工规则。原问题由你指出，未经程序验证。", "Manual rule. The issue was reported by you and has not been verified automatically.")
        };
        return Col(Txt(T("原始纠正", "Original correction"), 12.5, Muted, true), Space(5),
            Txt(rule.Reason, 13, Ink, false, true), Space(8), Txt(text, 13, rule.Reproduced == false ? "#965611" : Violet, true, true));
    }

    private void NewRule(Session run, Part part, CorrectionRule? previous = null)
    {
        var reason = Input(previous?.Reason ?? "", T("我的纠正", "My correction"), 1000, true);
        var requirement = Input(previous?.Requirement ?? "", T("验收要求", "Requirement"), 1000, true);
        var literal = Input(previous?.Literal ?? "", T("核对短语", "Exact phrase"), 240);
        reason.Name = "CorrectionInput"; requirement.Name = "RuleRequirement"; literal.Name = "RuleLiteral";
        var phrase = Labeled(T("短语，区分大小写", "Case-sensitive phrase"), literal);
        var mode = Pick(Enum.GetValues<RuleTest>().Select(t => t.Caption()), (int)(previous?.Test ?? RuleTest.Review),
            i => phrase.Visibility = i == 0 ? Visibility.Collapsed : Visibility.Visible, T("核对方法", "Check type"));
        mode.Name = "RuleTest";
        phrase.Visibility = mode.SelectedIndex == 0 ? Visibility.Collapsed : Visibility.Visible;
        var restrict = new CheckBox
        {
            Name = "RuleTopic", IsChecked = previous == null || previous.Topic != null, VerticalContentAlignment = VerticalAlignment.Center,
            Content = T("仅同类任务", "Same task type only") + "   ·   " + AssignmentPlanner.Classify(AssignmentPlanner.Catalog(), run.Text).Name
        };
        var from = Btn(T("提取要求", "Suggest wording"), () =>
        {
            if (string.IsNullOrWhiteSpace(reason.Text)) { reason.Focus(); return; }
            requirement.Text = CorrectionRule.Suggest(reason.Text);
            requirement.Focus();
        }, style: "link", small: true);
        var editor = Col(Txt(T("写下你的纠正，可用 → 分开问题和做法。只提取你写的后半句。保存前请确认最终措辞。",
                "Write your correction. Use → to separate the problem from the desired behavior. Review the suggested wording before saving."), 13, Muted, false, true),
            Space(10), Labeled(T("我的纠正", "My correction"), reason), Space(8),
            Spread(Txt(T("验收要求", "Requirement"), 12.5, Muted, true), from), Space(5), requirement,
            Space(13), Labeled(T("核对方法", "Check type"), mode), Space(10), phrase, Space(8), restrict, Space(10),
            Txt(part.Phase.Caption() + "   ·   " + run.Folder, 12.5, Muted, false, true));
        var original = new Expander { Header = T("查看原答复", "Original answer"), Content = PagedText(part.Answer, 13, 160) };
        editor.Children.Add(Space(10)); editor.Children.Add(original);
        void Preview()
        {
            var book = new RuleBook(store);
            var rule = CorrectionRule.Propose(run, part, reason.Text, requirement.Text, (RuleTest)mode.SelectedIndex,
                literal.Text, restrict.IsChecked == true);
            var preview = Col(Box(RuleDescription(rule), Light, 10, 14, Clear), Space(14), RuleReplay(rule), Space(12),
                Txt(T("规则随当前 Windows 账户加密保存。仅匹配此目录、步骤及选定任务类型的后续答复。不会修改原记录或发送内容。",
                    "Saved locally under this Windows account. Applies to later replies in this folder, step and task scope. The original session stays unchanged. Nothing is sent."), 13, Muted, false, true));
            void Commit()
            {
                var check = records.Open(run.Id);
                var latest = check.Parts.FirstOrDefault(p => p.Id == part.Id);
                if (latest == null || !CorrectionRule.MayCreate(check, latest) || rule.Origin != UserFeedback.Receipt(latest) ||
                    check.Folder != run.Folder || check.Text != run.Text)
                    throw new InvalidOperationException(T("原记录已改变，请重新核对。", "The source changed. Reopen it before saving."));
                book.Add(rule with { Created = DateTimeOffset.UtcNow });
                CloseDialog();
                Notify(T("已保存本机规则。可在偏好设置中暂停或删除。", "Rule saved. Pause or delete it in Settings."));
            }
            Modal(T("核对规则和范围", "Review rule and scope"), preview,
                Buttons(Btn(T("返回编辑", "Back to edit"), () => NewRule(run, part, rule), style: "quiet"),
                    Btn(T("确认保存规则", "Save rule"), () => Safe(Commit), style: "main")), 600);
        }
        Modal(T("新建纠错规则", "New correction rule"), editor,
            Buttons(Btn(T("取消", "Cancel"), CancelDialog, style: "quiet"),
                Btn(T("预览规则", "Preview rule"), () => Safe(Preview), style: "main")), 600);
    }

    // The detail view creates rules from a verified reply. Drafting offers
    // only a separate, explicit copy of the requirement. Settings owns edits.
    private void RuleMenu(Session? run = null, Part? part = null, bool drafting = false)
    {
        CancelRuleHistory();
        var book = new RuleBook(store);
        var topic = CorrectionRule.TopicFor(run?.Text ?? draft.Text);
        string note = run != null
            ? T("只列出建立规则之后、适用于当前答复的项目规则。可以把你发现的问题保存为新规则。",
                "These rules predate this answer and match its scope. You can also save a new correction.")
            : drafting
                ? T("只显示匹配当前工作目录和任务类型的规则。选中后可预览要加入草稿的验收要求。",
                    "Only rules matching this folder and task type are shown. Choose one to preview its requirement.")
                : T("规则按工作目录和步骤生效。暂停后停止提示，历史核对结果保留。复发统计只读取当前任务记录目录。",
                    "Rules match a folder and step. Pausing preserves past findings. Recurrence uses the selected history folder only.");
        var list = Col(Txt(note, 13, Muted, false, true));
        var matches = book.Items.Where(rule => run != null
            ? rule.Enabled && RuleFindings.Eligible(rule, run, part!, topic)
            : !drafting || rule.Enabled && rule.InScope(draft.Folder, topic)).ToArray();
        if (matches.Length == 0)
        {
            list.Children.Add(Space(13));
            list.Children.Add(Txt(T("暂无匹配规则。在已保存的答复下方选择「纠错规则」即可创建。",
                "No matching rules. Use Rules below a saved answer to create one."), 13, Ink, true, true));
        }
        int shown = 0;
        var more = Btn(T("显示更多", "Show more"), () => { }, style: "link", small: true);
        void More()
        {
            list.Children.Remove(more);
            foreach (var rule in matches.Skip(shown).Take(12))
            {
                var card = Col(RuleDescription(rule), Space(10));
                if (run != null)
                {
                    string status = RuleFindings.Validated(rule, run, part!, topic)?.Caption() ?? T("未核对", "Unchecked");
                    card.Children.Add(Spread(Txt(status, 13, Muted), Btn(T("核对此项", "Review rule"),
                        () => CheckRule(book, rule, run, part!), style: "soft", small: true)));
                }
                else if (drafting)
                    card.Children.Add(Btn(T("预览加入草稿", "Preview in draft"), () => Safe(() =>
                    {
                        var original = draft;
                        string before = draft.Text;
                        string after = rule.AppendTo(before, draft.Folder);
                        Confirm(T("将要求加入共同任务？", "Add this requirement to the brief?"),
                            Col(PagedText(after, 13, 235), Space(12),
                                Txt(T("只加入验收要求。加入后它会成为可编辑的正文，确认发送时所有接收方都将看到。请先去掉私人信息。",
                                    "Only the requirement is added. It becomes editable text visible to all recipients if you later send the brief. Remove private details first."), 13, Muted, false, true)),
                            T("加入草稿", "Add to draft"), () =>
                            {
                                book.CheckUnchanged();
                                if (sample || original != draft || draft.Text != before || rule.AppendTo(before, draft.Folder) != after)
                                    throw new InvalidOperationException(T("草稿已变，请重新核对。", "Draft changed. Review it again."));
                                draft.RequirementEdit = (before, after);
                                draft.Text = after;
                                Draw(true);
                            });
                    }), style: "soft", small: true));
                else
                {
                    var state = Pill(rule.Enabled ? T("启用中", "Active") : T("已暂停", "Paused"));
                    var stats = Btn(T("复发记录", "Recurrence"), () => ShowRecurrence(rule), style: "soft", small: true);
                    var toggle = Btn(rule.Enabled ? T("暂停", "Pause") : T("恢复", "Resume"),
                        () => Safe(() => { book.Toggle(rule); RuleMenu(); }), small: true);
                    var delete = Btn(T("删除", "Delete"), () => Confirm(T("删除本机规则？", "Delete this local rule?"),
                        Col(RuleDescription(rule), Space(10), Txt(T("本操作不能撤销。已保存的任务、其中的核对标记和已复制到草稿的文字不变。",
                            "This cannot be undone. Existing sessions, saved findings and text already copied to drafts remain unchanged."), 13, Muted, false, true)),
                        T("删除规则", "Delete rule"), () => { book.Delete(rule); RuleMenu(); }, true), style: "danger", small: true);
                    var recall = Btn(T("提示与自检", "Suggestions & checks"), () => ConfigureRecall(book, rule), style: "plain", small: true);
                    card.Children.Add(Spread(state, Buttons(recall, stats, toggle, delete)));
                }
                list.Children.Add(Space(12));
                list.Children.Add(Box(card, Light, 10, 13, Clear));
                shown++;
            }
            if (shown < matches.Length) list.Children.Add(more);
        }
        more.Click += (_, _) => More();
        More();
        var footer = Buttons(Btn(T("关闭", "Close"), CancelDialog, style: "quiet"));
        if (run != null)
            footer.Children.Add(Btn(T("新建纠错规则", "New rule"), () => NewRule(run, part!), style: "main"));
        Modal(drafting ? T("项目验收规则", "Project rules") : T("纠错规则", "Correction rules"), list, footer, 635);
    }

    private void CheckRule(RuleBook book, CorrectionRule rule, Session run, Part part)
    {
        var auto = rule.Repeats(part.Answer) switch
        {
            true => T("文字检查提示可能复发。请核对上下文。", "Text check suggests a recurrence. Review the context."),
            false => T("文字检查未发现复发。请核对内容。", "Text check found no recurrence. Verify the contents."),
            _ => T("请按验收要求人工核对。", "Review the answer against the requirement.")
        };
        void Set(Finding? verdict) => Safe(() =>
        {
            book.CheckUnchanged();
            EditFeedback(run, () => RuleFindings.Record(rule, run, part, verdict));
        });
        var detail = Col(RuleDescription(rule), Space(11), PagedText(part.Answer, 13, 165),
            Space(10), Txt(auto, 13, Violet, true, true), Space(6),
            Txt(T("只记录你确认的核对结果。未核对与不适用不计入复发率。", "Only your decision is recorded. Unchecked and inapplicable replies are excluded."), 12, Muted, false, true));
        var buttons = Columns(Enum.GetValues<Finding>().Select(value => (UIElement)Btn(value.Caption(),
            () => Set(value), style: value == Finding.Recurred ? "soft" : "plain", small: true)).ToList(), 8);
        var footer = Col(buttons);
        if (RuleFindings.Validated(rule, run, part, CorrectionRule.TopicFor(run.Text)) != null)
            footer.Children.Add(Btn(T("撤销核对", "Clear finding"), () => Set(null), style: "link", small: true));
        Modal(T("核对应答", "Review reply"), detail, footer, 625);
    }

    private void ShowRecurrence(CorrectionRule rule)
    {
        CancelRuleHistory();
        var token = (ruleRead = new CancellationTokenSource()).Token;
        var archive = records;
        var read = archive.RuleHistory(rule);
        var status = Txt(T("正在核对记录…", "Checking history…"), 13, Ink, true, true);
        Modal(T("复发记录", "Recurrence"), Col(RuleDescription(rule), Space(11), RuleReplay(rule), Space(13),
                Box(status, Tint, 9, 13, Clear), Space(10),
                Txt(T("只计规则创建后、你已核对的适用答复。分母为符合要求与确认复发的答复总数。自动文字检查不会直接计入。",
                    "Only later replies you assessed count. The denominator is passed plus confirmed recurrences. Text matches alone do not count."), 12, Muted, false, true)),
            Buttons(Btn(T("返回规则", "Back to rules"), () => Safe(() => RuleMenu()), style: "plain")), 610);
        async void Read()
        {
            try
            {
                var stats = await Task.Run(() => read(token), token);
                if (token.IsCancellationRequested || records != archive) return;
                int skipped = stats.Skipped + store.Unreadable;
                status.Text = store.HistoryUnavailable ? T("记录目录不可用。", "History unavailable.") :
                    T($"确认复发 {stats.Rate}\n符合要求 {stats.Passed}   ·   不适用 {stats.NotApplicable}   ·   未核对 {stats.Unchecked}   ·   无法读取 {skipped}",
                      $"Confirmed recurrence {stats.Rate}\nPassed {stats.Passed}   ·   Not applicable {stats.NotApplicable}   ·   Unchecked {stats.Unchecked}   ·   Unreadable {skipped}");
                if (rule.Enabled && rule.Recall is { Check: true } && !store.HistoryUnavailable)
                    status.Text += "\n\n" + T($"按当前短语复查 {stats.Scanned} 条答复，提示 {stats.Flagged} 条。其中已核对 {stats.ReviewedFlags} 条，确认复发 {stats.ConfirmedFlags} 条。",
                        $"Current text check flagged {stats.Flagged} of {stats.Scanned} replies. Of the flags, {stats.ReviewedFlags} reviewed and {stats.ConfirmedFlags} confirmed.");
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception) { if (!token.IsCancellationRequested) status.Text = T("读取失败，请稍后重试。", "Could not read history."); }
        }
        Read();
    }
}
