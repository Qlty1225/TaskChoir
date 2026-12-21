using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using static TaskChoir.Ui;
using static TaskChoir.Words;

namespace TaskChoir;

// The topmost window gets counts and a phase. No session content, paths,
// member names, response fragments or credentials enter its chat prompt.
internal sealed record DeskTeamState(string RunId, string Phase, string Detail, bool Running, bool Amend);

internal sealed partial class DeskPanel
{
    private readonly Border teamStrip = new() { Visibility = Visibility.Collapsed };
    private DeskTeamState? progress;
    internal event Action<DeskTeamState, bool, string>? VisitTeam;

    internal void DisplayTeam(DeskTeamState? update)
    {
        if (closed || update == progress) return;
        progress = update;
        teamStrip.Child = null;
        teamStrip.Visibility = update == null ? Visibility.Collapsed : Visibility.Visible;
        if (update == null) return;

        void Visit(bool amend)
        {
            if (closed || progress != update || screen.Picking) return;
            if (voice.Listening || chat != null || talk.Busy || Speaking || Navigating)
            {
                Note(T("请先结束助手对话或按 Esc，再查看协作。", "Finish the assistant turn or press Esc first."), true);
                return;
            }
            string extra = amend ? question.Text.Trim() : "";
            if (extra.Length > 2000 || SensitiveText.Detected(extra))
            {
                Note(T("请先缩短至 2,000 字以内并移除疑似凭据。", "Keep the note under 2,000 characters and remove possible credentials."), true);
                return;
            }
            VisitTeam?.Invoke(update, amend, extra);
        }

        var title = Txt(update.Phase, 13, Ink, true);
        var detail = Txt(update.Detail, 12, Muted);
        AutomationProperties.SetLiveSetting(title, AutomationLiveSetting.Polite);
        title.Name = "DeskTeamPhase"; detail.Name = "DeskTeamDetail";
        detail.ToolTip = update.Detail;
        var open = Btn(T("进度", "View"), () => Visit(false), style: "link", small: true);
        open.Name = "DeskTeamVisit";
        var actions = Row(open);
        if (update.Amend)
        {
            var amend = Btn(update.Running ? T("接管并补充", "Take over") : T("补充要求", "Add note"),
                () => Visit(true), style: "soft", small: true);
            amend.Name = "DeskTeamAmend";
            amend.ToolTip = T("只把输入框里的文字带到未发送步骤。保存后仍需确认转交。",
                "Bring only the typed text to unsent steps. Saving still requires review before dispatch.");
            actions.Children.Add(amend);
        }
        teamStrip.Child = Box(Spread(Col(title, Space(2), detail), actions), White, 10, 9, Clear);
        teamStrip.Margin = new Thickness(14, 9, 14, 0);
    }

    internal void TeamWarning() => Note(T("请先处理协作台上已打开的对话框。",
        "Finish the open workspace dialog first."), true);
}

internal sealed partial class Workbench
{
    private Session? DeskSession() => active ?? (view == View.Run ? selected : queue.Pending.FirstOrDefault());

    private void RefreshDeskTeam()
    {
        if (assistant is not { } window) return;
        if (DeskSession() is not { } run)
        {
            window.Guide.DisplayTeam(null);
            return;
        }
        bool running = active == run;
        bool paused = running && engine?.PauseRequested == true;
        var current = run.Parts.FirstOrDefault(p => p.Status == Step.Running || p.Checking);
        string phase = run.InQueue && queue.Paused ? T("队列暂停", "Queue held") :
            running && paused ? T("已接管", "Taking over") :
            running && current != null ? current.Phase.Caption() : run.Status;
        string detail = T($"完成 {run.Count} 步", $"{run.Count} done");
        int held = run.Parts.Count(p => p.Status == Step.Waiting);
        int busy = run.Parts.Count(p => p.Status == Step.Running || p.Checking);
        if (busy > 0) detail += T($" · {busy} 步执行中", $" · {busy} running");
        if (held > 0) detail += T($" · {held} 步待转交", $" · {held} held");
        if (queue.Count > 0) detail += queue.Paused ? T($" · 已暂停 {queue.Count} 项", $" · {queue.Count} paused")
            : T($" · {queue.Count} 项排队", $" · {queue.Count} queued");
        window.Guide.DisplayTeam(new(run.Id, T("团队 · ", "Team · ") + phase, detail, running, CanAmend(run)));
    }

    private bool CanAmend(Session run) => run.Coordinator != null && !run.SaveFailed && !run.InQueue &&
        (active == run ? engine is { Busy: true } && run.Parts.All(p => p.Phase != Phase.Synthesis || p.Status == Step.Waiting)
            : Director.HeldAssignments(run).Length > 0);
}
