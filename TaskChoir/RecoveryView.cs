using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using static TaskChoir.Ui;
using static TaskChoir.Words;

namespace TaskChoir;

internal sealed partial class Workbench
{
    private static bool CanRetry(Session run, Part part) =>
        !run.Probe && !run.SaveFailed && !run.Active && !run.InQueue && run.Parts.Contains(part) &&
        part.Status is Step.Cancelled or Step.Failed && Conductor.Sources(run, part).All(s => s.Status == Step.Done);

    private static bool CanResumeAfterRetry(Session run) => run.Revision == null && run.Project == null &&
        run.Coordinator == null && !run.ConfirmHandoffs && !run.Offline;

    private static string StepName(Session run, Part part) =>
        $"{run.Parts.IndexOf(part) + 1}.  {part.Name}   ·   {part.Phase.Caption()}";

    private void ChooseRetryScope(Session run, Part part, List<Part> candidates, Action<bool> review)
    {
        var others = candidates.Where(p => p != part).ToArray();
        var details = Col(Txt(StepName(run, part), 16, Ink, true, true), Space(7),
            Txt(T("重试会再发一次当前请求。已完成的答复会保留。核对上次回执后再决定是否发送。",
                "Retrying sends the current request again. Completed replies stay intact. Check the previous receipt before sending."), 13, Muted, false, true),
            Space(14), Txt(T($"成功后可继续的步骤  ·  {others.Length}", $"Eligible follow-up steps  ·  {others.Length}"), 13, Ink, true), Space(7));
        var list = Col();
        foreach (var p in others)
        {
            if (list.Children.Count > 0) list.Children.Add(Space(7));
            list.Children.Add(Txt(StepName(run, p), 13, Ink, false, true));
        }
        details.Children.Add(Box(list, Light, 10, 12, Clear));
        details.Children.Add(Space(14));
        var follow = new CheckBox
        {
            Name = "ResumeAfterRetry", IsChecked = false, VerticalContentAlignment = VerticalAlignment.Center,
            Content = T("成功后允许自动转交到以上步骤", "Allow automatic handoffs to the steps above on success")
        };
        var budget = Txt("", 13, Violet, true, true);
        void Explain()
        {
            budget.Text = follow.IsChecked == true ?
                T($"最多调用 {candidates.Count} 次。遇到长答复或疑似凭据仍会暂停。",
                    $"Up to {candidates.Count} calls. Long or sensitive replies still pause sharing.") :
                T("本次只调用 1 次。后续步骤将等待你确认转交。", "One call only. Later steps wait for your approval.");
        }
        follow.Click += (_, _) => Explain(); Explain();
        details.Children.Add(follow); details.Children.Add(Space(9)); details.Children.Add(budget);
        var next = Btn(T("核对重试", "Review retry"), () => Safe(() =>
        {
            CloseDialog();
            review(follow.IsChecked == true);
        }), style: "main");
        Modal(T("选择重试范围", "Choose retry scope"), details,
            Buttons(Btn(T("取消", "Cancel"), CancelDialog, style: "quiet"), next), 594, focus: follow);
    }

    private static string RecoveryReason(Session run, Part step)
    {
        if (step.SubmissionUncertain) return T("提交状态待核查。请先检查客户端和上游记录，避免重复发送。",
            "Submission uncertain. Check client and provider history before resending.");
        if (step.QueuedAtExit && step.Calls.Count == 0) return T("上次退出时仍在排队，没有发送。", "This was queued at exit and was never sent.");
        if (run.Probe && step.Latest?.ChallengeMatched == false)
            return T("返回的校验码不一致。请先检查原答复和所选模型。", "The reply did not match the test code. Inspect the reply and model.");
        var blocked = Conductor.Sources(run, step).Where(p => p.Status != Step.Done).Select(p => run.Parts.IndexOf(p) + 1).ToArray();
        if (blocked.Length > 0)
            return T($"先处理步骤 {string.Join(", ", blocked)}。此步骤尚未具备全部输入。",
                $"Resolve steps {string.Join(", ", blocked)} first. This step still needs inputs.");
        if (step.Latest is { Issue: not null } facts) return IssueDescription(facts);
        if (step.Status == Step.Skipped)
            return T("此步骤被跳过，可从已完成的答复继续编辑。", "This step was skipped. You can continue with completed replies.");
        if (step.Calls.Count == 0 && run.SaveFailed)
            return T("任务记录保存失败。请先检查记录目录。", "History could not be saved. Check its folder first.");
        return T("没有完整答复。请查看步骤详情，核对上次是否已发出。", "No complete reply. Check the step details and whether the previous request was sent.");
    }

    private static bool NeedsRecovery(Session run, Part p) =>
        p.Status is Step.Failed or Step.Cancelled or Step.Skipped || run.Probe && p.Latest?.ChallengeMatched == false;

    private void ShowRecovery(Session run)
    {
        if (run.Active || run.InQueue || UserFeedback.BallotFor(run)?.State == Preference.Pending) return;
        var items = run.Parts.Where(p => NeedsRecovery(run, p)).ToArray();
        string progress = run.Probe ? T($"匹配 {run.Matched}/{run.Parts.Count}", $"Matched {run.Matched}/{run.Parts.Count}") : BriefProgress(run);
        var panel = Col(Spread(Txt(progress, 14, Ink, true, true),
            Pill(T("不会自动重发", "No automatic retries"), "#DEF6EE", Mint)),
            Space(8), Txt(T("已发送的请求可能仍在远端执行或计费。先核对原回执和已有答复。每次重试都需要重新确认。",
                "Submitted requests may still run or incur charges. Check prior receipts and replies. Each retry needs your confirmation."), 13, Muted, false, true));
        if (queue.Busy)
        {
            panel.Children.Add(Space(10));
            panel.Children.Add(Txt(T("其他任务正在运行，结束后可重试。", "Another session is active. Retry after it finishes."), 13, Violet, true));
        }
        foreach (var step in items)
        {
            var call = step.Latest;
            var name = Txt(StepName(run, step), 14, Ink, true, true);
            var status = call == null ? StatusBadge(new SessionStatus(step.Status)) : CallBadge(call);
            var card = Col(Spread(name, Row(X(9), status)), Space(7), Txt(RecoveryReason(run, step), 13, Ink, false, true));
            if (call != null)
            {
                string sent = call.Submitted != null ? T("有提交记录", "Submission recorded") :
                    T("未记录提交时间", "Submission time unavailable");
                card.Children.Add(Space(6));
                card.Children.Add(Txt(T($"第 {call.Attempt} 次尝试", $"Attempt {call.Attempt}") + "   ·   " + sent +
                    (step.Unfinished?.CallId == call.Id ? T("   ·   保留了片段", "   ·   Partial reply saved") : ""), 12, Muted, false, true));
            }
            var actions = new WrapPanel();
            void Add(string label, string key, Action action, bool primary = false)
            {
                var button = Btn(label, () => Safe(action), style: primary ? "soft" : "plain", small: true);
                AutomationProperties.SetAutomationId(button, key + "." + step.Id);
                AutomationProperties.SetHelpText(button, name.Text);
                button.Margin = new Thickness(0, 8, 8, 0);
                actions.Children.Add(button);
            }
            Add(T("定位步骤", "Go to step"), "Locate", () => GoToStep(run, step));
            if (call != null) Add(T("核对回执", "Check receipt"), "Receipt", () => ShowCall(new(run, step, step.Calls[^1])));
            if (step.Unfinished is { } partial && partial.CallId == call?.Id)
                Add(T("查看片段", "Partial reply"), "Partial", () => ShowFragment(step, partial));
            if (byId.TryGetValue(step.AgentId, out var agent) && !agent.Local)
            {
                Add(T("检查连接", "Connection"), "Inspect", () =>
                {
                    connectionFilter.Reset(); connectionFilter.Query = agent.Label; Go(View.Agents);
                });
                if (!queue.Busy && run.Probe && agent.Ready)
                    Add(T("单独验证", "Test this agent"), "ProbeAgain", () => CheckConnection(run.ModelFor(agent), run.Storage), true);
                else if (!queue.Busy && CanRetry(run, step))
                    Add(T("检查重试", "Review retry"), "Recover", () => Retry(run, step), true);
            }
            else if (!run.Offline)
                Add(T("检查成员", "Check agents"), "Inspect", () => Go(View.Agents));
            card.Children.Add(actions);
            panel.Children.Add(Space(12)); panel.Children.Add(Box(card));
        }
        var close = Btn(T("返回详情", "Back to session"), CancelDialog, style: "plain");
        Modal(T("处理未完成步骤", "Resolve incomplete steps"), panel,
            !run.Probe && AnswerReader.Open(run) != null
                ? Buttons(close, Btn(T("阅读已有答复", "Read completed replies"), () => OpenReader(run), style: "main"))
                : Buttons(close), 682, focus: close);
    }
}
