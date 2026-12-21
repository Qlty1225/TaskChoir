using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Shell;
using static TaskChoir.Words;

namespace TaskChoir;

// Register one fixed chord only for the lifetime of the optional side window.
// There is no keyboard hook and no access to other input.
internal sealed class DeskHotkey : IDisposable
{
    private const int Id = 0x496D, Message = 0x0312;
    private readonly HwndSource source;
    private readonly Action stop;
    private bool registered;

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint vk);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(IntPtr hwnd, int id);

    private DeskHotkey(HwndSource hwnd, Action cancel)
    {
        source = hwnd;
        stop = cancel;
        source.AddHook(Receive);
        registered = RegisterHotKey(source.Handle, Id, 0x4003, (uint)KeyInterop.VirtualKeyFromKey(Key.OemPeriod));
        if (!registered) source.RemoveHook(Receive);
    }

    internal static IDisposable? Register(Window window, Action cancel)
    {
        if (HwndSource.FromHwnd(new WindowInteropHelper(window).Handle) is not { } source) return null;
        var result = new DeskHotkey(source, cancel);
        return result.registered ? result : null;
    }

    private IntPtr Receive(IntPtr hwnd, int message, IntPtr id, IntPtr data, ref bool handled)
    {
        if (registered && message == Message && id.ToInt64() == Id)
        {
            handled = true;
            stop();
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        if (!registered) return;
        registered = false;
        if (source.IsDisposed) return;
        UnregisterHotKey(source.Handle, Id);
        source.RemoveHook(Receive);
    }
}

internal sealed class DeskWindow : Window
{
    private IDisposable? hotkey;
    private bool gone;
    internal DeskPanel Guide { get; }

    internal DeskWindow(Func<DeskSetup> setup, IRunner runner, Func<IDictation> mic, IScreenCapture capture,
        Func<Window, Action, IDisposable?> bind)
    {
        var screen = SystemParameters.WorkArea;
        Title = T("TaskChoir 桌面助手", "TaskChoir Desktop Assistant");
        Icon = Ui.Logo(32).Source;
        Topmost = true;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.CanResize;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Background = Ui.Paint(Ui.CanvasColor);
        MinWidth = Math.Min(384, screen.Width);
        MinHeight = Math.Min(530, screen.Height);
        Width = Math.Min(424, screen.Width);
        Height = Math.Min(754, screen.Height);
        Left = Math.Max(screen.Left, screen.Right - Width - 20);
        Top = Math.Max(screen.Top, screen.Top + (screen.Height - Height) * .45);
        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            CaptionHeight = 39, ResizeBorderThickness = new Thickness(5), CornerRadius = new CornerRadius(12),
            GlassFrameThickness = new Thickness(0), UseAeroCaptionButtons = false
        });
        Guide = new DeskPanel(setup, runner, mic, capture, HideForSelection, Overlaps);
        Content = Guide;
        Guide.ClosePanel += Close;
        Guide.Minimize += () => WindowState = WindowState.Minimized;
        PreviewKeyDown += (_, e) =>
        {
            if (e.IsRepeat && e.Key is Key.Escape or Key.M or Key.OemPeriod) { e.Handled = true; return; }
            if (Guide.Shortcut(e.Key == Key.System ? e.SystemKey : e.Key, Keyboard.Modifiers)) e.Handled = true;
        };
        SourceInitialized += (_, _) =>
        {
            try { hotkey = bind(this, Guide.TakeOver); }
            catch (InvalidOperationException) { hotkey = null; }
            Guide.SetGlobal(hotkey != null);
        };
        StateChanged += (_, _) => { if (WindowState == WindowState.Minimized) Guide.SuspendMedia(); };
        Closing += (_, _) =>
        {
            gone = true;
            hotkey?.Dispose();
            hotkey = null;
            Guide.Dispose();
        };
    }

    internal void Restore()
    {
        if (gone || Guide.IsSelecting) return;
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    private void HideForSelection(bool hidden)
    {
        if (gone) return;
        if (hidden) Hide();
        else Restore();
    }

    private bool Overlaps(ScreenArea area)
    {
        if (gone || !IsVisible || WindowState == WindowState.Minimized) return true;
        var from = PointToScreen(new Point());
        var to = PointToScreen(new Point(ActualWidth, ActualHeight));
        var bounds = new Rect(from, to);
        return bounds.IntersectsWith(new Rect(area.Region.X, area.Region.Y, area.Region.Width, area.Region.Height));
    }
}

internal sealed partial class Workbench
{
    private DeskWindow? assistant;
    internal IScreenCapture ScreenCapture { private get; init; } = new DesktopCapture();
    internal Func<Window, Action, IDisposable?> BindDeskHotkey { private get; init; } = DeskHotkey.Register;
    internal Action<DeskWindow>? PresentDesk { private get; init; }

    private DeskSetup DeskOptions()
    {
        if (sample) return new([], draft.Folder);
        int i = ControllerIndex();
        string? controller = ManagedDraft && i >= 0 && i < draft.Seats.Count ? draft.Seats[i].AgentId : null;
        var members = DraftRoster().Where(m => !m.Local && m.Ready)
            .OrderByDescending(m => m.Id == controller)
            .ThenByDescending(m => draft.Seats.Any(s => s.AgentId == m.Id))
            .Select(m => m with { }).ToArray();
        return new(members, draft.Folder, CanDelegate ? controller : null);
    }

    private void OpenDesk()
    {
        if (assistant != null) { RefreshDeskTeam(); assistant.Restore(); return; }
        var window = new DeskWindow(DeskOptions, queue.Runner, DictationFactory, ScreenCapture, BindDeskHotkey);
        assistant = window;
        window.Closed += (_, _) => { if (assistant == window) assistant = null; };
        window.Guide.InterruptTeam += InterruptQueue;
        window.Guide.BeforeListening += () => { if (voice?.Listening == true) voice.Stop(); };
        void Return(bool preserve = false)
        {
            if (preserve)
            {
                window.Guide.SuspendMedia();
                window.WindowState = WindowState.Minimized;
            }
            else window.Close();
            if (Window.GetWindow(this) is not { } host) return;
            if (inTray) { host.Show(); ReturnFromTray(); }
            if (host.WindowState == WindowState.Minimized) host.WindowState = WindowState.Normal;
            host.Activate();
        }
        window.Guide.Configure += () => Safe(() =>
        {
            if (layer.Visibility == Visibility.Visible) { Notify(T("请先结束工作台对话框。", "Finish the workspace dialog first.")); return; }
            Return(window.Guide.HasQuestion);
            if (sample) SampleMode(false);
            Go(View.Agents);
        });
        void TransferGoal(string text, bool delegateGoal) => Safe(() =>
        {
            if (layer.Visibility == Visibility.Visible)
            {
                Notify(T("请先结束工作台对话框。", "Finish the workspace dialog first.")); return;
            }
            var work = sample ? beforeSample : draft;
            bool empty = string.IsNullOrWhiteSpace(work?.Text);
            string value = empty ? text : work!.Text + "\r\n\r\n" + text;
            if (value.Length > TextLimits.Brief)
            {
                Notify(T("合并后超出 64,000 字，请先缩短草稿。", "Over 64,000 combined characters. Shorten the brief first."));
                return;
            }
            Return(window.Guide.HasQuestion && !window.Guide.TransferringQuestion(text));
            if (sample) SampleMode(false);
            Go(View.Compose);
            ChangeBrief(value, value.Length, 0);
            // Never silently include an unrelated unsent brief in a quick grant.
            if (delegateGoal && empty && CanDelegate) DelegateBrief();
            else Notify(delegateGoal && !empty ?
                T("已追加文字。请核对原有草稿再交给主控，尚未发送。", "Text appended. Review the existing draft before delegation. Nothing sent.") :
                T("文字已加入草稿。未附加图片，尚未发送。", "Text added to the draft without images. Nothing sent."));
        });
        window.Guide.BringToTeam += text => TransferGoal(text, false);
        window.Guide.ReviewWithLead += text => TransferGoal(text, true);
        window.Guide.VisitTeam += (state, amend, text) => Safe(() =>
        {
            if (layer.Visibility == Visibility.Visible) { window.Guide.TeamWarning(); return; }
            if (window != assistant || DeskSession() is not { } run || run.Id != state.RunId ||
                (active == run) != state.Running || amend && !CanAmend(run))
            { RefreshDeskTeam(); return; }
            Return(true);
            Go(View.Run, run);
            if (amend) AmendAssignments(run, text);
        });
        RefreshDeskTeam();
        try
        {
            if (PresentDesk == null) window.Show(); else PresentDesk(window);
        }
        catch { window.Close(); throw; }
    }

    internal void CloseDesk() => assistant?.Close();
}
