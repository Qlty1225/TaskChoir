using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using static TaskChoir.Ui;
using static TaskChoir.Words;

namespace TaskChoir;

internal sealed partial class Workbench
{
    private UIElement HistoryLocation()
    {
        var change = Btn(T("更改位置", "Change folder"), () => EditHistoryFolder(false), "\uE8B7", "soft", true);
        var reset = Btn(T("恢复默认", "Restore default"), () => EditHistoryFolder(true), style: "plain", small: true);
        reset.IsEnabled = !store.UsingDefaultHistory || store.HistoryUnavailable;
        string label = store.HistoryUnavailable ? T("不可用", "Unavailable") :
            store.UsingDefaultHistory ? T("默认", "Default") : T("自定义", "Custom");
        var heading = Row(Txt(T("任务记录保存位置", "History folder"), 14, Ink, true), X(9),
            Pill(label, store.HistoryUnavailable ? "#FFF1E5" : Tint, store.HistoryUnavailable ? Red : Violet));
        return Col(Spread(heading, Buttons(reset, change)), Space(10),
            Box(Readable(store.History, 13, 62), White, 9, 9),
            Space(8), Txt(T("任务、答复和工作路径以明文保存在此目录。请使用可信的私人文件夹。",
                "Briefs, answers and working paths are stored here in plain text. Choose a trusted private folder."), 13, Muted, false, true));
    }

    private void EditHistoryFolder(bool reset)
    {
        if (active != null)
        {
            Notify(T("请在任务结束后更换记录目录。", "Wait for the current session to finish before changing folders."));
            return;
        }
        var path = Input(reset ? store.DefaultHistory : store.History, T("记录目录", "History folder"), 32767);
        path.IsReadOnly = reset;
        var browse = Btn(T("浏览", "Browse"), () => Safe(() =>
        {
            var picker = new OpenFolderDialog
            {
                Title = T("选择任务记录目录", "Choose a history folder"),
                InitialDirectory = Directory.Exists(path.Text) ? path.Text : store.Root
            };
            if (picker.ShowDialog(Window.GetWindow(this)) == true)
            {
                path.Text = picker.FolderName;
                path.CaretIndex = path.Text.Length;
            }
        }), "\uE8B7");
        var copy = new CheckBox
        {
            Content = T($"复制当前的 {records.Count} 条记录，保留原文件", $"Copy {records.Count} current sessions and keep the originals"),
            IsEnabled = records.Count > 0, IsChecked = false, VerticalContentAlignment = VerticalAlignment.Center
        };
        var warning = Txt("", 13, Red, false, true);
        var content = Col(Txt(T("切换后只显示所选目录中的记录，新任务也会保存在这里。",
                "New sessions will be saved here. History will show only sessions in the selected folder."), 14, Ink, false, true),
            Space(14), reset ? path : Spread(path, Row(X(8), browse)), Space(14), copy, Space(10),
            Txt(T("记录含明文任务、答复和路径。共享或同步目录可能将这些内容传给他人。切换不会删除文件或复制密钥。",
                "History contains plain-text tasks, answers and paths. Shared or synced folders may expose them. Switching never deletes files or copies keys."), 13, Muted, false, true),
            Space(6), warning);
        void Apply()
        {
            try
            {
                var target = path.Text.Trim().Trim('"');
                if (reset) Directory.CreateDirectory(store.DefaultHistory);
                var loaded = store.ChangeHistoryFolder(prefs, target, records, copy.IsChecked == true);
                records.Clear(); records.AddRange(loaded);
                filter = ""; selected = null; carry.Clear();
                CloseDialog(); Draw(true);
                Notify(store.Unreadable > 0
                    ? T($"已切换。另有 {store.Unreadable} 条记录无法读取，原文件已保留。", $"Folder changed. {store.Unreadable} unreadable files left intact.")
                    : T($"已更新记录目录，载入 {records.Count} 条记录。", $"History folder updated. Loaded {records.Count} sessions."));
            }
            catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                warning.Text = e is InvalidOperationException or DirectoryNotFoundException ? e.Message :
                    T("请检查目录是否存在并允许读写。", "Check that the folder exists and allows reading and writing.");
            }
        }
        Modal(reset ? T("恢复默认记录目录", "Restore default history folder") : T("更改记录保存位置", "Change history folder"),
            content, Buttons(Btn(T("取消", "Cancel"), CancelDialog, style: "quiet"),
                Btn(T("确认切换", "Use folder"), () => Safe(Apply), style: "main")), 570);
    }
}
