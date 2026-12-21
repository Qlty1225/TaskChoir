using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using static TaskChoir.Ui;
using static TaskChoir.Words;

namespace TaskChoir;

internal sealed partial class DeskPanel
{
    internal Func<INarration> NarrationFactory { private get; init; } = () => new DesktopNarration();
    internal TimeProvider VoiceClock { private get; init; } = TimeProvider.System;
    private VoiceConversation? chat;
    private INarration? playback;
    private bool voiceReview, switching;
    private readonly Border chatButton = new(), talkControls = new();
    private readonly UIElement ordinary;
    private Grid spokenBar = null!;
    private readonly DispatcherTimer duration = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly TextBlock voiceBudget = Txt("", 12, Violet, true, true);
    private Button openVoice = null!, askNow = null!;
    private bool Speaking => playback != null;
    internal bool Chatting => chat != null;

    private void InitConversation()
    {
        openVoice = Btn(T("语音对话", "Voice chat"), StartVoiceReview, style: "link", small: true);
        openVoice.ToolTip = T("先核对范围，再连续提问，可听语音答复。", "Review the scope first, then ask by voice and hear answers.");
        askNow = Btn(T("发送本句", "Ask now"), () => AskSpoken(), "\uE724", "main", true);
        spokenBar = Spread(voiceBudget, askNow);
        voice.More.Child = chatButton;
        chatButton.Child = openVoice;
        chatButton.Margin = new Thickness(0, 0, 2, 0);
        voice.Command = Intercept;
        voice.BeforeListening += () =>
        {
            if (chat == null && Speaking) { StopPlayback(); RenderReply(); }
        };
        voice.Changed += () =>
        {
            if (!switching && !voice.Listening && chat != null) EndConversation();
        };
        duration.Tick += (_, _) => ConversationStatus();
    }

    private void StartVoiceReview()
    {
        if (closed || chat != null || talk.Busy || voice.Listening || voiceReview || review != null || Speaking ||
            inspecting || screen.Picking || choice == null || !CheckCurrent()) return;
        screen.Freeze();
        masking = false;
        try
        {
            var member = choice();
            var frame = screen.Attached ? screen.Frame : null;
            var example = DeskProposal.Review(member, setup.Folder, T("你接下来说的问题", "Your upcoming question"), frame, null, screen.Reference);
            if (SensitiveText.Detected(question.Text))
            {
                Note(T("请先移除输入中的疑似凭据。", "Remove possible credentials from the input first."), true);
                return;
            }
            var plan = new StackPanel();
            var detail = member.IsApi ? member.Host : member.Location + "\n" + T("工作目录  ", "Folder  ") + setup.Folder;
            plan.Children.Add(Txt(T("开启短时语音对话", "Start a short voice chat"), 18, Ink, true, true));
            plan.Children.Add(Space(9));
            plan.Children.Add(Box(Col(Txt(member.Label + "  ·  " + member.Transport, 14, Ink, true, true), Space(4),
                Txt(Workbench.RequestLabel(member), 12, Violet, true, true), Space(5), Txt(detail, 12, Muted, false, true)), White, 11, 11));
            plan.Children.Add(Space(10));
            int calls = 3;
            var times = Pick(Enumerable.Range(1, 3).Select(i => T($"{i} 次", i == 1 ? "1 call" : $"{i} calls")), 2, i => calls = i + 1,
                T("语音调用上限", "Voice call limit"));
            times.Name = "VoiceLimit";
            times.Width = 119;
            plan.Children.Add(Spread(Txt(T("2 分钟内最多调用", "Call cap over 2 minutes"), 13, Ink, true, true), times));
            var read = new CheckBox { Content = T("自动朗读答复（建议戴耳机）", "Read replies aloud (use headphones)"),
                FontSize = 13, Name = "AutoNarrate", IsChecked = true, Margin = new Thickness(0, 9, 0, 9) };
            plan.Children.Add(read);
            if (frame != null)
            {
                plan.Children.Add(Box(new ScreenPreview(frame, 162, point: example.Focus), Light, 10, 3, Clear));
                plan.Children.Add(Txt(T("只在首问附上这一帧。请检查隐私内容。", "Only the first question includes this still. Check it for private data."), 12, Red, true, true));
                plan.Children.Add(Space(7));
            }
            if (!string.IsNullOrWhiteSpace(question.Text))
            {
                plan.Children.Add(Txt(T("当前文字会保留在输入框", "Text already in the input"), 12, Ink, true, true));
                plan.Children.Add(Box(Readable(question.Text, 13, 72), White, 9, 9));
                plan.Children.Add(Space(8));
            }
            string phrase = voice.Chinese ? "请回答" : "please answer";
            plan.Children.Add(Txt(T($"开启后麦克风会持续听写。说完问题，停顿后单独说「{phrase}」或点「发送本句」，立即发送输入框里的文字，无需逐次预览。后续问题默认带上轮问答文字。周围的声音或错听也可能触发调用。",
                $"After starting, the mic stays on. Pause after your question, then say “{phrase}” alone or choose Ask now. The input is sent immediately without another review. Follow-ups include the last exchange by default. Background speech or misrecognition can trigger a call."), 12.5, Ink, false, true));
            plan.Children.Add(Space(8));
            plan.Children.Add(Txt(T("调用可能计费。音频只在本机处理，服务或客户端可能留存图文。打断或最小化会结束授权。",
                "Calls may incur charges. Audio stays local. Providers and clients may retain images or text. Interruption or minimizing ends permission.") +
                (member.IsApi ? "" : T(" 本机客户端保留自身权限。", " Local clients retain their permissions.")) +
                (frame != null && member.Kind == Adapter.Codex ? T(" Codex 读取关闭即删的临时 PNG。", " Codex reads a temporary, delete-on-close PNG.") : ""), 12.5, Red, false, true));
            plan.Children.Add(Space(9));
            plan.Children.Add(new Expander { Header = T("查看指令格式", "Show prompt format"), Content = Readable(example.Prompt, 12, 148) });
            var content = new DockPanel { Margin = new Thickness(14, 12, 14, 10) };
            var cancel = Btn(T("返回", "Back"), Back, style: "quiet");
            var accept = Btn(T("确认并开启麦克风", "Allow and start mic"), () =>
            {
                if (!voiceReview || page.Child != content || closed || !CheckCurrent()) return;
                Back();
                try
                {
                    chat = new VoiceConversation(member, setup.Folder, frame, voice.Chinese, calls, read.IsChecked == true, VoiceClock, example.Focus);
                    voice.Conversation = true;
                    chatButton.Child = Btn(T("结束语音对话", "End voice chat"), EndConversation, "\uE71A", "danger", true);
                    talkControls.Child = spokenBar;
                    previous.IsChecked = false;
                    previous.Visibility = Visibility.Collapsed;
                    screen.Freeze();
                    RedrawImage();
                    duration.Start();
                    voice.Toggle();
                    if (chat == null) { Note(T("未能开启语音对话，请检查语音输入。", "Voice chat could not start. Check speech input."), true); return; }
                    Status();
                    ConversationStatus();
                    Note(T($"单独说「{phrase}」发送本句。按打断键结束。", $"Say “{phrase}” by itself to send. Use Interrupt to end."));
                }
                catch (Exception)
                {
                    EndConversation();
                    Note(T("未能开启语音对话，请重新核对连接与设备。", "Could not start. Check connection and device."), true);
                }
            }, style: "main");
            var buttons = Spread(cancel, accept);
            buttons.Margin = new Thickness(0, 10, 0, 0);
            DockPanel.SetDock(buttons, Dock.Bottom); content.Children.Add(buttons);
            content.Children.Add(Scroll(plan));
            voiceReview = true;
            page.Child = content;
            Note(T("确认后开始听写，尚未发起调用。", "Confirmation starts listening. No call yet."));
            Status();
        }
        catch (Exception ex)
        {
            Note(ex is InvalidOperationException or DirectoryNotFoundException ? ex.Message :
                T("请核对问题和成员。", "Check the question and agent."), true);
        }
    }

    private bool Intercept(SpeechUpdate speech)
    {
        if (chat == null) return false;
        if (VoiceConversation.IsAsk(speech, chat.Chinese)) { AskSpoken(); return true; }
        return false;
    }

    private void ConversationStatus()
    {
        if (chat == null) return;
        if (chat.Expired) { EndConversation(); return; }
        int remaining = Math.Max(0, (int)Math.Ceiling(chat.TimeLeft.TotalSeconds));
        string phrase = chat.Chinese ? "请回答" : "please answer";
        voiceBudget.Text = T($"「{phrase}」  ·  余 {chat.Remaining} 次", $"“{phrase}”  ·  {chat.Remaining} left") + $"  ·  {remaining / 60}:{remaining % 60:00}";
        askNow.IsEnabled = chat.Remaining > 0 && voice.Listening && !voice.StopOnly && !talk.Busy && !Speaking &&
            !string.IsNullOrWhiteSpace(question.Text);
    }

    private void AskSpoken()
    {
        if (closed || chat == null || !voice.Listening || voice.StopOnly || talk.Busy || Speaking || choice == null) return;
        if (chat.Expired || !CheckCurrent()) { EndConversation(); return; }
        if (string.IsNullOrWhiteSpace(question.Text))
        {
            Note(T("请先说或输入问题，停顿后再单独说提问口令。", "Speak or type a question, pause, then say the ask phrase."), true);
            return;
        }
        try
        {
            var plan = chat.Take(choice(), setup.Folder, question.Text, screen.Attached ? screen.Frame : null,
                previous.IsChecked == true ? talk.Last : null);
            review = plan;
            _ = Send(plan);
            ConversationStatus();
        }
        catch (Exception e)
        {
            EndConversation();
            Note(e is InvalidOperationException ? e.Message : T("本次语音授权已结束。", "Voice permission ended."), true);
        }
    }

    private void EndConversation()
    {
        if (chat == null) return;
        chat = null;
        voice.Conversation = false;
        duration.Stop();
        StopPlayback();
        if (voice.Listening) voice.Stop(keepPartial: false);
        chatButton.Child = openVoice;
        talkControls.Child = ordinary;
        if (talk.Busy)
        {
            talk.Stop();
            monitor.Stop();
            RestoreQuestion();
        }
        ContextOption(false);
        RedrawImage();
        RenderReply();
        Status();
        Note(T("语音对话已结束。已发送的请求仍可能计费。", "Voice chat ended. Submitted requests may still incur charges."));
    }

    private void ReplyReady(DeskReply answer)
    {
        if (chat == null) return;
        if (chat.Expired) { EndConversation(); return; }
        if (chat.ReadAloud && !SensitiveText.Detected(answer.Text) && question.Text.Length == 0)
            Play(answer);
        else if (chat.Remaining == 0) EndConversation();
        else ConversationStatus();
    }

    private void Play(DeskReply answer)
    {
        if (closed || Speaking || talk.Busy || talk.Last != answer || review != null) return;
        try
        {
            string spoken = DesktopNarration.Excerpt(answer.Text);
            if (voice.Listening && chat == null) voice.Stop();
            var current = playback = NarrationFactory();
            if (chat != null) voice.StopOnly = true;
            RenderReply();
            Status();
            Note(answer.Text.Length > spoken.Length ?
                T("正在朗读开头部分，完整答复可在小窗中查看。", "Reading the beginning. Full text is in the window.") :
                T("本机朗读中。可随时停止。", "Reading aloud on this device. Stop anytime."));
            current.Speak(spoken, voice.Chinese, ok => { if (playback == current) FinishPlayback(ok); });
        }
        catch (Exception ex)
        {
            StopPlayback();
            if (chat != null) EndConversation();
            RenderReply();
            Status();
            Note(ex is InvalidOperationException && !SensitiveText.Detected(ex.Message) ? Short(ex.Message, 160) :
                T("无法朗读，请检查所选语言的本机声音和输出设备。", "Check the local voice and output device."), true);
        }
    }

    private async void FinishPlayback(bool success)
    {
        var active = chat;
        StopPlayback();
        RenderReply();
        Status();
        if (active == null)
        {
            Note(success ? T("朗读已结束。", "Reading ended.") : T("朗读未完成，请检查音频设备。", "Check the audio output."), !success);
            return;
        }
        if (!success || active.Remaining == 0 || active.Expired) { EndConversation(); return; }
        // Keep only stop commands live while playing, then abandon the old
        // recognizer so that a delayed echo can never become the next question.
        voice.StopOnly = true;
        await Task.Delay(450);
        if (chat != active || closed || Speaking) return;
        if (active.Expired) { EndConversation(); return; }
        switching = true;
        try
        {
            voice.Stop(keepPartial: false);
            voice.StopOnly = false;
            voice.Toggle();
        }
        finally { switching = false; }
        if (!voice.Listening) EndConversation();
        else Note(T("可以继续提问。", "Ready for your next question."));
        Status();
    }

    private void StopPlayback()
    {
        var speaker = playback;
        playback = null;
        speaker?.Dispose();
        voice.StopOnly = false;
    }
}
