using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using static TaskChoir.Words;
using Path = System.IO.Path;

namespace TaskChoir.Tests;

internal static partial class Checks
{
    private sealed class TestRegistration : IDisposable
    {
        internal bool Closed;
        public void Dispose() => Closed = true;
    }

    private static async Task TestDeskPanel()
    {
        Zh = true;
        var setup = new DeskSetup([A("Atlas") with { Name = "Atlas", Model = "vision-demo" },
            A("Nova") with { Name = "Nova", Model = "sample" }], sandbox);
        var frames = new ArtificialCapture();
        var inputs = new List<SpeechFixture>();
        IDictation Mic() { inputs.Add(new()); return inputs[^1]; }
        var answer = new TaskCompletionSource<Output>(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var runner = new Fixture(async (r, ct) =>
        {
            if (r.Original.Contains("超出")) return await answer.Task;
            if (r.Original == "下一步")
            {
                using var cb = ct.Register(() => cancelled.TrySetResult());
                started.TrySetResult();
                await Task.Delay(10000, ct);
            }
            return new("已检查");
        });
        bool hidden = false;
        int takeovers = 0;
        string? transferred = null;
        using var panel = new DeskPanel(() => setup, runner, Mic, frames, value => hidden = value, _ => false, TimeSpan.Zero);
        panel.BringToTeam += text => transferred = text;
        panel.InterruptTeam += () => takeovers++;
        bool Enabled(string label) => Walk<Button>(panel).Any(b => b.IsEnabled && b.Visibility == Visibility.Visible &&
            AutomationProperties.GetName(b) == label);
        T Named<T>(string name) where T : FrameworkElement => Walk<T>(panel).Single(c => c.Name == name);
        TextBox Ask() => Named<TextBox>("DeskQuestion");
        async Task Press(string name)
        {
            var button = Walk<Button>(panel).FirstOrDefault(b => b.IsEnabled && b.Visibility == Visibility.Visible &&
                AutomationProperties.GetName(b) == name);
            if (button == null) throw new Exception("Missing desk action " + name + " / " + string.Join(", ", Walk<Button>(panel).Select(b => AutomationProperties.GetName(b))));
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await DeskLayout(panel);
        }
        async Task Until(Func<bool> satisfied)
        {
            for (int i = 0; i < 150 && !satisfied(); i++) await Task.Delay(25);
            if (!satisfied()) throw new Exception("Assistant wait failed");
            await DeskLayout(panel);
        }
        try
        {
            await DeskLayout(panel, "desk-start-zh");
            Check(frames.Picks == 0 && inputs.Count == 0 && runner.Calls.IsEmpty && !Enabled("预览发送") &&
                Enabled("看屏幕") && Enabled("开始听写") && Enabled("打断并接管"), "opening the assistant grants no microphone, capture or send permission");
            await Press("模型与推理");
            Named<TextBox>("ModelId").Text = "model-vision";
            Named<ComboBox>("ReasoningEffort").SelectedIndex = 1;
            await Press("模型与推理");
            await Press("看屏幕");
            Check(frames.Picks == 1 && frames.Reads == 1 && !hidden && Walk<ScreenPreview>(panel).Count() == 1 &&
                runner.Calls.IsEmpty, "the first image stays entirely local after releasing the selection");
            await Press("实时预览");
            Check(frames.Reads >= 2 && runner.Calls.IsEmpty && Enabled("冻结画面"), "live view refreshes locally without issuing a call");
            await Press("开始听写");
            inputs[^1].Send("哪个环节超出了计划？");
            inputs[^1].Send("请指出位置。", SpeechSignal.Partial);
            Check(!Enabled("预览发送") && !panel.Shortcut(Key.Enter, ModifierKeys.Control) && runner.Calls.IsEmpty,
                "dictation cannot dispatch even with a live image");
            await DeskLayout(panel, "desk-live-zh");
            await Press("停止听写");
            await Press("冻结画面");
            await Press("遮挡");
            Check(Named<TextBlock>("DeskNotice").Text.Contains("拖动遮挡"), "explicit privacy mode prompts for the area to cover");
            await Press("完成遮挡");
            await Press("查看原图大小");
            Check(!panel.Shortcut(Key.M, ModifierKeys.Control) && Enabled("完成检查") &&
                Walk<ScreenPreview>(panel).Single().Width == 640, "pixel inspection freezes input and shows the full frame without auto sending");
            await Press("完成检查");
            await Press("预览发送");
            string prompt = Named<TextBox>("DeskApprovedPrompt").Text;
            int reads = frames.Reads;
            await DeskLayout(panel, "desk-review-zh");
            Check(Enabled("确认发送图文") && runner.Calls.IsEmpty && prompt.Contains("超出") && !panel.Shortcut(Key.Enter, ModifierKeys.Control),
                "the review displays the actual prompt and requires a separate send action");
            await Press("确认发送图文");
            await Until(() => runner.Calls.Count == 1);
            var sent = runner.Calls.Single();
            Check(sent.Agent.Model == "model-vision" && sent.Agent.Effort == "low" && setup.Members[0].Model == "vision-demo" &&
                sent.Prompt == prompt && sent.Frame != null && sent.Trace is { Data.KeepNative: false } && sent.Folder == setup.Folder &&
                sent.Frame.Encode().SequenceEqual(ExamplePicture().Encode()) && frames.Reads == reads,
                "one frozen image goes to the explicitly selected model and effort, with no write back");
            Ask().Text = "下一步";
            answer.TrySetResult(new("数据分析超出 3 小时。它计划用 5 小时，实际用了 8 小时。其余两项都按计划完成。\n[[point:697,589]]", "model-vision"));
            await Until(() => Walk<TextBox>(panel).Any(t => t.Name == "DeskAnswer"));
            Check(Ask().Text == "下一步" && Walk<Ellipse>(panel).Any(e => e.Name == "SuggestedPoint") &&
                !Named<TextBox>("DeskAnswer").Text.Contains("[[point:") && Enabled("再附上"), "a reply preserves the next question and marks only the reviewed preview");
            await DeskLayout(panel, "desk-answer-zh", 446, 946);
            await Press("将答复带到协作台");
            Check(transferred == Named<TextBox>("DeskAnswer").Text && runner.Calls.Count == 1, "returning the answer transfers text without an image or a new call");
            await Press("预览发送");
            Check(Enabled("确认发送文字") && Named<TextBox>("DeskApprovedPrompt").Text.Contains("8 小时") && !Walk<ScreenPreview>(panel).Any(),
                "a follow-up shares the prior exchange only, with the old screenshot detached");
            await Press("返回编辑");
            Named<ComboBox>("DeskMember").SelectedIndex = 1;
            await Press("预览发送");
            Check(!Named<TextBox>("DeskApprovedPrompt").Text.Contains("8 小时"), "a different member never inherits previous text");
            setup = setup with { Folder = Path.Combine(sandbox, "changed") };
            await Press("确认发送文字");
            Check(runner.Calls.Count == 1 && Named<TextBlock>("DeskNotice").Text.Contains("已变化") && Ask().Text == "下一步",
                "a changed folder invalidates the reviewed send and retains the question");
            await Press("预览发送");
            await Press("确认发送文字");
            await started.Task.WaitAsync(TimeSpan.FromSeconds(3));
            await Press("开始听写");
            inputs[^1].Send("停下");
            await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(3));
            await DeskLayout(panel);
            Check(!panel.HasWork && takeovers == 1 && inputs[^1].Closed && !Walk<ScreenPreview>(panel).Any() &&
                Ask().Text == "下一步" && runner.Calls.Count == 2, "voice takeover stops a live assistant request, clears the image and holds the team queue");
            await Press("看屏幕");
            await Press("预览发送");
            Check(panel.Shortcut(Key.OemPeriod, ModifierKeys.Control), "emergency in-app key is live during review");
            await DeskLayout(panel);
            Check(!Walk<ScreenPreview>(panel).Any() && !panel.HasWork && takeovers == 2 && runner.Calls.Count == 2,
                "interrupt also invalidates unsubmitted image consent");
            await Press("清除问答");
            await Press("开始听写");
            panel.SuspendMedia();
            Check(!panel.Listening && inputs[^1].Closed && !Walk<TextBox>(panel).Any(t => t.Name == "DeskAnswer"),
                "minimization disarms listening and clearing an exchange releases the local text");
            Zh = false;
            using var empty = new DeskPanel(() => new([], sandbox), runner, Mic, frames, _ => { }, _ => false, TimeSpan.Zero);
            await DeskLayout(empty, "desk-empty-en", 384, 530);
            Check(Walk<Button>(empty).Any(b => AutomationProperties.GetName(b) == "Set up an agent") &&
                !Walk<Button>(empty).Any(b => b.IsEnabled && AutomationProperties.GetName(b) == "Review"),
                "compact English desk supports local-only use without a live connection");
        }
        finally { Zh = true; answer.TrySetResult(new("cleanup")); }
    }

    private static async Task TestDeskHost()
    {
        Zh = true;
        var store = new Store(Path.Combine(sandbox, "isolated-desk-host"));
        var directory = Directory.CreateDirectory(Path.Combine(sandbox, "other desk folder")).FullName;
        var prefs = new Settings { Chinese = true, WorkingFolder = directory, Agents = [A("violet"), A("green")] };
        var fake = new Fixture();
        var queue = new SessionQueue(store, fake);
        var registration = new TestRegistration();
        var mic = new SpeechFixture();
        Action? trigger = null;
        DeskWindow? window = null;
        var root = new Workbench(store, prefs, queue)
        {
            DictationFactory = () => mic,
            ScreenCapture = new ArtificialCapture(),
            BindDeskHotkey = (_, stop) => { trigger = stop; return registration; },
            PresentDesk = w => { window = w; _ = new WindowInteropHelper(w).EnsureHandle(); }
        };
        var ui = new DesktopView(() => root);
        await ui.Layout();
        var brief = Walk<TextBox>(root).Single(t => AutomationProperties.GetName(t) == "共同任务");
        brief.Text = "原始团队草稿";
        await ui.Shot("workspace-assist-zh", 1280, 810);
        await ui.Press("桌面助手");
        if (window == null || trigger == null) throw new Exception("missing isolated window");
        try
        {
            var assistant = window.Guide;
            await DeskLayout(assistant);
            Check(window.Topmost && !window.IsVisible && Walk<TextBlock>(assistant).Any(b => b.Text.Contains("Ctrl+Alt+.")) &&
                fake.Calls.Count == 0, "a dedicated native topmost HWND accepts an isolated global stop binding without showing a window");
            assistant.Shortcut(Key.M, ModifierKeys.Control);
            mic.Send("追加问题");
            trigger();
            Check(!assistant.HasWork && mic.Closed, "host interruption disarms the assistant from outside the panel");
            await DeskLayout(assistant);
            var button = Walk<Button>(assistant).Single(b => AutomationProperties.GetName(b) == "交给团队");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await ui.Layout();
            Check(Walk<TextBox>(root).Single(t => AutomationProperties.GetName(t) == "共同任务").Text ==
                "原始团队草稿\r\n\r\n追加问题" && registration.Closed && !store.Load().Any() && fake.Calls.IsEmpty,
                "return to the team keeps the earlier draft, releases the shortcut and writes no assistant history");
        }
        finally { root.CloseDesk(); }
    }
}
