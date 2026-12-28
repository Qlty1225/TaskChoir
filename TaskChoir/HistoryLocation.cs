using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using static TaskChoir.Ui;
using static TaskChoir.Words;

namespace TaskChoir;

internal sealed partial class Workbench
{
    private static ComboBox StoragePicker(HistoryMode current, Action<HistoryMode> set, string id)
    {
        var modes = Enum.GetValues<HistoryMode>();
        var picker = Pick(modes.Select(x => x.Caption()), Array.IndexOf(modes, current), i => set(modes[i]),
            id == "SessionStorage" ? T("记录方式", "History mode") : T("新任务默认记录方式", "Default history mode"));
        picker.Name = id;
        picker.Width = 135;
        picker.ToolTip = T("加密记录需当前 Windows 账户解密。临时会话不写入历史，退出后清空。",
            "Encrypted records require this Windows account. Temporary sessions are not saved and disappear on exit.");
        System.Windows.Automation.AutomationProperties.SetAutomationId(picker, id);
        return picker;
    }

    private UIElement HistoryLocation()
    {
        var mode = StoragePicker(prefs.DefaultHistoryMode, next => Safe(() =>
        {
            var previous = prefs.DefaultHistoryMode;
            prefs.DefaultHistoryMode = next;
            try { SavePrefs(); }
            catch { prefs.DefaultHistoryMode = previous; Draw(true); throw; }
            var work = sample ? beforeSample : draft;
            if (work is { Source: null } && string.IsNullOrWhiteSpace(work.Text) && work.Storage == previous) work.Storage = next;
            Notify(T("已更新新任务的默认记录方式。现有记录未改动。", "Default updated for new tasks. Existing history is unchanged."));
        }), "DefaultStorage");
        var change = Btn(T("更改记录目录", "Change history folder"), () => EditHistoryFolder(false), "\uE8B7", "soft", true);
        var reset = Btn(T("恢复默认", "Restore default"), () => EditHistoryFolder(true), style: "plain", small: true);
        reset.IsEnabled = !store.UsingDefaultHistory || store.HistoryUnavailable;
        string label = store.HistoryUnavailable ? T("不可用", "Unavailable") :
            store.UsingDefaultHistory ? T("默认", "Default") : T("自定义", "Custom");
        var heading = Row(Txt(T("任务记录保存位置", "History folder"), 14, Ink, true), X(9),
            Pill(label, store.HistoryUnavailable ? "#FFF1E5" : Tint, store.HistoryUnavailable ? Red : Violet));
        return Col(Spread(heading, Buttons(reset, change)), Space(9),
            FolderLine(store.History, "HistoryLocation", T("任务记录保存位置", "History folder")), Space(6),
            Txt(T("保存任务、答复、回执和加密草稿。更改此处不会切换 Agent 的工作目录。",
                "Stores sessions, answers, receipts and protected drafts. Changing it leaves the working folder unchanged."), 13, Muted, false, true),
            Space(10), Spread(Txt(T("从备份还原后，可重新核对标题和调用回执。", "After restoring a backup, check titles and receipts."),
                13, Muted, false, true), Btn(T("校验历史索引", "Verify history index"), VerifyHistoryIndex, style: "soft", small: true)),
            Space(14), Spread(Txt(T("新任务默认记录方式", "Default for new sessions"), 13, Ink, true), mode),
            Space(8), Txt(T("明文文件可被有权访问目录的人读取。加密记录需当前 Windows 账户解密，换机后可能无法打开。临时会话退出后清空。更改默认值不影响已有记录。",
                "Anyone with file access can read plain text. Encrypted records require this Windows account and may not open on another PC. Temporary sessions disappear on exit. Existing history stays unchanged."), 13, Muted, false, true));
    }

    private CancellationTokenSource? indexVerification;
    private async void VerifyHistoryIndex()
    {
        if (queue.Busy || records.HasUnsaved)
        {
            Notify(T("请先完成队列并保存未存结果。", "Finish the queue and save pending results first."));
            return;
        }
        using var stop = new CancellationTokenSource();
        indexVerification = stop;
        var original = records;
        Modal(T("校验历史索引", "Verify history index"),
            Txt(T("正在核对任务原件、标题和回执。只更新本地索引，取消会回滚未完成的校验。",
                "Checking sessions, titles and receipts. Only the local index is updated. Cancelling rolls back the unfinished check."),
                14, Muted, false, true), Buttons(Btn(T("取消", "Cancel"), CancelDialog, style: "quiet")));
        try
        {
            var verified = await Task.Run(() => new HistoryCatalog(store, verifyContents: true, token: stop.Token), stop.Token);
            if (stop.IsCancellationRequested || original != records || queue.Busy || records.HasUnsaved) return;
            records = verified;
            CloseDialog();
            Draw(true);
            Notify(T($"历史校验完成。可读 {verified.Count} 条，无法读取 {store.Unreadable} 条。",
                $"History verified. {verified.Count} readable, {store.Unreadable} unreadable."));
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception)
        {
            if (stop.IsCancellationRequested) return;
            CloseDialog();
            Notify(T("索引校验未完成。请检查目录权限或文件占用，原记录已保留。",
                "Verification did not finish. Check permissions and file locks. Original sessions were kept."));
        }
        finally { if (indexVerification == stop) indexVerification = null; }
    }

    private void ShowDiagnostics()
    {
        var rows = Col(Txt(T("仅统计保存到当前目录的协作失败情况。最近 12 次按结束时间排列。故障摘要用当前 Windows 账户加密，最多占用 3 个 256 KiB 文件。",
            "Up to 12 recent failures in this folder, ordered by finish time. Summaries are protected for this Windows account in up to three 256 KiB files."), 13, Muted, false, true));
        var items = new FailureJournal(store).Recent();
        if (items.Count == 0) { rows.Children.Add(Space(16)); rows.Children.Add(Txt(T("没有可读的故障摘要。", "No readable diagnostics."), 14, Ink)); }
        foreach (var item in items)
        {
            rows.Children.Add(Space(12));
            rows.Children.Add(Spread(Txt(item.Time.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"), 13, Ink, true),
                Txt(T($"失败 {item.Failed} 步   ·   超时 {item.TimedOut}   ·   客户端异常退出 {item.ClientExits}",
                    $"{item.Failed} failed   ·   {item.TimedOut} timed out   ·   {item.ClientExits} client exits"), 13, Muted)));
        }
        Modal(T("本机故障摘要", "Local diagnostics"), rows, Buttons(Btn(T("关闭", "Close"), CancelDialog, style: "main")), 570);
    }

    private void EditHistoryFolder(bool reset)
    {
        if (queue.Busy)
        {
            Notify(T("请在任务结束后更换记录目录。暂停时可先继续队列或撤回。", "Wait for the queue to finish before changing folders. Resume or withdraw any paused sessions."));
            return;
        }
        var unsaved = records.Unsaved();
        bool rescue = unsaved.Length > 0;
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
        var content = Col(Txt(rescue
                ? T($"将 {unsaved.Length} 条未保存的结果按原保护方式另存到新目录，再切换记录目录。不会重发任务。请确认目标目录可信。",
                    $"Save {unsaved.Length} unsaved sessions to a trusted new folder with their original protection, then switch to it. No calls will be repeated.")
                : T("切换后只显示所选目录中的记录，新任务也会保存在这里。",
                    "New sessions will be saved here. History will show only sessions in the selected folder."), 14, Ink, false, true),
            Space(14), reset ? path : Spread(path, Row(X(8), browse)), Space(14), copy, Space(10),
            Txt(T("复制时保留每条记录原有的加密状态。共享或同步目录可能暴露明文记录。不会复制临时会话或连接密钥。",
                "Each copy keeps its original protection. Shared folders may expose plain-text records. Temporary sessions and connection keys are excluded."), 13, Muted, false, true),
            Space(6), Txt(T("草稿箱、收藏和别名按记录目录分开保存，切换或复制记录时会留在原目录。",
                "Drafts, favorites and labels stay in their original folder when you switch or copy history."), 13, Muted, false, true),
            Space(6), warning);
        void Apply()
        {
            try
            {
                var target = path.Text.Trim().Trim('"');
                if (reset) Directory.CreateDirectory(store.DefaultHistory);
                if (rescue && Path.IsPathFullyQualified(target) && string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(target)),
                    Path.TrimEndingDirectorySeparator(store.History), StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException(T("请另选目录，或恢复原目录后在任务详情中重新保存。", "Choose a different folder, or restore the original and save again in the session."));
                bool all = copy.IsChecked == true;
                store.SwitchFolder(prefs, target, all ? records.ForCopy() : unsaved, all || rescue);
                foreach (var item in unsaved) item.SaveFailed = false;
                records = new HistoryCatalog(store);
                marks = new HistoryMarks(store);
                ResetHistoryFilters(); selected = null; carry.Clear();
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
                Btn(rescue ? T("另存并切换", "Save and switch") : T("确认切换", "Use folder"), () => Safe(Apply), style: "main")), 570);
    }
}
