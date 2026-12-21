using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using static TaskChoir.Ui;
using static TaskChoir.Words;

namespace TaskChoir;

// Owns one explicit listening period. A late event cannot reach a new period,
// another editor, or a window that has already gone away.
internal sealed class VoiceInput : IDisposable
{
    private readonly Func<IDictation> create;
    private readonly TextBox field;
    private readonly ComboBox language;
    private readonly TextBlock state, partial;
    private readonly Button start, stop;
    private readonly Action? interrupt;
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly Stopwatch elapsed = new();
    private readonly TimeSpan maxDuration;
    private IDictation? source;
    private bool closed;
    internal bool Listening => source != null;
    internal bool Chinese => language.SelectedIndex == 0;
    private bool quiet, conversation;
    internal bool StopOnly
    {
        get => quiet;
        set { quiet = value; if (Listening) ListeningStatus(); }
    }
    internal bool Conversation
    {
        get => conversation;
        set { conversation = value; Controls(); if (Listening) ListeningStatus(); }
    }
    internal Func<SpeechUpdate, bool>? Command { get; set; }
    internal event Action? Changed;
    internal event Action? BeforeListening;
    internal FrameworkElement Panel { get; }
    internal Button StartButton => start;
    internal Border More { get; } = new();

    internal VoiceInput(TextBox target, Func<IDictation> factory, Action? takeOver = null, TimeSpan? duration = null)
    {
        field = target;
        create = factory;
        interrupt = takeOver;
        maxDuration = duration ?? TimeSpan.FromSeconds(120);
        language = Pick(["普通话", "English (US)"], Zh ? 0 : 1, _ => { }, T("识别语言", "Speech language"));
        language.Width = 133;
        language.Name = "SpeechLanguage";
        state = Txt("", 12, Muted, true, true);
        state.Name = "SpeechState";
        AutomationProperties.SetLiveSetting(state, AutomationLiveSetting.Polite);
        partial = Txt("", 13, Violet);
        partial.Name = "SpeechPartial";
        partial.Visibility = Visibility.Collapsed;
        start = Btn(T("开始听写", "Start dictation"), Start, "\uE720", "soft", true);
        stop = Btn(T("停止听写", "Stop dictation"), () => Stop(), "\uE71A", "danger", true);
        Panel = Col(Spread(Row(language), Row(More, start, stop)), Space(6), state, partial);
        timer.Tick += (_, _) =>
        {
            if (elapsed.Elapsed >= maxDuration) Stop(T("已到听写时限，可再次开始。", "Time limit reached. Start again to continue."));
            else ListeningStatus();
        };
        Update(T("麦克风已关闭", "Microphone off"));
    }

    internal static bool StopPhrase(string phrase)
    {
        string words = phrase.Trim().TrimEnd('.', '!', '。', '！', '?', '？').Trim();
        if (words.Replace(" ", "") is "我来接管" or "停止操作" or "停下" or "停止" or "打断") return true;
        return words.ToLowerInvariant() is "stop now" or "stop" or "take over" or "let me take over";
    }

    private void Controls()
    {
        language.IsEnabled = !Listening;
        start.Visibility = Listening || Conversation ? Visibility.Collapsed : Visibility.Visible;
        stop.Visibility = Listening && !Conversation ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Update(string message, bool error = false)
    {
        Controls();
        state.Text = message;
        state.Foreground = Paint(error ? Red : Listening ? Mint : Muted);
        Changed?.Invoke();
    }

    private void ListeningStatus()
    {
        int remaining = Math.Max(0, (int)Math.Ceiling((maxDuration - elapsed.Elapsed).TotalSeconds));
        var time = $"{remaining / 60}:{remaining % 60:00}";
        string command = Chinese ? "停下" : "stop";
        state.Text = (StopOnly ? T("只听停止口令", "Stop command only") : T("正在听写", "Listening")) +
            (Conversation ? "" : "  ·  " + time) +
            (interrupt == null ? "" : T($"  ·  单独说「{command}」可打断", $"  ·  Say “{command}” to interrupt"));
    }

    internal void Toggle()
    {
        if (Listening) Stop();
        else Start();
    }

    private void Start()
    {
        if (closed || Listening) return;
        try
        {
            BeforeListening?.Invoke();
            source = create();
            var mine = source;
            elapsed.Restart();
            Update(T("正在打开麦克风…", "Starting microphone…"));
            mine.Start(language.SelectedIndex == 0, u =>
            {
                if (closed || source != mine) return;
                switch (u.Signal)
                {
                    case SpeechSignal.Partial:
                        if (!StopOnly) Preview(u.Text);
                        break;
                    case SpeechSignal.Phrase:
                        Preview("");
                        if (interrupt != null && StopPhrase(u.Text))
                        {
                            Stop(keepPartial: false);
                            interrupt();
                        }
                        else if (!StopOnly && Command?.Invoke(u) != true && !Append(u.Text)) Stop(Full, false, true);
                        break;
                    case SpeechSignal.Missed:
                        if (!StopOnly) Preview(T("没听清，请再说一遍。", "Please repeat that phrase."), hint: true);
                        break;
                    case SpeechSignal.End:
                        Stop();
                        break;
                }
            });
            if (source == mine) { ListeningStatus(); timer.Start(); }
        }
        catch (Exception ex)
        {
            Stop(ex is InvalidOperationException ? ex.Message :
                T("无法听写。请检查麦克风权限、默认输入设备和语音包，或改用键盘。",
                  "Check microphone access, the default input and the speech pack, or type instead."), false, true);
        }
    }

    private string pending = "";
    private static string Full => T("输入空间不足，最后一句未添加。请先缩短文字。", "Last phrase did not fit. Shorten the text first.");
    private void Preview(string text, bool hint = false)
    {
        pending = hint ? "" : text.Trim();
        partial.Text = text;
        partial.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private bool Append(string next)
    {
        if (string.IsNullOrWhiteSpace(next)) return true;
        string addition = (field.Text.Length > 0 && !char.IsWhiteSpace(field.Text[^1]) ? " " : "") + next.Trim();
        if (field.Text.Length + addition.Length > field.MaxLength) return false;
        field.AppendText(addition);
        field.CaretIndex = field.Text.Length;
        field.ScrollToEnd();
        return true;
    }

    internal void Stop(string? message = null, bool keepPartial = true, bool error = false)
    {
        timer.Stop();
        elapsed.Stop();
        var active = source;
        source = null;
        active?.Dispose();
        if (keepPartial && pending.Length > 0)
        {
            bool ok = Append(pending);
            error = !ok;
            message = ok ? T("最后一句取自临时识别结果，请核对。", "Review the last phrase. It came from a partial result.") : Full;
        }
        Preview("");
        Update(message ?? T("麦克风已关闭", "Microphone off"), error);
    }

    public void Dispose()
    {
        if (closed) return;
        closed = true;
        Stop(keepPartial: false);
        Changed = null;
        BeforeListening = null;
        Command = null;
    }
}
