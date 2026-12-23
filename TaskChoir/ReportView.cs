using System.Windows;
using System.Windows.Controls;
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
                T("支持标题、表格、代码和一张兼容的 SVG 图。链接保留为文字。", "Headings, tables, code and one supported SVG drawing. Links stay plain text.") :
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
        int length = Math.Min(16_000, source.Length);
        if (!TextLimits.Boundary(source, length)) length--;
        string visible = source[..length];
        clipped = length < source.Length;
        if (PaperLayout.Read(visible).Skip(230).Any())
        {
            int lines = 0, cut = 0;
            while (lines++ < 230 && cut < visible.Length)
            {
                int next = visible.IndexOf('\n', cut);
                cut = next < 0 ? visible.Length : next + 1;
            }
            clipped |= cut < visible.Length;
            visible = visible[..cut];
        }
        var view = ReplyDocument.Create(visible, 14, double.PositiveInfinity);
        view.Name = "PrintPreview";
        view.Background = Paint(White);
        view.BorderBrush = Paint(BorderColor);
        view.BorderThickness = new Thickness(1);
        view.Padding = new Thickness(12, 8, 12, 10);
        return view;
    }
}
