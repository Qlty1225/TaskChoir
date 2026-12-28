using System.Windows;
using System.Windows.Controls;
using static TaskChoir.Ui;
using static TaskChoir.Words;

namespace TaskChoir;

internal sealed partial class Workbench
{
    private void SelectForSend(Session run, List<Part> targets, AnswerSlice[]? prior, Action<AnswerSlice[]?> review)
    {
        if (prior == null && !targets.Any(p => Conductor.ReviewSize(run, p))) { review(null); return; }
        var sources = Conductor.Sources(run, targets[0]);
        if (targets.Any(p => !Conductor.Sources(run, p).SequenceEqual(sources)))
            throw new InvalidOperationException(T("各项依赖不同，请单独核对转交。", "Review each handoff separately. Its sources differ."));
        int Measure(AnswerSlice[] ranges, bool _) => targets.Max(p => Conductor.ComposePrompt(run, p, ranges).Length);
        SelectMaterial(sources, prior, false, Measure, (selection, _) => review(selection));
    }

    private static FrameworkElement PagedText(string text, double size, double max, string name = "", string? description = null,
        bool format = false)
    {
        if (text.Length <= TextLimits.Page)
        {
            var body = Readable(text, size, max);
            if (name != "") body.Name = name;
            if (description != null) System.Windows.Automation.AutomationProperties.SetName(body, description);
            return format ? ReplyPresentation.Card(body) : body;
        }
        var pages = TextLimits.Pages(text).ToArray();
        var literal = format ? PaperLayout.LiteralPages(text, pages) : null;
        int page = 0;
        var field = Readable("", size, max);
        if (name != "") field.Name = name;
        if (description != null) System.Windows.Automation.AutomationProperties.SetName(field, description);
        ComboBox selector = null!;
        var previous = IconBtn("\uE76B", T("上一段", "Previous segment"), () => selector.SelectedIndex--);
        var next = IconBtn("\uE76C", T("下一段", "Next segment"), () => selector.SelectedIndex++);
        void Show(int index)
        {
            page = index;
            var (start, count) = pages[index];
            field.Text = text.Substring(start, count);
            field.ScrollToHome();
            previous.IsEnabled = index > 0; next.IsEnabled = index < pages.Length - 1;
        }
        selector = Pick(Enumerable.Range(1, pages.Length).Select(n => $"{n} / {pages.Length}"), 0, Show,
            T("查看段落", "View segment"));
        selector.Width = 92; selector.Name = name == "PromptText" ? "PromptSegment" : "TextSegment";
        Show(0);
        return Col(Spread(Txt(T($"{text.Length:N0} 字符", $"{text.Length:N0} chars"), 11.5, Muted, false, true),
            Row(previous, selector, next)), Space(6), format ? ReplyPresentation.Card(field, () => literal![page]) : field);
    }

    private sealed class SliceOption(Part part, CheckBox include, ComboBox from, ComboBox to,
        (int Start, int Length)[] pages, Expander preview)
    {
        private readonly string digest = CallFacts.Digest(part.Answer);
        internal bool Enabled => include.IsChecked == true;
        internal AnswerSlice Value()
        {
            var start = pages[from.SelectedIndex].Start;
            var last = pages[to.SelectedIndex];
            return new(part.Id, start, last.Start + last.Length - start, digest);
        }
        internal void Refresh()
        {
            from.IsEnabled = to.IsEnabled = Enabled;
            var value = Value();
            preview.Header = T($"查看第 {value.Start + 1:N0} 至 {value.Start + value.Length:N0} 个字符",
                $"Preview characters {value.Start + 1:N0}–{value.Start + value.Length:N0}");
            preview.Content = preview.IsExpanded ? PagedText(value.Resolve(part), 13, 190) : null;
        }
    }

    // Inspect the exact payload size before showing the final send confirmation.
    // No mutation of the originals, and cancelling never broadens an earlier scope.
    private void SelectMaterial(IReadOnlyList<Part> sources, AnswerSlice[]? prior, bool draftMode,
        Func<AnswerSlice[], bool, int> measure, Action<AnswerSlice[], bool> review)
    {
        if (prior != null) AnswerSlice.ResolveAll(sources, prior);
        var content = Col(Txt(T("每段最多 12,000 字符。可排除整份答复，或选择连续几段。预览不会更改原文。",
            "Segments hold up to 12,000 characters. Exclude a reply or pick consecutive segments. The original text stays intact."), 13, Muted, false, true));
        var brief = new CheckBox
        {
            Name = "IncludeOriginal", Content = T("保留原始任务", "Keep the original brief"), IsChecked = true,
            VerticalContentAlignment = VerticalAlignment.Center
        };
        if (draftMode) { content.Children.Add(Space(12)); content.Children.Add(brief); }
        var status = Txt("", 13, Ink, true, true);
        var options = new List<SliceOption>();
        int limit = draftMode ? TextLimits.Brief : TextLimits.Prompt;
        AnswerSlice[] Chosen() => options.Where(o => o.Enabled).Select(o => o.Value()).ToArray();
        var accept = Btn(draftMode ? T("生成草稿", "Create draft") : T("核对发送范围", "Review recipients"), () => Safe(() =>
        {
            var selection = Chosen();
            bool includeBrief = brief.IsChecked == true;
            if (selection.Length == 0 || measure(selection, includeBrief) > limit) return;
            review(selection, includeBrief);
        }), style: "main");
        void Update()
        {
            var chosen = Chosen();
            int length = chosen.Length == 0 ? 0 : measure(chosen, brief.IsChecked == true);
            accept.IsEnabled = chosen.Length > 0 && length <= limit;
            status.Foreground = Paint(accept.IsEnabled ? Violet : Red);
            string kind = draftMode ? T("草稿", "Draft") : T("最长单次指令", "Longest prompt");
            status.Text = chosen.Length == 0 ? T("请至少选择一份答复。", "Select at least one reply.") :
                T($"已选 {chosen.Length} 份   ·   {kind} {length:N0} / {limit:N0} 字符",
                    $"{chosen.Length} selected   ·   {kind} {length:N0} / {limit:N0} characters") +
                (length > limit ? T("。请缩小范围。", ". Select less material.") : "");
        }
        brief.Click += (_, _) => Update();
        foreach (var source in sources)
        {
            if (source.Answer.Length == 0) continue;
            var saved = prior?.FirstOrDefault(s => s.PartId == source.Id);
            var pages = TextLimits.Pages(source.Answer).ToArray();
            int first = saved == null ? 0 : Array.FindIndex(pages, p => p.Start == saved.Start);
            int last = saved == null ? pages.Length - 1 : Array.FindIndex(pages, p => p.Start + p.Length == saved.Start + saved.Length);
            if (first < 0 || last < first) throw new InvalidOperationException(T("上次选取的范围已无法还原。", "The previous excerpt cannot be reconstructed."));
            var include = new CheckBox
            {
                Name = "IncludeAnswer", IsChecked = prior == null || saved != null, VerticalContentAlignment = VerticalAlignment.Center,
                Content = Txt(source.Name + "  ·  " + source.Phase.Caption() + "  ·  " + source.Answer.Length.ToString("N0"), 13, Ink, true, true)
            };
            var from = Pick(Enumerable.Range(1, pages.Length).Select(i => T($"第 {i} 段", $"Part {i}")), first,
                _ => { }, T("起始段", "Start segment"));
            var to = Pick(Enumerable.Range(1, pages.Length).Select(i => T($"第 {i} 段", $"Part {i}")), last,
                _ => { }, T("结束段", "End segment"));
            from.Name = "SliceFrom"; to.Name = "SliceTo"; from.Width = to.Width = 100;
            var preview = new Expander { Foreground = Paint(Violet), FontSize = 12.5 };
            var option = new SliceOption(source, include, from, to, pages, preview);
            options.Add(option);
            void Refresh() { option.Refresh(); Update(); }
            from.SelectionChanged += (_, _) => { if (to.SelectedIndex < from.SelectedIndex) to.SelectedIndex = from.SelectedIndex; else Refresh(); };
            to.SelectionChanged += (_, _) => { if (from.SelectedIndex > to.SelectedIndex) from.SelectedIndex = to.SelectedIndex; else Refresh(); };
            preview.Expanded += (_, _) => option.Refresh();
            preview.Collapsed += (_, _) => option.Refresh();
            include.Click += (_, _) => Refresh();
            option.Refresh();
            UIElement line = pages.Length == 1 ? include : Spread(include, Row(X(8), from, X(8), Txt("–", 13, Muted), X(8), to));
            content.Children.Add(Space(12));
            content.Children.Add(Box(Col(line, Space(7), preview), Light, 10, 13, Clear));
        }
        Update();
        if (!draftMode)
        {
            content.Children.Add(Space(12));
            content.Children.Add(Txt(T("指令长度包含任务和格式字符。实际费用和上下文上限以服务方为准。下一步仍需确认发送。",
                "Prompt length includes the brief and formatting. Provider costs and context limits vary. Sending requires a separate confirmation."), 12.5, Muted, false, true));
        }
        Modal(draftMode ? T("选择带入草稿的内容", "Select material for the draft") : T("选择长答复的转交范围", "Select handoff excerpts"),
            content, Col(status, Space(12), Buttons(Btn(T("取消", "Cancel"), CancelDialog, style: "quiet"), accept)), 644);
    }
}
