using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using Drawing = System.Drawing;
using static TaskChoir.Words;

namespace TaskChoir;

// A visible, click-through pointer. It never moves the user's cursor.
internal sealed class DesktopGuide : IScreenGuide
{
    private sealed class Marker : IDisposable
    {
        private readonly Window window;
        public Marker(Drawing.Point point)
        {
            var glyph = Pointer();
            window = new Window
            {
                Content = glyph, Width = 80, Height = 80, IsHitTestVisible = false,
                Topmost = true, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
                AllowsTransparency = true, Background = Brushes.Transparent, ShowActivated = false,
                Focusable = false, ShowInTaskbar = false, Opacity = 0
            };
            try
            {
                window.Show();
                var handle = new WindowInteropHelper(window).Handle;
                const int extended = -20, transparent = 0x20, tool = 0x80, noActivate = 0x08000000;
                var bits = GetWindowLongPtr(handle, extended).ToInt64() | transparent | tool | noActivate;
                SetWindowLongPtr(handle, extended, new IntPtr(bits));
                if ((GetWindowLongPtr(handle, extended).ToInt64() & transparent) == 0 ||
                    !SetWindowPos(handle, new IntPtr(-1), point.X - 40, point.Y - 40, 80, 80, 0x0010))
                    throw ControlCheck.Changed();
                window.Opacity = 1;
            }
            catch { window.Close(); throw; }
        }
        public void Dispose() { if (window.IsVisible) window.Close(); }
    }

    internal static Viewbox Pointer()
    {
        var cross = new Grid { Height = 80, Width = 80 };
        void Circle(int diameter, int stroke, string hex) => cross.Children.Add(new Ellipse
        {
            Width = diameter, Height = diameter, Stroke = Ui.Paint(hex), StrokeThickness = stroke,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
        });
        Circle(73, 2, "#AFE9DAFF");
        Circle(62, 11, "#BA201638");
        Circle(60, 9, Ui.White);
        Circle(58, 5, "#EF482D");
        return new Viewbox { Child = cross, IsHitTestVisible = false };
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr window, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr(IntPtr window, int index, IntPtr value);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr window, IntPtr above, int x, int y, int width, int height, uint flags);

    public IDisposable Mark(ScreenLocation location) => new Marker(location.Pixel);

    // Serialize provider access, including a timed-out provider that has not
    // returned yet. Never block the WPF dispatcher on cross-process UIA.
    private static readonly SemaphoreSlim provider = new(1, 1);

    private static async Task<TResult> Call<TResult>(Func<CancellationToken, TResult> operation, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(4));
        var stop = deadline.Token;
        return await Task.Run(() =>
        {
            stop.ThrowIfCancellationRequested();
            if (!provider.Wait(0)) throw new InvalidOperationException(T("上次控件查询还未结束。", "The previous control lookup is still busy."));
            try { return operation(stop); }
            finally { provider.Release(); }
        }, stop).WaitAsync(stop);
    }

    private sealed record Controls(DeskTarget Snapshot, AutomationElement Element, ScrollPattern? Scroll,
        ExpandCollapsePattern? Tree, SelectionItemPattern? Tab);

    private static ControlIdentity Identify(AutomationElement element, Point point, int process)
    {
        var info = element.Current;
        var bounds = info.BoundingRectangle;
        if (!info.IsEnabled || info.IsOffscreen || info.IsPassword || info.ProcessId <= 0 ||
            process != info.ProcessId || !bounds.Contains(point)) throw ControlCheck.Changed();
        int[] id = element.GetRuntimeId();
        if (id.Length == 0) throw ControlCheck.Changed();
        string name = info.Name ?? "";
        if (SensitiveText.Detected(name)) name = "";
        return new(info.ProcessId, string.Join(".", id), bounds, info.ControlType.Id,
            Short((info.LocalizedControlType + "  " + name).Trim(), 70));
    }

    private static Controls Resolve(ScreenLocation location, CancellationToken stop)
    {
        var spot = location.Pixel;
        var point = new Point(spot.X, spot.Y);
        var element = AutomationElement.FromPoint(point);
        if (element == null) throw ControlCheck.Changed();
        var current = element.Current;
        int pid = current.ProcessId;
        if (pid == Environment.ProcessId) throw ControlCheck.Changed();
        var control = Identify(element, point, pid);
        var choices = new List<NavigationStep>();
        ScrollPattern? scroll = null;
        ControlIdentity? viewport = null;
        ExpandCollapsePattern? tree = null;
        SelectionItemPattern? tab = null;
        if (current.IsKeyboardFocusable && current.ControlType != ControlType.Window) choices.Add(NavigationStep.Focus);
        if ((current.ControlType == ControlType.ComboBox || current.ControlType == ControlType.TreeItem) &&
            element.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out var expand) && expand is ExpandCollapsePattern pattern)
        {
            tree = pattern;
            if (pattern.Current.ExpandCollapseState == ExpandCollapseState.Collapsed) choices.Add(NavigationStep.Expand);
            else if (pattern.Current.ExpandCollapseState == ExpandCollapseState.Expanded) choices.Add(NavigationStep.Collapse);
        }
        if (current.ControlType == ControlType.TabItem && element.TryGetCurrentPattern(SelectionItemPattern.Pattern, out var select)
            && select is SelectionItemPattern item && !item.Current.IsSelected)
        {
            tab = item;
            choices.Add(NavigationStep.SelectTab);
        }
        var parent = element;
        for (int i = 0; i < 8 && parent != null && parent.Current.ProcessId == pid; i++)
        {
            stop.ThrowIfCancellationRequested();
            if (parent.TryGetCurrentPattern(ScrollPattern.Pattern, out var candidate) && candidate is ScrollPattern vertical &&
                vertical.Current.VerticallyScrollable)
            {
                viewport = Identify(parent, point, pid);
                scroll = vertical;
                var percent = vertical.Current.VerticalScrollPercent;
                if (percent < 100) choices.Add(NavigationStep.PageDown);
                if (percent > 0) choices.Add(NavigationStep.PageUp);
                break;
            }
            if (parent.Current.ControlType == ControlType.Window) break;
            parent = TreeWalker.ControlViewWalker.GetParent(parent);
        }
        stop.ThrowIfCancellationRequested();
        return new(new(location, control, viewport, [.. choices]), element, scroll, tree, tab);
    }

    public Task<DeskTarget> Find(ScreenLocation location, CancellationToken token) =>
        Call(stop => Resolve(location, stop).Snapshot, token);

    public Task Apply(DeskTarget target, NavigationStep step, CancellationToken token) => Call(stop =>
    {
        var live = Resolve(target.Location, stop);
        if (!target.Allows(step, live.Snapshot)) throw ControlCheck.Changed();
        stop.ThrowIfCancellationRequested();
        Navigate(live.Element, step, live.Scroll, live.Tree, live.Tab);
        return true;
    }, token);

    internal static void Navigate(AutomationElement element, NavigationStep step, ScrollPattern? scroll = null,
        ExpandCollapsePattern? tree = null, SelectionItemPattern? tab = null)
    {
        switch (step)
        {
            case NavigationStep.Focus: element.SetFocus(); break;
            case NavigationStep.PageUp when scroll != null: scroll.Scroll(ScrollAmount.NoAmount, ScrollAmount.LargeDecrement); break;
            case NavigationStep.PageDown when scroll != null: scroll.Scroll(ScrollAmount.NoAmount, ScrollAmount.LargeIncrement); break;
            case NavigationStep.Expand when tree != null: tree.Expand(); break;
            case NavigationStep.Collapse when tree != null: tree.Collapse(); break;
            case NavigationStep.SelectTab when tab != null: tab.Select(); break;
            default: throw ControlCheck.Changed();
        }
    }
}
