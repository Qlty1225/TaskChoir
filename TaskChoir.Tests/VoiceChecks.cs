using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using static TaskChoir.Words;

namespace TaskChoir.Tests;

internal static partial class Checks
{
    private sealed class SpeechFixture : IDictation
    {
        internal bool Chinese, Closed, Fail;
        private Action<SpeechUpdate>? changed;
        public void Start(bool chinese, Action<SpeechUpdate> receive)
        {
            changed = receive;
            Chinese = chinese;
            if (Fail) throw new UnauthorizedAccessException("private audio device");
        }
        internal void Send(string text, SpeechSignal signal = SpeechSignal.Phrase) => changed?.Invoke(new(signal, text));
        internal void Control(string text) => changed?.Invoke(new(SpeechSignal.Phrase, text, Command: true));
        public void Dispose() => Closed = true; // Allow deliberately late callbacks.
    }

    private static async Task TestSpeechViews()
    {
        var store = new Store(Path.Combine(sandbox, "voice"));
        var settings = new Settings { Chinese = true, Agents = [A("dawn"), A("pine")] };
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var runner = new Fixture(async (request, ct) =>
        {
            if (request.Original == "first")
            {
                using var sub = ct.Register(() => stopped.TrySetResult());
                await gate.Task; // Deliberately ignore cancellation when returning a late answer.
            }
            else if (request.Original == "second") await Task.Delay(10000, ct);
            return new Output("completed");
        });
        var queue = new SessionQueue(store, runner);
        var inputs = new List<SpeechFixture>();
        bool fail = false;
        IDictation Factory() { inputs.Add(new() { Fail = fail }); return inputs[^1]; }
        var shell = new Workbench(store, settings, queue) { DictationFactory = Factory };
        var ui = new DesktopView(() => shell);
        TextBox Brief() => Walk<TextBox>(shell).Single(t => AutomationProperties.GetName(t) == T("共同任务", "Shared brief"));
        TextBox Transcript() => Walk<TextBox>(shell).Single(t => t.Name == "Transcript");
        bool Enabled(string label) => ui.Buttons().Any(b => AutomationProperties.GetName(b) == label);
        bool Ctrl(Key key) => shell.HandleShortcut(key, ModifierKeys.Control);
        Session Add(string text)
        {
            var session = Conductor.Create(text, store.Workspace, Flow.Relay, 1,
                [new Seat("dawn"), new Seat("pine")], "dawn", settings.Agents, true, HistoryMode.Temporary);
            queue.Submit(session, settings.Agents, WaitPolicy.From(settings));
            return session;
        }
        try
        {
            await ui.Layout();
            Brief().Text = "核对旧数据并整理";
            Brief().Select(2, 3);
            await ui.Press("语音输入");
            Check(inputs.Count == 0 && ui.Text("麦克风已关闭") && !Enabled("插入草稿"), "the voice editor does not request microphone access on open");
            await ui.Press("开始听写");
            var first = inputs.Single();
            first.Send("上个", SpeechSignal.Partial);
            Check(first.Chinese && Transcript().Text == "" && ui.Text("上个"), "provisional words stay outside the editable transcript");
            first.Send("上季度的数据");
            first.Send("并标记异常值", SpeechSignal.Partial);
            await ui.Shot("voice-zh", 1230, 776);
            Check(Transcript().Text == "上季度的数据" && !Enabled("插入草稿") && !Ctrl(Key.Enter), "a live transcript cannot be submitted or inserted");
            await ui.Press("停止听写");
            first.Send("这一句不能出现");
            Check(first.Closed && Transcript().Text == "上季度的数据 并标记异常值" && ui.Text("临时识别"),
                "manual stop retains a marked hypothesis, releases the input and ignores late events");
            Transcript().Text = "password=examplefakevalue";
            Check(!Enabled("插入草稿") && ui.Text("疑似凭据"), "voice insert checks for credentials");
            Transcript().Text = new string('a', TextLimits.Brief);
            Check(!Enabled("插入草稿") && ui.Text("请减少"), "combined text length is checked before inserting voice input");
            Transcript().Text = "本季度数据";
            await ui.Press("插入草稿");
            Check(Brief().Text == "核对本季度数据并整理" && Brief().CaretIndex == 7 && runner.Calls.IsEmpty,
                "corrected speech replaces only the selection and never dispatches a call");
            Check(Ctrl(Key.M), "Ctrl+M opens the editor");
            await ui.Layout();
            Walk<ComboBox>(shell).Single(c => c.Name == "SpeechLanguage").SelectedIndex = 1;
            Check(Ctrl(Key.M) && !inputs[^1].Chinese, "explicit dictation uses the selected language");
            inputs[^1].Send("private sample");
            first.Send("stale");
            shell.UpdateCaption(WindowState.Minimized);
            Check(inputs[^1].Closed && Transcript().Text == "private sample", "minimizing stops listening without losing final words");
            shell.UpdateCaption(WindowState.Normal);
            Ctrl(Key.M);
            shell.HandleShortcut(Key.Escape, ModifierKeys.None);
            inputs[^1].Send("more words");
            await ui.Layout();
            Check(inputs[^1].Closed && !ui.Text("private sample") && Brief().Text == "核对本季度数据并整理", "Esc releases the mic and discards the separate transcript");
            fail = true;
            await ui.Press("语音输入");
            await ui.Press("开始听写");
            Check(inputs[^1].Closed && ui.Text("麦克风权限") && !ui.Text("private audio device"), "microphone denial falls back to typing with a safe error");
            await ui.Press("取消");
            fail = false;
            using (var brief = new VoiceInput(Brief(), Factory, duration: TimeSpan.FromMilliseconds(110)))
            {
                brief.Toggle();
                await ui.Until(() => !brief.Listening);
                Check(!brief.Listening && inputs[^1].Closed, "a bounded listening period closes even when there is no audio");
            }
            var running = Add("first");
            var next = Add("second");
            await ui.Until(() => runner.Calls.Count == 1);
            Check(Enabled("打断并接管") && Ctrl(Key.K), "a visible interruption control is available as a session runs");
            await ui.Layout();
            Check(Ctrl(Key.OemPeriod) && Ctrl(Key.OemPeriod), "the interrupt shortcut works over a modal and is idempotent");
            await stopped.Task.WaitAsync(TimeSpan.FromSeconds(2));
            gate.TrySetResult();
            await ui.Until(() => queue.Active == null);
            Check(queue.Paused && queue.Pending.Single() == next && runner.Calls.Count == 1 &&
                running.Parts.All(p => p.Status == Step.Cancelled && p.Answer.Length == 0),
                "interrupt rejects a late completion and prevents the next agent and queued session from starting");
            shell.HandleShortcut(Key.Escape, ModifierKeys.None);
            await ui.Layout();
            queue.Resume();
            await ui.Until(() => runner.Calls.Count == 2);
            await ui.Press("协作台");
            await ui.Press("语音输入"); await ui.Press("开始听写");
            inputs[^1].Send("不要停止操作");
            inputs[^1].Send("停下", SpeechSignal.Partial);
            Check(!inputs[^1].Closed && queue.Active == next, "neither embedded words nor a partial stop phrase takes control");
            inputs[^1].Send("我来接管。");
            await queue.Completion.WaitAsync(TimeSpan.FromSeconds(4));
            Check(inputs[^1].Closed && next.Parts[0].Status == Step.Cancelled && Transcript().Text == "不要停止操作" &&
                runner.Calls.Count == 2, "a standalone voice stop terminates dictation and the running relay");
            await ui.Press("取消");
            Zh = false;
            Check(Ctrl(Key.M), "in-app voice shortcut remains reachable");
            await ui.Shot("voice-small-en", 880, 570);
            Check(Enabled("Start dictation") && VoiceInput.StopPhrase("Stop now!") && !VoiceInput.StopPhrase("do not stop"),
                "English voice input has a separate stop phrase");
            await ui.Press("Cancel");
        }
        finally
        {
            gate.TrySetResult();
            queue.StopAll();
            await queue.Completion.WaitAsync(TimeSpan.FromSeconds(5));
            Zh = true;
        }
    }
}
