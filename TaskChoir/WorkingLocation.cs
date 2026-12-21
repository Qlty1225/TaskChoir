using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Microsoft.Win32;
using static TaskChoir.Ui;
using static TaskChoir.Words;

namespace TaskChoir;

internal sealed partial class Workbench
{
    private UIElement FolderCaption()
    {
        var path = Txt(draft.Folder, 12, Ink);
        path.TextTrimming = TextTrimming.CharacterEllipsis;
        path.ToolTip = draft.Folder;
        AutomationProperties.SetAutomationId(path, "DraftWorkingFolder");
        return Spread(Row(Txt(draft.CustomFolder ? T("本次目录", "Task folder") : T("默认目录", "Default folder"), 12, Muted), X(9)), path, true);
    }

    private UIElement WorkingLocation()
    {
        var title = Row(Txt(T("默认工作目录", "Default working folder"), 14, Ink, true), X(9),
            Pill(string.IsNullOrWhiteSpace(prefs.WorkingFolder) ? T("默认", "Default") : T("自定义", "Custom")));
        var set = Btn(T("更改工作目录", "Change working folder"), () => EditWorkingFolder(true), "\uE8B7", "soft", true);
        var reset = Btn(T("恢复工作区", "Reset workspace"), () => EditWorkingFolder(true, true), style: "plain", small: true);
        reset.IsEnabled = !string.IsNullOrWhiteSpace(prefs.WorkingFolder);
        string folder = store.WorkingFolder(prefs);
        var body = Col(Spread(title, Buttons(reset, set)), Space(9),
            FolderLine(folder, "DefaultWorkingFolder", T("默认工作目录", "Default working folder")), Space(6),
            Txt(T("新任务从这里启动本机客户端。API 不使用此目录，项目验收使用独立副本。更改工作目录不会搬移文件或记录。",
                "Local clients start here for new tasks. API calls use no working folder. Project checks use separate copies. Changing this setting moves no files or history."), 13, Muted, false, true));
        var current = sample ? beforeSample : draft;
        if (current != null && !string.Equals(current.Folder, folder, StringComparison.OrdinalIgnoreCase))
        {
            body.Children.Add(Space(9));
            var currentPath = Txt(T("当前草稿另有目录   ", "Current draft uses   ") + current.Folder, 13, "#905018", true, true);
            var use = Btn(T("草稿改用默认目录", "Use default for draft"), () => Safe(() =>
            {
                current.Folder = Store.RequireFolder(folder); current.CustomFolder = false;
                Draw(true);
                Notify(T("当前草稿已改用默认目录。已发送和排队任务保持原目录。", "Draft updated. Running and queued sessions keep their folders."));
            }), style: "plain", small: true);
            body.Children.Add(Box(Spread(currentPath, Row(X(6), use)), "#FFF5E7", 10, 10, Clear));
        }
        return body;
    }

    private void EditWorkingFolder(bool defaults, bool reset = false)
    {
        // Switching settings from the offline demo must affect the user's
        // retained draft, never the closed demonstration's neutral workspace.
        var current = sample ? beforeSample : draft;
        string initial = store.WorkingFolder(prefs);
        var path = Input(reset ? store.Workspace : defaults ? initial : current?.Folder ?? initial, T("工作目录", "Working folder"), 32767);
        AutomationProperties.SetAutomationId(path, "WorkingFolderPath");
        path.IsReadOnly = reset;
        var browse = Btn(T("浏览", "Browse"), () => Safe(() =>
        {
            var picker = new OpenFolderDialog
            {
                Title = T("选择工作目录", "Select a working folder"),
                InitialDirectory = Directory.Exists(path.Text) ? path.Text : store.Workspace
            };
            if (picker.ShowDialog(Window.GetWindow(this)) == true)
            {
                path.Text = picker.FolderName;
                path.CaretIndex = path.Text.Length;
            }
        }), "\uE8B7");
        var use = new CheckBox
        {
            Content = defaults ? T("同时用于当前草稿", "Apply to the current draft too") :
                T("同时设为默认工作目录", "Also use as the default working folder"),
            IsChecked = defaults && current is { CustomFolder: false },
            VerticalContentAlignment = VerticalAlignment.Center
        };
        AutomationProperties.SetAutomationId(use, "WorkingFolderScope");
        var warning = Txt("", 13, Red, false, true);
        var content = Col(Txt(defaults
                ? T("新建任务和重启后都会使用这个目录。已发送和排队中的任务保留原目录。",
                    "New tasks will use this folder, including after restart. Running and queued tasks keep their original folder.")
                : T("仅修改当前草稿。再次开始协作时，请核对发送范围和工作目录。",
                    "Changes the draft only. Review recipients and the folder before starting again."), 14, Ink, false, true),
            Space(14), reset ? path : Spread(path, Row(X(8), browse)), Space(10));
        if (!defaults)
        {
            content.Children.Add(Btn(T("使用默认工作目录", "Use default working folder"), () => path.Text = initial, style: "link", small: true));
            content.Children.Add(Space(9));
        }
        if (!defaults || current != null) content.Children.Add(use);
        if (defaults && current != null)
        {
            content.Children.Add(Space(6));
            content.Children.Add(Txt(T("当前草稿   ", "Current draft   ") + current.Folder, 12, Muted, false, true));
        }
        content.Children.Add(Space(12));
        content.Children.Add(Txt(T("请选择可信的项目文件夹。本机客户端可能读取其中的文件，建议将任务记录保存在其他目录。",
            "Choose a trusted project folder. Local clients may read files there. Keep history in a separate location."), 13, Muted, false, true));
        content.Children.Add(Space(8));
        content.Children.Add(warning);
        void Apply()
        {
            try
            {
                if (reset) Directory.CreateDirectory(store.Workspace);
                string selected = Store.RequireFolder(path.Text.Trim().Trim('"'));
                bool remember = defaults || use.IsChecked == true;
                bool update = current != null && (!defaults || use.IsChecked == true);
                if (remember) store.SaveWorkingFolder(prefs, selected);
                if (update)
                {
                    current!.Folder = selected;
                    current.CustomFolder = !string.Equals(selected, store.WorkingFolder(prefs), StringComparison.OrdinalIgnoreCase);
                }
                else if (current != null) current.CustomFolder = !string.Equals(current.Folder, store.WorkingFolder(prefs), StringComparison.OrdinalIgnoreCase);
                CloseDialog();
                Draw(true);
                Notify(!remember ? T("已更新本次工作目录。", "Draft working folder updated.") :
                    update ? T("已更新默认工作目录和当前草稿。", "Default and draft working folders updated.") :
                    T("已更新默认工作目录，当前草稿保留原目录。", "Default updated. Current draft unchanged."));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                warning.Text = e is DirectoryNotFoundException ? e.Message :
                    T("无法保存工作目录。请检查路径及设置文件权限。", "Cannot save the folder. Check the path and settings permissions.");
            }
        }
        Modal(defaults ? T("默认工作目录", "Default working folder") : T("本次工作目录", "Task working folder"), content,
            Buttons(Btn(T("取消", "Cancel"), CancelDialog, style: "quiet"),
                Btn(T("应用目录", "Apply folder"), () => Safe(Apply), style: "main")), 565);
    }
}
