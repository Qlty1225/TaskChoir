using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Microsoft.Win32;
using static TaskChoir.Ui;
using static TaskChoir.Words;

namespace TaskChoir;

internal sealed partial class Workbench
{
    internal Func<string, string?>? SelectReportPath { private get; init; }

    private void ReviewReport(string name, IReadOnlyList<(string Label, Func<string> Read)> scopes,
        Action? back = null)
    {
        bool single = back != null;
        var edits = new Dictionary<int, string>();
        int chosen = 0;
        ReportFormat format = ReportFormat.Markdown;
        var editor = Input(scopes[0].Read(), single ? T("仅答复正文", "Reply text only") : T("导出内容", "Export text"), 0, true);
        editor.Name = single ? "SingleReplyPreview" : "ExportText";
        editor.UndoLimit = 30;
        var frame = new Border { Child = editor };
        var warning = Txt("", 12.5, Muted, false, true);
        var length = Txt("", 12.5, Muted, false, true);
        var formatHelp = Txt("", 12, Muted, false, true);
        var view = new Border();
        bool formatted = false;
        var status = Txt("", 12.5, Violet, true, true);
        void Switch(bool show)
        {
            formatted = show;
            bool rich = format is ReportFormat.Word or ReportFormat.Html;
            if (show)
            {
                frame.Child = PaperPreview(editor.Text, out bool clipped);
                status.Text = clipped ? T("仅显示开头，保存时包含全文", "Showing the start. Saves in full.") :
                    T("排版示意，分页以实际文件为准", "Layout preview. Pagination may vary.");
            }
            else
            {
                frame.Child = editor;
                status.Text = "";
            }
            view.Child = rich ? Btn(show ? T("编辑原文", "Edit source") : T("排版预览", "Layout preview"),
                () => Safe(() => Switch(!formatted)), show ? "\uE70F" : "\uE7B3", "soft", true) : null;
        }
        void Change(int index)
        {
            if (chosen == index) return;
            edits[chosen] = editor.Text;
            chosen = index;
            editor.IsUndoEnabled = false;
            editor.Text = edits.TryGetValue(index, out var saved) ? saved : scopes[index].Read();
            editor.IsUndoEnabled = true;
            editor.ScrollToHome();
            Switch(formatted);
        }
        FrameworkElement scope;
        if (single) scope = Txt(scopes[0].Label, 14, Ink, true, true);
        else
        {
            scope = Pick(scopes.Select(s => s.Label), 0, Change, T("导出范围", "Export scope"));
            scope.Name = "ExportScope";
        }
        void PickFormat(int index)
        {
            format = (ReportFormat)index;
            bool rich = format is ReportFormat.Html or ReportFormat.Word;
            formatHelp.Text = rich ?
                T("支持标题、加粗、引用、代码和简单表格。链接保留为文字。", "Headings, bold, quotes, code and simple tables. Links stay plain text.") :
                T("原样保存下方文字，使用 UTF-8 编码。", "Save the text below as UTF-8.");
            Switch(formatted && rich);
        }
        var formats = Pick(Enum.GetValues<ReportFormat>().Select(f => f.Label() + "  ·  " + f.Suffix()),
            0, PickFormat, T("文件格式", "File format"));
        formats.Width = Zh ? 170 : 194;
        formats.Name = "ExportFormat";
        PickFormat(0);

        var close = Btn(single ? T("返回阅读", "Back to reader") : T("取消", "Cancel"), CancelDialog, style: "quiet");
        var save = Btn(T("另存为", "Save as"), () => { }, "\uE74E", "main");
        var buttons = Buttons(close, save);
        var header = Spread(scope, Row(X(10), formats));
        var tip = Spread(formatHelp, Row(X(10), view));
        var panel = Col(header, Space(9), tip, Space(10), frame, Space(9), Spread(warning, Row(X(12), length)));
        void Check()
        {
            save.IsEnabled = !string.IsNullOrWhiteSpace(editor.Text);
            bool caution = SensitiveText.Detected(editor.Text);
            warning.Foreground = Paint(caution ? Red : Muted);
            warning.Text = caution ?
                T("疑似包含凭据。请先移除私密信息，导出文件未加密。", "Possible credentials. Remove private details before saving an unencrypted file.") :
                single ? T("仅导出当前答复。文件未加密，不改变原记录。", "Only this reply is saved, unencrypted. History stays intact.") :
                T("文件未加密。各范围的编辑保留至关闭窗口，原记录不变。", "Files are unencrypted. Each scope keeps its edits until you close this preview.");
            length.Text = T($"{editor.Text.Length:N0} 字符", $"{editor.Text.Length:N0} characters");
        }
        editor.TextChanged += (_, _) => Check();
        Check();
        async Task Save()
        {
            string? file;
            var select = single ? SelectReplyPath : SelectReportPath;
            if (select != null) file = select(name);
            else
            {
                var picker = new SaveFileDialog
                {
                    FileName = name, Filter = format.Label() + "|*" + format.Suffix(), DefaultExt = format.Suffix(),
                    AddExtension = true, OverwritePrompt = true, DereferenceLinks = false
                };
                file = picker.ShowDialog(Window.GetWindow(this)) == true ? picker.FileName : null;
            }
            if (file == null) return;
            var original = layer.Child;
            var value = editor.Text;
            var selectedFormat = format;
            panel.IsEnabled = buttons.IsEnabled = false;
            status.Text = T("正在保存…", "Saving…");
            try
            {
                await Task.Run(() => ReportFile.Save(file, selectedFormat, value));
                if (layer.Child == original)
                {
                    if (back != null) back(); else CloseDialog();
                }
                Notify(T("已导出", "Saved") + "  ·  " + System.IO.Path.GetFileName(file));
            }
            finally
            {
                panel.IsEnabled = buttons.IsEnabled = true;
                if (layer.Child == original) status.Text = "";
            }
        }
        save.Click += async (_, _) =>
        {
            try { await Save(); }
            catch (Exception error) { ShowError(error); }
        };
        Modal(single ? T("导出这份答复", "Export reply") : T("导出预览", "Export preview"), panel,
            Spread(status, buttons), 776, back, editor,
            () => frame.Height = Math.Clamp(ActualHeight - 350, 130, 575));
    }

    private static RichTextBox PaperPreview(string source, out bool clipped)
    {
        var doc = new FlowDocument
        {
            PagePadding = new Thickness(20, 15, 20, 15), FontFamily = Ui.Font, FontSize = 14,
            Foreground = Paint(Ink), Background = Paint(White)
        };
        Paragraph Line(string text, PaperKind kind, bool header = false)
        {
            bool literal = kind == PaperKind.Code;
            bool heading = kind is PaperKind.Title or PaperKind.Section or PaperKind.Subheading;
            var p = new Paragraph
            {
                FontSize = kind switch { PaperKind.Title => 23, PaperKind.Section => 18, PaperKind.Subheading => 16, _ => 14 },
                FontWeight = header || heading ? FontWeights.SemiBold : FontWeights.Normal,
                Margin = literal ? new Thickness(0) : new Thickness(0, heading ? 6 : 0, 0, 4),
                Foreground = Paint(header || kind is PaperKind.Section or PaperKind.Quote ? "#493CBB" : Ink),
                LineHeight = heading ? 32 : 21
            };
            if (kind is PaperKind.Quote or PaperKind.Code)
            {
                p.Background = Paint(literal ? Light : Tint);
                p.Padding = new Thickness(10, literal ? 1 : 6, 8, literal ? 1 : 6);
            }
            if (kind == PaperKind.Rule)
            {
                p.BorderBrush = Paint(BorderColor);
                p.BorderThickness = new Thickness(0, 0, 0, 1);
                p.LineHeight = 3;
            }
            foreach (var span in PaperLayout.Spans(text, literal))
            {
                var run = new Run(span.Text);
                if (span.Strong) run.FontWeight = FontWeights.Bold;
                if (span.Code) { run.FontFamily = new FontFamily("Consolas, Microsoft YaHei UI"); run.Background = Paint(Light); }
                p.Inlines.Add(run);
            }
            return p;
        }
        clipped = false;
        int length = 0, count = 0;
        foreach (var block in PaperLayout.Read(source))
        {
            if (++count > 230 || length >= 16000) { clipped = true; break; }
            if (block.Cells is { } rows)
            {
                var table = new Table { CellSpacing = 0, Margin = new Thickness(0, 7, 0, 12) };
                for (int c = 0; c < rows[0].Length; c++) table.Columns.Add(new TableColumn());
                var group = new TableRowGroup();
                table.RowGroups.Add(group);
                for (int r = 0; r < rows.Length; r++)
                {
                    if (count > 230 || length >= 16000) { clipped = true; break; }
                    var row = new TableRow();
                    foreach (string value in rows[r])
                    {
                        row.Cells.Add(new TableCell(Line(value, PaperKind.Text, r == 0))
                        {
                            BorderBrush = Paint(BorderColor), BorderThickness = new Thickness(.5),
                            Padding = new Thickness(9, 6, 9, 3), Background = Paint(r == 0 ? Tint : r % 2 == 1 ? White : Light)
                        });
                        length += value.Length; count++;
                    }
                    group.Rows.Add(row);
                }
                doc.Blocks.Add(table);
                if (clipped) break;
            }
            else
            {
                int left = Math.Min(16000 - length, block.Text.Length);
                if (!TextLimits.Boundary(block.Text, left)) left--;
                doc.Blocks.Add(Line(block.Text[..left], block.Kind));
                length += left;
                if (left < block.Text.Length) { clipped = true; break; }
            }
        }
        return new RichTextBox(doc)
        {
            Name = "PrintPreview", IsReadOnly = true, IsDocumentEnabled = false,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Background = Paint(White),
            BorderBrush = Paint(BorderColor), BorderThickness = new Thickness(1), Padding = new Thickness(12, 8, 12, 10)
        };
    }
}
