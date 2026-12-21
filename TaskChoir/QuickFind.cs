using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using static TaskChoir.Ui;
using static TaskChoir.Words;

namespace TaskChoir;

internal sealed partial class Workbench
{
    private sealed record Destination(string Label, string Key, string Icon, string Tags, Action Open);

    private void QuickFind()
    {
        var actions = new List<Destination>();
        void Add(string name, string key, string icon, string tags, Action open) => actions.Add(new(name, key, icon, tags, open));
        if (active is { } running)
        {
            Add(T("返回运行中的任务", "Current session"), "", "\uE916", "进度 running", () => Go(View.Run, running));
            Add(T("打断并接管", "Interrupt"), "Ctrl+.", "\uE71A", "停止 暂停 stop hold", Interrupt);
        }
        if (queue.Busy) Add(T("任务队列", "Queue"), "", "\uE8FD", "排队 暂停 继续 queue resume", ShowQueue);
        Add(T("继续编辑任务", "Continue editing"), "", "\uE70F", "协作台 workspace", () => { Go(View.Compose); composer?.Focus(); });
        Add(T("语音输入", "Voice input"), "Ctrl+M", "\uE720", "麦克风 听写 口述 microphone dictate", () => { Go(View.Compose); Dictate(); });
        Add(T("桌面助手", "Desktop assistant"), "Ctrl+J", "\uE7F4", "屏幕 框选 听写 语音 置顶 screen voice floating", OpenDesk);
        Add(T("草稿箱", "Drafts"), "", "\uE8D5", "草稿箱 恢复 draft", ShowDrafts);
        if (!sample)
            Add(T("检查任务", "Check task"), "", "\uE73E", "本机检查 预检 指令 预览 prompt preview check", () =>
            {
                Go(View.Compose);
                ReviewDraft();
            });
        if (!sample && draft.Storage != HistoryMode.Temporary)
            Add(T("保存当前草稿", "Save current draft"), "Ctrl+S", "\uE74E", "保存 save", () => SaveDraft(draft));
        if (!sample && draft.Seats.Count > 0)
            Add(T("本次模型与推理", "Task models and effort"), "", "\uE713", "设置 强度 档位 model reasoning effort", () =>
            {
                Go(View.Compose);
                TuneTeam();
            });
        Add(T("新建任务", "New task"), "Ctrl+N", "\uE710", "新建任务 new", NewTask);
        Add(T("成员与连接", "Connections"), "", "\uE716", "agent 添加模型 推理 api acp cli model effort", () => Go(View.Agents));
        Add(T("团队预设", "Teams"), "", "\uE8F1", "分工 团队 模板 team roles templates", () => Go(View.Teams));
        Add(T("任务记录", "History"), "Ctrl+H", "\uE81C", "历史记录 history", () => Go(View.History));
        Add(T("收藏的任务", "Favorite sessions"), "", "\uE735", "收藏 星标 favorites starred", () =>
        { ResetHistoryFilters(favorites: true); Go(View.History); });
        Add(T("待处理任务", "Sessions needing action"), "", "\uE823", "待处理 继续 待审批 pending resume", () =>
        { ResetHistoryFilters(state: HistoryFilter.Action); Go(View.History); });
        Add(T("调用记录", "Call log"), "Ctrl+L", "\uE9D9", "调用记录 log", () => OpenActivity());
        Add(T("偏好设置", "Settings"), "Ctrl+,", "\uE713", "偏好设置 语言 等待 settings language", () => Go(View.Settings));
        Add(T("快捷键", "Shortcuts"), "F1", "\uE765", "帮助 键盘 help keys", ShowShortcuts);
        Add(T("更改默认工作目录", "Default working folder"), "", "\uE8B7", "目录 路径 workspace folder", () => { Go(View.Settings); EditWorkingFolder(true); });
        Add(T("更改记录目录", "Change history folder"), "", "\uE8B7", "记录 路径 保存 存储 folder storage", () => { Go(View.Settings); EditHistoryFolder(false); });
        Add(T("打开本地示例", "Open offline demo"), "", "\uE768", "试用 离线 demo", () => { Go(View.Compose); SampleMode(true); });
        foreach (var team in prefs.Teams.Where(t => t.WellFormed()))
            Add(T("载入团队 · ", "Load team · ") + team.Name, "", "\uE8F1", "团队预设 team", () => UseTeam(team, team));

        // Only already visible history metadata. Never display temporary or unsaved text in the launcher.
        if (!prefs.HideRecentTitles)
            foreach (var r in records.Page(0, 15).Where(r => r.Storage != HistoryMode.Temporary))
                Add(marks.Title(r.Id, r.Title), HistoryTime(r.Created), marks.For(r.Id).Starred ? "\uE735" : "\uE8F2",
                    "最近协作 recent " + r.Title, () => Go(View.Run, records.Open(r.Id)));

        var query = Input("", T("查找操作或最近任务", "Find actions or recent tasks"), 200);
        query.Name = "QuickQuery"; query.FontSize = 15; query.Height = 43;
        var list = Col();
        var scroller = Scroll(list);
        var help = Txt(T("↑ ↓ 选择     Enter 打开     Esc 关闭", "↑ ↓ Select     Enter Open     Esc Close"), 12, Muted);
        var count = Txt("", 12, Violet, true);
        List<Destination> matches = [];
        int at = 0;
        void Open(Destination item) => Safe(() => { CloseDialog(); item.Open(); });
        void Mark(int index)
        {
            at = index;
            for (int i = 0; i < list.Children.Count; i++)
            {
                ((Button)list.Children[i]).Background = Paint(i == at ? Tint : White);
                ((Button)list.Children[i]).BorderBrush = Paint(i == at ? "#DBD6FC" : Clear);
            }
            ((Button)list.Children[at]).BringIntoView();
        }
        void Filter()
        {
            var q = query.Text.Trim();
            matches = actions.Where(d => (d.Label + " " + d.Tags + " " + d.Key).Contains(q, StringComparison.CurrentCultureIgnoreCase)).ToList();
            if (q.Length > 0)
                matches.Add(new(T("搜索全部任务记录", "Search all history"), "→", "\uE721", "", () =>
                {
                    ResetHistoryFilters(q); Go(View.History);
                }));
            at = 0; list.Children.Clear();
            foreach (var entry in matches)
            {
                var meta = Txt(entry.Key, 12, Muted);
                var caption = Spread(Row(Symbol(entry.Icon, 15, Violet), X(12)), Txt(entry.Label, 14, Ink, true), true);
                var button = Click(Spread(caption, meta), () => Open(entry), White, Clear, 12, 9);
                AutomationProperties.SetName(button, entry.Label);
                button.ToolTip = entry.Label;
                list.Children.Add(button);
            }
            Mark(0);
            scroller.ScrollToTop();
            count.Text = T($"{matches.Count} 项", $"{matches.Count} results");
        }
        query.TextChanged += (_, _) => Filter();
        query.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { e.Handled = true; Open(matches[at]); }
            else if (e.Key is Key.Up or Key.Down)
            {
                e.Handled = true;
                Mark((at + (e.Key == Key.Down ? 1 : -1) + matches.Count) % matches.Count);
            }
        };
        Filter();
        Modal(T("快速查找", "Quick find"),
            Col(Hint(query, T("输入功能、最近任务或关键词…", "Type an action, recent task or keyword…")),
                Space(12), scroller, Space(10), Rule(), Space(10), Spread(help, count)), width: 615, focus: query,
            fit: () => scroller.MaxHeight = Math.Clamp(ActualHeight - 274, 180, 410));
    }
}
