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

internal enum View { Compose, Agents, Teams, History, Run, Settings }

internal sealed partial class Workbench : UserControl
{
    private readonly Store store;
    private readonly Settings prefs;
    private readonly List<Session> records;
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
    private Session? selected, active;
    private Conductor? engine;
    private Task? execution;
    private readonly IRunner runner;
    private bool quitting;
    private TextBox? composer;
    private Action? lastCancel;
    private readonly Dictionary<string, Agent> byId = [];
    internal Workbench(Store local, Settings settings, IRunner? executor = null)
    {
        store = local; prefs = settings; runner = executor ?? new AgentRunner();
        Zh = prefs.Chinese;
        FontFamily = Ui.Font; FontSize = 14; Foreground = Paint(Ink); Background = Paint(CanvasColor);
        UseLayoutRounding = true; SnapsToDevicePixels = true; TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        records = store.Load(); Reindex();
        ResetDraft();
        var main = Spread(side, body, true);
        side.Width = 206;
        WindowChrome.SetIsHitTestVisibleInChrome(caption, true);
        WindowChrome.SetIsHitTestVisibleInChrome(layer, true);
        surface.Children.Add(main); surface.Children.Add(layer); surface.Children.Add(caption); surface.Children.Add(toast); Content = surface;
        popTimer.Tick += (_, _) => { toast.Visibility = Visibility.Collapsed; popTimer.Stop(); };
        clock.Tick += (_, _) => { foreach (var p in timers) p.Value.Text = p.Key.Duration; };
        SizeChanged += (_, _) => side.Width = ActualWidth < 1100 ? 174 : 210;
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
        catch (Exception e)
        {
            Notify(e is InvalidOperationException or ArgumentException or InvalidDataException or DirectoryNotFoundException ? e.Message :
                T("操作未完成，请检查本机文件与权限。", "Action failed. Check local files and permissions.") + " (" + e.GetType().Name + ")");
        }
    }
    private void SavePrefs() => store.Write(prefs);
    private void DefaultTeam()
    {
        draft.Seats = prefs.Agents.Where(a => !a.Local && a.Ready).Take(3).Select(a => new Seat(a.Id, a.Role)).ToList();
    }
    private void Go(View page, Session? run = null)
    {
        if (layer.Visibility == Visibility.Visible) CloseDialog();
        if (run != null) selected = run;
        view = page; Draw();
    }
    private void Draw(bool preserve = false)
    {
        double offset = preserve ? (currentScroll?.VerticalOffset ?? 0) : 0;
        timers.Clear(); composer = null;
        Sidebar();
        string title = view switch
        {
            View.Compose => T("协作台", "Workspace"),
            View.Agents => T("成员与连接", "Connections"),
            View.Teams => T("团队预设", "Teams"),
            View.History => T("任务记录", "History"),
            View.Run => T("任务详情", "Session"),
            _ => T("偏好设置", "Settings")
        };
        FrameworkElement toolbar = view == View.Compose ? ComposeBar() : Btn(T("新建任务", "New task"), NewTask, "\uE710", "main", true);
        toolbar.VerticalAlignment = VerticalAlignment.Center;
        WindowChrome.SetIsHitTestVisibleInChrome(toolbar, true);
        UpdateCaption(Window.GetWindow(this)?.WindowState ?? WindowState.Normal);
        var header = Box(Spread(Txt(title, 17, Ink, true), toolbar), CanvasColor, 0, 0, Clear);
        header.Height = 56;
        header.Padding = new Thickness(30, 0, 158, 0);
        UIElement panel = view switch
        {
            View.Compose => Compose(),
            View.Agents => Connections(),
            View.Teams => TeamPage(),
            View.History => HistoryPage(),
            View.Run when selected != null => ResultPage(selected),
            _ => Preferences()
        };
        var inner = new Border { Child = panel, Padding = new Thickness(29, 20, 29, 25), MaxWidth = 1250 };
        currentScroll = Scroll(inner);
        var page = new DockPanel();
        DockPanel.SetDock(header, Dock.Top); page.Children.Add(header); page.Children.Add(currentScroll);
        body.Child = page;
        if (offset > 0) currentScroll.ScrollToVerticalOffset(offset);
    }
    private ScrollViewer? currentScroll;
    internal void UpdateCaption(WindowState state)
    {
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
            zoom, WindowButton("CloseWindow", T("关闭窗口", "Close window"), "\uE8BB", SystemCommands.CloseWindow));
    }
    private void Sidebar()
    {
        var dock = new DockPanel { Margin = new Thickness(13, 19, 13, 15) };
        void Top(UIElement e) { DockPanel.SetDock(e, Dock.Top); dock.Children.Add(e); }
        var logo = Row(Logo(34), X(10), Txt("TaskChoir", 21, White, true));
        logo.Margin = new Thickness(9, 0, 0, 24); Top(logo);
        var newTask = Btn(T("新建任务", "New task"), NewTask, "\uE710", "main"); newTask.Height = 43; Top(newTask);
        Top(Space(20));
        Button Nav(View page, string text, string glyph)
        {
            bool on = page == view;
            var color = on ? White : "#B7BBD1";
            var b = Click(Row(Symbol(glyph, 16, on ? "#BCB5FF" : color), X(12), Txt(text, 14, color, on)), () => Go(page), on ? "#34344F" : Clear, Clear, 13, 9);
            b.Height = 43; AutomationProperties.SetName(b, text); return b;
        }
        Top(Nav(View.Compose, T("协作台", "Workspace"), "\uE80F"));
        Top(Nav(View.Agents, T("成员与连接", "Connections"), "\uE716"));
        Top(Nav(View.Teams, T("团队预设", "Teams"), "\uE8F1"));
        Top(Nav(View.History, T("任务记录", "History"), "\uE81C"));
        Top(Space(18)); Top(Rule("#36384C")); Top(Space(19));
        var head = Txt(T("最近协作", "RECENT"), 11.5, "#949AB7", true); head.Margin = new Thickness(12, 0, 0, 8); Top(head);
        var bottom = Col(Space(10), Rule("#36384C"), Space(9), Nav(View.Settings, T("偏好设置", "Settings"), "\uE713"),
            Space(4), Spread(LanguagePicker(sidebar: true), Row(X(7), Txt("v" + App.ProductVersion, 11, "#A3AAC7"))));
        DockPanel.SetDock(bottom, Dock.Bottom); dock.Children.Add(bottom);
        var recent = Col();
        foreach (var r in records.Take(15))
        {
            var on = view == View.Run && selected == r;
            var glyph = Symbol(r.Active ? "\uE916" : r.Offline ? "\uE770" : "\uE8F2", 13, r.Active ? "#77EBD0" : "#9298B4");
            var line = Spread(Row(glyph, X(10)), Txt(r.Title, 12.5, on ? White : "#C7CBDB"), true);
            var b = Click(line, () => Go(View.Run, r), on ? "#32334A" : Clear, Clear, 11, 8); b.ToolTip = r.Title;
            recent.Children.Add(b);
        }
        if (records.Count == 0)
        {
            var empty = Txt(T("完成首次协作后，任务会显示在这里。", "Your recent sessions will appear here."), 12, "#969DB9", false, true);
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
        prefs.Chinese = Zh = chinese;
        Safe(SavePrefs);
        if (sample && draft.Text == demoText) draft.Text = demoText = Offline.Sample;
        Draw(true);
    }
    private void Modal(string heading, UIElement content, UIElement? footer = null, double width = 510, Action? cancel = null)
    {
        lastCancel = cancel;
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
        card.Margin = new Thickness(24);
        layer.Child = card; layer.Visibility = Visibility.Visible;
        body.IsEnabled = false; side.IsEnabled = false;
        card.Loaded += (_, _) => card.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
    }
    private void CloseDialog()
    {
        lastCancel = null; layer.Visibility = Visibility.Collapsed; layer.Child = null; body.IsEnabled = side.IsEnabled = true;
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
    private void AskDiscard(Action then)
    {
        if ((string.IsNullOrWhiteSpace(draft.Text) || sample && draft.Text == demoText)) then();
        else Confirm(T("替换当前草稿？", "Replace this draft?"), Txt(T("尚未提交的输入将被清空。", "Your unsent text will be cleared."), 14, Muted, false, true), T("继续", "Continue"), then);
    }
    private void NewTask() => AskDiscard(() => { ResetDraft(); Go(View.Compose); composer?.Focus(); });
    internal void Shortcut(KeyEventArgs e)
    {
        if (layer.Visibility == Visibility.Visible) { if (e.Key == Key.Escape) { e.Handled = true; CancelDialog(); } return; }
        if (Keyboard.Modifiers != ModifierKeys.Control) return;
        if (e.Key == Key.N) { NewTask(); e.Handled = true; }
        else if (e.Key == Key.Enter && view == View.Compose) { RequestRun(); e.Handled = true; }
        else if (e.Key == Key.H) { Go(View.History); e.Handled = true; }
    }
    internal void OnClosing(Window host, CancelEventArgs e)
    {
        if (quitting || execution == null || execution.IsCompleted) return;
        e.Cancel = true;
        Confirm(T("停止并退出？", "Stop and exit?"), Txt(T("仍有任务在运行。退出会停止本机执行，远程服务可能仍会计费。", "Work is still running. Exiting stops local work, but remote charges may continue."), 14, Muted, false, true), T("停止并退出", "Stop and exit"), async () =>
        {
            quitting = true; engine?.StopAll();
            await Task.WhenAny(execution, Task.Delay(4500)); host.Close();
        }, true);
    }
}
