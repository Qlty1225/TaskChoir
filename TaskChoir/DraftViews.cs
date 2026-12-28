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
    private DraftContent CaptureDraft(Draft source)
    {
        DraftMember Remember(Seat seat)
        {
            var a = byId[seat.AgentId];
            return new(a.Id, a.Kind, a.Label, seat.Instruction, source.Choices.GetValueOrDefault(a.Id));
        }
        var team = source.Seats.Select(Remember).ToArray();
        var lead = source.Lead.Length == 0 || !byId.ContainsKey(source.Lead) ? null :
            team.FirstOrDefault(m => m.Id == source.Lead) ?? Remember(new Seat(source.Lead));
        return new(source.Text, source.Folder, team, lead, source.Mode, source.Coordinate,
            team.Any(m => m.Id == source.Controller) ? source.Controller : "", source.ShareRoles,
            source.Limit, source.Storage, source.ConfirmHandoffs, source.NeedsController);
    }

    private bool Dirty(Draft d)
    {
        if (d.Source == null) return !string.IsNullOrWhiteSpace(d.Text);
        return !d.Source.Content.Same(CaptureDraft(d));
    }

    private void ProtectDraft(Action next, bool exiting = false)
    {
        bool exampleChanged = sample && draft.Text != demoText && !string.IsNullOrWhiteSpace(draft.Text);
        var work = sample ? beforeSample : draft;
        bool pending = work != null && Dirty(work);
        if (!exampleChanged && !pending) { next(); return; }
        string heading = exiting ? T("退出前保存草稿？", "Save before exiting?") : T("替换当前草稿？", "Replace this draft?");
        var note = Col(Txt(sample && pending
            ? T("「我的 Agent」中还有未保存的输入。继续将丢失这些更改。", "My agents has unsaved edits. Continuing will discard them.")
            : T("尚未保存的输入将被清空。", "Unsent changes will be discarded."), 14, Ink, false, true));
        if (exampleChanged || pending && work!.Storage == HistoryMode.Temporary)
        {
            note.Children.Add(Space(8));
            note.Children.Add(Txt(T("本地示例和临时会话的输入不会写入草稿箱。", "Offline demo and temporary inputs are never saved to Drafts."), 13, Muted, false, true));
        }
        var cancel = Btn(T("取消", "Cancel"), CancelDialog, style: "quiet");
        var drop = Btn(exiting ? T("放弃草稿并退出", "Discard and exit") : T("继续", "Continue"),
            () => Safe(() => { CloseDialog(); next(); }), style: "danger");
        Modal(heading, note, pending && work!.Storage != HistoryMode.Temporary
            ? Buttons(cancel, drop, Btn(T("先保存", "Save first"), () => Safe(() => SaveDraft(work, next)), style: "main"))
            : Buttons(cancel, drop), 540);
    }

    private void SaveDraft(Draft work, Action? after = null)
    {
        if (sample && ReferenceEquals(work, draft) || work.Storage == HistoryMode.Temporary)
        {
            Notify(T("本地示例与临时会话不会写入草稿箱。", "Offline demos and temporary sessions stay out of Drafts."));
            return;
        }
        var book = new DraftBook(store);
        var previous = string.Equals(book.FilePath, work.SourceFile, StringComparison.OrdinalIgnoreCase) ? work.Source : null;
        var title = Input(work.Source?.Title ?? T("任务草稿 ", "Draft ") + DateTime.Now.ToString("MM-dd HH:mm"), T("草稿名称", "Draft name"), 80);
        title.Name = "DraftName";
        var header = Labeled(T("草稿名称", "Draft name"), title);
        var folder = Txt(store.History, 12, Muted, false, true);
        var content = Col(header, Space(12),
            Txt(T("将任务全文、附加文本、工作目录、分工和本次模型选择加密保存在记录目录。仅当前 Windows 账户可读取。",
                "The brief, attached text, folder, roles and model choices are encrypted for this Windows account in the history folder."), 13, Muted, false, true),
            Space(7), folder, Space(12),
            Txt(T("提交任务后保留这份草稿。不会保存连接密钥或执行授权。", "Drafts remain after submission. Connection keys and execution permissions are excluded."), 12.5, Mint, false, true));
        if (previous == null && work.Source != null)
        {
            content.Children.Add(Space(8));
            content.Children.Add(Txt(T("记录目录已改变。将在此处另存一份。", "History folder changed. A new copy will be saved here."), 13, Violet, true, true));
        }
        bool writing = false;
        async void Write(bool overwrite)
        {
            if (writing) return;
            writing = true;
            var dialog = layer.Child;
            try
            {
                var value = CaptureDraft(work);
                title.IsReadOnly = true;
                for (int attempt = 0; ; attempt++)
                {
                    try
                    {
                        work.Source = book.Save(title.Text, value, overwrite ? previous : null);
                        break;
                    }
                    catch (PrivateListBusyException) when (attempt < 4)
                    {
                        await Task.Delay(25 << attempt);
                        // A closed or replaced dialog cancels the pending save.
                        if (dialog != layer.Child) return;
                    }
                }
                work.SourceFile = book.FilePath;
                CloseDialog();
                if (after != null) { after(); return; }
                if (view == View.Compose) Draw(true);
                Notify(T("已保存到草稿箱", "Draft saved") + "  ·  " + work.Source.Title);
            }
            catch (Exception e) { ShowError(e); }
            finally { title.IsReadOnly = false; writing = false; }
        }
        var cancel = Btn(T("取消", "Cancel"), CancelDialog, style: "quiet");
        var save = Btn(previous == null ? T("保存", "Save") : T("更新草稿", "Update draft"), () => Write(true), style: "main");
        title.PreviewKeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; Write(true); } };
        Modal(T("保存草稿", "Save draft"), content, previous == null ? Buttons(cancel, save) :
            Buttons(cancel, Btn(T("另存一份", "Save a copy"), () => Write(false)), save), 535, focus: title);
        title.SelectAll();
    }

    private void ShowDrafts()
    {
        var book = new DraftBook(store);
        var items = book.List();
        var search = Input("", T("查找草稿", "Find a draft"), 160);
        search.Name = "FindDraft";
        var list = Col();
        void Render()
        {
            list.Children.Clear();
            string q = search.Text.Trim();
            bool Match(string s) => s.Contains(q, StringComparison.CurrentCultureIgnoreCase);
            foreach (var item in items.Where(x => Match(x.Title) || Match(x.Content.Text) ||
                x.Content.Team.Any(m => Match(m.Label)) || Match(x.Content.Folder)))
            {
                var c = item.Content;
                var sub = item.Updated.ToLocalTime().ToString("yyyy-MM-dd HH:mm") + "   ·   " +
                    T($"{c.Team.Length} 位成员   ·   {c.Text.Length:N0} 字符", $"{c.Team.Length} members   ·   {c.Text.Length:N0} characters");
                var labels = Col(Txt(item.Title, 14, Ink, true), Space(4), Txt(sub, 12, Muted));
                var open = Click(Spread(labels, Symbol("\uE76C", 13, Violet)), () => PreviewDraft(book, item), White, BorderColor, 14, 11);
                AutomationProperties.SetName(open, T("预览草稿 · ", "Preview draft · ") + item.Title);
                open.Margin = new Thickness(0, 0, 0, 7);
                list.Children.Add(open);
            }
            if (list.Children.Count == 0) list.Children.Add(Box(Txt(items.Count == 0
                ? T("还没有保存草稿。在协作台按 Ctrl+S，稍后可以回到这里继续。", "No drafts yet. Press Ctrl+S in the workspace to save your work for later.")
                : T("没有匹配的草稿。试试其他名称、内容或成员。", "No match. Try another name, phrase or member."), 14, Muted, false, true), Light, 10, 17, Clear));
        }
        search.TextChanged += (_, _) => Render();
        Render();
        var scroll = Scroll(list);
        var caption = Txt(T("手动保存 · 当前账户加密 · ", "Saved manually · Account encrypted · ") + store.History, 12, Muted, false, true);
        var footer = Buttons(Btn(T("返回", "Back"), CancelDialog, style: "quiet"));
        if (!sample && draft.Storage != HistoryMode.Temporary)
            footer = Buttons(Btn(T("返回", "Back"), CancelDialog, style: "quiet"),
                Btn(T("保存当前草稿", "Save current draft"), () => Safe(() => SaveDraft(draft)), "\uE74E", "main", true));
        Modal(T("草稿箱", "Drafts") + $"   {items.Count} / {DraftBook.Capacity}",
            Col(Hint(search, T("按名称、任务内容、成员或工作目录查找", "Search names, briefs, members or folders")),
                Space(12), scroll, Space(7), caption), footer, 590, focus: search,
            fit: () => scroll.MaxHeight = Math.Clamp(ActualHeight - 362, 150, 390));
    }

    private void PreviewDraft(DraftBook book, SavedDraft item)
    {
        var content = item.Content;
        bool Available(DraftMember member) => byId.TryGetValue(member.Id, out var a) && !a.Local && a.Kind == member.Kind && a.Ready;
        var chosen = content.Team.Where(Available).ToArray();
        var missing = content.Team.Where(m => !Available(m)).Select(m => m.Label).ToList();
        if (content.Lead != null && !Available(content.Lead)) missing.Add(content.Lead.Label);
        var folder = Txt(content.Folder, 12.5, Muted, false, true);
        var preview = Col(Txt(item.Title, 16, Ink, true, true), Space(10),
            Box(Readable(content.Text, 14, 154), Light, 9, 13, Clear), Space(12),
            Txt(T("工作目录", "Working folder"), 12, Ink, true), Space(4), folder, Space(12),
            Txt(T("成员与模型", "Members and models"), 12, Ink, true));
        foreach (var m in content.Team.Concat(content.Lead == null ? [] : [content.Lead]).Distinct())
        {
            var label = m.Label;
            if (Available(m))
            {
                var now = byId[m.Id];
                if (m.Label != now.Label) label += " → " + now.Label;
                label += "   ·   " + RequestLabel(m.Choice?.Apply(now) ?? now);
            }
            preview.Children.Add(Space(4));
            preview.Children.Add(Txt(label, 13, Available(m) ? Muted : Red, false, true));
        }
        if (missing.Count > 0)
        {
            preview.Children.Add(Space(10));
            preview.Children.Add(Txt(T("无法接入的成员将留空，请重新选择。", "Unavailable members will be left out. Select replacements before sending."), 13, Red, true, true));
        }
        preview.Children.Add(Space(10));
        preview.Children.Add(Txt(T("沿用当前连接。恢复后先检查成员与目录，不会自动发送。", "Uses current connections. Review members and folder before sending. Nothing runs on restore."), 12.5, Mint, false, true));

        void Load()
        {
            var originalController = content.Controller.Length > 0 ? content.Controller :
                content.Team.Any(m => m.Id == content.Lead?.Id) ? content.Lead!.Id : content.Team.FirstOrDefault()?.Id;
            bool wasManaged = content.Coordinate ?? content.Team.Length >= 2;
            var restored = new Draft
            {
                Source = item, SourceFile = book.FilePath,
                Text = content.Text, Folder = content.Folder, CustomFolder = true,
                Storage = content.Storage, Mode = content.Mode, Limit = content.Limit,
                Coordinate = missing.Count > 0 ? wasManaged : content.Coordinate, ShareRoles = content.ShareRoles && missing.Count == 0,
                Controller = chosen.Any(m => m.Id == content.Controller) ? content.Controller : "",
                NeedsController = content.NeedsController || wasManaged && originalController != null && !chosen.Any(m => m.Id == originalController),
                Lead = content.Lead != null && Available(content.Lead) ? content.Lead.Id : "",
                ConfirmHandoffs = content.ConfirmHandoffs,
                Seats = chosen.Select(m => new Seat(m.Id, m.Instruction)).ToList()
            };
            foreach (var m in chosen.Concat(content.Lead != null && Available(content.Lead) ? [content.Lead] : []))
                if (m.Choice != null) restored.Choices[m.Id] = m.Choice;
            draft = restored; sample = false; beforeSample = null; rosterFilter.Reset();
            Go(View.Compose);
            if (missing.Count > 0) Notify(T("已跳过无法接入的成员，请检查分工与主控。", "Unavailable members skipped. Check assignments and coordinator."));
        }
        void Remove()
        {
            book.Delete(item);
            foreach (var d in new[] { draft, beforeSample })
                if (d?.Source?.Id == item.Id && d.SourceFile == book.FilePath) { d.Source = null; d.SourceFile = ""; }
            if (view == View.Compose) Draw(true);
            ShowDrafts();
        }
        Modal(T("预览草稿", "Preview draft"), preview, Buttons(
            Btn(T("删除草稿", "Delete draft"), () => Confirm(T("删除这份草稿？", "Delete this draft?"),
                Txt(T("仅删除草稿箱中的副本。当前输入和已提交的任务会保留。", "Only this saved copy will be removed. Current edits and submitted sessions will remain."), 14, Muted, false, true),
                T("确认删除", "Delete"), Remove, true), style: "danger"),
            Btn(T("返回", "Back"), () => Safe(ShowDrafts), style: "quiet"),
            Btn(T("恢复到协作台", "Restore to workspace"), () => Safe(() => { CloseDialog(); AskDiscard(Load); }), style: "main")), 630);
    }
}
