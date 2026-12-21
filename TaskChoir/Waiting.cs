using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using static TaskChoir.Ui;
using static TaskChoir.Words;

namespace TaskChoir;

internal sealed partial class Workbench
{
    private readonly Dictionary<Part, Action<WaitState>> waitCards = [];
    private readonly HashSet<string> alerted = [];
    private Action? refreshFragment;

    private static UIElement WaitPicker(WaitPolicy initial, string prefix, Action<WaitPolicy> apply)
    {
        var policy = initial;
        int minutes = (int)initial.Interval.TotalMinutes;
        int[] values = Enumerable.Range(1, 60).Concat([90, 120, 180, 240, 360, 480, 720, 1440, minutes])
            .Distinct().Order().ToArray();
        var help = Txt("", 12.5, Muted, false, true);
        void Describe()
        {
            help.Text = policy.Mode switch
            {
                WaitMode.Idle => T($"连续 {minutes} 分钟未收到进展时停止。收到活动信号会重新计时。",
                    $"Stop after {minutes} min without progress. Activity restarts the idle timer."),
                WaitMode.Fixed => T($"每项开始后 {minutes} 分钟停止，即使仍在输出。排队时间不计入。",
                    $"Stop {minutes} min after each call starts, even during output. Queue time is excluded."),
                _ => T($"连续 {minutes} 分钟没有进展时提醒。继续等待原请求，不会自动停止或重发。",
                    $"Remind after {minutes} min without progress. Keep waiting without stopping or resending.")
            };
            help.Foreground = Paint(policy.Mode == WaitMode.Notify ? Mint : "#905018");
        }
        var mode = Pick(Enum.GetValues<WaitMode>().Select(x => x.Caption()), (int)policy.Mode, index =>
        {
            policy = policy with { Mode = (WaitMode)index };
            Describe(); apply(policy);
        }, T("等待方式", "Wait mode"));
        var interval = Pick(values.Select(n => n + T(" 分钟", " min")), Array.IndexOf(values, minutes), index =>
        {
            minutes = values[index];
            policy = policy with { Interval = TimeSpan.FromMinutes(minutes) };
            Describe(); apply(policy);
        }, T("提醒或停止间隔", "Reminder or stop interval"));
        mode.Name = prefix + "WaitMode"; interval.Name = prefix + "WaitMinutes";
        AutomationProperties.SetAutomationId(mode, mode.Name);
        AutomationProperties.SetAutomationId(interval, interval.Name);
        mode.Width = Zh ? 171 : 221; interval.Width = 113;
        Describe();
        var label = prefix == "Default" ? T("单次调用时限", "Time limit per call") : T("本次等待方式", "This run");
        return Col(Spread(Txt(label, 13.5, Ink, true, true), Row(X(8), mode, X(9), interval)), Space(7), help);
    }

    private void RefreshWaiting()
    {
        if (active == null || engine == null) return;
        int count = 0;
        string name = "";
        bool reminder = false;
        foreach (var p in active.Parts.Where(p => p.Status == Step.Running))
        {
            if (engine.Waiting(p.Id) is not { } status) continue;
            if (waitCards.TryGetValue(p, out var draw)) draw(status);
            if (!status.Attention) { alerted.Remove(p.Id); continue; }
            if (!alerted.Add(p.Id)) continue;
            count++;
            name = UserFeedback.BallotFor(active)?.State == Preference.Pending ? T("盲选成员", "Blind review") : p.Name;
            reminder = status.Report.Mode == WaitMode.Notify;
        }
        if (count > 0)
        {
            var members = count == 1 ? Short(name, 24) : T($"{count} 位成员", $"{count} agents");
            Notify(members + "  ·  " + (reminder
                ? T("暂时没有新进展，已继续等待。", "No recent progress. Still waiting.")
                : T("即将达到时限，可在任务详情中延长。", "Time limit approaching. Extend it in the session.")));
        }
        refreshFragment?.Invoke();
    }

    private UIElement WaitCard(Part part, bool masked = false)
    {
        var info = Txt("", 12.5, Ink, true, true);
        var last = Txt("", 12, Muted, false, true);
        var extra = Txt("", 12, Violet, false, true);
        var details = Box(Col(info, Space(4), last, extra), Light, 10, 11, Clear);
        void Adjust(bool unlimited)
        {
            if (!queue.Adjust(part.Id, unlimited))
            {
                Notify(T("此项已结束或无需再延长。", "This step finished or no longer has a limit."));
                return;
            }
            alerted.Remove(part.Id);
            RefreshWaiting();
            Notify(unlimited ? T("此项将持续等待，仍可手动停止。", "This call will keep waiting. You can still stop it.") :
                T("已延长 15 分钟，原请求继续执行。", "Added 15 minutes to the same request."));
        }
        var extend = Btn(T("延长 15 分钟", "Add 15 min"), () => Adjust(false), "\uE710", "soft", true);
        var open = Btn(T("本项不限时", "No time limit"), () => Adjust(true), style: "plain", small: true);
        var partial = Btn(T("查看片段", "View partial"), () =>
        {
            if (part.Latest != null && engine?.Preview(part) is { } text) ShowFragment(part, text, true);
        }, "\uE8A7", "link", true);
        var buttons = new WrapPanel();
        foreach (var b in new[] { extend, open, partial }) { b.Margin = new Thickness(0, 7, 6, 0); buttons.Children.Add(b); }
        void Display(WaitState value)
        {
            var r = value.Report;
            string time = WaitLabels.Clock(value.Remaining);
            info.Text = r.Unlimited ? T("持续等待 · 可手动停止", "No limit · Stop manually") :
                r.Mode == WaitMode.Notify ? value.Attention
                    ? T("暂无新进展，仍在等待", "No recent activity · Still waiting")
                    : T("仅提醒 · 不自动停止", "Reminder only · No automatic stop") :
                (r.Mode == WaitMode.Fixed ? T("固定总时限", "Fixed limit") : T("无进展时停止", "Idle limit")) +
                    T($" · 剩余 {time}", $" · {time} left");
            info.Foreground = Paint(value.Attention ? "#905018" : r.Mode == WaitMode.Notify || r.Unlimited ? Mint : Ink);
            details.Background = Paint(value.Attention ? "#FFF1E3" : Light);
            last.Text = r.LastSignal.Caption() + T("   ·   距今 ", "   ·   ") +
                WaitLabels.Clock(value.Silent) + T("", " ago");
            extra.Text = value.TextLength > 0 ? T($"已收到 {value.TextLength:N0} 字符 · 尚未结束", $"{value.TextLength:N0} chars received · In progress") :
                value.Attention && r.Mode != WaitMode.Notify && active?.Project == null ? T("继续等待可延长时限或取消本项时限。", "Extend or remove the limit to keep waiting.") : "";
            extra.Visibility = extra.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            partial.Visibility = !masked && value.TextLength > 0 ? Visibility.Visible : Visibility.Collapsed;
            extend.Visibility = open.Visibility = r.Unlimited || active?.Project != null ? Visibility.Collapsed : Visibility.Visible;
            extend.ToolTip = r.Mode == WaitMode.Notify ? T("推迟下一次无进展提醒", "Postpone the next idle reminder") :
                T("只延长本次请求，不会重新发送", "Extend this request without resending");
            open.ToolTip = T("本项不再自动停止或提醒，不影响其他成员。", "Disable reminders and automatic stops for this step only.");
            if (timers.TryGetValue(part, out var duration)) duration.Text = WaitLabels.Clock(value.Elapsed);
        }
        waitCards[part] = Display;
        if (engine?.Waiting(part.Id) is { } state) Display(state);
        return Col(details, buttons, Space(8));
    }

    private static bool Recoverable(CallFacts f) => f.Adapter == Adapter.Codex && f.KeepNative &&
        f.End is CallEnd.Failed or CallEnd.Interrupted or CallEnd.Cancelled &&
        f.PromptDigest != null && Guid.TryParseExact(f.SessionId, "D", out _);

    private async void CheckNativeAnswer(Session run, Part part, CallFacts call)
    {
        if (queue.Busy || !NativeRecovery.Eligible(run, part)) return;
        try
        {
            var answer = await Task.Run(() => CodexRecord.ReadCompletion(call));
            if (queue.Busy || quitting || selected != run || view != View.Run || layer.Child != null) return;
            if (answer == null || !NativeRecovery.Matches(run, part, answer))
            {
                Notify(T("未核对到匹配的完成事件。没有发起新请求，片段仍按未完成处理。",
                    "No matching completion found. Nothing was sent. Partial output remains incomplete."));
                return;
            }
            var notice = Txt(T("线程、轮次和原指令已核对。以下文本来自本地 Codex 完成事件，文件可能被改动，请核实全文。采纳后原回执保留，后续转交仍需确认。",
                "Thread, turn and prompt checked. Local Codex files can be edited. Review the completed text before accepting. The original receipt stays intact and handoffs require approval."),
                13, Muted, false, true);
            var text = PagedText(answer.Text, 14, Math.Clamp(ActualHeight - 355, 130, 430), "RecoveredAnswer");
            var accept = Btn(T("采纳此答复", "Accept reply"), () => Safe(() =>
            {
                if (queue.Busy || selected != run) return;
                NativeRecovery.Accept(run, part, answer);
                queue.Save(run);
                records.Refresh(run);
                CloseDialog();
                Draw(true);
            }), style: "main");
            Modal(T("核对原生最终答复", "Check for final reply"), Col(notice, Space(10), text),
                Buttons(Btn(T("取消", "Cancel"), CancelDialog, style: "quiet"), accept), 650);
        }
        catch (Exception) { Notify(T("原生记录无法核对，未发送请求。", "Native history could not be verified. No request sent.")); }
    }

    private async void ReadNativeFragment(Part p, CallFacts f, Action? back = null)
    {
        if (!Recoverable(f)) return;
        var current = selected;
        var dialog = layer.Child;
        var previousView = view;
        try
        {
            var found = await Task.Run(() => CodexRecord.ReadFragment(f));
            if (current != selected || dialog != layer.Child || previousView != view || quitting) return;
            if (found != null) ShowFragment(p, found, back: back);
            else Notify(T("没找到与原指令匹配的可见片段。未重新调用客户端。", "No visible text matched the original prompt. No new call was made."));
        }
        catch (Exception) { Notify(T("无法读取此线程，原记录保持不变。", "Could not read this thread. The record is unchanged.")); }
    }

    private void ShowFragment(Part part, IncompleteReply text, bool live = false, Action? back = null)
    {
        var fields = Readable(text.Text, 13.5, Math.Clamp(ActualHeight - 330, 150, 475));
        fields.Name = "IncompleteText";
        string how = T("这是客户端已返回的可见片段，尚非完整答复。不会用于自动转交、复核或汇总。",
            "Partial client text. Excluded from handoffs, review and synthesis.");
        var note = Txt("", 12.5, "#905018", false, true);
        void Update(IncompleteReply value, bool following)
        {
            note.Text = (following ? T("实时更新。", "Live updates. ") : "") + how +
                (value.Truncated ? T("仅保留末尾最多 60,000 字符。", "Only the last 60,000 characters are kept.") : "");
            if (fields.Text == value.Text) return;
            bool atEnd = fields.VerticalOffset >= fields.ExtentHeight - fields.ViewportHeight - 2;
            fields.Text = value.Text;
            if (atEnd) fields.ScrollToEnd();
        }
        Update(text, live);
        if (live)
            refreshFragment = () =>
            {
                if (part.Status == Step.Running && engine?.Preview(part) is { } current && current.CallId == text.CallId)
                    Update(current, true);
                else
                {
                    refreshFragment = null;
                    if (part.Status == Step.Done) note.Text = T("本次调用已完成。关闭此预览可查看最终答复。", "Call completed. Close this preview for the final answer.");
                    else Update(part.Unfinished?.CallId == text.CallId ? part.Unfinished : text, false);
                }
            };
        Modal(part.Name + "  ·  " + T("未完成片段", "Partial output"), Col(note, Space(12), fields),
            Buttons(Btn(T("复制片段", "Copy partial"), () => Copy(fields.Text), "\uE8C8", "soft", true),
                Btn(T("关闭", "Close"), CancelDialog, style: "main", small: true)), 660, back);
    }
}
