using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using static TaskChoir.Ui;
using static TaskChoir.Words;

namespace TaskChoir;

internal sealed partial class Workbench
{
    private const int PageSize = 25;
    private int historyOffset;
    private HistoryFilter historyFilter;
    private CancellationTokenSource? historySearch;

    private void CancelHistorySearch()
    {
        historySearch?.Cancel();
        historySearch?.Dispose();
        historySearch = null;
    }

    private static Border HistoryBadge(HistoryEntry row)
    {
        if (row.Probe && row.Status is not (Step.Queued or Step.Running))
        {
            bool matched = row.Matched == row.Total;
            return Pill(T($"匹配 {row.Matched}/{row.Total}", $"Matched {row.Matched}/{row.Total}"),
                matched ? "#DEF6EE" : "#FFF1E5", matched ? Mint : "#A75410");
        }
        return StatusBadge(row.Summary);
    }

    private static Border StatusBadge(SessionStatus state)
    {
        bool active = state.StepStatus is Step.Queued or Step.Running;
        bool done = state.StepStatus == Step.Done;
        return Pill(state.Caption, active ? Tint : done ? "#DEF6EE" : "#FFF1E5",
            active ? Violet : done ? Mint : "#A75410");
    }

    private UIElement HistoryPage(double initialScroll)
    {
        if (store.HistoryUnavailable)
            return Box(Col(Txt(T("记录目录不可用", "History folder unavailable"), 16, Ink, true), Space(9),
                Readable(store.History, 13, 64), Space(12),
                Btn(T("选择记录目录", "Choose history folder"), () => Go(View.Settings), "\uE8B7", "soft")));

        var query = historyQuery = Input(filter, T("搜索记录", "Find sessions"), 200);
        query.Name = "HistorySearch";
        var rows = Col();
        var page = Txt("", 12, Muted, true);
        var count = Txt("", 12, Muted);
        var filterHelp = Txt("", 12, Muted, false, true);
        var reset = Btn(T("清除筛选", "Reset filters"), () =>
        {
            ResetHistoryFilters(); Draw(); FocusHistorySearch();
        }, "\uE894", "link", true);
        Button previous = null!, next = null!;
        StackPanel nav = null!;
        previous = Btn(T("上一页", "Previous"), () => Change(-PageSize), style: "plain", small: true);
        next = Btn(T("下一页", "Next"), () => Change(PageSize), style: "plain", small: true);
        nav = Row(previous, X(12), page, X(12), next);
        var picker = Pick([T("全部状态", "All states"), T("待处理", "Needs action"), T("验收未通过", "No pass"),
            T("有通过方案", "Pass available"), T("已写回", "Applied"), T("已恢复原件", "Restored")],
            (int)historyFilter, value =>
            {
                historyFilter = (HistoryFilter)value;
                historyOffset = 0;
                Filter();
            }, T("按状态筛选", "Filter by state"));
        picker.Name = "HistoryOutcome";
        picker.Width = 158;
        var kind = Pick([T("全部记录", "All records"), T("协作任务", "Collaboration"), T("连接验证", "Probes"),
            T("本地示例", "Examples"), T("加密记录", "Encrypted"), T("今天", "Today"), T("最近 7 天", "Last 7 days"),
            T("未完成或失败", "Partial or failed")], (int)historyKind, value =>
        {
            historyKind = (HistoryKind)value;
            historyOffset = 0;
            Filter();
        }, T("按记录范围筛选", "History scope"));
        kind.Name = "HistoryScope";
        kind.Width = Zh ? 132 : 171;
        var favorites = Btn(T("只看收藏", "Favorites"), () => { favoritesOnly = !favoritesOnly; historyOffset = 0; Draw(); },
            favoritesOnly ? "\uE735" : "\uE734", favoritesOnly ? "main" : "plain", true);
        favorites.Name = "HistoryFavorites";
        favorites.IsEnabled = !marks.Unavailable || favoritesOnly;
        AutomationProperties.SetItemStatus(favorites, favoritesOnly ? T("已选中", "Selected") : T("未选中", "Not selected"));
        var searchArea = Hint(query, "", out var placeholder);
        void ShowHint()
        {
            var hint = titlesOnly ? T("查找标题和别名", "Search titles and labels") :
                T("搜索别名、任务、成员、分工、模型或答复", "Search labels, briefs, members, assignments, models or answers");
            query.ToolTip = hint + "   Ctrl+F";
            placeholder.Text = hint;
        }
        ShowHint();
        var field = Pick([T("全文", "Full text"), T("标题和别名", "Titles and labels")], titlesOnly ? 1 : 0, value =>
        {
            titlesOnly = value == 1;
            historyOffset = 0;
            ShowHint();
            Filter();
            query.Focus();
        }, T("搜索范围", "Search in"));
        field.Name = "SearchArea";
        field.Width = Zh ? 132 : 171;

        void Change(int delta)
        {
            historyOffset = Math.Max(0, historyOffset + delta);
            currentScroll?.ScrollToTop();
            Filter();
        }
        async void Filter(double restore = 0, bool typing = false)
        {
            CancelHistorySearch();
            var owner = historySearch = new CancellationTokenSource();
            var token = owner.Token;
            var archive = records;
            bool filtered = !string.IsNullOrWhiteSpace(filter) || historyFilter != HistoryFilter.All ||
                            historyKind != HistoryKind.All || favoritesOnly;
            reset.Visibility = filtered || titlesOnly ? Visibility.Visible : Visibility.Collapsed;
            filterHelp.Text = historyFilter switch
            {
                HistoryFilter.Action => T("包括待分工、待接管、待转交、待继续、待验收、恢复待核对和退出时中断或未发送的任务。",
                    "Includes pending assignments, approvals, checks, takeover, recovery and tasks interrupted or queued at exit."),
                HistoryFilter.Passed => T("包括已写回或已恢复的通过方案。", "Includes passing proposals that were applied or undone."),
                HistoryFilter.Rejected => T("已完成全部验收，尚无通过方案。", "All checks finished without a passing proposal."),
                _ => ""
            };
            filterHelp.Visibility = filterHelp.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            rows.Children.Clear();
            previous.IsEnabled = next.IsEnabled = false;
            page.Text = ""; count.Text = "";
            if (historyOffset >= archive.Count) historyOffset = Math.Max(0, (archive.Count - 1) / PageSize * PageSize);
            List<HistoryEntry> items;
            try
            {
                if (!filtered) items = archive.Page(historyOffset, PageSize + 1);
                else
                {
                    var scope = new HistoryScope(historyKind, favoritesOnly, marks.Snapshot, titlesOnly);
                    var search = archive.Search(filter.Trim(), historyOffset, PageSize + 1, historyFilter, scope);
                    if (archive.Count <= PageSize && string.IsNullOrWhiteSpace(filter)) items = search(token);
                    else
                    {
                        rows.Children.Add(Txt(T("正在筛选记录…", "Filtering history…"), 13, Muted));
                        if (typing && !string.IsNullOrWhiteSpace(filter)) await Task.Delay(180, token);
                        items = await Task.Run(() => search(token), token);
                    }
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
            catch (HistoryBusyException)
            {
                if (token.IsCancellationRequested) return;
                rows.Children.Clear();
                rows.Children.Add(Btn(T("索引正忙，重新加载记录", "Index busy. Reload history"), () => Filter(), style: "soft"));
                return;
            }
            catch (Exception)
            {
                if (token.IsCancellationRequested) return;
                rows.Children.Clear();
                rows.Children.Add(Txt(T("无法加载此页，请检查原记录目录。", "Cannot read this page. Check the history folder."), 13, Red));
                return;
            }
            if (token.IsCancellationRequested) return;
            if (items.Count == 0 && historyOffset > 0)
            {
                historyOffset = 0;
                Filter();
                return;
            }
            rows.Children.Clear();
            previous.IsEnabled = historyOffset > 0;
            next.IsEnabled = items.Count > PageSize;
            nav.Visibility = previous.IsEnabled || next.IsEnabled ? Visibility.Visible : Visibility.Collapsed;
            page.Text = T($"第 {historyOffset / PageSize + 1} 页", $"Page {historyOffset / PageSize + 1}");
            int visible = Math.Min(PageSize, items.Count);
            count.Text = filtered ? T($"本页 {visible} 条  ·  已保存 {archive.Count} 条", $"{visible} on page  ·  {archive.Count} saved")
                : T($"共 {archive.Count} 条记录", archive.Count == 1 ? "1 session" : $"{archive.Count} sessions");
            foreach (var row in items.Take(PageSize))
            {
                string type = row.Probe ? T("验证", "Probe") : row.Offline ? T("本地示例", "Example") : row.Storage.Caption();
                string desc = type + "   ·   " + row.Members;
                string title = marks.Title(row.Id, row.Title);
                var info = Col(Txt(title, 14, Ink, true), Space(4), Txt(desc, 12, Muted));
                var meta = Row(X(9), Txt(HistoryTime(row.Created), 12, Muted), X(13), HistoryBadge(row));
                var item = Click(Spread(info, meta), () => Safe(() => OpenHistoryItem(archive, row.Id)), White, Clear, 11, 10);
                item.ToolTip = (row.Title == title ? "" : row.Title + "\n") + row.Created.ToLocalTime().ToString("yyyy-MM-dd  HH:mm:ss") + "\n" + desc;
                AutomationProperties.SetAutomationId(item, "Session." + row.Id);
                AutomationProperties.SetName(item, title);
                AutomationProperties.SetHelpText(item, HistoryTime(row.Created) + "   " + row.Summary.Caption);
                var actions = MarkActions(row.Id, row.Title);
                if (row.Status is Step.Queued or Step.Running) actions.IsEnabled = false;
                rows.Children.Add(Box(Spread(item, Row(X(8), actions, X(5))), White, 12, 3));
                rows.Children.Add(Space(8));
            }
            if (rows.Children.Count == 0)
            {
                string caption = archive.Count == 0 ? T("这里还没有任务记录。", "No sessions yet.") :
                    favoritesOnly && !marks.Snapshot.Values.Any(m => m.Starred) ?
                    T("点击记录旁的星标，常用任务就会出现在这里。", "Use the star beside a session to find it here.") :
                    T("暂无匹配的任务。", "No sessions found.");
                rows.Children.Add(Box(Spread(Txt(caption, 14, Muted, false, true), archive.Count == 0
                    ? Btn(T("前往协作台", "Open workspace"), () => Go(View.Compose), style: "soft", small: true)
                    : Btn(T("查看全部记录", "Show all sessions"), () => { ResetHistoryFilters(); Draw(); }, style: "soft", small: true))));
            }
            if (previous.IsEnabled || next.IsEnabled)
            {
                var back = Btn(T("上一页", "Previous"), () => Change(-PageSize), style: "plain", small: true);
                var forward = Btn(T("下一页", "Next"), () => Change(PageSize), style: "plain", small: true);
                back.IsEnabled = previous.IsEnabled; forward.IsEnabled = next.IsEnabled;
                rows.Children.Add(Spread(Btn(T("回到顶部", "Back to top"), () => currentScroll?.ScrollToTop(), "\uE74A", "link", true),
                    Row(back, X(10), Txt(page.Text, 12, Muted, true), X(10), forward)));
            }
            if (restore > 0) _ = Dispatcher.InvokeAsync(() =>
            {
                if (!token.IsCancellationRequested && view == View.History && IsAncestorOf(rows))
                    currentScroll?.ScrollToVerticalOffset(restore);
            }, System.Windows.Threading.DispatcherPriority.Loaded);
        }
        query.TextChanged += (_, _) => { filter = query.Text; historyOffset = 0; Filter(typing: true); };
        refreshQueuePage = change =>
        {
            if (change is not (RunChange.Reordered or RunChange.QueueState)) Filter(currentScroll?.VerticalOffset ?? 0);
        };
        Filter(initialScroll);
        var heading = Spread(Row(Txt(T("全部协作", "All sessions"), 22, Ink, true), X(14), count), nav);
        var controls = Spread(Row(kind, X(8), picker, X(8), favorites), reset);
        var filters = Col(Spread(searchArea, Row(X(8), field)), Space(10), controls);
        if (marks.Unavailable)
        {
            filters.Children.Add(Space(8));
            filters.Children.Add(Txt(T("收藏与别名文件不可用，原文件已保留。", "Favorites and labels unavailable. Original file preserved."), 12, Red, false, true));
        }
        return Col(heading, Space(13), Box(filters, White, 13, 13), Space(7), filterHelp, Space(8), rows);
    }
}
