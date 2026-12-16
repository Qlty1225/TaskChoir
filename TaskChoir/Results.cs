using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using static TaskChoir.Ui;
using static TaskChoir.Words;

namespace TaskChoir;

internal sealed partial class Workbench
{
    private readonly HashSet<string> carry = [];
    private string filter = "";
    private void Start(Session session, Part? retry = null)
    {
        if (active != null) { Notify(T("已有协作在执行。", "A session is already running.")); return; }
        if (retry == null)
        {
            store.Write(session);
            records.Insert(0, session);
            if (sample) { draft = beforeSample ?? new Draft { Folder = store.Workspace }; beforeSample = null; sample = false; }
            else draft.Text = "";
        }
        carry.Clear(); active = selected = session; view = View.Run;
        engine = new Conductor(runner, TimeSpan.FromMinutes(prefs.TimeoutMinutes));
        engine.Changed += () =>
        {
            Safe(() => store.Write(session));
            if (view == View.Run && selected == session) Draw(true);
            else Sidebar();
        };
        clock.Start();
        execution = RunToEnd(session, engine, retry);
    }
    private async Task RunToEnd(Session session, Conductor owner, Part? retry)
    {
        try { await owner.Execute(session, prefs.Agents, retry); }
        catch (Exception)
        {
            foreach (var step in session.Parts.Where(x => x.Active))
            {
                step.Status = Step.Failed; step.Error = T("本次协作意外中止。", "Session interrupted.");
            }
            Notify(T("协作中断，已保留此前的结果。", "Run interrupted. Earlier results were kept."));
        }
        finally
        {
            clock.Stop(); engine = null; active = null;
            Safe(() => store.Write(session));
            if (view == View.Run && selected == session || view == View.Compose || view == View.History) Draw(true);
            else Sidebar();
            if (selected != session || view != View.Run) Notify(session.Title + " · " + session.Status);
        }
    }
    private void Retry(Session r, Part p) => Safe(() =>
    {
        if (active != null) throw new InvalidOperationException(T("请等待当前协作结束。", "Wait for the active run to finish."));
        var steps = r.Parts.Where(x => x == p || x.Status == Step.Skipped && Conductor.Sources(r, x).Contains(p)).ToList();
        // A history file can come from another folder. Check the live profile
        // before allowing the offline shortcut to skip confirmation.
        if (steps.Any(x => !byId.TryGetValue(x.AgentId, out var a) || !a.Ready || a.Local != r.Offline))
            throw new InvalidOperationException(T("原连接不可用，请将所需结果带入新任务。", "A connection is unavailable. Continue in a new session."));
        if (r.Offline) { Start(r, p); return; }
        var details = Col(Txt(T("使用当前连接重试。成功后会继续执行依赖它、且尚未发送的步骤。", "Retry using the current connections. Unsent dependent steps will resume on success."), 13, Violet, false, true),
            Space(12), SendScope(r, steps));
        Confirm(T("重试这一项？", "Retry this step?"), details, T("确认重试", "Retry"), () => Start(r, p));
    });
    private void Copy(string text) => Safe(() => { Clipboard.SetText(text); Notify(T("已复制到剪贴板。", "Copied.")); });
    private void Export(Session r) => Safe(() =>
    {
        var dialog = new SaveFileDialog { Filter = "Markdown|*.md|Text|*.txt", FileName = $"TaskChoir-{r.Created:yyyyMMdd-HHmm}-{r.Id[..5]}.md", DefaultExt = ".md" };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true)
        {
            File.WriteAllText(dialog.FileName, Store.Report(r), new UTF8Encoding(false));
            Notify(T("已导出任务与答复。", "Brief and responses exported."));
        }
    });
    private void Continue(Session r, bool include)
    {
        var chosen = r.Parts.Where(p => p.Status == Step.Done && carry.Contains(p.Id)).ToList();
        string text = r.Text;
        if (include)
        {
            if (chosen.Count == 0) { Notify(T("先勾选要带入下一轮的结果。", "Select results to carry forward.")); return; }
            text = T("请根据以下材料继续完成任务。\n\n原始任务\n", "Continue this task using the selected material.\n\nOriginal brief\n") + r.Text +
                "\n\n" + string.Join("\n\n", chosen.Select(p => $"【{p.Name} · {p.Phase.Caption()}】\n{p.Answer}"));
        }
        if (text.Length > 64000) { Notify(T("材料超过 64,000 字符。请选择较少的结果。", "Over 64,000 characters. Select fewer answers.")); return; }
        AskDiscard(() =>
        {
            ResetDraft();
            if (!r.Offline)
            {
                draft.Seats = r.Parts.Where(p => p.Phase == Phase.Work && byId.ContainsKey(p.AgentId)).Select(p => new Seat(p.AgentId, p.Role)).ToList();
                draft.Folder = r.Folder; draft.Mode = r.Flow; draft.Limit = r.Limit;
                draft.Lead = r.Parts.FirstOrDefault(p => p.Phase == Phase.Synthesis)?.AgentId ?? "";
            }
            else if (!include) SampleMode(true);
            draft.Text = text; Go(View.Compose); composer?.Focus();
        });
    }
    private void Delete(Session r)
    {
        Confirm(T("删除本地记录？", "Delete this local session?"),
            Txt(T("删除后无法在本机恢复，外部客户端的会话和计费记录不会受影响。", "This cannot be undone locally. External sessions and billing are unaffected."), 14, Muted, false, true),
            T("删除记录", "Delete session"), () => { store.Delete(r); records.Remove(r); Go(View.History); }, true);
    }
    private static Border RunStatus(Session r) => Pill(r.Status, r.Active ? Tint : r.Done ? "#DEF6EE" : "#FFF1E5", r.Active ? Violet : r.Done ? Mint : "#A75410");

    private UIElement ResultPage(Session r)
    {
        bool running = active == r;
        var tools = Row();
        if (running) tools.Children.Add(Btn(T("全部停止", "Stop all"), () => engine?.StopAll(), "\uE71A", "danger", true));
        else
        {
            tools.Children.Add(Btn(T("重新编辑", "Edit again"), () => Continue(r, false), "\uE70F", "plain", true));
            tools.Children.Add(X(6));
            tools.Children.Add(Btn(T("导出", "Export"), () => Export(r), "\uE896", "plain", true));
            tools.Children.Add(X(6)); tools.Children.Add(IconBtn("\uE74D", T("删除记录", "Delete session"), () => Delete(r)));
        }
        var meta = Row(RunStatus(r), X(10), Txt(r.Flow.Caption() + "  ·  " + r.Created.ToString("MM-dd HH:mm"), 12.5, Muted));
        var page = Col(Spread(meta, tools), Space(15), Txt(r.Title, 22, Ink, true, true), Space(9));
        if (r.Text != r.Title || r.Folder.Length > 0 && !r.Offline)
        {
            var details = Col(Readable(r.Text, 13, 190));
            if (!r.Offline && r.Folder.Length > 0)
            {
                details.Children.Add(Space(9)); details.Children.Add(Txt(T("工作目录   ", "Folder   ") + r.Folder, 12, Muted, false, true));
            }
            page.Children.Add(new Expander { Header = T("查看任务全文", "Full brief"), Content = Box(details, White, 10, 12), Foreground = Paint(Muted), FontSize = 13 });
            page.Children.Add(Space(10));
        }
        if (r.Offline)
        {
            string method = PaginationDemo.PageSize(r.Text) > 0
                ? T("内置分页测试 · 未调用模型，未修改项目文件", "Built-in pagination checks · No model calls or project edits")
                : T("本地规则分析 · 未调用模型", "Offline rules · No model calls");
            page.Children.Add(Box(Spread(Txt(method, 13, Mint, true, true),
                Btn(T("连接 Agent", "Connect agents"), () => Go(View.Agents), "\uE72A", "plain", true)), "#EBF8F3", 10, 11, Clear));
            page.Children.Add(Space(8));
        }
        var segments = r.Parts.Select(p => (UIElement)new Border
        {
            Height = 5,
            CornerRadius = new CornerRadius(3),
            Background = Paint(p.Status switch
            {
                Step.Done => "#43B599",
                Step.Running => Violet,
                Step.Failed => "#E07588",
                Step.Cancelled or Step.Skipped => "#CFD1DC",
                _ => "#E4E6F0"
            })
        }).ToList();
        var counts = Txt($"{r.Count} / {r.Parts.Count}  " + T("已完成", "completed"), 13, Muted, true);
        var next = Btn(T("带入下一轮", "Next round"), () => Continue(r, true), "\uE72A", "main", true);
        int Chosen() => r.Parts.Count(p => p.Status == Step.Done && carry.Contains(p.Id));
        void SetNext()
        {
            int n = Chosen();
            next.IsEnabled = n > 0;
            next.Content = Row(Txt(T($"带入下一轮  ·  {n}", $"Next round  ·  {n}"), 12, White, true), X(8), Symbol("\uE72A", 13, White));
        }
        SetNext();
        page.Children.Add(Spread(counts, running ? Txt(T("每个成员都可以单独停止", "Stop any member individually"), 12, Muted) : next));
        page.Children.Add(Space(9)); page.Children.Add(Columns(segments, 5));
        if (!running && r.Count > 0)
        {
            page.Children.Add(Space(11)); page.Children.Add(Txt(T("勾选答复可带入新草稿，检查后再发送。", "Select answers to include in a new draft. Nothing is sent automatically."), 12, Muted, false, true));
        }
        if (!r.Done && !running)
        {
            page.Children.Add(Space(14));
            page.Children.Add(Box(Txt(T("存在未完成的步骤。可逐项重试，或只选择已完成的结果继续。", "Some steps are incomplete. Retry individual failures or continue with finished work."), 13, "#8D5420", false, true), "#FFF1E3", 9, 12, Clear));
        }
        foreach (var phase in r.Parts.GroupBy(p => p.Phase).OrderBy(g => g.Key == Phase.Synthesis && !running ? -1 : (int)g.Key))
        {
            var batch = phase.ToList();
            page.Children.Add(Space(21));
            string title = phase.Key switch
            {
                Phase.Work => r.Flow == Flow.Relay ? T("接力结果", "Relay answers") : T("独立结果", "Individual outputs"),
                Phase.Review => T("交叉复核", "Peer review"),
                _ => T("汇总答复", "Final synthesis")
            };
            page.Children.Add(Txt(title, 16, Ink, true)); page.Children.Add(Space(11));
            int width = batch.Count == 1 ? 1 : 2;
            var deck = new Grid();
            void Arrange(double available)
            {
                int columns = available >= 910 && batch.Count == 3 ? 3 : available >= 620 && batch.Count > 1 ? 2 : 1;
                if (deck.ColumnDefinitions.Count > 0 && width == columns) return;
                width = columns;
                deck.ColumnDefinitions.Clear(); deck.RowDefinitions.Clear();
                for (int i = 0; i < columns; i++) deck.ColumnDefinitions.Add(new ColumnDefinition());
                for (int i = 0; i < batch.Count; i++)
                {
                    if (i % columns == 0) deck.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                    FrameworkElement card = (FrameworkElement)deck.Children[i]; Grid.SetColumn(card, i % columns); Grid.SetRow(card, i / columns);
                    card.Margin = new Thickness(i % columns == 0 ? 0 : 6, 0, i % columns == columns - 1 ? 0 : 6, 12);
                }
            }
            foreach (var p in batch) deck.Children.Add(AnswerCard(r, p, SetNext));
            Arrange(Math.Max(0, ActualWidth - side.Width - 70));
            deck.SizeChanged += (_, _) => Arrange(deck.ActualWidth);
            page.Children.Add(deck);
        }
        return page;
    }

    private UIElement AnswerCard(Session session, Part p, Action change)
    {
        var agent = byId.GetValueOrDefault(p.AgentId) ?? new Agent { Name = p.Name, Kind = Adapter.Compatible };
        var duration = Txt(p.Duration, 11.5, Muted);
        if (p.Status == Step.Running) timers[p] = duration;
        bool done = p.Status == Step.Done;
        var status = Pill(p.Status.Caption(), done ? "#E5F8F2" : p.Status == Step.Failed ? "#FFEBF1" : p.Active ? Tint : Light, done ? Mint : p.Status == Step.Failed ? Red : p.Active ? Violet : Muted);
        var who = Spread(Row(Avatar(agent, 35), X(10)), Col(Txt(p.Name, 14, Ink, true), Row(Txt(p.Via, 11.5, Muted), X(7), duration)), true);
        var list = Col(Spread(who, status));
        if (p.Model.Length != 0) { list.Children.Add(Space(7)); list.Children.Add(Txt(p.Model, 11.5, Muted)); }
        if (p.Role != "" && !session.Offline)
        {
            list.Children.Add(Space(10)); list.Children.Add(Txt(p.Role, 12.5, Muted, false, true));
        }
        list.Children.Add(Space(12)); list.Children.Add(Rule()); list.Children.Add(Space(13));
        if (done)
        {
            list.Children.Add(Readable(p.Answer, 13.5, p.Phase == Phase.Synthesis ? 550 : 356));
            if (p.InputTokens + p.OutputTokens > 0)
            {
                list.Children.Add(Space(10)); list.Children.Add(Txt($"↑ {p.InputTokens:N0}   ↓ {p.OutputTokens:N0}   tokens", 11.5, Muted));
            }
            var use = new CheckBox
            {
                Content = T("带入下一轮", "Use next"),
                FontSize = 12,
                Foreground = Paint(Muted),
                VerticalAlignment = VerticalAlignment.Center,
                IsChecked = carry.Contains(p.Id),
                Cursor = System.Windows.Input.Cursors.Hand
            };
            use.Click += (_, _) => { if (use.IsChecked == true) carry.Add(p.Id); else carry.Remove(p.Id); change(); };
            var copy = IconBtn("\uE8C8", T("复制", "Copy"), () => Copy(p.Answer));
            var expand = IconBtn("\uE8A7", T("展开答复", "Expand"), () => Modal(p.Name + " · " + p.Phase.Caption(), Readable(p.Answer, 14, 510),
                Buttons(Btn(T("复制", "Copy"), () => Copy(p.Answer), "\uE8C8", "soft"), Btn(T("关闭", "Close"), CancelDialog)), 720));
            list.Children.Add(Space(11)); list.Children.Add(Spread(use, Row(copy, expand)));
        }
        else
        {
            var text = p.Active ? p.Status == Step.Queued ? T("等待前序任务或空闲名额…", "Waiting for inputs or a free slot…") : T("正在处理共同任务…", "Working on the brief…") : p.Error;
            list.Children.Add(Txt(text, 13, p.Status == Step.Failed ? Red : Muted, false, true)); list.Children.Add(Space(12));
            if (p.Active && active == session) list.Children.Add(Btn(T("停止此项", "Stop step"), () => engine?.Stop(p.Id), "\uE71A", "danger", true));
            else if (active == null && p.Status is Step.Cancelled or Step.Failed && Conductor.Sources(session, p).All(s => s.Status == Step.Done))
                list.Children.Add(Btn(T("只重试此项", "Retry step"), () => Retry(session, p), "\uE72C", "soft", true));
        }
        return Box(list, White, 13, 16, p.Status == Step.Running ? "#AEA3FC" : BorderColor);
    }

    private UIElement HistoryPage()
    {
        if (store.HistoryUnavailable)
            return Box(Col(Txt(T("记录目录不可用", "History folder unavailable"), 16, Ink, true), Space(9),
                Readable(store.History, 13, 64), Space(12),
                Btn(T("选择记录目录", "Choose history folder"), () => Go(View.Settings), "\uE8B7", "soft")));
        var query = Input(filter, T("搜索记录", "Find sessions"), 200);
        var rows = Col();
        void Filter()
        {
            filter = query.Text; rows.Children.Clear();
            foreach (var r in records.Where(r => r.Text.Contains(filter, StringComparison.CurrentCultureIgnoreCase) || r.Parts.Any(p => p.Name.Contains(filter, StringComparison.CurrentCultureIgnoreCase))))
            {
                var desc = string.Join("   ·   ", r.Parts.Where(x => x.Phase == Phase.Work).Select(x => x.Name));
                var info = Col(Txt(r.Title, 14, Ink, true), Space(5), Txt(desc, 12, Muted));
                var meta = Row(X(12), Txt(r.Created.ToString("MM-dd  HH:mm"), 12, Muted), X(16), RunStatus(r), X(9), Symbol("\uE76C", 12, Muted));
                rows.Children.Add(Click(Spread(info, meta), () => Go(View.Run, r), px: 17, py: 15)); rows.Children.Add(Space(9));
            }
            if (rows.Children.Count == 0) rows.Children.Add(Box(Txt(T("暂无匹配的任务。", "No sessions found."), 14, Muted)));
        }
        query.TextChanged += (_, _) => Filter(); Filter();
        return Col(Txt(T("全部协作", "All sessions") + "  ·  " + records.Count, 23, Ink, true), Space(15), Hint(query, T("搜索任务或成员", "Search by task or member")), Space(17), rows);
    }
}
