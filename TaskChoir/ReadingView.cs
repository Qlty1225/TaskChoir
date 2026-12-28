using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Threading;
using static TaskChoir.Ui;
using static TaskChoir.Words;

namespace TaskChoir;

internal sealed partial class Workbench
{
    private int readingSize = 15;
    internal Func<string, string?>? SelectReplyPath { private get; init; }
    internal Action<string>? CopyReplyText { private get; init; }

    private void OpenReader(Session run, Part? initial = null, bool search = false,
        string keyword = "", int startAt = 0, bool single = false, bool raw = false)
    {
        if (AnswerReader.Open(run) is not { } reader)
        {
            Notify(T("暂无可公开阅读的答复。请等待答复完成或结束盲选。", "No readable replies yet. Wait for completion or finish blind review."));
            return;
        }
        int section = Math.Max(0, Array.FindIndex(reader.Items, item => item.Part == initial));
        var item = reader.Items[section];
        int page = 0, hit = -1;
        bool changing = false;
        var body = Readable("", readingSize, 680);
        body.Name = "ReadingText";
        body.Padding = new Thickness(4, 1, 10, 1);
        body.IsInactiveSelectionHighlightEnabled = true;
        body.SelectionBrush = Paint("#A294F3");
        AutomationProperties.SetName(body, T("答复正文", "Reply text"));
        var print = ReplyDocument.Create("", readingSize, 680);
        print.Name = "ReadingLayout";
        AutomationProperties.SetName(print, T("排版答复", "Formatted reply"));
        var surface = new Grid();
        surface.Children.Add(body);
        surface.Children.Add(print);
        var query = Input(keyword, T("在答复中查找", "Find in replies"), 180);
        query.Name = "ReplyQuery";
        query.ToolTip = T("查找时按原文定位，清除后返回阅读", "Search uses original text. Clear to return to reading.");
        var counts = Txt("", 12, Violet, true);
        var position = Txt("", 12, Muted, true);
        var caption = Txt("", 12, Muted);
        int countedSection = -1;
        var context = Txt("", 13, Muted);
        context.Name = "MatchContext";
        context.Height = 26;
        var matches = reader.Search("");
        var only = new CheckBox
        {
            Content = T("仅本份", "This reply"), IsChecked = single, VerticalContentAlignment = VerticalAlignment.Center,
            IsEnabled = reader.Items.Length > 1, FontSize = 12.5,
            Width = Zh ? 74 : 101
        };
        AutomationProperties.SetAutomationId(only, "SingleReply");
        var sources = Pick(reader.Items.Select((s, i) => $"{i + 1}.   " + s.Title), section, _ => { }, T("切换答复", "Choose reply"));
        sources.Name = "ReadingSource";
        var font = Txt("", 12, Muted, true);
        Button before = null!, after = null!, previous = null!, next = null!, smaller = null!, larger = null!, selection = null!;
        var toggle = new Border();
        Button rawButton = null!, styledButton = null!;
        before = IconBtn("\uE70E", T("上一处匹配", "Previous match"), () => Navigate(-1), "soft");
        after = IconBtn("\uE70D", T("下一处匹配", "Next match"), () => Navigate(1), "soft");
        previous = IconBtn("\uE76B", T("上一段", "Previous segment"), () => Segment(page - 1));
        next = IconBtn("\uE76C", T("下一段", "Next segment"), () => Segment(page + 1));
        smaller = IconBtn("\uE738", T("减小字号", "Smaller text"), () => Zoom(-1));
        larger = IconBtn("\uE710", T("增大字号", "Larger text"), () => Zoom(1));
        selection = Btn(T("摘录到新草稿", "Draft from selection"), () => Safe(Excerpt), "\uE70F", "link", true);
        var choose = Btn(T("定位步骤", "Go to step"), () => GoToStep(run, item.Part), "\uE8FD", "quiet", true);

        rawButton = Btn(T("查看原文", "Original"), () => { raw = true; Display(); }, "\uE943", "quiet", true);
        styledButton = Btn(T("排版阅读", "Format"), () => { raw = false; Display(); }, "\uE8A5", "soft", true);
        bool Formatted() => !raw && query.Text.Length == 0;
        void CanExcerpt() => selection.IsEnabled = Formatted() ? !print.Selection.IsEmpty : body.SelectionLength > 0;
        void Display()
        {
            bool styled = Formatted();
            toggle.Child = styled ? rawButton : styledButton;
            styledButton.IsEnabled = query.Text.Length == 0;
            styledButton.ToolTip = styledButton.IsEnabled ? null : T("清除查找后可切换", "Clear search to switch");
            body.Visibility = styled ? Visibility.Collapsed : Visibility.Visible;
            print.Visibility = styled ? Visibility.Visible : Visibility.Collapsed;
            if (styled && body.Tag != null && (!Equals(print.Tag, body.Tag) || print.FontSize != readingSize))
            {
                bool changed = !Equals(print.Tag, body.Tag);
                double offset = print.VerticalOffset;
                ReplyDocument.Render(print, body.Text, readingSize, item.Literal(page));
                print.Tag = body.Tag;
                if (changed) print.ScrollToHome();
                else print.ScrollToVerticalOffset(offset);
            }
            CanExcerpt();
        }

        void Zoom(int delta)
        {
            readingSize = Math.Clamp(readingSize + delta, 12, 23);
            body.FontSize = readingSize;
            body.SetValue(TextBlock.LineHeightProperty, Math.Ceiling(readingSize * 1.72));
            font.Text = readingSize.ToString();
            smaller.IsEnabled = readingSize > 12;
            larger.IsEnabled = readingSize < 23;
            Display();
        }

        void Excerpt()
        {
            var snippet = Formatted() ? SourceExcerpt(print, body.Text, item.Literal(page)) : body.SelectedText;
            if (snippet == null)
            {
                raw = true;
                Display();
                Notify(T("排版选区无法与原文准确对应。已切换到原文，请重新选择。", "Selection differs from the source. Select it again in Original view."));
                return;
            }
            if (snippet.Length == 0) return;
            var material = T("请根据以下摘录继续完成任务。", "Continue the task using the following excerpt.") +
                "\r\n\r\n【" + item.Title + "】\r\n" + snippet;
            if (material.Length > TextLimits.Brief) { Notify(T("摘录过长。", "Selection too long.")); return; }
            CloseDialog();
            EditFromSession(run, material, false);
        }

        void Highlight(int source, int offset, int length)
        {
            changing = true;
            section = source;
            item = reader.Items[source];
            sources.SelectedIndex = section;
            var frame = item.Window(offset, length);
            page = frame.Index;
            if (body.Tag is not ValueTuple<int, int, int> prior || prior != (section, frame.Start, frame.Length))
            {
                body.Text = item.Text.Substring(frame.Start, frame.Length);
                body.Tag = (section, frame.Start, frame.Length);
            }
            if (countedSection != section)
            {
                countedSection = section;
                int? count = ReplyPresentation.BodyLength(item.Text);
                string bodyCount = count is int n ? T($"正文 {n:N0} 字 · ", $"{n:N0} in text · ") : "";
                caption.Text = bodyCount + T($"原文 {item.Text.Length:N0} 字符", $"{item.Text.Length:N0} raw chars") +
                    (reader.Items.Length > 1 ? " · " + T($"第 {section + 1}/{reader.Items.Length} 份", $"Reply {section + 1}/{reader.Items.Length}") : "");
                caption.ToolTip = count == null
                    ? T("原文包含空白、换行和标记。", "The source includes spaces, line breaks and markup.")
                    : T("正文按纯文本计数，含标点和表格内容，忽略空白。原文包含空白、换行和标记。",
                        "Text counts non-space characters in the plain copy, including punctuation and cells. The source includes whitespace and markup.");
            }
            position.Text = T($"第 {page + 1}/{item.Pages.Length} 段", $"Segment {page + 1}/{item.Pages.Length}");
            previous.IsEnabled = page > 0; next.IsEnabled = page < item.Pages.Length - 1;
            body.Select(offset - frame.Start, length);
            Display();
            changing = false;
            if (length == 0) body.ScrollToHome();
            else Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                if (dialogQuery != query || body.SelectionLength == 0) return;
                body.UpdateLayout();
                int line = body.GetLineIndexFromCharacterIndex(body.SelectionStart);
                if (line >= 0) body.ScrollToLine(Math.Max(0, line - 2));
            }));
        }

        void CountMatches()
        {
            bool any = matches.Count > 0;
            before.IsEnabled = after.IsEnabled = any;
            counts.Text = query.Text.Length == 0 ? "" : !any ? T("无匹配", "No matches") :
                hit < 0 ? T($"{matches.Count:N0} 处", $"{matches.Count:N0} hits") : $"{hit + 1:N0} / {matches.Count:N0}";
            context.Inlines.Clear();
            if (hit >= 0 && any)
            {
                int at = matches.At(hit).Offset;
                int start = Math.Max(0, at - 22);
                int end = Math.Min(item.Text.Length, at + matches.Length + 35);
                if (!TextLimits.Boundary(item.Text, start)) start--;
                if (!TextLimits.Boundary(item.Text, end)) end++;
                static string Line(string text) => text.Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ');
                context.Inlines.Add(new Run((start > 0 ? "… " : "") + Line(item.Text[start..at])));
                context.Inlines.Add(new Run(item.Text.Substring(at, matches.Length))
                {
                    Background = Paint("#FFE392"), Foreground = Paint(Ink), FontWeight = FontWeights.Bold
                });
                context.Inlines.Add(new Run(Line(item.Text[(at + matches.Length)..end]) + (end < item.Text.Length ? " …" : "")));
            }
            else context.Text = T("Enter 下一处    ·    Shift+Enter 上一处    ·    选中文字可摘录", "Enter for next    ·    Shift+Enter for previous    ·    Select text for a draft");
        }

        void Segment(int index)
        {
            if (index < 0 || index >= item.Pages.Length) return;
            hit = -1;
            Highlight(section, item.Pages[index].Start, 0);
            CountMatches();
        }

        void Navigate(int direction)
        {
            if (matches.Count == 0) return;
            if (hit < 0)
            {
                var first = matches.AtOrAfter(section, item.Pages[page].Start);
                hit = first + (direction < 0 ? -1 : 0);
            }
            else hit += direction;
            hit = (hit + matches.Count) % matches.Count;
            var where = matches.At(hit);
            Highlight(where.Section, where.Offset, matches.Length);
            CountMatches();
        }

        void Search(bool jump)
        {
            hit = -1;
            matches = reader.Search(query.Text, only.IsChecked == true ? section : null);
            if (jump && matches.Count > 0) Navigate(1);
            else
            {
                var standard = item.Pages[page];
                if (body.Text.Length != standard.Length) Highlight(section, standard.Start, 0);
                else
                {
                    body.Select(body.SelectionStart, 0);
                    Display();
                }
                CountMatches();
            }
        }

        void ReturnToReader()
        {
            int offset = hit >= 0 ? matches.At(hit).Offset : item.Pages[page].Start;
            OpenReader(run, item.Part, false, query.Text, offset, only.IsChecked == true, raw);
        }

        sources.SelectionChanged += (_, _) =>
        {
            if (changing || sources.SelectedIndex < 0) return;
            section = sources.SelectedIndex;
            item = reader.Items[section];
            Segment(0);
            if (only.IsChecked == true) Search(true);
            else if (matches.Positions[section].Count > 0) Navigate(1);
        };
        body.SelectionChanged += (_, _) =>
        {
            if (!changing) CanExcerpt();
        };
        print.SelectionChanged += (_, _) => { if (!changing) CanExcerpt(); };
        query.TextChanged += (_, _) => Search(true);
        only.Click += (_, _) => Search(true);
        var input = Hint(query, T("输入关键词查找答复", "Find a word or phrase"));
        query.Padding = new Thickness(10, 4, 32, 4);
        var clear = IconBtn("\uE711", T("清除查找", "Clear search"), () => { query.Clear(); query.Focus(); });
        clear.Width = 26; clear.Height = 26; clear.HorizontalAlignment = HorizontalAlignment.Right;
        clear.VerticalAlignment = VerticalAlignment.Center; clear.Margin = new Thickness(0, 0, 3, 0);
        void CanClear() => clear.Visibility = query.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        query.TextChanged += (_, _) => CanClear();
        CanClear(); input.Children.Add(clear);
        var find = new DockPanel();
        var navigation = Row(X(10), counts, X(8), before, X(4), after, X(14), only);
        DockPanel.SetDock(navigation, Dock.Right);
        find.Children.Add(navigation);
        find.Children.Add(input);
        var top = Spread(sources, Row(X(8), toggle, X(6), smaller, font, larger, X(8), choose));
        var bottom = Spread(Row(caption, X(10), selection), Row(previous, X(5), position, X(5), next));
        var panel = Col(top, Space(10), find, Space(4), context, Space(6), Box(surface, White, 11, 12), Space(7), bottom);
        panel.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.F3 || e.Key == Key.Enter && query.IsKeyboardFocused)
            {
                e.Handled = true;
                Navigate((Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift ? -1 : 1);
            }
        };
        var copy = Btn(T("复制整份", "Copy reply"), () => Copy(item.Text), "\uE8C8", "soft", true);
        copy.ToolTip = T("保留原始标记和换行", "Keep original markup and line breaks");
        var plain = Btn(T("复制纯文本", "Copy plain text"), () => Copy(ReplyPresentation.Plain(item.Text)), style: "plain", small: true);
        plain.ToolTip = T("去掉排版标记，表格各列以制表符分隔", "Remove formatting and separate table columns with tabs");
        var export = Btn(T("导出这份答复", "Export reply"), () => ExportReply(run, item, ReturnToReader), "\uE896", "plain", true);
        var close = Btn(T("完成阅读", "Done"), CancelDialog, style: "main", small: true);
        Zoom(0);
        startAt = Math.Clamp(startAt, 0, item.Text.Length - 1);
        Highlight(section, startAt, 0);
        Modal(T("阅读答复", "Read replies"), panel, Buttons(export, plain, copy, close), 828,
            focus: search ? query : Formatted() ? print : body, fit: () => surface.Height = Math.Clamp(ActualHeight - 414, 143, 680));
        dialogQuery = query;
        Search(false);
        if (matches.Count > 0)
        {
            hit = matches.AtOrAfter(section, startAt);
            Navigate(0);
        }
    }

    // RichTextBox uses paragraph separators regardless of the original
    // newline sequence. Return a source slice, never reconstructed code.
    private static string? SourceExcerpt(RichTextBox view, string source, bool literal)
    {
        string selected = view.Selection.Text.ReplaceLineEndings("\n");
        if (selected.Length == 0) return "";
        string normalized = source.ReplaceLineEndings("\n");
        int at = literal
            ? new TextRange(view.Document.ContentStart, view.Selection.Start).Text.ReplaceLineEndings("\n").Length
            : normalized.IndexOf(selected, StringComparison.Ordinal);
        if (at < 0 || at > normalized.Length) return null;
        // A selection through ContentEnd may include WPF's final paragraph.
        if (at + selected.Length == normalized.Length + 1 && selected.EndsWith('\n')) selected = selected[..^1];
        if (!normalized.AsSpan(at).StartsWith(selected, StringComparison.Ordinal)) return null;
        int Offset(int chars)
        {
            int i = 0;
            while (chars-- > 0)
                if (source[i++] == '\r' && i < source.Length && source[i] == '\n') i++;
            return i;
        }
        int start = Offset(at), end = Offset(at + selected.Length);
        return TextLimits.Boundary(source, start) && TextLimits.Boundary(source, end) ? source[start..end] : null;
    }

    private void ExportReply(Session run, AnswerSection item, Action back) =>
        ReviewReport($"TaskChoir-{run.Created:yyyyMMdd-HHmm}-reply-{run.Parts.IndexOf(item.Part) + 1}",
            [(item.Title, () => item.Text)], back);
}
