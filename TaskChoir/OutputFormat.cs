using System.Windows.Controls;
using static TaskChoir.Ui;
using static TaskChoir.Words;

namespace TaskChoir;

internal sealed partial class Workbench
{
    // A visible sentence in the brief. Never attach hidden instructions on send.
    private static readonly (string Label, string English, string Prompt, string EnglishPrompt)[] OutputStyles =
    [
        ("重点摘要", "Briefing", "先用一句话给出结论，再用小标题和短列表列出关键依据、风险和下一步。",
            "Start with a one-sentence conclusion. Use headings and short lists for evidence, risks and next steps."),
        ("对比表格", "Comparison table", "先给结论，用 Markdown 表格逐项对比，标明单位和汇总范围。缺失值留缺，已知小计不得用来推算整体指标。最后说明选择依据。",
            "Lead with the conclusion. Compare in a Markdown table with units and scope. Mark missing values and never infer totals from partial data. Explain the choice."),
        ("操作步骤", "Procedure", "列出前置条件，再按编号给出每步操作、预期结果和验收方法。代码独立成块。",
            "List prerequisites, then number the actions with expected results and checks. Use fenced blocks for code."),
        ("图片排行", "Ranking chart", "请直接交付一张图片排行，标出标题、名次、数值和单位。简要说明依据和汇总范围。数据缺失时不排名，不用局部数据推算完整指标。",
            "Create an image of the ranking with a title, ranks, values and units. State the basis and scope briefly. Exclude incomplete entries and never use partial data to infer full metrics."),
        ("直接出图", "Create an image", "请直接交付完整图片，确保文字清晰、内容与任务一致。",
            "Create an image that meets the brief, with clear and readable labels."),
        ("仅文字", "Text only", "只需文字，保留必要的标题、列表和表格，不要生成图片。",
            "Text only. Keep useful headings, lists and tables. Do not generate an image.")
    ];

    private void ChooseOutputFormat()
    {
        if (composer == null) return;
        string source = composer.Text;
        var prompts = OutputStyles.Select(s => T("输出要求：" + s.Prompt, "Output request: " + s.EnglishPrompt)).ToList();
        int at = AgentArtwork.AttachmentStart(source);
        if (at < 0) at = source.Length;
        string goal = source[..at], tail = source[at..];
        int start = goal.LastIndexOf('\n') + 1;
        var current = OutputStyles.Select((s, i) =>
            (goal[start..] == "输出要求：" + s.Prompt || goal[start..] == "Output request: " + s.EnglishPrompt) ? i : -1)
            .FirstOrDefault(i => i >= 0, -1);
        var options = OutputStyles.Select(s => T(s.Label, s.English)).ToList();
        if (current >= 0)
        {
            goal = goal[..(start > 1 && goal[start - 2] == '\r' ? start - 2 : Math.Max(0, start - 1))];
            options.Add(T("移除格式要求", "Remove output request"));
            prompts.Add("");
        }
        int choice = Math.Max(0, current);
        var preview = Txt("", 14, Ink, false, true);
        var delivery = Txt("", 12.5, Violet, true, true);
        var counter = Txt("", 12, Muted);
        string result = "";
        bool conflict = false;
        void Apply()
        {
            if (composer == null || composer.Text != source || conflict || result.Length > TextLimits.Brief) return;
            CloseDialog();
            ChangeBrief(result, result.Length - tail.Length, 0);
        }
        var apply = Btn(T("应用到任务", "Apply to task"), Apply, style: "main", small: true);
        void Show(int i)
        {
            string prompt = prompts[i];
            preview.Text = prompt.Length == 0 ? T("只移除上次添加的格式要求。", "Remove only the previous output request.") : prompt;
            result = goal + (goal.Length > 0 && prompt.Length > 0 ? "\r\n" : "") + prompt + tail;
            bool picture = AgentArtwork.Requested(result);
            conflict = !picture && AgentArtwork.Requested(prompt);
            delivery.Text = picture ? T("工作台会向 Agent 请求图片。", "TaskChoir will request an image.") :
                conflict ? T("任务中有不出图的要求，请先核对原文。", "The brief asks for no image. Review the original wording.") :
                T("工作台不会追加作图指令。", "TaskChoir will not add drawing instructions.");
            delivery.Foreground = Paint(conflict ? Red : Violet);
            counter.Text = result.Length.ToString("N0") + " / " + TextLimits.Brief.ToString("N0");
            apply.IsEnabled = !conflict && result.Length <= TextLimits.Brief && result != source;
            counter.Foreground = Paint(result.Length > TextLimits.Brief ? Red : Muted);
        }
        var styles = Pick(options, choice, Show, T("输出格式", "Output format"));
        styles.Name = "OutputStyle";
        Show(choice);
        var panel = Col(Txt(T("要求会写入共同任务，可继续编辑。应用时不会调用 Agent。",
            "The request is added to the editable brief. Applying it makes no agent call."), 13, Muted, false, true),
            Space(13), styles, Space(12), Box(preview, Light, 10, 14, Clear), Space(10), delivery, Space(8), counter);
        Modal(T("输出格式", "Output format"), panel, Buttons(Btn(T("取消", "Cancel"), CancelDialog, style: "quiet", small: true), apply), 530,
            focus: styles);
    }
}
