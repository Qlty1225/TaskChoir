using System.Windows;
using Forms = System.Windows.Forms;
using static TaskChoir.Words;

namespace TaskChoir;

// Only create a notification icon when there is actually background work.
// No task titles, member names, prompts or paths are sent to shell notifications.
internal sealed class DesktopTray : IDisposable
{
    private readonly Window window;
    private readonly Workbench workbench;
    private readonly SessionQueue queue;
    private Forms.NotifyIcon? tray;
    private Forms.ContextMenuStrip? menu;
    private System.Drawing.Icon? icon;
    private readonly HashSet<string> warned = [];

    internal DesktopTray(Window host, Workbench shell, SessionQueue sessions)
    {
        window = host;
        workbench = shell;
        queue = sessions;
        queue.Changed += OnChanged;
        queue.Pulse += OnPulse;
    }

    // Preparing the menu without making the icon visible is also exercised
    // by the offline package self-check.
    internal void Prepare()
    {
        if (tray == null)
        {
            using var stream = Application.GetResourceStream(new Uri("pack://application:,,,/TaskChoir;component/Assets/TaskChoir.ico")).Stream;
            using var original = new System.Drawing.Icon(stream, 32, 32);
            icon = (System.Drawing.Icon)original.Clone();
            menu = new Forms.ContextMenuStrip();
            menu.Items.Add("", null, (_, _) => Restore());
            menu.Items.Add("", null, (_, _) => { Restore(); workbench.RequestExit(window); });
            tray = new Forms.NotifyIcon { Icon = icon, Text = "TaskChoir", ContextMenuStrip = menu };
            tray.MouseClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) Restore(); };
            tray.BalloonTipClicked += (_, _) => Restore();
        }
        menu!.Items[0].Text = T("打开工作台", "Open TaskChoir");
        menu.Items[1].Text = T("退出", "Exit");
    }
    internal bool HideWindow()
    {
        try
        {
            Prepare();
            tray!.Visible = true;
            window.Hide();
            Tell(T("任务在后台继续。点击托盘图标或再次启动程序可返回。", "Work continues in the background. Open the tray icon or launch TaskChoir again to return."));
            return true;
        }
        catch (Exception)
        {
            // Never leave the only window hidden if shell integration failed.
            if (!window.IsVisible) window.Show();
            ReleaseIcon();
            return false;
        }
    }

    internal void Restore()
    {
        if (!window.IsVisible) window.Show();
        workbench.ReturnFromTray();
        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        window.Activate();
        if (tray != null) tray.Visible = false;
    }

    private void Tell(string text)
    {
        try { tray?.ShowBalloonTip(3500, "TaskChoir", text, Forms.ToolTipIcon.Info); }
        catch (Exception) { /* Optional shell messages cannot interrupt a session. */ }
    }

    private void OnChanged(Session run, RunChange change)
    {
        if (change == RunChange.Started) warned.Clear();
        if (tray?.Visible != true) return;
        if (change == RunChange.SaveFailed)
            Tell(T("无法保存进度，请检查记录目录。", "Unable to save progress. Check the history folder."));
        else if (change == RunChange.Finished && queue.Paused)
            Tell(T("当前任务结束。排队任务已暂停，打开工作台可继续。", "Session finished. Open TaskChoir to resume the paused queue."));
        else if (change == RunChange.Finished && !queue.Busy)
            Tell(T("队列运行结束。打开工作台查看结果或待转交任务。", "Queue finished. Open TaskChoir to check results and pending handoffs."));
    }

    private void OnPulse()
    {
        if (tray?.Visible != true || queue.Active is not { } active || queue.Engine is not { } engine) return;
        bool notify = false;
        foreach (var part in active.Parts)
        {
            if (engine.Waiting(part.Id)?.Attention == true) notify |= warned.Add(part.Id);
            else warned.Remove(part.Id);
        }
        if (notify) Tell(active.Waiting?.Mode == WaitMode.Notify
            ? T("有成员暂时没有进展，仍在后台等待。", "A member has no recent activity. Still waiting.")
            : T("有成员即将达到时限。请打开工作台查看或延长。", "A call is approaching its limit. Open TaskChoir to review or extend it."));
    }

    private void ReleaseIcon()
    {
        tray?.Dispose(); tray = null;
        menu?.Dispose(); menu = null;
        icon?.Dispose(); icon = null;
    }
    public void Dispose()
    {
        queue.Changed -= OnChanged;
        queue.Pulse -= OnPulse;
        ReleaseIcon();
    }
}
