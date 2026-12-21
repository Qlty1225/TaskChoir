using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using static TaskChoir.Ui;
using static TaskChoir.Words;

namespace TaskChoir;

internal sealed partial class Workbench
{
    private static void SelectRange(TextBox field, int start, int length)
    {
        var pos = Math.Clamp(start, 0, field.Text.Length);
        field.Select(pos, Math.Clamp(length, 0, field.Text.Length - pos));
    }

    private void ExpandBrief()
    {
        var original = draft.Text;
        int start = draft.Selection, length = draft.SelectionLength;
        var editor = Input(original, T("大窗口编辑任务", "Expanded brief editor"), TextLimits.Brief, true);
        editor.Name = "BriefEditor";
        void Fit() => editor.Height = Math.Clamp(ActualHeight - 298, 180, 582);
        editor.FontSize = 16; editor.Padding = new Thickness(13);
        editor.SetValue(TextBlock.LineHeightProperty, 26d);
        SelectRange(editor, start, length);
        var count = Txt("", 12, Muted);
        void Update()
        {
            count.Text = T($"{editor.Text.Count(c => c == '\n') + 1:N0} 行", $"{editor.Text.Count(c => c == '\n') + 1:N0} lines")
                + $"    ·    {editor.Text.Length:N0} / 64,000";
        }
        Update();
        editor.TextChanged += (_, _) =>
        {
            // Keep edits protected if the user closes the whole window with the editor open.
            ChangeBrief(editor.Text, editor.SelectionStart, editor.SelectionLength, false);
            Update();
        };
        void Finish(bool accept)
        {
            ChangeBrief(accept ? editor.Text : original, accept ? editor.SelectionStart : start, accept ? editor.SelectionLength : length);
        }
        var status = Spread(Txt(T("仅编辑，完成后返回协作台", "Edit here, then return to the workspace"), 12, Muted), count);
        Modal(T("编辑共同任务", "Edit shared brief"), Col(editor, Space(7), status),
            Buttons(Btn(T("取消", "Cancel"), CancelDialog, style: "quiet"),
                Btn(T("完成编辑", "Done editing"), () => { CloseDialog(); Finish(true); }, style: "main")),
            Math.Clamp(ActualWidth - 128, 620, 818), () => Finish(false), editor, Fit);
    }

    private void ChangeBrief(string text, int position, int length, bool focus = true)
    {
        if (composer == null) return;
        if (composer.Text != text) composer.Text = text;
        SelectRange(composer, position, length);
        if (focus)
        {
            composer.Focus();
            if (composer.LineCount > 0) composer.ScrollToLine(Math.Max(0, composer.GetLineIndexFromCharacterIndex(composer.CaretIndex)));
        }
    }

    private void Attach()
    {
        var picker = new OpenFileDialog
        {
            Filter = T("文本与 Office 文档", "Text and Office files") + "|" + BriefFiles.Extensions + "|" +
                T("Office 文档", "Office files") + "|" + BriefFiles.OfficeExtensions + "|" +
                T("文本文件", "Text files") + "|" + BriefFiles.TextExtensions,
            Multiselect = true, DereferenceLinks = false
        };
        if (picker.ShowDialog(Window.GetWindow(this)) == true) _ = PreviewAttachments(picker.FileNames);
    }

    internal async Task PreviewAttachments(IReadOnlyList<string> files)
    {
        var request = files.ToArray();
        var owner = draft;
        var original = owner.Text;
        using var cancel = new CancellationTokenSource();
        var stop = Btn(T("取消", "Cancel"), CancelDialog, style: "quiet");
        Modal(T("正在本机提取文本", "Extracting text locally"),
            Txt(T("只读取选中的文件。完成后可先删改文字。", "Reading the selected files. You can edit the preview before inserting it."),
                14, Ink, false, true), Buttons(stop), 490, cancel.Cancel, stop);
        var pending = layer.Child;
        try
        {
            var preview = await Task.Run(() => BriefFiles.Preview(original, request, cancel.Token), cancel.Token);
            if (layer.Child != pending || cancel.IsCancellationRequested) return;
            if (draft != owner || draft.Text != original)
            {
                CloseDialog();
                Notify(T("草稿已更改，请重新添加文件。", "Draft changed. Add the files again."));
                return;
            }
            ReviewAttachments(preview);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        catch (Exception e)
        {
            if (layer.Child != pending || cancel.IsCancellationRequested) return;
            CloseDialog();
            ShowError(e);
        }
    }

    private void ReviewAttachments(BriefFiles preview)
    {
        var original = draft.Text;
        var editor = Input(preview.Addition, T("可编辑的附件文字", "Editable attachment text"), BriefFiles.PreviewLimit, true);
        editor.Name = "AttachmentText";
        editor.FontSize = 14;
        editor.UndoLimit = 30;
        var status = Txt("", 12.5, Muted, true, true);
        status.Name = "AttachmentStatus";
        var reset = Btn(T("恢复原文", "Reset text"), () => { editor.Text = preview.Addition; editor.Focus(); }, style: "link", small: true);
        var selection = Btn(T("仅保留选中内容", "Keep selection"), () =>
        {
            if (editor.SelectionLength == 0) return;
            var excerpt = editor.SelectedText;
            editor.SelectAll();
            editor.SelectedText = excerpt;
            editor.Select(0, 0);
            editor.ScrollToHome();
            editor.Focus();
        }, style: "soft", small: true);
        selection.IsEnabled = false;
        editor.SelectionChanged += (_, _) => selection.IsEnabled = editor.SelectionLength > 0;
        var search = Input("", T("查找附件内容", "Find in attachments"), 200);
        search.Name = "AttachmentSearch";
        var found = Txt("", 12, Muted);
        void Next()
        {
            var key = search.Text;
            var start = Math.Min(editor.Text.Length, editor.SelectionStart + editor.SelectionLength);
            if (key.Length == 0) { search.Focus(); return; }
            int pos = editor.Text.IndexOf(key, start, StringComparison.OrdinalIgnoreCase);
            if (pos < 0) pos = editor.Text.IndexOf(key, StringComparison.OrdinalIgnoreCase);
            found.Text = pos < 0 ? T("没有匹配", "No match") : "";
            if (pos < 0) return;
            editor.Select(pos, key.Length);
            editor.Focus();
            int line = editor.GetLineIndexFromCharacterIndex(pos);
            if (line >= 0) editor.ScrollToLine(line);
        }
        search.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; Next(); } };
        search.TextChanged += (_, _) => found.Text = "";
        var find = Btn(T("下一处", "Find next"), Next, style: "plain", small: true);
        var count = Txt("", 13, Ink, true, true);
        var insert = Btn(T("加入任务", "Insert text"), () =>
        {
            var value = original + editor.Text;
            if (draft.Text != original || value.Length > TextLimits.Brief || string.IsNullOrWhiteSpace(editor.Text) ||
                SensitiveText.Detected(editor.Text)) return;
            CloseDialog();
            ChangeBrief(value, value.Length, 0);
        }, style: "main");
        void Update()
        {
            string text = editor.Text;
            int total = original.Length + text.Length;
            bool sensitive = SensitiveText.Detected(text);
            count.Text = T($"{preview.Names.Length} 个文件  ·  任务合计 {total:N0} / 64,000 字符",
                $"{preview.Names.Length} {(preview.Names.Length == 1 ? "file" : "files")}  ·  {total:N0} / 64,000 characters with brief");
            reset.IsEnabled = text != preview.Addition;
            insert.IsEnabled = !sensitive && total <= TextLimits.Brief && !string.IsNullOrWhiteSpace(text);
            status.Foreground = Paint(insert.IsEnabled ? Muted : Red);
            status.Text = sensitive ? T("可能含有密钥或凭据。请先在预览中删去敏感信息。", "Possible credentials. Remove sensitive information in the preview.") :
                total > TextLimits.Brief ? T($"请再减少 {total - TextLimits.Brief:N0} 字符。可选中需要的段落，再点「仅保留选中内容」。",
                    $"Remove {total - TextLimits.Brief:N0} characters. Select a passage and choose Keep selection.") :
                string.IsNullOrWhiteSpace(text) ? T("请保留需要的文字。", "Keep the text you need.") :
                sample ? T("只在本机示例中使用。", "For use in the offline demo only.") :
                T("确认发送后，接收方会看到这里的文字。不会附加原文件或路径。", "Recipients see this text after you confirm sending. No original files or paths are attached.");
            found.Text = "";
        }
        editor.TextChanged += (_, _) => Update();
        Update();

        var names = Txt(string.Join("   ·   ", preview.Names), 12.5, Violet, false);
        names.ToolTip = string.Join("\n", preview.Names);
        var panel = Col(Spread(count, Row(reset, X(8), selection)), Space(6), names);
        if (preview.GuessedEncoding.Length > 0)
        {
            panel.Children.Add(Space(7));
            panel.Children.Add(Txt(T("以下文件尝试按 GB18030 读取，请检查中文是否正确。", "Check the text decoded as GB18030.") +
                "  " + string.Join(" · ", preview.GuessedEncoding), 12.5, "#8D5420", false, true));
        }
        if (preview.WithOffice)
        {
            string detail = T("仅提取正文，不含图片识别、批注或演讲备注。请核对排版和隐私内容。",
                "Text only. Images, comments and speaker notes are excluded. Check formatting and private data.");
            if (preview.WithSheets) detail += T(" 表格显示原始值，日期可能为数字。公式仅读取缓存，可能过期。", " Cells use raw values. Dates may be numbers. Cached formulas can be stale.");
            panel.Children.Add(Space(8));
            panel.Children.Add(Txt(detail, 12.5, Muted, false, true));
        }
        panel.Children.Add(Space(11));
        panel.Children.Add(Spread(Hint(search, T("查找附件内容", "Find in attachments")), Row(X(8), found, X(8), find)));
        panel.Children.Add(Space(8)); panel.Children.Add(editor);
        double max = preview.Addition.Length < 250 && !preview.WithOffice ? 168 : 510;
        void Fit() => editor.Height = Math.Clamp(ActualHeight - (preview.WithOffice ? 423 : 372), 112, max);
        Modal(T("预览附加文本", "Review attached text"), panel,
            Spread(status, Buttons(Btn(T("取消", "Cancel"), CancelDialog, style: "quiet"), insert)), 754,
            focus: editor, fit: Fit);
        dialogQuery = search;
    }

    private void BindFileDrop(Border card)
    {
        card.AllowDrop = true;
        card.PreviewDragOver += (_, e) =>
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            e.Effects = DragDropEffects.Copy & e.AllowedEffects;
            e.Handled = true;
            card.BorderBrush = Paint(Violet);
            card.Background = Paint("#F8F7FF");
        };
        void Reset()
        {
            card.Background = Paint(White);
            card.BorderBrush = Paint(composer?.IsKeyboardFocusWithin == true ? "#9084F7" : BorderColor);
        }
        card.PreviewDragLeave += (_, _) => Reset();
        card.PreviewDrop += (_, e) =>
        {
            Reset();
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            e.Handled = true;
            e.Effects = DragDropEffects.Copy & e.AllowedEffects;
            Safe(() =>
            {
                if (e.Data.GetData(DataFormats.FileDrop) is string[] paths) _ = PreviewAttachments(paths);
            });
        };
    }

    private UIElement EditControls(TextBox field, TextBlock count)
    {
        var expand = IconBtn("\uE8A7", T("展开编辑", "Expand editor"), ExpandBrief);
        var save = IconBtn("\uE74E", T("保存草稿", "Save draft"), () => Safe(() => SaveDraft(draft)), "link");
        save.ToolTip = T("保存草稿", "Save draft") + "  ·  Ctrl+S";
        AutomationProperties.SetAutomationId(save, "SaveDraft");
        if (sample) save.Visibility = Visibility.Collapsed;
        var undo = IconBtn("\uE7A7", T("撤销清空", "Undo clear"), () =>
        {
            if (draft.Cleared is not { } old) return;
            draft.Cleared = null;
            ChangeBrief(old, old.Length, 0);
        }, "soft");
        void Refresh()
        {
            if (field.Text.Length > 0) draft.Cleared = null;
            undo.Visibility = draft.Cleared == null ? Visibility.Collapsed : Visibility.Visible;
        }
        Refresh(); field.TextChanged += (_, _) => Refresh();
        return Row(count, X(4), undo, save, expand);
    }
}
