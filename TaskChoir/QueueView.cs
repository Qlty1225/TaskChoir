using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using static TaskChoir.Ui;
using static TaskChoir.Words;

namespace TaskChoir;

internal sealed partial class Workbench
{
    private Action? refreshQueuePosition;
    private Action<Session>? refreshQueueMove;

    private void ShowQueue()
    {
        const int pageSize = 8;
        int page = 0;
        var jobs = Col();
        var rows = Col();
        var visible = new Dictionary<Session, (Border Card, Action<int> Update)>();
        Session? running = null;
        bool paused = false, busy = false;
        int total = -1, start = -1;

        void ChangePage(int target)
        {
            page = target;
            Render();
            jobs.BringIntoView(new Rect(0, 0, 1, 1));
        }

        void Pager(int last)
        {
            Button Link(string title, int target)
            {
                var button = Btn(title, () => ChangePage(target), style: "soft", small: true);
                button.IsEnabled = target >= 0 && target <= last && target != page;
                return button;
            }
            jobs.Children.Add(Space(10));
            jobs.Children.Add(Spread(Txt($"{page + 1} / {last + 1}", 13, Muted, true), Row(
                Link(T("首页", "First"), 0), X(5), Link(T("上一页", "Previous"), page - 1), X(5),
                Link(T("下一页", "Next"), page + 1), X(5), Link(T("末页", "Last"), last))));
        }

        void AddRow(Session run, int position)
        {
            bool waiting = run.InQueue;
            var badge = Pill("", waiting ? Light : Tint, waiting ? Muted : Violet);
            var title = Spread(Txt(SessionLabel(run), 14, Ink, true), badge);
            string target = run.Temporary ? T("临时会话", "Temporary session") : FolderSummary(run) +
                (ShowFolder(run) ? "   ·   " + run.Folder : "");
            var actions = Row();
            Button? up = null, down = null;
            if (waiting)
            {
                up = IconBtn("\uE74A", T("提前一位", "Move earlier"), () => queue.Move(run, -1));
                down = IconBtn("\uE74B", T("推后一位", "Move later"), () => queue.Move(run, 1));
                actions.Children.Add(up); actions.Children.Add(down); actions.Children.Add(X(7));
            }
            actions.Children.Add(Btn(T("查看任务", "View task"), () => Go(View.Run, run), style: "soft", small: true));
            if (waiting)
            {
                actions.Children.Add(X(6));
                actions.Children.Add(Btn(T("撤回排队", "Withdraw"), () => queue.Withdraw(run), style: "danger", small: true));
            }
            string count = run.Parts.Count + T(" 步", run.Parts.Count == 1 ? " step" : " steps");
            var progress = Txt("", 12, Muted, false, true);
            var card = Box(Col(title, Space(7), Txt(target, 12, Muted, false, true), Space(9), Spread(progress, actions)));
            card.Margin = new Thickness(0, 10, 0, 0);
            void Update(int index)
            {
                ((TextBlock)badge.Child).Text = waiting ? T($"排队 {index}", $"Queued {index}") : Step.Running.Caption();
                progress.Text = waiting ? run.Workflow + "  ·  " + count : BriefProgress(run);
                if (up != null) up.IsEnabled = index > 1;
                if (down != null) down.IsEnabled = index < queue.Count;
            }
            Update(position);
            visible.Add(run, (card, Update));
            rows.Children.Add(card);
        }

        void Render()
        {
            int last = Math.Max(0, (queue.Count - 1) / pageSize);
            page = Math.Clamp(page, 0, last);
            int offset = page * pageSize;
            var pending = queue.Pending.Skip(offset).Take(pageSize).ToArray();
            if (busy == queue.Busy && total == queue.Count && running == active && paused == queue.Paused && start == offset &&
                pending.All(visible.ContainsKey))
            {
                // A move changes two adjacent ranks. Keep every other control
                // attached, including the focused button and the scroll host.
                if (running != null) visible[running].Update(0);
                var focus = Keyboard.FocusedElement as UIElement;
                for (int i = 0; i < pending.Length; i++)
                {
                    int slot = i + (running == null ? 0 : 1);
                    var row = visible[pending[i]];
                    if (rows.Children[slot] == row.Card) continue;
                    rows.Children.Remove(row.Card);
                    rows.Children.Insert(slot, row.Card);
                    row.Update(offset + i + 1);
                    if (i + 1 < pending.Length) visible[pending[i + 1]].Update(offset + i + 2);
                }
                if (focus is { IsEnabled: true } && focus != Keyboard.FocusedElement && rows.IsAncestorOf(focus))
                    focus.Focus();
                return;
            }
            busy = queue.Busy; total = queue.Count; start = offset; running = active; paused = queue.Paused;
            jobs.Children.Clear(); rows.Children.Clear(); visible.Clear();
            if (!queue.Busy)
            {
                jobs.Children.Add(Txt(T("队列已清空。", "Queue empty."), 14, Muted));
                return;
            }
            if (total > 0)
            {
                var hint = paused ?
                    active == null ? T("队列已暂停。继续后按下方顺序执行。", "Queue paused. Resume to start in the order below.") :
                        T("后续已暂停。当前任务将继续运行。", "Queued sessions are on hold. The current session continues.") :
                    T("暂停只影响排队中的任务。", "Pausing affects queued sessions only.");
                var change = Btn(paused ? T("继续队列", "Resume queue") : T("暂停后续任务", "Pause queue"), () =>
                {
                    if (queue.Paused) queue.Resume();
                    else queue.Pause();
                }, paused ? "\uE768" : "\uE769", paused ? "main" : "plain", true);
                change.Name = paused ? "ResumeQueue" : "PauseQueue";
                jobs.Children.Add(Box(Spread(Txt(hint, 13, paused ? Violet : Muted, paused, true), Row(X(10), change)),
                    paused ? Tint : Light, 10, 11, Clear));
                jobs.Children.Add(Space(9));
            }
            jobs.Children.Add(Txt(T("可调整尚未开始的任务顺序。各任务保留确认时的工作目录、成员、模型和并发上限。",
                "Reorder waiting tasks. Each keeps its confirmed folder, members, models and concurrency limit."), 13, Muted, false, true));
            if (last > 0) Pager(last);
            if (running != null) AddRow(running, 0);
            for (int i = 0; i < pending.Length; i++) AddRow(pending[i], offset + i + 1);
            jobs.Children.Add(rows);
        }
        Render();
        var close = Btn(T("关闭", "Close"), CancelDialog, style: "main", small: true);
        var footer = Window.GetWindow(this) is { } window ? Buttons(
            Btn(T("停止并退出", "Stop and exit"), () => RequestExit(window), style: "danger", small: true), close) : Buttons(close);
        Modal(T("任务队列", "Session queue"), jobs, footer, 590);
        refreshQueue = Render;
        refreshQueueMove = moved =>
        {
            int previous = page;
            if (visible.ContainsKey(moved))
                page = queue.Pending.TakeWhile(r => r != moved).Count() / pageSize;
            Render();
            if (page != previous && visible.TryGetValue(moved, out var row) && row.Card.IsLoaded) row.Card.BringIntoView();
        };
    }
}
