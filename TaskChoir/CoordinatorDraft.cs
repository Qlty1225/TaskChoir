using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using static TaskChoir.Ui;
using static TaskChoir.Words;

namespace TaskChoir;

internal sealed partial class Workbench
{
    // Draft choice is separate from the frozen execution graph. A saved team
    // or explicit manual workflow must never start a paid planning step.
    private bool ManagedDraft => !sample && (draft.Coordinate ?? draft.Seats.Count >= 2);

    private int ControllerIndex()
    {
        if (draft.NeedsController) return -1;
        int picked = draft.Seats.FindIndex(s => s.AgentId == draft.Controller);
        if (picked < 0) picked = draft.Seats.FindIndex(s => s.AgentId == draft.Lead);
        return Math.Max(0, picked);
    }

    private UIElement AssignmentModes()
    {
        Button Option(bool guided, string title, string note, string symbol)
        {
            bool selected = ManagedDraft == guided;
            var name = Row(Symbol(symbol, 15, selected ? Violet : Muted), X(7), Txt(title, 14, selected ? Violet : Ink, true));
            var button = Click(Col(Spread(name, selected ? Symbol("\uE73E", 13, Violet) : X(13)),
                Space(4), Txt(note, 12, Muted, false, true)), () =>
                {
                    draft.Coordinate = guided;
                    draft.ShareRoles = false;
                    Draw(true);
                }, selected ? "#F1EFFF" : White, selected ? "#9889F6" : BorderColor, 13, 11);
            AutomationProperties.SetName(button, title);
            AutomationProperties.SetAutomationId(button, guided ? "CoordinatorMode" : "ManualMode");
            AutomationProperties.SetHelpText(button, note);
            button.VerticalContentAlignment = VerticalAlignment.Top;
            return button;
        }
        return Columns([
            Option(true, T("主控协作", "Coordinator"), T("主控拆解任务、选人、复核与汇总", "Plan, assign, review and synthesize"), "\uE716"),
            Option(false, T("手动分工", "Manual roles"), T("自己安排并行、复核或接力", "Parallel, peer review or relay"), "\uE8AB")
        ], 10);
    }

    private UIElement CoordinatorDraft()
    {
        var panel = Col();
        if (draft.Seats.Count < 2)
        {
            panel.Children.Add(Txt(T("请在右侧至少选两位成员。一位担任主控，其余为执行候选。",
                "Select at least two agents on the right. One will coordinate the others."), 13, Muted, false, true));
            return Box(panel);
        }
        string[] names = draft.Seats.Select(s => byId[s.AgentId].Label).ToArray();
        int lead = ControllerIndex();
        var choice = Pick(names, lead, index =>
        {
            draft.Controller = draft.Seats[index].AgentId;
            draft.NeedsController = false;
            Draw(true);
        }, T("选择主控", "Select coordinator"));
        AutomationProperties.SetAutomationId(choice, "DraftCoordinator");
        var title = Row(Symbol("\uE716", 16, Violet), X(8), Txt(T("主控成员", "Coordinator"), 14, Ink, true));
        var save = Btn(T("保存团队", "Save team"), SaveTeam, "\uE74E", "link", true);
        panel.Children.Add(Spread(Spread(Row(title, X(8)), choice, true), Row(X(6), save)));
        if (draft.NeedsController)
        {
            panel.Children.Add(Space(9));
            panel.Children.Add(Txt(T("原主控不可用，请在上方选择一位成员。", "Original coordinator unavailable. Choose another above."), 13, Red, true, true));
        }
        panel.Children.Add(Space(12));
        var others = string.Join("  ·  ", names.Where((_, i) => i != lead));
        panel.Children.Add(Txt(T("执行候选   ", "Candidates   ") + others, 13, Ink, true, true));
        panel.Children.Add(Space(7));
        panel.Children.Add(Txt(names.Length == 2
            ? T("当前有一位执行者。主控先制定计划，再复核和汇总。想让多人分头执行，可再勾选成员。",
                "One worker is available. The coordinator plans, reviews and synthesizes. Select more agents for separate assignments.")
            : T("主控根据目标选择执行者，决定谁负责哪部分、哪些可同时进行。",
                "The coordinator assigns the parts of your goal and decides what can run in parallel."),
            13, Muted, false, true));
        var dispatch = new CheckBox
        {
            Name = "DispatchAfterPlan", IsChecked = !HoldDelegation,
            Content = T("分工后自动执行、复核与汇总", "Run assignments, review and synthesize automatically"),
            Foreground = Paint(Ink), VerticalContentAlignment = VerticalAlignment.Center,
            ToolTip = T("开始时确认本次范围。取消勾选后，每批转交前都会暂停。",
                "Approve the scope at the start. Clear this to review each handoff.")
        };
        AutomationProperties.SetAutomationId(dispatch, dispatch.Name);
        dispatch.Click += (_, _) =>
        {
            draft.ConfirmHandoffs = dispatch.IsChecked != true;
            Draw(true);
        };
        panel.Children.Add(Space(12)); panel.Children.Add(dispatch);
        var hints = draft.Seats.Where(s => !string.IsNullOrWhiteSpace(s.Instruction)).ToList();
        if (hints.Count > 0)
        {
            var opt = new CheckBox
            {
                Content = T("让主控参考已有分工偏好", "Share existing role preferences"),
                IsChecked = draft.ShareRoles, VerticalContentAlignment = VerticalAlignment.Center, Foreground = Paint(Ink)
            };
            AutomationProperties.SetAutomationId(opt, "CoordinatorShareRoles");
            var roles = Col();
            foreach (var seat in hints)
            {
                roles.Children.Add(Space(6));
                roles.Children.Add(Txt(byId[seat.AgentId].Label + "  ·  " + seat.Instruction, 12, Muted, false, true));
            }
            roles.Visibility = draft.ShareRoles ? Visibility.Visible : Visibility.Collapsed;
            opt.Click += (_, _) =>
            {
                draft.ShareRoles = opt.IsChecked == true;
                roles.Visibility = draft.ShareRoles ? Visibility.Visible : Visibility.Collapsed;
            };
            panel.Children.Add(Space(12)); panel.Children.Add(opt); panel.Children.Add(roles);
        }
        return Box(panel, White, 14, 16);
    }
}
