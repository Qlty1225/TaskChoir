using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Shell;
using System.Windows.Threading;
using static TaskChoir.Ui;
using static TaskChoir.Words;

namespace TaskChoir;

internal sealed record DeskSetup(Agent[] Members, string Folder, string? Coordinator = null);

internal sealed partial class DeskPanel : UserControl, IDisposable
{
    private readonly Func<DeskSetup> roster;
    private DeskSetup setup;
    private readonly DeskTalk talk;
    private readonly DeskScreen screen;
    private readonly VoiceInput voice;
    private readonly TextBox question = Input("", T("助手问题", "Ask the assistant"), DeskProposal.Limit, true);
    private readonly TextBlock hint = Txt("", 12, Muted, true, true);
    private readonly TextBlock activity = Txt("", 12.5, Mint, true);
    private readonly Border account = new(), picture = new(), replies = new(), page = new();
    private readonly CheckBox previous = new()
    {
        Content = T("带上上轮问答文字", "Include last exchange"),
        FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed
    };
    private readonly DispatcherTimer monitor = new() { Interval = TimeSpan.FromMilliseconds(450) };
    private readonly DockPanel main = new();
    private readonly Button check, team, snip, interrupt;
    private Button? delegateButton;
    private readonly ScrollViewer middle;
    private readonly StackPanel start;
    private Agent? original;
    private Func<Agent>? choice;
    private DeskProposal? review;
    private bool closed;
    private bool global;
    private bool masking;
    private long? escape;
    internal bool HasWork => talk.Busy || voice.Listening || screen.Live || screen.Picking || review != null ||
        inspecting || voiceReview || Speaking || chat != null || Navigating;
    internal bool Listening => voice.Listening;
    internal bool IsSelecting => screen.Picking;
    internal void PinPreview(ScreenPoint point)
    {
        if (HasWork || closed || masking) return;
        screen.Pin(point);
        Note(screen.Attached ? T("已标出关注点。确认时将附上它在图中的坐标。", "Marked. Review includes the location in this image.") :
            T("已在旧图上标记。需要发送时点「再附上」。", "Marked locally. Use Attach again to include it."));
    }
    internal bool HasQuestion => !string.IsNullOrWhiteSpace(question.Text);
    internal bool TransferringQuestion(string value) => value == question.Text;
    internal event Action? BeforeListening;
    internal event Action? ClosePanel, Minimize, Configure, InterruptTeam;
    internal event Action<string>? BringToTeam;
    internal event Action<string>? ReviewWithLead;

    internal DeskPanel(Func<DeskSetup> options, IRunner runner, Func<IDictation> microphone,
        IScreenCapture capture, Action<bool> hideHost, Func<ScreenArea, bool> overlaps, TimeSpan? settle = null)
    {
        roster = options;
        setup = options();
        talk = new DeskTalk(runner);
        screen = new DeskScreen(capture, hideHost, overlaps, settle);
        voice = new VoiceInput(question, microphone, TakeOver);
        FontFamily = Ui.Font;
        FontSize = 14;
        Foreground = Paint(Ink);
        Background = Paint(CanvasColor);
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;
        question.Name = "DeskQuestion"; question.MinHeight = 66; question.MaxHeight = 120;
        question.FontSize = 15;
        question.Padding = new Thickness(10, 8, 10, 8);
        hint.Name = "DeskNotice"; activity.Name = "DeskStatus";
        AutomationProperties.SetLiveSetting(hint, AutomationLiveSetting.Polite);
        AutomationProperties.SetLiveSetting(activity, AutomationLiveSetting.Polite);
        interrupt = Btn(T("打断并接管", "Interrupt"), TakeOver, "\uE71A", "danger", true);
        interrupt.Name = "DeskInterrupt";
        var brand = Row(Logo(26), X(9), Txt(T("桌面助手", "Desktop assistant"), 15, White, true));
        var caption = Row(IconBtn("\uE921", T("最小化助手", "Minimize assistant"), () => Minimize?.Invoke(), "dark"),
            IconBtn("\uE8BB", T("关闭助手", "Close assistant"), () => ClosePanel?.Invoke(), "dark"));
        WindowChrome.SetIsHitTestVisibleInChrome(caption, true);
        var title = Box(Spread(brand, caption), Navy, 0, 0, Clear);
        title.Height = 45;
        title.Padding = new Thickness(15, 0, 5, 0);
        var controls = Box(Spread(activity, interrupt), White, 0, 0, Clear);
        controls.Padding = new Thickness(16, 8, 13, 8);
        var host = new DockPanel();
        DockPanel.SetDock(title, Dock.Top); host.Children.Add(title);
        DockPanel.SetDock(controls, Dock.Top); host.Children.Add(controls);
        var news = Box(hint, White, 0, 0, Clear);
        news.Padding = new Thickness(16, 4, 16, 10);
        DockPanel.SetDock(news, Dock.Bottom); host.Children.Add(news);
        host.Children.Add(page);
        Content = host;
        start = Welcome();
        middle = Scroll(Col(account, Space(10), start, picture, replies));
        middle.Margin = new Thickness(14, 12, 14, 8);

        snip = Btn(T("看屏幕", "Screen"), () => SelectArea(false), "\uE7F4", "soft", true);
        snip.ToolTip = T("框选一块屏幕，在本机预览", "Select an area for local preview") + "  ·  Ctrl+Shift+S";
        team = Btn(T("交给团队", "To team"), () => Transfer(question.Text), "\uE716", "quiet", true);
        team.ToolTip = T("只把问题文字带到协作台，稍后确认发送", "Move the question text to the workspace for review");
        check = Btn(T("预览发送", "Review"), Review, "\uE724", "main", true);
        check.ToolTip = T("核对收件人和本次内容", "Check recipient and content") + "  ·  Ctrl+Enter";
        var tray = Box(Col(voice.Panel, Space(7),
            Hint(question, T("说说你想做什么，或在这里打字…", "Say what you need or type here…"), 10, 8),
            previous, Space(8), talkControls), White, 0, 12, Clear);
        ordinary = Spread(Row(snip, X(3), team), check);
        talkControls.Child = ordinary;
        InitConversation();
        previous.Margin = new Thickness(2, 7, 0, 0);
        DockPanel.SetDock(tray, Dock.Bottom);
        main.Children.Add(tray);
        DockPanel.SetDock(teamStrip, Dock.Top);
        main.Children.Add(teamStrip);
        main.Children.Add(middle);
        page.Child = main;
        screen.Changed += RedrawImage;
        screen.Warning += message => Note(message, true);
        voice.Changed += Status;
        voice.BeforeListening += () => BeforeListening?.Invoke();
        question.TextChanged += (_, _) => Status();
        monitor.Tick += (_, _) => Status();
        SetRoster();
        Status();
        Note(T("临时对话  ·  关闭后清空，确认前不发送。", "Temporary chat. Review before sending. Cleared on close."));
    }

    private StackPanel Welcome()
    {
        var title = Txt(T("今天想一起做什么？", "What can I help with?"), 19, Ink, true, true);
        var text = Txt(T("说出目标，或框选屏幕上遇到问题的地方。我会根据你确认的内容给出下一步建议。",
            "Describe your goal or select part of your screen. Get the next step after reviewing what to share."), 13, Muted, false, true);
        var guide = Box(Col(Row(Symbol("\uE720", 18, Violet), X(9), Symbol("\uE7F4", 18, Violet)), Space(12), title, Space(8), text),
            White, 14, 18);
        var panel = Col(guide);
        if (setup.Coordinator != null)
        {
            delegateButton = Btn(T("交给主控", "Delegate"), () => Transfer(question.Text, true), "\uE8AB", "soft", true);
            delegateButton.ToolTip = T("只带回文字，在协作台确认范围", "Review the team and goal in the workspace. Text only.") +
                "  ·  Ctrl+Shift+Enter";
            panel.Children.Add(Space(9));
            panel.Children.Add(Spread(Txt(T("只把目标文字带到协作台，确认后由主控分工。",
                "Review the text goal and team before delegation."), 12, Muted, false, true), Row(X(9), delegateButton)));
        }
        return panel;
    }

    private void Note(string message, bool error = false)
    {
        hint.Foreground = Paint(error ? Red : Muted);
        hint.Text = message;
    }

    internal void SetGlobal(bool available)
    {
        global = available;
        if (!available) Note(T("全局打断键不可用。请在应用内按 Ctrl+. 或点「打断并接管」。",
            "Global shortcut unavailable. Use Ctrl+. in TaskChoir or click Interrupt."), true);
        Status();
    }

    private void Status()
    {
        if (closed) return;
        bool editing = review == null && !screen.Picking && !voiceReview && !inspecting && chat == null && !Speaking && !Navigating;
        bool ready = editing && !talk.Busy && !voice.Listening && !string.IsNullOrWhiteSpace(question.Text);
        team.IsEnabled = ready;
        if (delegateButton != null) delegateButton.IsEnabled = ready;
        check.IsEnabled = ready && original != null;
        snip.IsEnabled = editing && !voice.Listening && !talk.Busy;
        account.IsEnabled = !talk.Busy && chat == null && !Speaking;
        openVoice.IsEnabled = editing && !talk.Busy && !voice.Listening && original != null;
        picture.IsEnabled = chat == null && !Speaking;
        if (chat != null) ConversationStatus();
        start.Visibility = screen.Frame == null && talk.Last == null && !talk.Busy ? Visibility.Visible : Visibility.Collapsed;
        string keys = global ? "Ctrl+Alt+." : "Ctrl+.";
        string state = screen.Picking ? T("正在框选", "Selecting") :
            Navigating ? T("本机定位", "Local guide") :
            screen.Live ? T("仅本机实时预览", "Local live view") :
            talk.Trace?.Data is { } data ? (data.Submitted == null ? T("正在连接", "Connecting") :
                data.FirstTextAt != null ? T("正在接收", "Receiving") : T("等待答复", "Waiting")) +
                $"  {(int)(DateTimeOffset.UtcNow - data.Started).TotalSeconds}s" :
            Speaking ? T("正在朗读", "Speaking") :
            voice.Listening ? T("麦克风开启", "Mic on") :
            review != null || voiceReview ? T("等待你确认", "Review") :
            screen.Attached ? T("本机预览", "Local preview") : T("由你控制", "In your control");
        activity.Text = state + "   ·   " + keys;
        activity.ToolTip = interrupt.ToolTip = (global ?
            T("助手打开期间，全局快捷键可打断助手、停止任务并暂停队列", "Global shortcut while open. Interrupt assistant and session and hold queue") :
            T("全局快捷键不可用。请在应用内打断助手和任务，暂停队列", "Global shortcut unavailable. Interrupt in this app and hold the queue")) + "  ·  " + keys;
        activity.Foreground = Paint(talk.Busy || screen.Live || voice.Listening ? Violet : Mint);
    }

    private void SetRoster()
    {
        if (setup.Members.Length == 0)
        {
            original = null; choice = null;
            account.Child = Box(Col(Txt(T("选择一个能回答的成员", "Choose an agent"), 14, Ink, true),
                Space(5), Txt(T("你仍可在本机听写和预览画面。", "Local dictation and preview are available."), 12, Muted, false, true),
                Space(8), Btn(T("配置成员", "Set up an agent"), () => Configure?.Invoke(), "\uE710", "soft", true)), White, 11, 12);
            return;
        }
        var options = new Border();
        var label = Txt("", 12, Muted);
        var adjust = Btn(T("模型与推理", "Model"), () =>
        {
            options.Visibility = options.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        }, style: "link", small: true);
        void Select(int n)
        {
            original = setup.Members[n];
            var member = original;
            var id = Input(member.Model, T("模型 ID", "Model ID"), 160);
            var effort = Workbench.EffortSelector(member, id, true);
            var level = (ComboBox)effort.Field;
            Agent Selected() => member with { Model = id.Text.Trim(), Effort = effort.Selected() };
            var select = Workbench.ModelSelector(member, id, member.IsApi ? "Model ID" : T("客户端默认", "Client default"));
            options.Child = Col(Space(8), select, Space(8), Spread(Txt(T("推理强度", "Effort"), 12.5, Muted, true), effort.Field));
            options.Visibility = Visibility.Collapsed;
            void Refresh()
            {
                choice = level.SelectedIndex < 0 ? null : Selected;
                if (choice == null) options.Visibility = Visibility.Visible;
                label.ToolTip = label.Text = choice == null
                    ? T("当前推理档位不可用，请重新选择。", "The current effort is unavailable. Choose a new level.")
                    : Workbench.RequestLabel(choice());
                ContextOption(false);
            }
            id.TextChanged += (_, _) => Refresh();
            level.SelectionChanged += (_, _) => Refresh();
            Refresh();
        }
        var picker = Pick(setup.Members.Select(m => m.Label + "  ·  " + m.Transport), 0, Select, T("助手成员", "Assistant member"));
        picker.Name = "DeskMember";
        Select(0);
        account.Child = Col(Spread(picker, adjust), Space(4), label, options);
    }

    private void ContextOption(bool include)
    {
        bool valid = talk.Last is { } prior && prior.Receiver == choice?.Invoke() && prior.Folder == setup.Folder &&
            prior.Text.Length <= DeskProposal.Limit && !SensitiveText.Detected(prior.Text) && !SensitiveText.Detected(prior.Question);
        previous.Visibility = valid ? Visibility.Visible : Visibility.Collapsed;
        previous.IsChecked = valid && include;
    }

    private bool CheckCurrent()
    {
        var latest = roster();
        if (original != null && latest.Members.Contains(original) && latest.Folder == setup.Folder) return true;
        Back();
        setup = latest;
        SetRoster();
        Note(T("连接或工作目录已变化。请重新检查成员和内容。", "Connection or folder changed. Review the member and content again."), true);
        return false;
    }

    private void Transfer(string text, bool delegateGoal = false)
    {
        if (closed || voice.Listening || talk.Busy || Speaking || screen.Picking || string.IsNullOrWhiteSpace(text)) return;
        if (SensitiveText.Detected(text) || text.Length > TextLimits.Brief)
        {
            Note(T("请检查凭据或文字长度，再带回协作台。", "Check for credentials or excessive length before moving this text."), true);
            return;
        }
        screen.Freeze();
        if (delegateGoal) ReviewWithLead?.Invoke(text);
        else BringToTeam?.Invoke(text);
    }

    internal void SuspendMedia()
    {
        if (closed) return;
        if (Navigating) DismissNavigation();
        EndConversation();
        StopPlayback();
        if (voice.Listening) voice.Stop();
        screen.Clear();
        if (review != null || inspecting || voiceReview) Back();
        if (!talk.Busy) RenderReply();
        Note(T("麦克风已关闭，画面已清除。", "Microphone off. Image cleared."));
    }

    internal void TakeOver()
    {
        if (closed) return;
        CancelSide();
        InterruptTeam?.Invoke();
    }

    internal void CancelSide(bool includeTeam = true)
    {
        if (closed) return;
        talk.Stop();
        monitor.Stop();
        RestoreQuestion();
        RenderReply();
        SuspendMedia();
        Status();
        Note(includeTeam ? T("已接管。已请求停止当前调用并暂缓排队任务，外部请求仍可能计费。", "In your control. Stop requested and queue held. External charges may continue.") :
            T("已停止助手，团队队列未改变。外部请求仍可能计费。", "Assistant stopped. Team queue unchanged. External charges may continue."));
    }

    internal bool Shortcut(Key key, ModifierKeys modifiers)
    {
        if (closed) return false;
        if (key != Key.Escape) escape = null;
        if (key == Key.OemPeriod && (modifiers == ModifierKeys.Control || modifiers == (ModifierKeys.Control | ModifierKeys.Alt)))
        { TakeOver(); return true; }
        if (key == Key.Escape && modifiers == ModifierKeys.None)
        {
            var stamp = VoiceClock.GetTimestamp();
            if (escape.HasValue && VoiceClock.GetElapsedTime(escape.Value, stamp) <= TimeSpan.FromMilliseconds(650))
            {
                escape = null;
                TakeOver();
                ClosePanel?.Invoke();
                return true;
            }
            escape = stamp;
            if (Navigating) StopNavigation();
            else if (review != null || inspecting || voiceReview) Back();
            else if (voice.Listening || screen.Live || screen.Picking || talk.Busy || Speaking || chat != null) CancelSide(false);
            else if (screen.Frame != null) screen.Clear();
            else return false;
            return true;
        }
        if (review != null || screen.Picking || inspecting || voiceReview || Navigating) return false;
        if (modifiers == ModifierKeys.Control && key == Key.M) { voice.Toggle(); return true; }
        if (modifiers == ModifierKeys.Control && key == Key.Enter && check.IsEnabled) { Review(); return true; }
        if (modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && key == Key.Enter && delegateButton?.IsEnabled == true)
        { Transfer(question.Text, true); return true; }
        if (modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && key == Key.S && snip.IsEnabled)
        { SelectArea(false); return true; }
        return false;
    }

    public void Dispose()
    {
        if (closed) return;
        closed = true;
        DismissNavigation();
        chat = null;
        duration.Stop();
        StopPlayback();
        monitor.Stop();
        talk.Clear();
        screen.Dispose();
        voice.Dispose();
        question.Clear();
        question.IsUndoEnabled = false;
        review = null;
        picture.Child = replies.Child = account.Child = page.Child = null;
    }
}
