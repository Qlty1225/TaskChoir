using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using static TaskChoir.Words;

namespace TaskChoir.Tests;

internal static partial class Checks
{
    private sealed class SyntheticNarrator : INarration
    {
        internal bool Chinese, Stopped, Fail;
        internal string Text = "";
        private Action<bool>? finished;
        public void Speak(string text, bool chinese, Action<bool> done)
        {
            Chinese = chinese;
            Text = text;
            finished = done;
            if (Fail) throw new UnauthorizedAccessException("private speaker error");
        }
        internal void End(bool ok = true) => finished?.Invoke(ok);
        public void Dispose() => Stopped = true;
    }

    private static async Task TestVoiceConversation()
    {
        Zh = true;
        var clock = new TestClock();
        var member = A("assistant") with { Name = "Atlas", Model = "vision-demo" };
        var area = ExamplePicture();
        Reject(() => new VoiceConversation(member, sandbox, null, true, 4, false, clock), "a voice grant cannot exceed three calls");
        Reject(() => new VoiceConversation(new Agent { Kind = Adapter.Risks }, sandbox, null, true, 1, true, clock),
            "an offline rule cannot receive a spoken agent turn");
        Reject(() => DesktopNarration.Excerpt("password=unsafe-example"), "possible credentials are never read through the speaker");
        var excerpt = DesktopNarration.Excerpt(new string('a', 899) + "🌈" + new string('b', 5));
        Check(excerpt.Length == 899 && !char.IsHighSurrogate(excerpt[^1]), "long spoken answers are bounded without splitting a surrogate pair");
        var permit = new VoiceConversation(member, sandbox, area, true, 2, false, clock);
        Reject(() => permit.Take(member with { Model = "stale" }, sandbox, "question", area, null), "voice authorization pins the model");
        Reject(() => permit.Take(member, sandbox + "-another", "question", area, null), "voice authorization pins the folder");
        Reject(() => permit.Take(member, sandbox, "question", SolidFrame(), null), "voice authorization pins the frame itself");
        var last = new DeskReply("old", "old reply", member, null, "", sandbox);
        Reject(() => DeskProposal.Review(member, sandbox + "-other", "new", null, last),
            "a previous text exchange cannot follow the same agent across working folders");
        var first = permit.Take(member, sandbox, "first", area, last);
        var second = permit.Take(member, sandbox, "second", null, first.Answer(new("first reply")));
        Check(!first.IncludeLast && first.Frame == area && second.IncludeLast && second.Frame == null &&
            !first.Prompt.Contains("old reply") && second.Prompt.Contains("first reply") && permit.Remaining == 0,
            "no stale initial context, one reviewed still and exactly one follow-up within a two-call budget");
        Reject(() => permit.Take(member, sandbox, "third", null, null), "exhausted voice authorization cannot be reused");
        Check(!VoiceConversation.IsAsk(new(SpeechSignal.Partial, "请回答", Command: true), true) &&
            !VoiceConversation.IsAsk(new(SpeechSignal.Phrase, "请回答"), true) &&
            !VoiceConversation.IsAsk(new(SpeechSignal.Phrase, "请回答我的问题", Command: true), true) &&
            VoiceConversation.IsAsk(new(SpeechSignal.Phrase, "Please answer!", Command: true), false),
            "the ask command requires a matching final grammar result in the selected language");

        var settings = new DeskSetup([member], sandbox);
        var capture = new ArtificialCapture();
        var mics = new List<SpeechFixture>();
        var players = new List<SyntheticNarrator>();
        bool failMic = false, failAudio = false;
        IDictation Microphone() { mics.Add(new() { Fail = failMic }); return mics[^1]; }
        INarration Speak() { players.Add(new() { Fail = failAudio }); return players[^1]; }
        var waiting = new TaskCompletionSource<Output>(TaskCreationOptions.RunContinuationsAsynchronously);
        var runner = new Fixture(async (request, token) =>
        {
            await Task.Delay(25, token);
            if (request.Original == "等待打断") return await waiting.Task.WaitAsync(token);
            if (request.Original == "模拟失败") throw new InvalidOperationException("failure");
            return new Output(request.Original == "请核对这张工时表" ? "数据分析多用了三小时。" : "下一轮答复。");
        });
        using var panel = new DeskPanel(() => settings, runner, Microphone, capture, _ => { }, _ => false, TimeSpan.Zero)
            { NarrationFactory = Speak, VoiceClock = clock };
        int stops = 0;
        panel.InterruptTeam += () => stops++;
        TextBox Input() => Walk<TextBox>(panel).Single(t => t.Name == "DeskQuestion");
        Button? Action(string title) => Walk<Button>(panel).FirstOrDefault(b => b.IsEnabled && b.Visibility == Visibility.Visible &&
            AutomationProperties.GetName(b) == title);
        async Task Press(string title)
        {
            var b = Action(title) ?? throw new Exception("No voice button " + title);
            b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await DeskLayout(panel);
        }
        async Task Until(Func<bool> status)
        {
            for (int i = 0; i < 200 && !status(); i++) await Task.Delay(20);
            if (!status()) throw new Exception("Timed out in spoken session: " + string.Join(" ", Walk<TextBlock>(panel).Select(b => b.Text)));
            await DeskLayout(panel);
        }
        async Task Permit(int turns, bool read)
        {
            await Press("语音对话");
            Walk<ComboBox>(panel).Single(c => c.Name == "VoiceLimit").SelectedIndex = turns - 1;
            Walk<CheckBox>(panel).Single(c => c.Name == "AutoNarrate").IsChecked = read;
            await Press("确认并开启麦克风");
        }
        try
        {
            await DeskLayout(panel);
            await Press("开始听写");
            mics[^1].Send("我有一个问题");
            mics[^1].Control("请回答");
            Check(Input().Text.Contains("请回答") && runner.Calls.IsEmpty, "the ask phrase in ordinary dictation can never dispatch");
            await Press("停止听写");
            Input().Clear();
            await Press("看屏幕");
            await Press("实时预览");
            int before = mics.Count;
            await Press("语音对话");
            await DeskLayout(panel, "voice-permission-zh");
            Check(Action("确认并开启麦克风") != null && runner.Calls.IsEmpty && mics.Count == before &&
                !panel.Shortcut(Key.M, ModifierKeys.Control), "voice scope review freezes the screen and leaves the mic off");
            await Press("返回");
            Check(!panel.HasWork && runner.Calls.IsEmpty, "back gives no voice permission");
            await Permit(2, true);
            mics[^1].Control("请回答");
            Check(panel.Chatting && panel.Listening && runner.Calls.IsEmpty, "enabling conversation and saying the trigger alone cannot issue an empty call");
            mics[^1].Send("请核对这张工时表");
            mics[^1].Send("请回答", SpeechSignal.Partial);
            Check(runner.Calls.IsEmpty, "a provisional ask phrase is inert");
            mics[^1].Control("请回答");
            mics[^1].Control("请回答");
            await Until(() => players.Count == 1);
            Check(runner.Calls.Count == 1 && runner.Calls.Single().Frame != null &&
                runner.Calls.Single().Original == "请核对这张工时表" && players[0].Chinese && players[0].Text.Contains("三小时"),
                "one spoken question, one selected image and one local narration");
            var oldMic = mics[^1];
            oldMic.Send("不要把声音发回去");
            oldMic.Control("请回答");
            await DeskLayout(panel, "voice-conversation-zh", 445, 885);
            Check(runner.Calls.Count == 1 && string.IsNullOrEmpty(Input().Text) && Action("停止朗读") != null,
                "playback ignores echo and cannot send a new question");
            players[0].End();
            await Until(() => mics[^1] != oldMic);
            oldMic.Send("late echo");
            oldMic.Control("请回答");
            mics[^1].Send("如何调整人手");
            mics[^1].Control("请回答");
            await Until(() => players.Count == 2);
            Check(runner.Calls.Count == 2 && runner.Calls.Last().Frame == null && runner.Calls.Last().Prompt.Contains("三小时") &&
                !runner.Calls.Last().Prompt.Contains("echo") && oldMic.Closed, "after speech a fresh recognizer accepts the follow-up and no previous image");
            players[^1].End();
            await Until(() => !panel.HasWork);
            mics[^1].Control("请回答");
            Check(!panel.Chatting && mics[^1].Closed && players.All(x => x.Stopped) && runner.Calls.Count == 2,
                "the budget closes the voice session, releases speech and prevents further requests");
            await Press("朗读");
            Check(!panel.Listening && players.Count == 3 && !players[^1].Stopped, "manual playback never opens a microphone");
            await Press("停止朗读");
            Check(players[^1].Stopped && !panel.HasWork, "manual playback stops immediately");

            await Permit(3, true);
            mics[^1].Send("讲一遍"); mics[^1].Control("请回答");
            await Until(() => players.Count == 4);
            mics[^1].Control("停下");
            var count = mics.Count;
            players[^1].End();
            await Task.Delay(515);
            Check(!panel.HasWork && stops == 1 && players[^1].Stopped && mics.Count == count && mics[^1].Closed,
                "voice interruption during playback cannot rearm the microphone through a delayed completion");
            await DeskLayout(panel);
            await Permit(2, false);
            mics[^1].Send("等待打断");
            await Press("发送本句");
            await Until(() => runner.Calls.Count == 4);
            panel.TakeOver();
            await DeskLayout(panel);
            Check(Input().Text == "等待打断" && !panel.HasWork && stops == 2 && mics[^1].Closed, "interrupting an unanswered turn restores the question and ends permission");
            Input().Clear();
            await Permit(2, false);
            int sent = runner.Calls.Count;
            clock.Advance(TimeSpan.FromMinutes(2));
            mics[^1].Send("过期"); mics[^1].Control("请回答");
            await DeskLayout(panel);
            Check(runner.Calls.Count == sent && !panel.Chatting && mics[^1].Closed, "the actual send path checks elapsed time before the UI timer fires");

            Input().Clear();
            await Permit(2, false);
            mics[^1].Send("password=private-synthetic-value"); mics[^1].Control("请回答");
            await DeskLayout(panel);
            Check(runner.Calls.Count == sent && !panel.Chatting, "a possible credential ends the short grant before delivery");
            Input().Clear();
            await Permit(2, false);
            settings = settings with { Folder = sandbox + "-different" };
            mics[^1].Send("切换目录"); mics[^1].Control("请回答");
            await DeskLayout(panel);
            Check(!panel.HasWork && runner.Calls.Count == sent, "a changed folder invalidates active spoken permission");
            Input().Clear();
            await Permit(2, false);
            mics[^1].Send("模拟失败"); mics[^1].Control("请回答");
            await Until(() => !panel.HasWork);
            Check(runner.Calls.Count == sent + 1 && Input().Text == "模拟失败", "a rejected call ends the grant without retry");
            Input().Clear();
            await Permit(1, false);
            panel.SuspendMedia();
            await DeskLayout(panel);
            Check(!panel.HasWork && !panel.Listening && mics[^1].Closed, "minimize clears all future voice permission");
            failMic = true;
            await Permit(1, true);
            Check(!panel.Chatting && mics[^1].Closed && !panel.HasWork, "a denied microphone never leaves a grant alive");
            failAudio = true;
            await Press("朗读");
            Check(!panel.HasWork && players[^1].Stopped && !Walk<TextBlock>(panel).Any(t => t.Text.Contains("private speaker")),
                "playback failure releases the local voice without leaking device details");
            int exits = 0;
            panel.ClosePanel += () => exits++;
            panel.Shortcut(Key.Escape, ModifierKeys.None);
            clock.Advance(TimeSpan.FromSeconds(1));
            panel.Shortcut(Key.Escape, ModifierKeys.None);
            Check(exits == 0 && panel.Shortcut(Key.Escape, ModifierKeys.None) && exits == 1 && stops == 3,
                "two distinct Esc presses in the short window interrupt the team and close the sidecar");
        }
        finally { waiting.TrySetResult(new("closed")); }
    }
}
