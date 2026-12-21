using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using static TaskChoir.Ui;
using static TaskChoir.Words;

namespace TaskChoir.Tests;

internal static partial class Checks
{
    private static readonly ScreenArea MockArea = new("test", new(-1560, 0, 1560, 900), new(-1230, 80, 640, 324));
    private sealed class ArtificialCapture : IScreenCapture
    {
        internal ScreenArea? Area = MockArea;
        internal int Picks, Reads;
        internal bool Error;
        internal Func<Task<ScreenFrame>>? WaitForFrame;
        public Task<ScreenArea?> Pick(CancellationToken token) { Picks++; return Task.FromResult(Area); }
        public Task<ScreenFrame> Read(ScreenArea area, CancellationToken token)
        {
            if (area != MockArea) throw new Exception("Unknown display");
            Reads++;
            if (Error) throw new IOException("private path");
            return WaitForFrame?.Invoke() ?? Task.FromResult(ExamplePicture());
        }
    }

    private static ScreenFrame ExamplePicture()
    {
        var table = Col();
        void Line(string a, string b, string c, bool top = false)
        {
            var row = Columns([Txt(a, 20, top ? Muted : Ink), Txt(b, 20, top ? Muted : Ink), Txt(c, 20, top ? Muted : Ink)]);
            row.Margin = new Thickness(13, 8, 0, 8);
            table.Children.Add(row);
            table.Children.Add(Rule());
        }
        Line(T("环节", "Step"), T("计划", "Plan"), T("实际", "Actual"), true);
        Line(T("资料整理", "Collect"), "4 h", "4 h");
        Line(T("数据分析", "Analysis"), "5 h", "8 h");
        Line(T("排版核对", "Review"), "3 h", "3 h");
        var canvas = Box(Col(Spread(Txt(T("项目工时核对", "Project hours"), 26, Ink, true), Pill("Q3")),
            Space(17), table, Space(13), Txt(T("本周合计  ·  计划 12 h，实际 15 h", "This week  ·  Plan 12 h, actual 15 h"), 18, Mint, true)), White, 0, 22, Clear);
        var size = new Size(640, 324);
        canvas.Measure(size); canvas.Arrange(new Rect(size)); canvas.UpdateLayout();
        var bmp = new RenderTargetBitmap(640, 324, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(canvas);
        return ScreenFrame.From(bmp);
    }

    private static async Task TestDeskScreen()
    {
        var bounds = MockArea.DisplayBounds;
        using (var source = new System.Drawing.Bitmap(96, 72, System.Drawing.Imaging.PixelFormat.Format32bppRgb))
        {
            source.SetPixel(0, 0, System.Drawing.Color.FromArgb(25, 100, 203));
            var rgb = DesktopCapture.Pixels(source);
            var sample = new byte[3];
            rgb.Picture.CopyPixels(new Int32Rect(0, 0, 1, 1), sample, 3, 0);
            Check(rgb.Width == 96 && rgb.Height == 72 && sample.SequenceEqual(new byte[] { 203, 100, 25 }),
                "synthetic native bitmap conversion keeps dimensions, pixel order and channel values");
        }
        var selected = ScreenArea.Select("test", bounds, new Point(-27.7, 232.1), new Point(-1452.4, 9.01));
        Check(selected?.Region == new System.Drawing.Rectangle(-1452, 10, 1424, 222), "reverse selection at fractional DPI rounds inwards on a negative-origin display");
        Check(ScreenArea.Select("test", bounds, new Point(60, -1), new Point(-64, 1024))?.Region == new System.Drawing.Rectangle(-64, 0, 64, 900) &&
            ScreenArea.Select("test", bounds, new Point(50, 30), new Point(33, 55)) == null &&
            ScreenArea.Select("test", bounds, new Point(-100, 0), new Point(-102, 23)) == null &&
            ScreenArea.Select("test", bounds, new Point(double.NaN, 5), new Point(-55, 25)) == null,
            "crop stays on the chosen monitor and rejects tiny or invalid areas");
        Check(ScreenPreview.Mask(new(36.2, 88.2), new(-1.5, 40.2), 50, 81) == new Int32Rect(0, 40, 37, 41),
            "redaction rounds outwards and clips to the image");
        var fake = new ArtificialCapture();
        bool crossing = false;
        var visibility = new List<bool>();
        string warning = "";
        using var scene = new DeskScreen(fake, visibility.Add, _ => crossing, TimeSpan.Zero,
            TimeSpan.FromMilliseconds(18), TimeSpan.FromMilliseconds(145));
        scene.Warning += text => warning = text;
        fake.Area = null;
        await scene.Select();
        Check(!scene.Attached && fake.Reads == 0 && visibility.SequenceEqual([true, false]),
            "cancelling the live picker before release never samples pixels");
        fake.Area = MockArea;
        await scene.Select();
        Check(scene.Attached && !scene.Live && scene.Frame != null && fake.Reads == 1 && fake.Picks == 2,
            "area selection takes a single still frame and restores the host");
        crossing = true;
        await scene.Watch();
        Check(!scene.Live && fake.Reads == 1 && warning.Contains("选区外"), "live refresh stops before reading the assistant itself");
        crossing = false;
        await scene.Watch();
        Check(!scene.Live && fake.Reads > 1 && scene.Attached, "the local preview has a hard time limit and freezes on expiry");
        int count = fake.Reads;
        var barrier = new TaskCompletionSource<ScreenFrame>(TaskCreationOptions.RunContinuationsAsynchronously);
        fake.WaitForFrame = () => barrier.Task;
        var active = scene.Watch();
        var approved = scene.Frame;
        scene.Freeze();
        barrier.TrySetResult(SolidFrame());
        await active;
        Check(approved == scene.Frame && !scene.Live && fake.Reads == count + 1, "a late live frame cannot replace the reviewed still");
        scene.Hide(new(32, 4, 34, 29));
        var redacted = scene.Frame;
        await scene.Select(true);
        await scene.Watch();
        Check(redacted != approved && scene.Masked && scene.Frame == redacted && fake.Reads == count + 1,
            "neither refresh nor watch can undo a redaction");
        scene.Sent(redacted);
        scene.PointAt(approved, new(100, 200));
        Check(!scene.Attached && scene.Point == null, "an answer for an older screen cannot mark a new one");
        scene.PointAt(redacted, new(100, 200));
        Check(scene.Point == new ScreenPoint(100, 200), "a position hint is bound to the exact frame shown");
        scene.Attach(true);
        Check(scene.Attached && scene.Point == null, "including a previous image again requires an explicit action");
        fake.WaitForFrame = null;
        fake.Error = true;
        await scene.Select();
        Check(!scene.Picking && !warning.Contains("private") && scene.Frame == redacted, "read failure restores the host and masks private diagnostics");
        fake.Error = false;
        var late = new TaskCompletionSource<ScreenFrame>(TaskCreationOptions.RunContinuationsAsynchronously);
        fake.WaitForFrame = () => late.Task;
        var selection = scene.Select();
        scene.Clear();
        late.TrySetResult(SolidFrame());
        await selection;
        Check(scene.Frame == null && !scene.Attached && !scene.Live && !scene.Picking && !visibility[^1],
            "takeover during selection discards a late frame and restores the assistant");
        var receiver = A("atlas");
        var proposal = DeskProposal.Review(receiver, sandbox, "question", SolidFrame(), null);
        Check(proposal.Answer(new("Check here\n[[point:32,1000]]")).Point == new ScreenPoint(32, 1000) &&
            proposal.Answer(new("Check here\n[[point:32,1001]]")).Point == null &&
            proposal.Answer(new("Check here\n[[point:-2,22]]")).Point == null &&
            proposal.Answer(new("Check here\n[[point:1,2]]\nOther")).Point == null &&
            proposal.Answer(new("[[point:4,4]]")).Point == null,
            "only a single valid final coordinate is interpreted and it is only a visual hint");
        var answer = proposal.Answer(new("result"));
        Reject(() => DeskProposal.Review(receiver with { Id = "another" }, sandbox, "follow up", null, answer),
            "prior exchange never crosses member identity");
        Reject(() => DeskProposal.Review(receiver with { Model = "changed" }, sandbox, "follow up", null, answer),
            "changing model invalidates the previous turn");
        Reject(() => DeskProposal.Review(receiver, sandbox, "ask", null, answer with { Text = "password=fictionalExampleValue" }),
            "sensitive prior text cannot be forwarded");
        var textOnly = DeskProposal.Review(receiver, sandbox, "follow up", null, answer);
        Check(textOnly.Frame == null && textOnly.Prompt.Contains("result") &&
            textOnly.Answer(new("answer\n[[point:80,80]]")).Point == null, "a follow-up includes approved text without the previous image");
        var wait = new TaskCompletionSource<Output>(TaskCreationOptions.RunContinuationsAsynchronously);
        var blocked = new Fixture((r, _) => r.Original == "question" ? wait.Task : Task.FromResult(new Output("newer")));
        var talk = new DeskTalk(blocked);
        var first = talk.Send(proposal);
        await Task.Delay(35);
        talk.Stop();
        Check(await first == null && !talk.Busy, "interrupt immediately detaches even if the model ignores cancellation");
        await talk.Send(textOnly);
        wait.TrySetResult(new("old"));
        await Task.Delay(35);
        Check(talk.Last?.Text == "newer", "a late answer cannot supersede a new exchange");
        var slow = new Fixture(async (_, token) => { await Task.Delay(5000, token); return new("reply"); });
        var limit = new DeskTalk(slow, TimeSpan.FromMilliseconds(160));
        try { await limit.Send(proposal); throw new Exception("missing timeout"); }
        catch (InvalidOperationException) { Check(!limit.Busy && slow.Calls.Count == 1 && limit.Last == null, "assistant timeout stops with no retry"); }
    }

    private static async Task DeskLayout(DeskPanel panel, string name = "", int w = 424, int h = 754)
    {
        panel.Width = w; panel.Height = h;
        for (int i = 0; i < 3; i++)
        {
            panel.Measure(new Size(w, h)); panel.Arrange(new Rect(0, 0, w, h)); panel.UpdateLayout();
            await Dispatcher.Yield(DispatcherPriority.Background);
        }
        if (name.Length == 0 || Environment.GetEnvironmentVariable("TASKCHOIR_SNAPSHOTS") is not { Length: > 0 } output) return;
        Directory.CreateDirectory(output);
        var bmp = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(panel);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bmp));
        using var stream = File.Create(Path.Combine(output, name + ".png")); encoder.Save(stream);
    }
}
