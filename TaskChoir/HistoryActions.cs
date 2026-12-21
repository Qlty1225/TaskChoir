using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using static TaskChoir.Ui;
using static TaskChoir.Words;

namespace TaskChoir;

internal sealed partial class Workbench
{
    private HistoryMarks marks;
    private HistoryKind historyKind;
    private bool favoritesOnly, titlesOnly;
    private double? historyReturn, restoreHistory;
    private TextBox? historyQuery;

    private void ResetHistoryFilters(string query = "", bool favorites = false, HistoryFilter state = HistoryFilter.All)
    {
        filter = query; historyOffset = 0; historyFilter = state;
        historyKind = HistoryKind.All; favoritesOnly = favorites; titlesOnly = false;
        historyReturn = restoreHistory = null;
    }

    private void OpenHistoryItem(HistoryCatalog archive, string id)
    {
        var item = archive.Open(id);
        var scroll = currentScroll?.VerticalOffset ?? 0;
        Go(View.Run, item, fromHistory: scroll);
    }

    private static string HistoryTime(DateTimeOffset created)
    {
        var local = created.ToLocalTime();
        return local.ToString(local.Year == DateTime.Today.Year ? "MM-dd  HH:mm" : "yyyy-MM-dd  HH:mm");
    }

    private StackPanel MarkActions(string id, string title)
    {
        var original = marks.For(id);
        var star = IconBtn(original.Starred ? "\uE735" : "\uE734",
            original.Starred ? T("取消收藏", "Remove favorite") : T("收藏任务", "Add favorite"),
            () => Safe(() =>
            {
                try { marks.Save(original, original.Alias, !original.Starred); }
                finally { Draw(true); }
            }), original.Starred ? "soft" : "quiet");
        var edit = IconBtn("\uE70F", T("设置别名", "Edit label"), () => EditHistoryMark(original, title));
        AutomationProperties.SetAutomationId(star, "Favorite." + id);
        AutomationProperties.SetAutomationId(edit, "Label." + id);
        foreach (var b in new[] { star, edit })
        {
            AutomationProperties.SetHelpText(b, marks.Title(id, title));
            b.IsEnabled = !marks.Unavailable;
        }
        return Row(star, X(2), edit);
    }

    private void EditHistoryMark(HistoryMark original, string title)
    {
        var input = Input(original.Alias, T("任务别名", "Session label"), 80);
        input.Name = "SessionLabel";
        input.SelectAll();
        var note = Txt(T("别名只用于本机查找，留空可恢复原标题。收藏和别名加密保存在当前记录目录，不会发送给成员。",
            "This local label helps you find the session. Clear it to restore the original title. Labels and favorites are encrypted in this history folder and stay out of prompts."), 13, Muted, false, true);
        var error = Txt("", 13, Red, false, true);
        void Save()
        {
            try
            {
                marks.Save(original, input.Text, original.Starred);
                CloseDialog();
                Draw(true);
                Notify(string.IsNullOrWhiteSpace(input.Text) ? T("已恢复原标题", "Original title restored") : T("别名已保存", "Label saved"));
            }
            catch (Exception e) when (e is InvalidDataException or InvalidOperationException or IOException or UnauthorizedAccessException)
            {
                error.Text = e is InvalidDataException or InvalidOperationException ? e.Message :
                    T("无法保存，请检查记录目录。", "Could not save. Check the history folder.");
            }
        }
        input.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None) { e.Handled = true; Safe(Save); }
        };
        var clear = Btn(T("恢复原标题", "Restore original"), () => { input.Clear(); input.Focus(); }, style: "quiet", small: true);
        Modal(T("设置任务别名", "Edit session label"), Col(Txt(title, 14, Ink, true, true), Space(14),
            Hint(input, T("例如：第二版 · 图片已核对", "e.g. Second draft · images reviewed")), Space(9), note, Space(7), error),
            Spread(clear, Buttons(Btn(T("取消", "Cancel"), CancelDialog, style: "quiet"),
                Btn(T("保存别名", "Save label"), () => Safe(Save), style: "main"))), 510, () => Draw(true), input);
    }

    private void DeleteSavedSession(Session run)
    {
        store.Delete(run);
        records.Remove(run);
        selected = null; carry.Clear();
        try { marks.Remove(run.Id); }
        catch (Exception)
        {
            Go(View.History);
            Notify(T("记录已删除，但没能清除收藏与别名。请检查记录目录。", "Session deleted. Could not remove its label and favorite. Check the history folder."));
            return;
        }
        Go(View.History);
    }

    private void FocusHistorySearch()
    {
        if (historyQuery is not { } box) return;
        currentScroll?.ScrollToTop();
        box.Focus();
        box.SelectAll();
    }
}
