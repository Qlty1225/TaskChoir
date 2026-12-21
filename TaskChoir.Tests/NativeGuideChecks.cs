using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;

namespace TaskChoir.Tests;

internal static partial class Checks
{
    // Bind explicitly to one hidden fixture HWND. No desktop traversal, focus,
    // point lookup, keyboard/mouse simulation or external program is involved.
    private static async Task TestNativeNavigation()
    {
        var scroller = new ScrollViewer
        {
            Width = 340, Height = 150,
            Content = new TextBlock { Text = "isolated\n" + string.Join("\n", Enumerable.Range(1, 100)) }
        };
        var tabs = new TabControl { Width = 310, Height = 92 };
        var first = new TabItem { Header = "One", Content = "Local A" };
        var second = new TabItem { Header = "Two", Content = "Local B" };
        tabs.Items.Add(first); tabs.Items.Add(second); tabs.SelectedIndex = 0;
        AutomationProperties.SetAutomationId(scroller, "FixtureScroll");
        AutomationProperties.SetAutomationId(first, "FixtureFirst");
        AutomationProperties.SetAutomationId(second, "FixtureSecond");
        var fixture = new StackPanel();
        fixture.Children.Add(scroller); fixture.Children.Add(tabs);
        var parameters = new HwndSourceParameters("TaskChoir UIA test")
        {
            WindowStyle = unchecked((int)0x80000000), Width = 380, Height = 270
        };
        using var source = new HwndSource(parameters);
        source.RootVisual = fixture;
        var handle = source.Handle;
        if (handle == IntPtr.Zero) throw new Exception("No isolated handle");
        fixture.Measure(new Size(380, 270)); fixture.Arrange(new Rect(0, 0, 380, 270)); fixture.UpdateLayout();
        await Dispatcher.Yield(DispatcherPriority.Background);
        Check(scroller.ScrollableHeight > 0 && tabs.SelectedIndex == 0, "an isolated scroll viewer and tabs are laid out before the test");
        async Task OnFixture(Action<AutomationElement> action)
        {
            await Task.Run(() =>
            {
                var root = AutomationElement.FromHandle(handle);
                if (root.Current.ProcessId != Environment.ProcessId) throw new Exception("Not our fixture");
                action(root);
            }).WaitAsync(TimeSpan.FromSeconds(6));
            await Dispatcher.Yield(DispatcherPriority.Background);
        }
        AutomationElement Child(AutomationElement root, string id)
        {
            var target = root.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, id));
            if (target == null || target.Current.ProcessId != Environment.ProcessId) throw new Exception("Fixture element unavailable " + id);
            return target;
        }
        await OnFixture(root =>
        {
            var target = Child(root, "FixtureScroll");
            var scroll = (ScrollPattern)target.GetCurrentPattern(ScrollPattern.Pattern);
            if (!scroll.Current.VerticallyScrollable) throw new Exception("Fixture cannot scroll");
            DesktopGuide.Navigate(target, NavigationStep.PageDown, scroll);
        });
        Check(scroller.VerticalOffset > 0 && tabs.SelectedIndex == 0, "UIA page down advances only the test scroll viewer");
        await OnFixture(root =>
        {
            var target = Child(root, "FixtureScroll");
            DesktopGuide.Navigate(target, NavigationStep.PageUp, (ScrollPattern)target.GetCurrentPattern(ScrollPattern.Pattern));
        });
        Check(scroller.VerticalOffset == 0, "UIA page up restores the initial offset");
        await OnFixture(root =>
        {
            var target = Child(root, "FixtureSecond");
            DesktopGuide.Navigate(target, NavigationStep.SelectTab, tab: (SelectionItemPattern)target.GetCurrentPattern(SelectionItemPattern.Pattern));
        });
        Check(tabs.SelectedIndex == 1 && scroller.VerticalOffset == 0, "UIA selects the second synthetic tab only");
    }
}
