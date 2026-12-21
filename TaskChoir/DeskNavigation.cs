using System.IO;
using System.Windows;
using System.Windows.Controls;
using static TaskChoir.Ui;
using static TaskChoir.Words;

namespace TaskChoir;

internal sealed partial class DeskPanel
{
    internal IScreenGuide GuideService { private get; init; } = new DesktopGuide();
    private CancellationTokenSource? guiding;
    private IDisposable? marker;
    private DeskTarget? target;
    private bool Navigating => guiding != null || target != null;
    private long inspectionTime;

    private void AddNavigation(StackPanel body)
    {
        if (screen.Point == null)
        {
            body.Children.Add(Txt(T("可在图上单击，指出你想问的位置。", "Click the image to point out a detail."), 12, Muted, false, true));
            return;
        }
        var actions = new WrapPanel();
        if (screen.Location is { } location)
        {
            var mark = Btn(T("在屏幕上标出", "Show on screen"), () => _ = Locate(location, false), "\uE707", "soft", true);
            var controls = Btn(T("单步导航", "Navigate"), () => _ = Locate(location, true), "\uE8AD", "link", true);
            mark.ToolTip = T("在本机核对选区，显示约 3 秒。不会移动光标。", "Recheck locally. Mark for about 3 seconds without moving the cursor.");
            controls.ToolTip = T("在本机核对位置并读取控件可用操作，逐次确认。", "Check the point and available local controls. Confirm each step.");
            actions.Children.Add(mark);
            actions.Children.Add(controls);
        }
        actions.Children.Add(Btn(T("清除标注", "Unmark"), () => screen.Pin(null), style: "quiet", small: true));
        body.Children.Add(Rule());
        body.Children.Add(Space(4));
        body.Children.Add(actions);
        body.Children.Add(Txt(screen.Masked ? T("已遮挡，仅在图中标注。", "Covered image. Preview markers only.") :
            T("定位与导航会在本机重新读取选区，不发送。", "Location and navigation recheck this area locally."), 11.5, Muted, false, true));
    }

    private void DismissNavigation()
    {
        var command = guiding;
        guiding = null;
        target = null;
        command?.Cancel();
        marker?.Dispose();
        marker = null;
        if (!closed && page.Child != main) page.Child = main;
    }

    private void StopNavigation()
    {
        DismissNavigation();
        Status();
        Note(T("已停止定位。没有执行后续操作。", "Location cancelled. No further action taken."));
    }

    private void ProgressNavigation(string message)
    {
        var cancel = Btn(T("取消操作", "Cancel step"), StopNavigation, style: "danger", small: true);
        var card = Box(Col(Txt(message, 14, Ink, true, true), Space(12), cancel), White, 13, 16);
        card.Margin = new Thickness(14); card.VerticalAlignment = VerticalAlignment.Center;
        page.Child = card;
        Status();
    }

    private void GuidanceFailure(Exception e, bool applying = false)
    {
        DismissNavigation();
        Status();
        Note(e is InvalidDataException ? e.Message : applying ?
            T("未能确认操作结果。请查看当前窗口，不会自动重试。", "Outcome unknown. Check the window. No automatic retry.") :
            T("无法核对此处的画面或控件，请重新框选并自行操作。", "Could not verify the screen or control. Select again or act manually."), true);
    }

    private async Task Locate(ScreenLocation location, bool inspect)
    {
        if (closed || HasWork || screen.Location != location) return;
        using var command = guiding = new CancellationTokenSource();
        var token = command.Token;
        try
        {
            ProgressNavigation(T("正在本机核对同一位置…", "Checking the same area locally…"));
            Note(T("核对时会读取选区，不会发给成员。", "Checking the selection on this device only."));
            await screen.Verify(location, token);
            token.ThrowIfCancellationRequested();
            if (inspect)
            {
                var proposal = await GuideService.Find(location, token);
                token.ThrowIfCancellationRequested();
                if (screen.Location != location || proposal.Location != location) throw ControlCheck.Changed();
                target = proposal;
                inspectionTime = VoiceClock.GetTimestamp();
                ShowNavigation(proposal);
            }
            else
            {
                marker = GuideService.Mark(location);
                ProgressNavigation(T("已标出位置。你可以直接操作原窗口。", "Location marked. You can use the original window."));
                Note(T("圆圈约 3 秒后消失。没有移动光标或点击。", "Marker clears in about 3 seconds. No cursor movement or click."));
                for (int step = 0; step < 5; step++)
                {
                    await Task.Delay(520, token);
                    await screen.Verify(location, token, markerVisible: true);
                }
                token.ThrowIfCancellationRequested();
                marker?.Dispose();
                marker = null;
                page.Child = main;
                Note(T("已结束标注。", "Marker cleared."));
            }
        }
        catch (Exception e) { if (guiding == command && !closed) GuidanceFailure(e); }
        finally
        {
            if (guiding == command) guiding = null;
            if (!closed) Status();
        }
    }

    private void ShowNavigation(DeskTarget candidate)
    {
        var area = candidate.Location;
        var actions = new WrapPanel();
        var description = Txt("", 12.5, Muted, false, true);
        var confirm = new Border();
        var info = Col(Txt(T("单步导航", "Navigate one step"), 18, Ink, true), Space(10),
            new ScreenPreview(area.Picture, 205, point: area.Point), Space(10),
            Txt(T("目标控件", "Target control"), 12, Muted, true), Space(4),
            Txt(candidate.Control.Label, 14, Ink, true, true), Space(5),
            Txt($"PID {candidate.Control.Pid}  ·  ({area.Pixel.X}, {area.Pixel.Y})", 12, Muted), Space(10),
            Txt(T("仅执行你选择的一步。请核对目标，操作后由你继续。", "Choose one step. Check the target. Control returns to you afterward."), 12.5, Muted, false, true),
            Space(8), actions, Space(8), description);
        foreach (var action in candidate.Choices)
        {
            var name = ControlCheck.Label(action);
            var button = Btn(name, () =>
            {
                string selected = action is NavigationStep.PageDown or NavigationStep.PageUp && candidate.Viewport != null ?
                    candidate.Viewport.Label : candidate.Control.Label;
                description.Text = T($"将对「{selected}」执行「{name}」。请先检查当前窗口。", $"Apply “{name}” to “{selected}”. Check the window first.");
                confirm.Child = Btn(T("确认执行一步", "Confirm one step"), () => _ = PerformStep(candidate, action), style: "main");
            }, style: "soft", small: true);
            button.Margin = new Thickness(0, 3, 6, 3);
            actions.Children.Add(button);
        }
        if (candidate.Choices.Length == 0)
            description.Text = T("此处没有可用导航操作。请返回后自行处理。", "No supported navigation here. Go back and continue manually.");
        var panel = new DockPanel { Margin = new Thickness(16) };
        var footer = Spread(Btn(T("返回助手", "Back"), StopNavigation, "\uE72B", "quiet"), confirm);
        footer.Margin = new Thickness(0, 10, 0, 0);
        DockPanel.SetDock(footer, Dock.Bottom); panel.Children.Add(footer);
        panel.Children.Add(Scroll(info));
        page.Child = panel;
        Note(T("30 秒内有效。确认时会再次核对画面与控件。", "Valid for 30 seconds. The screen and control will be checked again."));
    }

    private async Task PerformStep(DeskTarget expected, NavigationStep step)
    {
        if (closed || !ReferenceEquals(expected, target) || guiding != null || !expected.Choices.Contains(step)) return;
        using var command = guiding = new CancellationTokenSource();
        var token = command.Token;
        target = null;
        try
        {
            ProgressNavigation(T("正在核对后执行单步导航…", "Checking before navigation…"));
            void CheckAge()
            {
                if (VoiceClock.GetElapsedTime(inspectionTime) >= TimeSpan.FromSeconds(30)) throw ControlCheck.Changed();
            }
            CheckAge();
            command.CancelAfter(TimeSpan.FromSeconds(30) - VoiceClock.GetElapsedTime(inspectionTime));
            await screen.Verify(expected.Location, token);
            token.ThrowIfCancellationRequested();
            CheckAge();
            await GuideService.Apply(expected, step, token);
            token.ThrowIfCancellationRequested();
            guiding = null;
            page.Child = main;
            screen.Clear();
            Note(T("已请求执行一步并清除旧图。请核对结果，需要时重新框选。", "One step requested. Old image cleared. Verify and select again if needed."));
        }
        catch (Exception e) { if (guiding == command && !closed) GuidanceFailure(e, true); }
        finally
        {
            if (guiding == command) guiding = null;
            if (!closed) Status();
        }
    }
}
