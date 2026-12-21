using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace TaskChoir.Tests;

internal static partial class Checks
{
    private static async Task TestOrganizer()
    {
        var store = new Store(Path.Combine(sandbox, "任务收藏 labels"));
        var empty = new HistoryMarks(store);
        Check(!empty.Unavailable && empty.Snapshot.Count == 0 && !Directory.EnumerateFileSystemEntries(store.History).Any(),
            "opening a history folder creates no organizer file or temporary metadata");
        bool missing = false;
        try { empty.Save(empty.For(Guid.NewGuid().ToString("N")), "temporary", true); }
        catch (InvalidOperationException) { missing = true; }
        Check(missing && !File.Exists(empty.FilePath), "unsaved and temporary sessions cannot create labels");
        var names = new[] { "整理客户访谈中的产品建议", "把版本说明翻成英文并复核术语", "分析各行业的 AI 应用，制作图片排行",
            "汇总项目评审意见", "准备周报和图表", "归纳用户反馈，给出改进优先级" };
        var rows = new List<Session>();
        const string marker = "数据已核对 · 第二版";
        var today = DateTimeOffset.Now.Date;
        for (int i = 0; i < 64; i++)
        {
            var basis = SimulatedHistory(store, i, 60, new[] { "规划助手", "行业研究", "项目复核" }[i % 3]);
            var item = new Session
            {
                Created = new DateTimeOffset(today.AddHours(18).AddMinutes(-17 * i).AddDays(-i / 8)),
                Text = names[i < 3 ? 2 : i % names.Length], Flow = Flow.Parallel, Limit = 1,
                Folder = store.Workspace, Storage = i % 2 == 0 ? HistoryMode.Encrypted : HistoryMode.Plain,
                Parts = basis.Parts
            };
            rows.Add(item);
            store.Write(item);
        }
        string Id(int i) => rows[i].Id;
        string Original(int i) => Path.Combine(store.History, Id(i) + ".json");
        var protectedBytes = File.ReadAllBytes(Original(2));
        var cold = new HistoryCatalog(store);
        var archive = new HistoryCatalog(store);
        Check(cold.Count == rows.Count && archive.UsingIndex && archive.RecordsRead == 0, "organizing uses the existing warm history catalog");
        var marks = new HistoryMarks(store);
        var old = marks.For(Id(2));
        marks.Save(old, " " + marker + " ", true);
        var snapshot = marks.Snapshot;
        var late = new HistoryMarks(store);
        Check(late.Title(Id(2), "untitled") == marker && late.For(Id(2)).Starred &&
            File.ReadAllBytes(marks.FilePath).AsSpan().IndexOf(Encoding.UTF8.GetBytes(marker)) < 0,
            "personal labels and favorites reopen under the current account and do not appear in cleartext");
        marks.Save(marks.For(Id(0)), "排版待复核", false);
        late.Save(late.For(Id(1)), "已收集资料", true);
        Check(snapshot.Count == 1 && late.Snapshot.Count == 3 && late.For(Id(0)).Alias == "排版待复核",
            "two windows merge edits on separate items without mutating an in-flight search");
        var frozen = File.ReadAllBytes(marks.FilePath);
        bool conflict = false, invalid = false;
        try { marks.Save(old, "stale", false); } catch (InvalidOperationException) { conflict = true; }
        try { marks.Save(marks.For(Id(2)), new string('x', 81), false); } catch (InvalidDataException) { invalid = true; }
        Check(conflict && invalid && frozen.SequenceEqual(File.ReadAllBytes(marks.FilePath)), "stale and oversized labels preserve the last good version");
        var only = new HistoryScope(HistoryKind.All, true, late.Snapshot);
        using (File.Open(Original(2), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Check(archive.Search("第二版", 0, 25, scope: only)(default).Single().Id == Id(2) &&
                archive.Search("", 0, 25, scope: only)(default).Select(x => x.Id).SequenceEqual([Id(1),Id(2)]),
                "favorites and aliases can be found through metadata while the encrypted source is locked");
            var namesOnly = only with { TitlesOnly = true };
            Check(archive.Search(names[2], 0, 25, scope: namesOnly)(default).Count == 2 &&
                archive.Search("Result-", 0, 25, scope: namesOnly)(default).Count == 0,
                "title search includes the original even with aliases and never matches answer text");
        }
        Check(archive.Search("", 0, 25, scope: only with { Kind = HistoryKind.Encrypted })(default).Single().Id == Id(2) &&
            archive.Search("", 0, 25, HistoryFilter.Action, only)(default).Count == 0 &&
            archive.Search("Result-00001", 0, 25, scope: only)(default).Single().Id == Id(1),
            "favorites intersect status, privacy mode, and full answer search");
        Check(archive.Search("", 0, 75, scope: new(HistoryKind.Today, false, snapshot))(default).Count == 8 &&
            archive.Search("", 0, 75, scope: new(HistoryKind.Week, false, snapshot))(default).Count ==
            rows.Count(x => x.Created.LocalDateTime.Date >= today.AddDays(-6)), "recent filters use the local calendar");
        var live = archive.Open(Id(2));
        live.Parts[0].Status = Step.Running;
        archive.Pin(live);
        Check(archive.Search(marker, 0, 5, scope: only)(default).Single().Status == Step.Running,
            "live progress replaces saved status without losing a personal label");
        archive.Refresh(rows[2]);
        Check(File.ReadAllBytes(archive.IndexPath).AsSpan().IndexOf(Encoding.UTF8.GetBytes(marker)) < 0 &&
            File.ReadAllBytes(Original(2)).SequenceEqual(protectedBytes) && archive.Open(Id(2)).Title == names[2],
            "neither the protected session nor its disposable cache stores the label");
        var runner = new Fixture();
        var prefs = new Settings { Chinese = true, Agents = [A("benchmark")] };
        var shell = new Workbench(store, prefs, new SessionQueue(store, runner), archive);
        var ui = new DesktopView(() => shell);
        IEnumerable<Button> VisibleRows() => ui.Buttons().Where(b => AutomationProperties.GetAutomationId(b).StartsWith("Session."));
        async Task Click(string key)
        {
            var b = ui.Buttons().Single(b => AutomationProperties.GetAutomationId(b) == key);
            b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await ui.Layout();
        }
        ScrollViewer BodyScroll() => Walk<ScrollViewer>(shell).Single(s => Walk<TextBox>(s).Any(t => t.Name == "HistorySearch") && s.Content is Border);
        TextBox Field(string name) => Walk<TextBox>(shell).Single(b => b.Name == name);
        await ui.Layout(); await ui.Press("任务记录");
        Check(VisibleRows().Count() == 25 && ui.Text(marker) && ui.Text("排版待复核") && ui.Text("已收集资料"),
            "labels disambiguate repeated briefs in the sidebar and list");
        await ui.Shot("organized-history-zh", 1150, 820);
        await ui.Press("只看收藏"); await ui.Until(() => VisibleRows().Count() == 2);
        Check(VisibleRows().Select(AutomationProperties.GetName).SequenceEqual(["已收集资料",marker]),
            "the star toggle lists only saved favorites in chronological order");
        await Click("Label." + Id(2));
        Field("SessionLabel").Text = "未保存的改动";
        await ui.Press("取消");
        await ui.Until(() => VisibleRows().Count() == 2);
        Check(new HistoryMarks(store).For(Id(2)).Alias == marker && ui.Text(marker), "canceling a label keeps the selected filter and title");
        Walk<ComboBox>(shell).Single(c => c.Name == "SearchArea").SelectedIndex = 1;
        Field("HistorySearch").Text = "Result-00002";
        await ui.Until(() => ui.Text("暂无匹配的任务"));
        Check(VisibleRows().Count() == 0, "title mode excludes matches from answer text in the native window");
        Field("HistorySearch").Text = "第二版";
        await ui.Until(() => VisibleRows().Count() == 1);
        await Click("Session." + Id(2));
        Check(ui.Text("返回任务记录") && ui.Text(marker) && ui.Text(names[2]) && ui.Text("Result-00002"),
            "details retain the original brief beside the personal label");
        await ui.Press("设置别名");
        Field("SessionLabel").Text = "图片排行 · 已确认";
        await ui.Press("保存别名");
        Check(ui.Text("图片排行 · 已确认") && !ui.Text(marker), "a detail edit also updates the recent sidebar");
        await ui.Press("返回任务记录"); await ui.Until(() => ui.Text("暂无匹配的任务"));
        Check(VisibleRows().Count() == 0 && Field("HistorySearch").Text == "第二版" && ui.Text("查看全部记录") &&
            Walk<ComboBox>(shell).Single(c => c.Name == "SearchArea").SelectedIndex == 1,
            "returning from a renamed session restores the query and explains empty results");
        await ui.Press("查看全部记录");
        Field("HistorySearch").Text = "Result-";
        await ui.Until(() => VisibleRows().Count() == 25);
        await ui.Press("下一页"); await ui.Until(() => VisibleRows().Count() == 25 && ui.Text("第 2 页"));
        BodyScroll().ScrollToVerticalOffset(645);
        await ui.Layout();
        var offset = BodyScroll().VerticalOffset;
        await Click("Session." + Id(32));
        await ui.Press("返回任务记录");
        await ui.Until(() => VisibleRows().Count() == 25 && BodyScroll().VerticalOffset > 0);
        Check(ui.Text("第 2 页") && Field("HistorySearch").Text == "Result-" && offset > 550 &&
            Math.Abs(BodyScroll().VerticalOffset - offset) < 3,
            "an asynchronous full text page returns to the exact prior position");
        await Click("Favorite." + Id(32));
        await ui.Until(() => VisibleRows().Count() == 25 && BodyScroll().VerticalOffset > 0);
        Check(new HistoryMarks(store).For(Id(32)).Starred && Math.Abs(BodyScroll().VerticalOffset - offset) < 3,
            "marking an item does not jump to the top of a long asynchronous list");
        await ui.Press("快速查找"); Field("QuickQuery").Text = "收藏的任务"; await ui.Layout();
        await ui.Press("收藏的任务");
        await ui.Until(() => VisibleRows().Count() == 3);
        Check(VisibleRows().Count() == 3 && Field("HistorySearch").Text.Length == 0, "quick find opens favorites without carrying a stale search");
        await Click("Favorite." + Id(32));
        await ui.Until(() => VisibleRows().Count() == 2);
        Check(new HistoryMarks(store).Snapshot.Count == 3 && !new HistoryMarks(store).Snapshot.ContainsKey(Id(32)),
            "unstarring an unnamed session removes its side entry");
        await ui.Press("清除筛选"); await Click("Recent." + Id(2));
        Check(!ui.Text("返回任务记录") && ui.Text("图片排行 · 已确认"), "opening from the sidebar has no stale return target");
        await ui.Press("设置别名"); await ui.Press("恢复原标题"); await ui.Press("保存别名");
        Check(new HistoryMarks(store).For(Id(2)) == new HistoryMark(Id(2), "", true) &&
            File.ReadAllBytes(Original(2)).SequenceEqual(protectedBytes), "clearing a label leaves its star and original file intact");
        await ui.Press("删除记录"); await ui.Press("删除记录");
        Check(!new HistoryMarks(store).Snapshot.ContainsKey(Id(2)) && !File.Exists(Original(2)) && File.Exists(Original(1)),
            "deleting a local session also drops its favorite and retains unrelated records");
        var source = new HistoryMarks(store);
        string other = Directory.CreateDirectory(Path.Combine(sandbox, "empty history labels")).FullName;
        store.SwitchFolder(prefs, other, [rows[1]], true);
        Check(new HistoryMarks(store).Snapshot.Count == 0 && File.Exists(Path.Combine(other, Id(1) + ".json")) &&
            source.For(Id(1)).Alias == "已收集资料", "copying history keeps all personal labels in the original folder");
        var broken = new HistoryMarks(store);
        byte[] unfamiliar = [4,8,15,16,23,42];
        File.WriteAllBytes(broken.FilePath, unfamiliar);
        broken.Reload();
        bool denied = false;
        try { broken.Save(broken.For(Id(1)), "new", false); } catch (InvalidDataException) { denied = true; }
        Check(broken.Unavailable && denied && File.ReadAllBytes(broken.FilePath).SequenceEqual(unfamiliar),
            "a damaged or foreign organizer is shown as unavailable and never overwritten");
        prefs.Chinese = false;
        shell = new Workbench(store, prefs, runner);
        await ui.Layout(); await ui.Press("History"); await ui.Shot("organized-unavailable-en", 880, 570);
        Check(ui.Text("Favorites and labels unavailable") && VisibleRows().Count() == 1 && runner.Calls.IsEmpty,
            "a damaged side file does not prevent regular history browsing or contact an agent");
    }
}
