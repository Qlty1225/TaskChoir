using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;
using static TaskChoir.Ui;
using static TaskChoir.Words;

namespace TaskChoir;

internal enum View { Compose, Agents, Teams, History, Activity, Run, Settings, Profiles }

internal sealed partial class Workbench : UserControl
{
    private readonly Store store;
    private readonly Settings prefs;
    private HistoryCatalog records;
    private readonly List<Session> temporaryRuns = [];
    private View view;
    private readonly Grid surface = new();
    private readonly Border body = new();
    private readonly Border side = new() { Background = Paint(Navy) };
    private readonly Border caption = new()
    {
        HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
        Margin = new Thickness(0, 9, 9, 0)
    };
    private readonly Border layer = new() { Background = Paint("#6521243C"), Visibility = Visibility.Collapsed };
    private readonly Border toast = new()
    {
        Name = "StatusMessage",
        IsHitTestVisible = false,
        Background = Paint("#FA252741"),
        Padding = new Thickness(18, 12, 18, 12),
        CornerRadius = new CornerRadius(12),
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Bottom,
        MaxWidth = 600,
        Margin = new Thickness(30),
        Visibility = Visibility.Collapsed
    };
    private readonly DispatcherTimer popTimer = new() { Interval = TimeSpan.FromSeconds(4) };
    private readonly DispatcherTimer clock = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly Dictionary<Part, TextBlock> timers = [];
    private readonly Dictionary<Part, TextBlock> stages = [];
    private Action<bool>? refreshCalls;
    private Action? refreshDetail;
    private Action? refreshQueue;
    private Action? refreshHeader;
    private Action<RunChange>? refreshQueuePage;
    private Action? refreshDraftHint;
    private Session? selected;
    private readonly SessionQueue queue;
    private Session? active => queue.Active;
    private Conductor? engine => queue.Engine;
    private bool quitting, stopping, inTray;
    private TextBox? composer;
    private Action? lastCancel;
    private Action? fitDialog;
    private WeakReference<UIElement>? priorFocus;
    private readonly Dictionary<string, Agent> byId = [];
    internal Workbench(Store local, Settings settings, IRunner? executor = null, TimeProvider? timeProvider = null)
        : this(local, settings, new SessionQueue(local, executor ?? new AgentRunner(), timeProvider)) { }
    internal Workbench(Store local, Settings settings, SessionQueue sessions, HistoryCatalog? catalog = null)
    {
        store = local; prefs = settings; queue = sessions;
        queue.Changed += OnRunChanged;
        Unloaded += (_, _) => EndDictation();
        Zh = prefs.Chinese;
        readingSize = prefs.ReadingSize is >= 12 and <= 23 ? prefs.ReadingSize : 15;
        FontFamily = Ui.Font; FontSize = 14; Foreground = Paint(Ink); Background = Paint(CanvasColor);
        UseLayoutRounding = true; SnapsToDevicePixels = true; TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        records = catalog ?? new HistoryCatalog(store); Reindex();
        queue.IndexSavedAsync = async batch =>
        {
            try
            {
                if (view == View.Activity) CancelHistorySearch();
                await records.RefreshSavedAsync(batch);
            }
            catch (Exception error) { ShowError(error); }
        };
        queue.BatchWithdrawn += _ => Safe(() =>
        {
            if (!inTray && queue.Withdrawing > 0)
                Notify(T($"正在撤回排队任务，还剩 {queue.Withdrawing} 项。", $"Withdrawing queued sessions. {queue.Withdrawing} remaining."));
        });
        marks = new HistoryMarks(store);
        ResetDraft();
        var main = Spread(side, body, true);
        side.Width = 206;
        WindowChrome.SetIsHitTestVisibleInChrome(caption, true);
        WindowChrome.SetIsHitTestVisibleInChrome(layer, true);
        surface.Children.Add(main); surface.Children.Add(layer); surface.Children.Add(caption); surface.Children.Add(toast); Content = surface;
        popTimer.Tick += (_, _) => { toast.Visibility = Visibility.Collapsed; popTimer.Stop(); };
        clock.Tick += (_, _) =>
        {
            foreach (var p in timers) p.Value.Text = p.Key.Duration;
            foreach (var p in stages) if (p.Key.Latest is { } f) p.Value.Text = CallOutcome(f);
            RefreshWaiting();
            refreshCalls?.Invoke(false);
            refreshDetail?.Invoke();
            refreshStepTimes?.Invoke();
        };
        SizeChanged += (_, _) =>
        {
            side.Width = ActualWidth < 1100 ? 174 : 210;
            PositionMessage();
            PositionDialog();
        };
        Draw();
        if (store.HistoryUnavailable)
            Notify(T("记录目录不可用。请在偏好设置中重新选择。", "History folder unavailable. Choose a folder in Settings."));
        else if (store.Unreadable > 0)
            Notify(T($"有 {store.Unreadable} 条记录未能加载，原文件已保留。", $"{store.Unreadable} unreadable records left untouched."));
    }
    private void Reindex() { byId.Clear(); foreach (var a in prefs.Agents) byId[a.Id] = a; }
    private void Notify(string text)
    {
        popTimer.Stop(); toast.Child = Txt(text, 13, White, true, true); toast.Visibility = Visibility.Visible; popTimer.Start();
    }
    private void Safe(Action action)
    {
        try { action(); }
        catch (Exception e) { ShowError(e); }
    }
    private void ShowError(Exception e) =>
        Notify(e is InvalidOperationException or ArgumentException or InvalidDataException or DirectoryNotFoundException ? e.Message :
            T("操作未完成，请检查本机文件与权限。", "Action failed. Check local files and permissions.") + " (" + e.GetType().Name + ")");
    private string SettingsWriteFailed => T("无法保存偏好设置。请检查设置文件是否被占用，或确认有写入权限。",
        "Could not save preferences. Check whether the settings file is locked or read-only.");
    private void SavePrefs()
    {
        try { store.Write(prefs); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        { throw new InvalidOperationException(SettingsWriteFailed, e); }
        if (toast.Child is TextBlock message && message.Text == SettingsWriteFailed)
        { popTimer.Stop(); toast.Visibility = Visibility.Collapsed; }
    }
    private void DefaultTeam()
    {
        draft.Seats = prefs.Agents.Where(a => !a.Local && a.Ready).Take(3).Select(a => new Seat(a.Id, a.Role)).ToList();
    }
    private void Go(View page, Session? run = null, double? fromHistory = null)
    {
        if (layer.Visibility == Visibility.Visible) CloseDialog();
        restoreHistory = page == View.History && view == View.Run ? historyReturn : null;
        historyReturn = fromHistory;
        if (page == View.History) marks.Reload();
        if (run != null) selected = run;
        view = page; Draw();
    }
    private void Draw(bool preserve = false)
    {
        RefreshDeskTeam();
        CancelRecall();
        CancelHistorySearch();
        double offset = preserve ? (currentScroll?.VerticalOffset ?? 0) : 0;
        bool returnToEditor = preserve && composer?.IsKeyboardFocusWithin == true && view == View.Compose;
        timers.Clear(); stages.Clear(); waitCards.Clear(); stepCards.Clear(); refreshCalls = null; composer = null;
        pageQuery = historyQuery = null;
        refreshQueuePage = null;
        refreshQueuePosition = null;
        refreshDraftHint = null;
        // Keep the existing sidebar usable during the first layout of a
        // finished multi-member result. Live and recovery views stay eager.
        bool deferTools = !preserve && !queue.Busy && view == View.Run &&
            selected is { Done: true, Flow: Flow.Parallel, Parts.Count: > 3,
                Offline: false, Probe: false, InQueue: false, SaveFailed: false, ImageRequested: false,
                Project: null, Coordinator: null, Comparison: null, Revision: null };
        if (!deferTools) Sidebar();
        string title = view switch
        {
            View.Compose => T("协作台", "Workspace"),
            View.Agents => T("成员与连接", "Connections"),
            View.Teams => T("团队预设", "Teams"),
            View.History => T("任务记录", "History"),
            View.Activity => T("调用记录", "Call log"),
            View.Profiles => T("能力档案", "Member profiles"),
            View.Run => T("任务详情", "Session"),
            _ => T("偏好设置", "Settings")
        };
        var toolbar = new Border { VerticalAlignment = VerticalAlignment.Center };
        WindowChrome.SetIsHitTestVisibleInChrome(toolbar, true);
        void UpdateHeader()
        {
            toolbar.Child = view == View.Compose ? ComposeBar() :
                view == View.Run && historyReturn.HasValue
                    ? Btn(T("返回任务记录", "Back to history"), () => Go(View.History), "\uE72B", "soft", true) :
                active is { } current && (view != View.Run || selected != current)
                    ? Btn(T("回到运行任务", "Open active session"), () => Go(View.Run, current), "\uE916", "soft", true)
                    : Btn(T("新建任务", "New task"), NewTask, "\uE710", "main", true);
            UpdateCaption(Window.GetWindow(this)?.WindowState ?? WindowState.Normal);
        }
        refreshHeader = UpdateHeader;
        UpdateHeader();
        var header = Box(Spread(Txt(title, 17, Ink, true), toolbar), CanvasColor, 0, 0, Clear);
        header.Height = 56;
        header.Padding = new Thickness(30, 0, 158, 0);
        UIElement panel = view switch
        {
            View.Compose => Compose(),
            View.Agents => Connections(),
            View.Teams => TeamPage(),
            View.History => HistoryPage(restoreHistory ?? offset),
            View.Activity => ActivityPage(),
            View.Profiles => ProfilesPage(),
            View.Run when selected != null => ResultPage(selected, deferTools),
            _ => Preferences()
        };
        bool compose = view == View.Compose;
        var inner = new Border { Child = panel, MaxWidth = 1250 };
        void Fit(double width)
        {
            bool compact = width is > 0 and < 885;
            double x = compact ? 16 : 29;
            header.Padding = new Thickness(x, 0, 158, 0);
            inner.Padding = new Thickness(x, compose ? 10 : 20, x, compose ? 10 : 25);
        }
        Fit(ActualWidth - side.Width);
        inner.SizeChanged += (_, e) => Fit(e.NewSize.Width);
        currentScroll = Scroll(inner);
        var page = new DockPanel();
        DockPanel.SetDock(header, Dock.Top); page.Children.Add(header);
        if (compose)
        {
            var footer = new Border { Child = ComposeFooter() };
            refreshQueuePage = _ =>
            {
                refreshDraftHint = null;
                footer.Child = ComposeFooter();
            };
            DockPanel.SetDock(footer, Dock.Bottom); page.Children.Add(footer);
        }
        PositionMessage();
        page.Children.Add(currentScroll);
        body.Child = page;
        if (deferTools)
            _ = Dispatcher.InvokeAsync(() =>
            {
                if (body.Child == page) Safe(Sidebar);
            }, System.Windows.Threading.DispatcherPriority.Background);
        restoreHistory = null;
        if (offset > 0 && view != View.History) currentScroll.ScrollToVerticalOffset(offset);
        if (returnToEditor) composer?.Focus();
    }
    private void PositionMessage()
    {
        // Keep the lower controls accessible while a call is running.
        bool monitoring = view == View.Run && active != null && active == selected;
        toast.MaxWidth = monitoring ? Math.Clamp(ActualWidth - 570, 280, 600) : 600;
        toast.VerticalAlignment = monitoring ? VerticalAlignment.Top : VerticalAlignment.Bottom;
        toast.Margin = new Thickness(30, monitoring ? 6 : 30, 30, view == View.Compose ? 84 : 30);
    }
    private ScrollViewer? currentScroll;
    internal void UpdateCaption(WindowState state)
    {
        if (state == WindowState.Minimized && voice?.Listening == true) voice.Stop();
        Button WindowButton(string id, string label, string glyph, Action<Window> command)
        {
            var button = new Button
            {
                Name = id, ToolTip = label, Content = glyph,
                Style = (Style)FindResource("WindowButton")
            };
            AutomationProperties.SetName(button, label);
            AutomationProperties.SetAutomationId(button, id);
            button.Click += (_, _) => { if (Window.GetWindow(this) is { } window) command(window); };
            return button;
        }
        var zoom = state == WindowState.Maximized
            ? WindowButton("RestoreWindow", T("还原窗口", "Restore"), "\uE923", SystemCommands.RestoreWindow)
            : WindowButton("MaximizeWindow", T("最大化", "Maximize"), "\uE922", SystemCommands.MaximizeWindow);
        caption.Child = Row(
            WindowButton("MinimizeWindow", T("最小化", "Minimize"), "\uE921", SystemCommands.MinimizeWindow),
            zoom, WindowButton("CloseWindow", queue.Busy && HideInTray != null ?
                T("关闭到托盘，任务继续运行", "Close to tray and continue working") : T("关闭窗口", "Close window"), "\uE8BB", SystemCommands.CloseWindow));
    }
    private void Sidebar()
    {
        var dock = new DockPanel { Margin = new Thickness(13, 19, 13, 15) };
        void Top(UIElement e) { DockPanel.SetDock(e, Dock.Top); dock.Children.Add(e); }
        var logo = Row(Logo(34), X(10), Txt("TaskChoir", 21, White, true));
        logo.Margin = new Thickness(9, 0, 0, 17); Top(logo);
        var newTask = Btn(T("新建任务", "New task"), NewTask, "\uE710", "main"); newTask.Height = 43; Top(newTask);
        Top(Space(9));
        var search = Click(Spread(Row(Symbol("\uE721", 14, "#C2C6E0"), X(9), Txt(T("快速查找", "Find"), 13, "#E1E3F9")),
            Txt("Ctrl K", 11.5, "#B7BBD1")), QuickFind, "#272942", "#393C5A", 11, 7);
        AutomationProperties.SetName(search, T("快速查找", "Quick find"));
        AutomationProperties.SetAutomationId(search, "QuickFind");
        search.ToolTip = T("查找功能与最近任务", "Find actions and recent sessions") + "  ·  Ctrl+K";
        Top(search); Top(Space(11));
        var desk = Click(Spread(Row(Symbol("\uE7F4", 15, "#B7EAFF"), X(10), Txt(T("桌面助手", "Assistant"), 14, "#ECF4FF", true)),
            Txt("Ctrl J", 11, "#BCC6E9")), () => Safe(OpenDesk), "#303555", "#454C75", 11, 8);
        AutomationProperties.SetName(desk, T("桌面助手", "Desktop assistant"));
        desk.ToolTip = T("置顶小窗 · 语音、框选屏幕、随时打断", "Floating window · voice, selected screen area and interruption");
        Top(desk); Top(Space(5));
        Button Nav(View page, string text, string glyph)
        {
            bool on = page == view;
            var color = on ? White : "#B7BBD1";
            var b = Click(Row(Symbol(glyph, 16, on ? "#BCB5FF" : color), X(12), Txt(text, 14, color, on)), () =>
            {
                if (page == View.Activity) OpenActivity(); else Go(page);
            }, on ? "#34344F" : Clear, Clear, 13, 9);
            b.Height = 40; AutomationProperties.SetName(b, text); return b;
        }
        Top(Nav(View.Compose, T("协作台", "Workspace"), "\uE80F"));
        Top(Nav(View.Agents, T("成员与连接", "Connections"), "\uE716"));
        Top(Nav(View.Teams, T("团队预设", "Teams"), "\uE8F1"));
        Top(Nav(View.History, T("任务记录", "History"), "\uE81C"));
        Top(Nav(View.Activity, T("调用记录", "Call log"), "\uE9D9"));
        Top(Space(13)); Top(Rule("#36384C")); Top(Space(13));
        if (queue.Busy)
        {
            int live = active == null ? 0 : 1;
            var label = queue.Paused ? (live == 0 ? T($"已暂停  ·  {queue.Count} 项排队", $"Paused  ·  {queue.Count} queued") :
                T($"运行 1  ·  暂缓 {queue.Count}", $"1 active  ·  {queue.Count} held")) :
                T($"运行 {live}  ·  排队 {queue.Count}", $"{live} active  ·  {queue.Count} queued");
            var queued = Btn(label, ShowQueue, "\uE8FD", "dark", true);
            queued.Background = Paint(queue.Paused ? "#4E3D2C" : "#30324F");
            queued.BorderBrush = Paint(queue.Paused ? "#966C3A" : "#525576");
            queued.Padding = new Thickness(2, 6, 2, 6);
            queued.ToolTip = T("任务队列", "Session queue") + "   ·   " + label;
            AutomationProperties.SetHelpText(queued, T("查看任务队列与调整顺序", "View and reorder waiting sessions"));
            queued.Name = "TaskQueue";
            Top(queued); Top(Space(6));
            if (active != null) { Top(InterruptButton()); Top(Space(6)); }
        }
        else
        {
            var head = Txt(T("最近协作", "RECENT"), 11.5, "#949AB7", true); head.Margin = new Thickness(12, 0, 0, 8); Top(head);
        }
        var bottom = Col(Space(10), Rule("#36384C"), Space(9), Nav(View.Settings, T("偏好设置", "Settings"), "\uE713"),
            Space(4), Spread(LanguagePicker(sidebar: true), Row(X(7), Txt("v" + App.ProductVersion, 11, "#A3AAC7"))));
        DockPanel.SetDock(bottom, Dock.Bottom); dock.Children.Add(bottom);
        var recent = Col();
        foreach (var r in temporaryRuns.Select(HistoryEntry.From).Concat(records.Recent()).OrderByDescending(r => r.Created))
        {
            var on = view == View.Run && selected?.Id == r.Id;
            bool temp = r.Storage == HistoryMode.Temporary;
            bool activeRow = r.Status is Step.Queued or Step.Running;
            bool favorite = !temp && marks.For(r.Id).Starred;
            var glyph = Symbol(temp ? "\uE72E" : r.Status == Step.Queued ? "\uE8FD" : activeRow ? "\uE916" :
                favorite ? "\uE735" : r.Offline ? "\uE770" : "\uE8F2", 13, activeRow ? "#77EBD0" : favorite ? "#FFCF70" : "#9298B4");
            var title = temp ? T("临时会话", "Temporary") + " · " + r.Created.ToString("HH:mm:ss") :
                prefs.HideRecentTitles ? HistoryTime(r.Created) : marks.Title(r.Id, r.Title);
            var line = Spread(Row(glyph, X(10)), Txt(title, 12.5, on ? White : "#C7CBDB"), true);
            var b = Click(line, () => Safe(() => Go(View.Run, temp ? temporaryRuns.Single(x => x.Id == r.Id) : records.Open(r.Id))),
                on ? "#32334A" : Clear, Clear, 11, 8);
            b.ToolTip = temp || prefs.HideRecentTitles ? title : title + "\n" + HistoryTime(r.Created) + "   ·   " + r.Summary.Caption + "\n" + r.Members;
            AutomationProperties.SetName(b, title);
            AutomationProperties.SetAutomationId(b, "Recent." + r.Id);
            recent.Children.Add(b);
        }
        if (records.LastContention is { Recovered: false })
            recent.Children.Add(Txt(T("索引正忙，稍后刷新", "Index busy. Refresh shortly."), 12, "#FFCF70", false, true));
        else if (records.Count == 0 && temporaryRuns.Count == 0)
        {
            var empty = Txt(T("暂无协作记录", "No sessions yet"), 12, "#A3AAC7");
            empty.Margin = new Thickness(12, 6, 10, 0); recent.Children.Add(empty);
        }
        dock.Children.Add(Scroll(recent)); side.Child = dock;
    }
    private ComboBox LanguagePicker(bool sidebar = false)
    {
        string title = T("界面语言", "Language");
        var picker = Pick(["简体中文", "English"], Zh ? 0 : 1, i => SetLanguage(i == 0), title);
        picker.Name = sidebar ? "SidebarLanguage" : "SettingsLanguage";
        AutomationProperties.SetAutomationId(picker, picker.Name);
        picker.Style = (Style)FindResource("LanguagePicker");
        picker.ToolTip = title + " · " + picker.SelectedItem;
        if (sidebar)
        {
            picker.Background = Paint("#292B45");
            picker.BorderBrush = Paint("#40435D");
            picker.Foreground = Paint("#EAEAF7");
            picker.FontSize = 12.5;
        }
        else picker.Width = 154;
        return picker;
    }
    private void SetLanguage(bool chinese)
    {
        if (chinese == Zh) return;
        popTimer.Stop();
        toast.Visibility = Visibility.Collapsed;
        bool prior = prefs.Chinese;
        prefs.Chinese = chinese;
        try { SavePrefs(); }
        catch (InvalidOperationException e)
        {
            prefs.Chinese = prior;
            Draw(true);
            Notify(e.Message);
            return;
        }
        Zh = chinese;
        if (sample && draft.Text == demoText) draft.Text = demoText = Offline.Sample;
        Draw(true);
    }
    private void PositionDialog()
    {
        if (layer.Child is not Border card) return;
        // Keep the title-bar commands reachable without drawing them on top
        // of a wide modal when the window is resized.
        card.Margin = ActualWidth - card.Width < 296 ? new Thickness(24, 54, 24, 20) : new Thickness(24);
        fitDialog?.Invoke();
    }
    private void Modal(string heading, UIElement content, UIElement? footer = null, double width = 510, Action? cancel = null,
        FrameworkElement? focus = null, Action? fit = null)
    {
        refreshAmendment = null;
        StopReadingModels();
        EndDictation();
        popTimer.Stop();
        toast.Visibility = Visibility.Collapsed;
        if (layer.Visibility != Visibility.Visible)
            priorFocus = Keyboard.FocusedElement is UIElement focused && IsAncestorOf(focused) ? new(focused) : null;
        lastCancel = cancel; fitDialog = fit;
        refreshSteps = null; refreshStepTimes = null; dialogQuery = null;
        var title = Spread(Txt(heading, 19, Ink, true), IconBtn("\uE711", T("关闭", "Close"), CancelDialog));
        var panel = new DockPanel { LastChildFill = true };
        var header = Col(title, Space(15)); DockPanel.SetDock(header, Dock.Top); panel.Children.Add(header);
        if (footer != null)
        {
            var foot = Col(Space(20), footer); DockPanel.SetDock(foot, Dock.Bottom); panel.Children.Add(foot);
        }
        var scroll = Scroll(content); panel.Children.Add(scroll);
        var card = Box(panel, White, 18, 24, Clear);
        card.Width = width; card.VerticalAlignment = VerticalAlignment.Center; card.HorizontalAlignment = HorizontalAlignment.Center;
        card.SetValue(KeyboardNavigation.TabNavigationProperty, KeyboardNavigationMode.Cycle);
        layer.Child = card; layer.Visibility = Visibility.Visible;
        PositionDialog();
        body.IsEnabled = false; side.IsEnabled = false;
        card.Loaded += (_, _) =>
        {
            if (card == layer.Child && focus?.Focus() != true) card.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
        };
    }
    private void CloseDialog()
    {
        refreshAmendment = null;
        StopReadingModels();
        EndDictation();
        exerciseStop?.Cancel();
        indexVerification?.Cancel();
        StopAdviceRead();
        CancelRuleHistory();
        lastCancel = null; fitDialog = null; refreshDetail = null; refreshFragment = null; refreshQueue = null; refreshQueueMove = null;
        refreshSteps = null; refreshStepTimes = null; dialogQuery = null;
        layer.Visibility = Visibility.Collapsed; layer.Child = null; body.IsEnabled = side.IsEnabled = true;
        if (priorFocus?.TryGetTarget(out var target) == true && target.IsVisible && target.IsEnabled) target.Focus();
        priorFocus = null;
    }
    private void CancelDialog() { var cancel = lastCancel; CloseDialog(); cancel?.Invoke(); }
    private StackPanel Buttons(params UIElement[] buttons)
    {
        var items = Row(buttons); items.HorizontalAlignment = HorizontalAlignment.Right;
        foreach (FrameworkElement b in items.Children) b.Margin = new Thickness(8, 0, 0, 0);
        return items;
    }
    private void Confirm(string heading, UIElement details, string label, Action yes, bool danger = false) =>
        Modal(heading, details, Buttons(Btn(T("取消", "Cancel"), CancelDialog, style: "quiet"), Btn(label, () => Safe(() => { CloseDialog(); yes(); }), style: danger ? "danger" : "main")));
    private void AskDiscard(Action then) => ProtectDraft(then);
    private void NewTask() => AskDiscard(() => { ResetDraft(); Go(View.Compose); composer?.Focus(); });
    private TextBox? pageQuery;
    internal void Shortcut(KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (e.IsRepeat && (key is Key.Escape || (Keyboard.Modifiers == ModifierKeys.Control && key is Key.M or Key.J or Key.OemPeriod)))
        { e.Handled = true; return; }
        if (HandleShortcut(key, Keyboard.Modifiers)) e.Handled = true;
    }

    internal bool HandleShortcut(Key key, ModifierKeys modifiers)
    {
        if (modifiers == ModifierKeys.Control && key == Key.OemPeriod && (queue.Busy || voice?.Listening == true || assistant != null))
        { Interrupt(); return true; }
        if (layer.Visibility == Visibility.Visible)
        {
            if (modifiers == ModifierKeys.Control && key == Key.M && voice != null) { voice.Toggle(); return true; }
            if (key == Key.Escape) { CancelDialog(); return true; }
            if (key == Key.F && modifiers == ModifierKeys.Control && dialogQuery != null)
            { dialogQuery.Focus(); dialogQuery.SelectAll(); return true; }
            return false;
        }
        if (modifiers == ModifierKeys.None && key == Key.F1) { ShowShortcuts(); return true; }
        if (key == Key.Escape && modifiers == ModifierKeys.None && assistant != null)
            return assistant.Guide.Shortcut(key, modifiers);
        if (modifiers == ModifierKeys.Alt && key == Key.Left && view == View.Run && historyReturn.HasValue)
        { Go(View.History); return true; }
        if (modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && key == Key.Enter && view == View.Compose && CanDelegate)
        { DelegateBrief(); return true; }
        if (modifiers != ModifierKeys.Control) return false;
        switch (key)
        {
            case Key.N: NewTask(); break;
            case Key.OemComma: Go(View.Settings); break;
            case Key.K: Safe(QuickFind); break;
            case Key.J: Safe(OpenDesk); break;
            case Key.M when view == View.Compose: Dictate(); break;
            case Key.F when view == View.History: FocusHistorySearch(); break;
            case Key.F when view == View.Run && selected is { } run:
                Safe(() => OpenReader(run, search: true)); break;
            case Key.F when pageQuery is { IsEnabled: true } query && IsAncestorOf(query):
                query.BringIntoView(); query.Focus(); query.SelectAll(); break;
            case Key.S when view == View.Compose: Safe(() => SaveDraft(draft)); break;
            case Key.Enter when view == View.Compose: RequestRun(); break;
            case Key.H: Go(View.History); break;
            case Key.L: OpenActivity(); break;
            default: return false;
        }
        return true;
    }
    internal Func<bool>? HideInTray { get; set; }
    internal void ReturnFromTray()
    {
        if (!inTray) return;
        inTray = false;
        if (active != null) clock.Start();
        refreshFragment?.Invoke();
        refreshDetail?.Invoke();
        refreshQueue?.Invoke();
        Draw(true);
        RefreshWaiting();
    }
    internal void RequestExit(Window host)
    {
        if (quitting || stopping) return;
        if (!queue.Busy) { host.Close(); return; }
        CloseDialog();
        Confirm(T("停止并退出？", "Stop and exit?"), Txt(T("将撤回全部排队任务并停止本机执行。远程服务可能仍会计费。",
            "All queued sessions will be withdrawn and local work stopped. Remote charges may continue."), 14, Muted, false, true), T("停止并退出", "Stop and exit"), async () =>
        {
            stopping = true;
            host.IsEnabled = false;
            try
            {
                queue.StopAll();
                // A client may ignore cancellation. Keep its bounded grace
                // period, but always finish local saves before checking them.
                await Task.WhenAll(queue.WithdrawalCompletion, Task.WhenAny(queue.Completion, Task.Delay(4500)));
            }
            finally { stopping = false; host.IsEnabled = true; }
            if (records.HasUnsaved) { WarnUnsavedExit(host); return; }
            ProtectDraft(() => { quitting = true; host.Close(); }, true);
        }, true);
    }
    private void WarnUnsavedExit(Window host)
    {
        CloseDialog();
        int count = records.Unsaved().Length;
        var warning = Txt(T($"有 {count} 条结果尚未保存。退出会丢失这些更改。可恢复原目录后重新保存，或在偏好设置中另存到新目录。",
            $"{count} sessions have unsaved results. Exiting will lose these changes. Restore the folder and save again, or save to a new folder in Settings."), 14, Ink, false, true);
        Modal(T("仍有未保存的结果", "Unsaved results"), warning, Buttons(
            Btn(T("取消", "Cancel"), CancelDialog, style: "quiet"),
            Btn(T("另存到新目录", "Save to new folder"), () => { Go(View.Settings); EditHistoryFolder(false); }, style: "main"),
            Btn(T("放弃并退出", "Discard and exit"), () => ProtectDraft(() => { quitting = true; host.Close(); }, true), style: "danger")));
    }
    internal void OnClosing(Window host, CancelEventArgs e)
    {
        StopReadingModels();
        if (voice?.Listening == true) voice.Stop();
        if (quitting) return;
        if (stopping) { e.Cancel = true; return; }
        if (!queue.Busy)
        {
            if (records.HasUnsaved) { e.Cancel = true; WarnUnsavedExit(host); return; }
            if ((sample && draft.Text != demoText && !string.IsNullOrWhiteSpace(draft.Text)) ||
                (sample ? beforeSample : draft) is { } work && Dirty(work))
            {
                e.Cancel = true;
                ProtectDraft(() => { quitting = true; host.Close(); }, true);
            }
            return;
        }
        e.Cancel = true;
        queue.Checkpoint();
        if (HideInTray?.Invoke() == true)
        {
            inTray = true;
            clock.Stop();
            return;
        }
        RequestExit(host);
    }
}
