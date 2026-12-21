using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using static TaskChoir.Ui;
using static TaskChoir.Words;

namespace TaskChoir;

internal sealed partial class Workbench
{
    private Action? refreshAmendment;

    private void AmendAssignments(Session run, string text = "")
    {
        if (selected != run || view != View.Run || !CanAmend(run) || text.Length > 2000)
            throw new InvalidOperationException(T("当前没有可接管的分工。", "No assignments are available for takeover."));
        if (active == run) engine!.TakeOver();
        if (assistant?.Guide.Listening == true) assistant.Guide.SuspendMedia();

        var title = Txt("", 13, Violet, true, true);
        var rows = Col();
        var editor = Input(text, T("本次补充", "New requirement"), 2000, true);
        editor.Name = "AmendmentText";
        editor.Padding = new Thickness(10);
        editor.CaretIndex = editor.Text.Length;
        editor.Height = 90;
        var input = new VoiceInput(editor, DictationFactory, Interrupt);
        var status = Txt("", 12, Muted, false, true);
        status.Name = "AmendStatus";
        var choices = new List<(Part Part, CheckBox Selected)>();
        Part[] Selected() => choices.Where(x => x.Selected.IsChecked == true).Select(x => x.Part).ToArray();
        void Save()
        {
            if (voice != input || input.Listening || active == run || selected != run) return;
            var checkedSteps = Selected();
            EditFeedback(run, () => Director.Amend(store, run, checkedSteps, editor.Text));
            if (!run.SaveFailed)
                Notify(T("已更新未发送步骤，仍需确认转交。", "Unsent steps updated. Review before dispatch."));
        }
        var save = Btn(T("保存补充", "Save note"), () => Safe(Save), style: "main");
        save.Name = "SaveAmendment";
        void Refresh()
        {
            bool waiting = active == run;
            var held = waiting ? [] : Director.HeldAssignments(run);
            if (!choices.Select(x => x.Part).SequenceEqual(held))
            {
                choices.Clear();
                rows.Children.Clear();
                foreach (var item in held)
                {
                    string member = $"{run.Parts.IndexOf(item) + 1}. {item.Name}  ·  {item.Phase.Caption()}";
                    var pick = new CheckBox { Name = "AmendStep" + run.Parts.IndexOf(item),
                        Content = Txt(member, 13, Ink, true, true), IsChecked = held.Length == 1,
                        VerticalContentAlignment = VerticalAlignment.Center };
                    AutomationProperties.SetName(pick, member);
                    pick.Click += (_, _) => Refresh();
                    choices.Add((item, pick));
                    rows.Children.Add(Space(8));
                    rows.Children.Add(Box(Col(pick, Space(5), Txt(item.Role, 12.5, Muted, false, true)), Light, 10, 12, Clear));
                }
            }
            title.Text = waiting ? T("已接管本次自动分工。已发出的请求继续处理，可先写下要求。取消后仍保持接管。",
                "Dispatch is on hold. Sent requests can finish. Write now while waiting. Cancel keeps the hold.") :
                held.Length > 0 ? T("勾选需要补充的步骤。保存后再检查转交内容，已发送的任务保持原样。",
                    "Choose unsent steps. Save, then review the handoff. Issued steps stay unchanged.") :
                T("当前没有可修改的步骤。可以复制文字后返回查看任务。", "No editable steps. Copy your text before returning to the run.");
            var targets = Selected();
            bool sensitive = SensitiveText.Detected(editor.Text);
            int extra = targets.Select(p => Director.WithNote(run, p, editor.Text).Length - 2000).DefaultIfEmpty().Max();
            bool valid = !sensitive && extra <= 0 && editor.Text.Length <= 2000 && !string.IsNullOrWhiteSpace(editor.Text);
            save.IsEnabled = !input.Listening && !waiting && targets.Length > 0 && valid;
            status.Foreground = Paint(sensitive || extra > 0 ? Red : Muted);
            status.Text = sensitive ? T("请移除疑似凭据。", "Remove possible credentials.") :
                extra > 0 ? T($"至少减少 {extra} 个字符。", $"Remove at least {extra} characters.") :
                input.Listening ? T("请先停止听写。", "Stop dictation to save.") :
                waiting ? T("等待当前请求结束…", "Waiting for issued calls…") :
                T($"已选 {targets.Length} 项 · 不会自动发送", $"{targets.Length} selected · No automatic calls");
        }
        editor.TextChanged += (_, _) => Refresh();
        input.Changed += Refresh;
        var panel = Col(title, Space(9), Box(input.Panel, Light, 10, 11, Clear), Space(9),
            Hint(editor, T("例如，金额保留两位小数，列出计算公式。", "For example, show formulas and round to two decimals."), 10, 10),
            Space(8), Txt(T("原分工和补充合计每步最多 2,000 字。后续复核或汇总可能看到分工和答复。其他排队任务不受影响。",
                "2,000 characters per step including the assignment. Later reviews or synthesis may see it. Other queued sessions are unaffected."),
                12, Muted, false, true), rows);
        Modal(T("补充要求", "Add a requirement"), panel, Spread(status, Buttons(
            Btn(T("取消", "Cancel"), CancelDialog, style: "quiet"), save)), 594, focus: editor);
        voice = input;
        refreshAmendment = Refresh;
        Refresh();
    }
}
