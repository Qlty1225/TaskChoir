using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using static TaskChoir.Ui;
using static TaskChoir.Words;

namespace TaskChoir;

internal sealed partial class Workbench
{
    internal Func<IDictation> DictationFactory { private get; init; } = () => new DesktopDictation();
    private VoiceInput? voice;

    private void EndDictation()
    {
        voice?.Dispose();
        voice = null;
    }

    private void Dictate()
    {
        if (composer == null) return;
        if (assistant?.Guide.Listening == true) assistant.Guide.SuspendMedia();
        var owner = draft;
        string original = draft.Text;
        int start = Math.Clamp(draft.Selection, 0, original.Length);
        int length = Math.Clamp(draft.SelectionLength, 0, original.Length - start);
        var editor = Input("", T("语音转文字", "Transcript"), TextLimits.Brief, true);
        editor.Name = "Transcript";
        editor.FontSize = 16;
        editor.Padding = new Thickness(12);
        void Fit() => editor.Height = Math.Clamp(ActualHeight - 403, 112, 244);
        var input = new VoiceInput(editor, DictationFactory, Interrupt);
        var status = Txt("", 12.5, Muted, false, true);
        var insert = Btn(T("插入草稿", "Insert into brief"), () =>
        {
            if (voice != input || input.Listening || owner != draft || draft.Text != original ||
                string.IsNullOrWhiteSpace(editor.Text) || SensitiveText.Detected(editor.Text)) return;
            string value = original.Remove(start, length).Insert(start, editor.Text);
            if (value.Length > TextLimits.Brief) return;
            CloseDialog();
            ChangeBrief(value, start + editor.Text.Length, 0);
        }, style: "main");
        void Update()
        {
            int extra = original.Length - length + editor.Text.Length - TextLimits.Brief;
            bool sensitive = SensitiveText.Detected(editor.Text);
            insert.IsEnabled = !input.Listening && extra <= 0 && !sensitive && !string.IsNullOrWhiteSpace(editor.Text);
            status.Foreground = Paint(extra > 0 || sensitive ? Red : Muted);
            status.Text = extra > 0 ? T($"请减少 {extra:N0} 个字符。", $"Remove {extra:N0} characters.") :
                sensitive ? T("请先移除疑似凭据。", "Remove possible credentials first.") :
                input.Listening ? T("停止听写后可插入。", "Stop dictation to insert.") :
                length > 0 ? T($"将替换选中的 {length:N0} 个字符。", $"Replaces {length:N0} selected characters.") :
                T("插入光标处，可继续编辑。", "Inserts at the cursor.");
        }
        editor.TextChanged += (_, _) => Update();
        input.Changed += Update;
        Update();
        var details = Col(Box(input.Panel, Light, 12, 13, Clear), Space(13),
            Hint(editor, T("点「开始听写」，也可以直接输入…", "Start dictation or type here…"), 12, 12), Space(10),
            Txt(T("使用 Windows 本机识别，每次最长 2 分钟。TaskChoir 不保存录音，也不会自动发送文字。",
                  "Windows recognizes speech locally for up to two minutes. TaskChoir saves no audio and never sends text automatically."), 12, Muted, false, true));
        Modal(T("语音输入", "Voice input"), details,
            Spread(status, Buttons(Btn(T("取消", "Cancel"), CancelDialog, style: "quiet"), insert)),
            563, focus: input.StartButton, fit: Fit);
        voice = input;
    }

    private void Interrupt()
    {
        assistant?.Guide.CancelSide();
        InterruptQueue();
    }

    private void InterruptQueue()
    {
        bool running = queue.Busy;
        queue.Interrupt();
        if (voice?.Listening == true) voice.Stop();
        Notify(running ? (queue.Paused ? T("已暂停队列。", "Queue on hold. ") : "") +
            T("已请求停止，已发出的请求仍可能计费。", "Stop requested. Submitted requests may still incur charges.") :
            T("已接管，协作队列中没有运行任务。", "In your control. No active team session."));
    }

    private Button InterruptButton()
    {
        var button = Btn(T("打断并接管", "Interrupt"), Interrupt, "\uE71A", "danger", true);
        button.ToolTip = T("停止当前调用并暂停队列", "Stop current calls and hold the queue") + "   ·   Ctrl+.";
        AutomationProperties.SetAutomationId(button, "Interrupt");
        return button;
    }
}
