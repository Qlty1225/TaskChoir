using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using static TaskChoir.Words;

namespace TaskChoir.Tests;

internal static partial class Checks
{
    private sealed class LocalGuide : IScreenGuide
    {
        internal int Shown, Checked, Applied;
        internal TestRegistration? Pin;
        internal NavigationStep? Action;
        internal bool Changed;
        internal Func<Task>? Delay;
        private static DeskTarget Synthetic(ScreenLocation location) => new(location,
            new(9042, "1.7", new(-840, 200, 92, 38), 7, T("单元格  ·  实际工时", "Cell  ·  Actual hours")),
            new(9042, "1.2", new(-1100, 85, 460, 300), 8, T("表格  ·  项目工时", "Table  ·  Project hours")),
            [NavigationStep.Focus, NavigationStep.PageDown, NavigationStep.PageUp]);
        public IDisposable Mark(ScreenLocation selected)
        {
            Shown++;
            return Pin = new TestRegistration();
        }
        public async Task<DeskTarget> Find(ScreenLocation location, CancellationToken token)
        {
            Checked++;
            if (Delay != null) await Delay();
            return Synthetic(location);
        }
        public Task Apply(DeskTarget target, NavigationStep step, CancellationToken token)
        {
            var fresh = Synthetic(target.Location);
            if (Changed) fresh = fresh with { Control = fresh.Control with { Runtime = "1.8" } };
            if (!target.Allows(step, fresh)) throw ControlCheck.Changed();
            token.ThrowIfCancellationRequested();
            Applied++; Action = step;
            return Task.CompletedTask;
        }
    }

    private static async Task TestDeskNavigation()
    {
        Zh = true;
        var image = ExamplePicture();
        var location = new ScreenLocation(MockArea, image, new(0, 0));
        Check(location.Pixel == MockArea.Region.Location && (location with { Point = new(1000, 1000) }).Pixel ==
            new System.Drawing.Point(MockArea.Region.Right - 1, MockArea.Region.Bottom - 1) &&
            (location with { Point = new(500, 500) }).Pixel == new System.Drawing.Point(-910, 242),
            "normalized endpoints, center and negative display origin map inside physical pixels");
        Check(ScreenLocation.Relative(new Point(320, 243), 640, 324) == new ScreenPoint(500, 750),
            "a preview click uses the intrinsic image size, independent of window zoom");
        Reject(() => _ = (location with { Point = new(1001, 1) }).Pixel, "a point past the display edge is invalid");
        var marker = DesktopGuide.Pointer();
        marker.Measure(new Size(80, 80)); marker.Arrange(new Rect(0, 0, 80, 80)); marker.UpdateLayout();
        var transparent = new RenderTargetBitmap(80, 80, 96, 96, PixelFormats.Pbgra32);
        transparent.Render(marker);
        byte Alpha(int x, int y)
        {
            byte[] sample = new byte[4];
            transparent.CopyPixels(new Int32Rect(x, y, 1, 1), sample, 4, 0);
            return sample[3];
        }
        Check(!marker.IsHitTestVisible && Alpha(40, 40) == 0 && Alpha(40, 13) > 90 && Alpha(0, 0) == 0,
            "the high-contrast ring marks the target without covering its center or intercepting input");
        var focus = new ScreenPoint(750, 650);
        var proposal = DeskProposal.Review(A("screen"), sandbox, "这里怎样", image, null, focus);
        Check(proposal.Prompt.Contains("(750, 650)") && proposal.Focus == focus && proposal.Frame == image,
            "a user point is disclosed in the exact text reviewed with the unchanged image");
        Reject(() => DeskProposal.Review(A("screen"), sandbox, "text", null, null, focus), "no coordinates from an old frame are sent in a text-only call");
        var scene = new ArtificialCapture { WaitForFrame = () => Task.FromResult(image) };
        bool overlap = false;
        using (var preview = new DeskScreen(scene, _ => { }, _ => overlap, TimeSpan.Zero))
        {
            await preview.Select();
            preview.Pin(new(10, 18));
            var point = preview.Location!;
            await preview.Verify(point, default);
            Check(preview.Reference == point.Point && image.Matches(ExamplePicture()), "a static screen passes revalidation before showing a mark");
            scene.WaitForFrame = () => Task.FromResult(image.Hide(new(9, 8, 1, 1)));
            await preview.Verify(point, default, markerVisible: true);
            bool rejected = false;
            try { await preview.Verify(point, default); } catch (InvalidDataException) { rejected = true; }
            Check(rejected, "even a one-pixel difference behind the marker blocks a subsequent action");
            preview.Hide(new(3, 3, 88, 57));
            preview.Pin(new(872, 597));
            Check(preview.Location == null && preview.Reference != null && preview.Masked,
                "the user can annotate a masked image but cannot use it to read the desktop again");
        }
        var guide = new LocalGuide();
        var snapshot = await guide.Find(location, default);
        Check(snapshot.Allows(NavigationStep.Focus, snapshot) &&
            !snapshot.Allows(NavigationStep.Expand, snapshot) &&
            !snapshot.Allows(NavigationStep.Focus, snapshot with { Control = snapshot.Control with { Pid = 42 } }) &&
            !snapshot.Allows(NavigationStep.Focus, snapshot with { Control = snapshot.Control with { Bounds = Rect.Empty } }) &&
            !snapshot.Allows(NavigationStep.Focus, snapshot with { Control = snapshot.Control with { Runtime = "other" } }) &&
            !snapshot.Allows(NavigationStep.Focus, snapshot with { Control = snapshot.Control with { Label = "new" } }) &&
            !snapshot.Allows(NavigationStep.PageDown, snapshot with { Viewport = null }) &&
            !snapshot.Allows(NavigationStep.Focus, snapshot with { Choices = [] }),
            "one-step approval binds the offered action, process, runtime control, name, bounds and viewport");
        scene.WaitForFrame = () => Task.FromResult(image);
        var clock = new TestClock();
        var offline = new Fixture();
        using var panel = new DeskPanel(() => new([A("Atlas")], sandbox), offline, () => new SpeechFixture(), scene,
            _ => { }, _ => overlap, TimeSpan.Zero) { VoiceClock = clock, GuideService = guide };
        Button? ButtonBy(string title) => Walk<Button>(panel).FirstOrDefault(b => b.IsEnabled && b.Visibility == Visibility.Visible &&
            AutomationProperties.GetName(b) == title);
        async Task Press(string title)
        {
            var button = ButtonBy(title) ?? throw new Exception("Missing navigation button " + title);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await DeskLayout(panel);
        }
        async Task Until(Func<bool> done)
        {
            for (int i = 0; i < 100 && !done(); i++) { await Task.Delay(20); await DeskLayout(panel); }
            if (!done()) throw new Exception("Navigation timeout " + string.Join(" ", Walk<TextBlock>(panel).Select(t => t.Text)));
        }
        async Task Choose()
        {
            await Press("单步导航");
            await Until(() => ButtonBy("向下翻一页") != null);
            await Press("向下翻一页");
        }
        await DeskLayout(panel);
        await Press("看屏幕");
        panel.PinPreview(new(697, 589));
        await DeskLayout(panel, "point-before-zh");
        Check(ButtonBy("在屏幕上标出") != null && guide.Shown == 0 && guide.Applied == 0 && offline.Calls.IsEmpty,
            "a pin alone initiates no screen read beyond the still, navigation or model call");
        await Press("在屏幕上标出");
        await Until(() => guide.Shown == 1);
        panel.TakeOver();
        await DeskLayout(panel);
        Check(guide.Pin is { Closed: true } && !panel.HasWork && !Walk<ScreenPreview>(panel).Any(),
            "takeover closes an on-screen pointer immediately and releases the frame");
        await Press("看屏幕"); panel.PinPreview(new(697, 589)); await DeskLayout(panel);
        overlap = true;
        int reads = scene.Reads;
        await Press("单步导航");
        await Until(() => !panel.HasWork);
        Check(scene.Reads == reads && guide.Checked == 1, "overlap blocks local inspection before capture");
        overlap = false;
        await Choose();
        await DeskLayout(panel, "navigate-zh");
        Check(guide.Applied == 0 && ButtonBy("确认执行一步") != null && !panel.Shortcut(Key.M, ModifierKeys.Control),
            "reviewing and choosing a local action never executes it or opens a mic");
        clock.Advance(TimeSpan.FromSeconds(31));
        await Press("确认执行一步");
        await Until(() => !panel.HasWork);
        Check(guide.Applied == 0, "expired confirmation does not navigate");
        await Choose();
        scene.WaitForFrame = () => Task.FromResult(image.Hide(new Int32Rect(122, 118, 3, 3)));
        await Press("确认执行一步");
        await Until(() => !panel.HasWork);
        Check(guide.Applied == 0, "pixel change after review cancels the step");
        scene.WaitForFrame = () => Task.FromResult(image);
        await Choose();
        guide.Changed = true;
        await Press("确认执行一步");
        await Until(() => !panel.HasWork);
        Check(guide.Applied == 0, "a control replaced at the same spot cannot be operated");
        guide.Changed = false;
        await Choose();
        var approval = ButtonBy("确认执行一步")!;
        await Press("确认执行一步");
        await Until(() => !panel.HasWork);
        approval.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(guide.Applied == 1 && guide.Action == NavigationStep.PageDown && !Walk<ScreenPreview>(panel).Any() && offline.Calls.IsEmpty,
            "a reviewed step runs once, clears its old frame and cannot repeat via a stale button");
        await Press("看屏幕"); panel.PinPreview(new(720, 430)); await DeskLayout(panel);
        var blocker = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        guide.Delay = () => blocker.Task;
        int start = guide.Checked;
        await Press("单步导航");
        await Until(() => guide.Checked > start);
        panel.TakeOver(); blocker.TrySetResult();
        await DeskLayout(panel);
        Check(!panel.HasWork && guide.Applied == 1 && ButtonBy("确认执行一步") == null && offline.Calls.IsEmpty,
            "a late provider lookup after interruption cannot resurrect the confirmation page");
    }
}
