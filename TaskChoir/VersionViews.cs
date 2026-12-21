using System.Windows;
using System.Windows.Controls;
using static TaskChoir.Ui;
using static TaskChoir.Words;

namespace TaskChoir;

internal sealed partial class Workbench
{
    private static string StepName(Part p, int index) => $"#{index + 1}   " + p.Name + "   ·   " + p.Phase.Caption();

    private void AddVersionTools(StackPanel page, Session run, VersionPlan? plan)
    {
        if (run.Revision != null && plan == null)
        {
            page.Children.Add(Txt(T("版本证据不匹配，无法确认沿用范围或继续重跑。", "Version evidence does not match. Reuse and reruns cannot be verified."), 13, Red, true, true));
            page.Children.Add(Space(10));
            return;
        }
        var actions = Buttons();
        if (plan != null)
            actions.Children.Add(Btn(T("核对版本", "Check version"), () => Safe(() => InspectVersion(run)), style: "plain", small: true));
        if (RequirementVersion.Candidate(run))
        {
            if (plan != null) actions.Children.Add(X(7));
            actions.Children.Add(Btn(T("变更需求", "Revise brief"), () => Safe(() => EditVersion(run)), style: "soft", small: true));
        }
        if (actions.Children.Count == 0) return;
        var message = plan == null ? T("保留原任务，预览哪些步骤需要重跑。", "Keep this version and preview affected steps.") :
            T($"需求 v{plan.Number}   ·   沿用 {plan.Reused} 步   ·   计划重跑 {plan.Steps.Length - plan.Reused} 步",
              $"v{plan.Number}   ·   {plan.Reused} reused   ·   {plan.Steps.Length - plan.Reused} planned reruns");
        var panel = Col(Spread(Txt(message, 13, Ink, true, true), actions));
        if (plan != null && !run.Active && !run.InQueue)
        {
            var audit = RequirementVersion.Audit(run, plan);
            if (audit.Invalid > 0 || audit.Passed + audit.Failed + audit.Unchecked > 0)
            {
                panel.Children.Add(Space(5));
                panel.Children.Add(Txt(audit.Summary(), 12.5, audit.Invalid + audit.Failed > 0 ? Red : Muted, false, true));
            }
        }
        page.Children.Add(Box(panel, Light, 10, 11, Clear));
        page.Children.Add(Space(10));
    }

    private void EditVersion(Session parent, string? text = null, StepEdit[]? previous = null)
    {
        var edits = previous ?? RequirementVersion.Edits(parent);
        var brief = Input(text ?? parent.Text, T("共同任务", "Brief"), TextLimits.Brief, true);
        brief.Name = "VersionBrief";
        brief.Height = 105;
        var panel = Col(Txt(T("修改共同任务会重跑全部步骤。只改一项分工时，沿用其他独立答复。若文件或外部条件已变，请勾选额外步骤。",
            "A new brief affects all steps. Changing a role preserves independent replies. Select extra steps for changes to files or external conditions."), 13, Muted, false, true),
            Space(10), Labeled(T("共同任务", "Brief"), brief), Space(12),
            Txt(T("原文检查区分大小写。核对短语会写入本版记录和完整导出报告，不随请求发送。", "Exact checks are case-sensitive. Phrases appear in history and full reports. They are excluded from requests."), 12.5, Muted, false, true));
        var fields = new List<Func<StepEdit>>();
        for (int i = 0; i < edits.Length; i++)
        {
            var p = parent.Parts[i];
            var edit = edits[i];
            var role = Input(edit.Role, StepName(p, i), 2000, true);
            role.Name = "VersionRole" + i;
            role.Height = 80;
            var again = new CheckBox
            {
                Name = "VersionRerun" + i, Content = T("手动重跑", "Rerun"), IsChecked = edit.Rerun,
                VerticalContentAlignment = VerticalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            };
            var literal = Input(edit.Literal, T("原文检查", "Exact text"), 240);
            literal.Name = "VersionLiteral" + i;
            literal.IsEnabled = edit.Test != RuleTest.Review;
            var test = Pick([T("不设文字检查", "No text check"), RuleTest.Require.Caption(), RuleTest.Avoid.Caption()],
                (int)edit.Test, n => literal.IsEnabled = n != 0, T("核对方法", "Check type"));
            test.Name = "VersionTest" + i;
            test.Width = 163;
            fields.Add(() => new(role.Text, again.IsChecked == true, (RuleTest)test.SelectedIndex,
                test.SelectedIndex == 0 ? "" : literal.Text));
            var head = Spread(Txt(StepName(p, i), 14, Ink, true, true), again);
            panel.Children.Add(Space(10));
            panel.Children.Add(Box(Col(head, Space(8), Labeled(T("分工", "Role"), role), Space(9),
                Spread(Row(test, X(8)), literal, true)), Light, 10, 12, Clear));
        }
        void Preview()
        {
            var updated = fields.Select(f => f()).ToArray();
            var next = RequirementVersion.Fork(parent, brief.Text, updated, prefs.Agents);
            PreviewVersion(parent, next, updated);
        }
        Modal(T("变更需求", "Revise brief") + "   ·   v" + (RequirementVersion.Number(parent) + 1), panel,
            Buttons(Btn(T("取消", "Cancel"), CancelDialog, style: "quiet"),
                Btn(T("预览影响", "Preview impact"), () => Safe(Preview), style: "main")), 665);
    }

    private static UIElement CompareInputs(Session parent, Session next)
    {
        var content = Col();
        void Pair(string title, string oldValue, string newValue)
        {
            string Empty(string s) => s.Length == 0 ? T("未填写", "Empty") : s;
            var left = Labeled("v" + RequirementVersion.Number(parent), PagedText(Empty(oldValue), 13, 175));
            var right = Labeled("v" + RequirementVersion.Number(next), PagedText(Empty(newValue), 13, 175));
            content.Children.Add(Space(9));
            content.Children.Add(Txt(title, 13, Ink, true, true)); content.Children.Add(Space(6));
            content.Children.Add(Columns([left, right], 12));
        }
        if (next.Text != parent.Text) Pair(T("共同任务", "Brief"), parent.Text, next.Text);
        for (int i = 0; i < next.Parts.Count; i++)
            if (next.Parts[i].Role != parent.Parts[i].Role)
                Pair(StepName(next.Parts[i], i), parent.Parts[i].Role, next.Parts[i].Role);
        if (content.Children.Count == 0)
            content.Children.Add(Txt(T("共同任务与分工未改动。", "The brief and roles are unchanged."), 13, Muted, false, true));
        return content;
    }

    private static UIElement ImpactList(Session run, VersionPlan plan, bool preview)
    {
        var list = Col();
        for (int i = 0; i < plan.Steps.Length; i++)
        {
            var p = run.Parts[i];
            var step = plan.Steps[i];
            bool reuse = step.Cause == ChangeCause.Reuse;
            var tag = reuse ? Pill(T("沿用", "Reuse"), "#E5F8F2", Mint) :
                Pill(preview ? T("重跑", "Rerun") : p.Status.Caption());
            var detail = step.Cause.Caption() + "   ·   " + T("原依赖 ", "Prior inputs ") + RequirementVersion.Inputs(step.Used);
            var line = Col(Spread(Txt(StepName(p, i), 14, Ink, true, true), tag), Space(4),
                Txt(detail, 12.5, Muted, false, true));
            if (step.Test != RuleTest.Review)
            {
                var verdict = reuse || !preview && (RequirementVersion.Evidence(run, p) || RequirementVersion.Recovered(run, p)) ? step.Check(p) : null;
                var prefix = verdict == null ? T("待核对", "Pending") : verdict.Value ? T("通过", "Passed") : T("未通过", "Failed");
                line.Children.Add(Space(6));
                line.Children.Add(Txt(prefix + "   ·   " + step.Test.Caption() + "   ·   " + step.Literal,
                    12.5, verdict == false ? Red : Ink, false, true));
            }
            if (reuse)
            {
                line.Children.Add(Space(4));
                line.Children.Add(new Expander
                {
                    Header = T("核对沿用原文", "Inspect reused text"),
                    Content = Col(Txt("SHA-256  " + step.OldAnswer, 12, Muted, false, true), Space(5), PagedText(p.Answer, 13, 155))
                });
            }
            list.Children.Add(Space(9));
            list.Children.Add(Box(line, Light, 10, 12, Clear));
        }
        return list;
    }

    private void PreviewVersion(Session parent, Session run, StepEdit[] edits)
    {
        var plan = RequirementVersion.Read(run) ?? throw new InvalidOperationException(T("无法核对版本。", "Cannot verify version."));
        var rerun = run.Parts.Where(p => p.Status == Step.Queued).ToArray();
        var direct = rerun.Where(p => Conductor.Sources(run, p).Count == 0).ToArray();
        int wait = rerun.Length - direct.Length;
        var title = T($"重跑 {rerun.Length} 步   ·   沿用 {plan.Reused} 步", $"To rerun {rerun.Length}   ·   To reuse {plan.Reused}");
        string action = direct.Length == 0 ? T("保存待转交版本", "Save for review") : T("核对发送", "Review recipients");
        var note = T($"本次可直接调用 {direct.Length} 步，另有 {wait} 步需再次确认转交。沿用的答复会复制到新记录，保留原记录。",
            $"Ready to start {direct.Length}   ·   Awaiting handoff approval {wait}. Reused answers are copied to the new record. The source is preserved.");
        var content = Col(Txt(title, 17, Violet, true, true), Space(7), Txt(note, 13, Ink, false, true), Space(7),
            Txt(run.Storage.Caption() + "   ·   " + (run.Chinese ? "简体中文" : "English") + "   ·   " + run.Folder, 12.5, Muted, false, true),
            Space(8), CompareInputs(parent, run), ImpactList(run, plan, true), Space(11),
            Txt(T("只追踪记录中的文本依赖。未检查工作目录里的文件变化。使用当前连接，转交时可重新选择摘录。",
                "Dependencies reflect recorded text only. File changes are not tracked. Current connections apply. Review excerpts again at each handoff."), 12.5, Muted, false, true));
        void Submit()
        {
            if (direct.Length == 0)
            {
                CloseDialog();
                Start(run);
                return;
            }
            bool busy = queue.Busy;
            ConfirmSend(run, direct, T("确认新版本", "Confirm new version"), busy ? T("确认排队", "Queue session") : T("确认发送", "Send"),
                () => Start(run), note + (busy ? T(" 排队后会依次启动，可在开始前撤回。", " Queued runs start in order. Withdraw before startup.") : ""),
                back: () => PreviewVersion(parent, run, edits));
        }
        Modal(T("影响范围", "Impact") + "   ·   v" + plan.Number, content, Buttons(
            Btn(T("取消", "Cancel"), CancelDialog, style: "quiet"),
            Btn(T("返回编辑", "Back to edit"), () => EditVersion(parent, run.Text, edits), style: "quiet"),
            Btn(action, () => Safe(Submit), style: "main")), 665);
    }

    private void InspectVersion(Session run)
    {
        var plan = RequirementVersion.Read(run) ?? throw new InvalidOperationException(T("无法核对版本。", "Cannot verify version."));
        var audit = RequirementVersion.Audit(run, plan);
        var content = Col(Box(Txt(audit.Summary(), 13.5, audit.Invalid + audit.Failed > 0 ? Red : Violet, true, true), Tint, 10, 14, Clear),
            Space(10), Txt(T("核对沿用原文的 SHA-256、新指令和答复回执，以及各步预设的文字检查。未执行项目代码。",
                "Checks cover reused answer hashes, new prompts, receipts and optional text tests. Project code has not run."), 12.5, Muted, false, true),
            Space(9));
        var buttons = Buttons();
        try
        {
            var parent = RequirementVersion.Parent(store, run, plan);
            content.Children.Add(Txt(T("上一版原件与记录的来源一致。", "The parent matches the recorded source."), 13, Mint, true, true));
            content.Children.Add(CompareInputs(parent, run));
            buttons.Children.Add(Btn(T("打开上一版", "Open parent"), () => Safe(() =>
                Go(View.Run, RequirementVersion.Parent(store, run, plan))), style: "soft", small: true));
            buttons.Children.Add(X(8));
        }
        catch (InvalidOperationException)
        {
            content.Children.Add(Txt(T("上一版缺失或已改变。仅能核对本版保存的副本和摘要。",
                "The parent is missing or changed. Only this version's saved copies and digests are available."), 13, Red, true, true));
        }
        content.Children.Add(ImpactList(run, plan, false));
        content.Children.Add(Space(10));
        content.Children.Add(new Expander { Header = T("依赖与摘要", "Inputs and hashes"),
            Content = PagedText(RequirementVersion.Report(run), 12.5, 220) });
        buttons.Children.Add(Btn(T("关闭", "Close"), CancelDialog, style: "main", small: true));
        Modal(T("核对版本", "Check version") + "   ·   v" + plan.Number, content, buttons, 665);
    }
}
