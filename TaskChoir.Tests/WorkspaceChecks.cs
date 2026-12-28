using System.ComponentModel;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using static TaskChoir.Words;

namespace TaskChoir.Tests;

internal static partial class Checks
{
    private static async Task TestWorkspace()
    {
        bool language = Zh;
        try
        {
            Zh = true;
            TestDraftBook();
            await TestFirstSteps();
            await TestDraftViews();
            await TestDraftPrivacy();
        }
        finally { Zh = language; }
    }

    private static void TestDraftBook()
    {
        var store = new Store(Path.Combine(sandbox, "books"));
        var settings = new Settings { Agents = [A("client")] };
        var book = new DraftBook(store);
        var member = new DraftMember("client", Adapter.Compatible, "Test", "First",
            new("client", Adapter.Compatible, "draft-model", "high"));
        var content = new DraftContent("unsubmitted-private-brief", store.Workspace, [member], member,
            Flow.Relay, false, member.Id, false, 2, HistoryMode.Encrypted, true);
        Check(book.List().Count == 0 && !File.Exists(book.FilePath), "empty draft shelf is read-only");
        Reject(() => book.Save("no temp", content with { Storage = HistoryMode.Temporary }), "temporary input cannot become a disk draft");
        Reject(() => book.Save("no extra", content with { Team = [member, member] }), "duplicate draft member rejected");
        Reject(() => book.Save("bad choice", content with { Team = [member with { Choice = new("other", Adapter.Compatible, "x", "low") }] }),
            "a task-only model must belong to its saved participant");
        Reject(() => book.Save("bad length", content with { Text = new string('x', 64001) }), "draft enforces brief size");
        var first = book.Save("private title", content);
        var second = book.Save("private title", content with { Text = "second-private" });
        var disk = File.ReadAllBytes(book.FilePath);
        var items = new DraftBook(store).List();
        Check(items.Count == 2 && items[0].Id == second.Id && items[1].Content.Same(content) &&
            !Encoding.UTF8.GetString(disk).Contains("private") && !Encoding.UTF8.GetString(disk).Contains("draft-model") &&
            store.Load().Count == 0 && Directory.GetFiles(store.History).Length == 1,
            "same-named encrypted drafts retain order, roles and models outside history");
        var update = book.Save("updated", content with { Mode = Flow.Review }, first);
        Check(update.Id == first.Id && update.Version != first.Version && book.List().Count == 2, "draft update retains identity and advances version");
        Reject(() => book.Save("old", content, first), "a stale editor cannot overwrite a newer draft");
        Reject(() => book.Delete(first), "a stale preview cannot delete a newer draft");
        book.Delete(update);
        Check(book.List().Single().Id == second.Id, "delete affects only the selected draft");
        var folder = Directory.CreateDirectory(Path.Combine(store.Root, "new history")).FullName;
        store.SwitchFolder(settings, folder, [], true);
        Check(new DraftBook(store).List().Count == 0 && book.List().Single().Id == second.Id, "copying history leaves private drafts in their old folder");
        var last = new DraftBook(store);
        Directory.Delete(folder);
        Reject(() => last.Save("lost", content), "missing folder never falls back to a different draft file");
        Reject(() => new DraftBook(store), "new draft shelf requires an available history folder");
        File.WriteAllText(book.FilePath, "broken");
        Reject(() => book.Save("must not replace", content), "unreadable draft file is preserved");
        Check(File.ReadAllText(book.FilePath) == "broken" && !Directory.EnumerateFiles(store.DefaultHistory, "*.tmp").Any(),
            "corruption leaves the original bytes intact without plaintext temporary files");
        var local = new Store(Path.Combine(sandbox, "brief files"));
        var md = Path.Combine(local.Workspace, "价格 表.md");
        var csv = Path.Combine(local.Workspace, "data.csv");
        File.WriteAllText(md, "\t正文\n  ");
        File.WriteAllText(csv, "price,count\n15,3");
        var files = BriefFiles.Read("  begin ", [md, csv]);
        Check(files.Addition.StartsWith("\r\n\r\n[价格 表.md]\r\n\t正文\n  ") &&
            files.Total == files.Addition.Length + 8 && files.Names.Length == 2 && !files.Sensitive &&
            !files.Addition.Contains(local.Root), "text preview preserves whitespace, names and order, excluding full paths");
        File.WriteAllText(csv, "password=example-for-test");
        Check(BriefFiles.Read("", [csv]).Sensitive, "known credential pattern raises an attachment warning");
        File.WriteAllBytes(csv, [0xff, 0x11]);
        Reject(() => BriefFiles.Read("", [md, csv]), "malformed attachment aborts the batch");
        File.WriteAllText(csv, "a\0b");
        Reject(() => BriefFiles.Read("", [csv]), "binary content rejected");
        Reject(() => BriefFiles.Read("", [Path.Combine(local.Workspace, "private.key")]), "unrecognized extension rejected");
        Reject(() => BriefFiles.Read(new string('x', 64000), [md]), "combined attachment size is bounded");
        Reject(() => BriefFiles.Read("", Enumerable.Repeat(md, 25).ToArray()), "file count is bounded");
    }

    private static async Task TestFirstSteps()
    {
        var store = new Store(Path.Combine(sandbox, "first steps"));
        var settings = new Settings { Chinese = true };
        foreach (var a in settings.Agents.Where(a => !a.Local)) a.Location = "";
        var fake = new Fixture();
        var executable = Path.Combine(store.Workspace, "MyLocalClient.exe");
        File.WriteAllText(executable, "inert");
        var shell = new Workbench(store, settings, fake) { SelectProgram = () => executable };
        var ui = new DesktopView(() => shell);
        TextBox Brief() => Walk<TextBox>(shell).Single(t => AutomationProperties.GetName(t) == "共同任务");
        await ui.Layout();
        Check(ui.Text("先体验一次协作") && !ui.Text("最终汇总") && !ui.Text("并发上限"), "initial view presents three routes before advanced options");
        await ui.Shot("first-steps-zh", 1320, 884);
        await ui.Shot("first-steps-small-zh", 880, 570);
        Brief().Text = "此处内容不发送";
        await ui.Press("先体验一次协作"); await ui.Press("我的 Agent");
        Check(Brief().Text == "此处内容不发送", "the first-use example keeps the unsent brief intact");
        await ui.Press("连接 API 或本地模型");
        await ui.Shot("first-provider-small-zh", 880, 570);
        Check(ui.Text("选择接入方式") && ui.Text("Ollama"), "provider setup is a single click from onboarding");
        await ui.Press("取消"); await ui.Press("浏览本机程序");
        Check(ui.Text(executable) && fake.Calls.IsEmpty, "desktop app setup accepts an explicit executable without launching it");
        await ui.Press("取消"); await ui.Press("接入首个 Agent");
        await ui.Press("Ollama");
        Walk<TextBox>(shell).Single(t => t.IsEnabled && AutomationProperties.GetName(t) == "模型 ID").Text = "local-test";
        await ui.Press("保存连接");
        Check(ui.Text("1 / 6") && ui.Text("并发上限") && Brief().Text == "此处内容不发送" && fake.Calls.IsEmpty,
            "the first saved connection is selected without submitting or clearing the draft");
    }

    private static async Task TestDraftViews()
    {
        var store = new Store(Path.Combine(sandbox, "workspace ui"));
        var prefs = new Settings { Chinese = true, Agents = CoordinatorTeam(), WorkingFolder = ExampleFolder("Demo") };
        store.Write(prefs);
        var fake = new Fixture();
        var shell = new Workbench(store, prefs, fake);
        var ui = new DesktopView(() => shell);
        TextBox Brief() => Walk<TextBox>(shell).Single(t => AutomationProperties.GetName(t) == "共同任务");
        TextBox Input(string name) => Walk<TextBox>(shell).Single(t => t.Name == name);
        ComboBox Combo(string name) => Walk<ComboBox>(shell).Single(t => AutomationProperties.GetAutomationId(t) == name);
        await ui.Layout();
        var title = "商品核算 · 第一版";
        var text = "  请核算商品小计、优惠与运费，列出核对过程。  ";
        Brief().Text = text; Brief().Select(3, 5);
        await ui.Press("模型与推理 · Orchid Studio");
        Input("ModelId").Text = "order-planner";
        Walk<ComboBox>(shell).Single(b => b.Name == "ReasoningEffort").SelectedIndex = 2;
        await ui.Press("仅用于本次");
        Check(Brief().SelectionStart == 3 && Brief().SelectionLength == 5, "changing the model preserves the text selection");
        await ui.Press("清空输入"); await ui.Press("撤销清空");
        Check(Brief().Text == text, "clearing the brief has an immediate undo action");
        await ui.Press("展开编辑");
        Input("BriefEditor").Text = "取消这一段";
        await ui.Press("取消");
        Check(Brief().Text == text, "cancelling expanded editing restores the whole original input");
        await ui.Press("展开编辑");
        Input("BriefEditor").Text = text + "\r\n输出人民币金额，保留两位小数。";
        await ui.Shot("brief-editor-small-zh", 880, 570);
        await ui.Press("完成编辑");
        text = Brief().Text;
        Check(text.EndsWith("两位小数。"), "expanded editing applies locally without submitting");
        var md = Path.Combine(store.Workspace, "价格.md");
        File.WriteAllText(md, "价格清单：单位 43.00，数量 3");
        await shell.PreviewAttachments([md]); await ui.Layout();
        Check(Brief().Text == text && ui.Text("价格清单"), "attached text awaits explicit review");
        await ui.Press("取消");
        File.WriteAllText(md, "password=example-for-test");
        await shell.PreviewAttachments([md]); await ui.Layout();
        Check(ui.Text("可能含有密钥") && !ui.Buttons().Any(b => AutomationProperties.GetName(b) == "加入任务"), "suspicious attachment blocks insertion");
        await ui.Press("取消");
        File.WriteAllText(md, "价格清单：单位 43.00，数量 3");
        await shell.PreviewAttachments([md]); await ui.Layout();
        await ui.Shot("attach-review-zh", 1120, 752);
        await ui.Press("加入任务");
        Check(Brief().Text == text + "\r\n\r\n[价格.md]\r\n价格清单：单位 43.00，数量 3", "reviewed attachment does not trim the existing brief");
        text = Brief().Text;
        Combo("DraftCoordinator").SelectedIndex = 1;
        await ui.Layout();
        await ui.Press("保存草稿"); Input("DraftName").Text = title; await ui.Press("保存");
        var shelf = new DraftBook(store);
        var saved = shelf.List();
        if (saved.Count != 1)
        {
            var messages = Walk<TextBlock>(shell).Where(t => t.Text.Contains("草稿") || t.Text.Contains("未完成"));
            throw new Exception($"Draft save returned {saved.Count} items, file exists={File.Exists(shelf.FilePath)}. " +
                string.Join(" | ", messages.Select(t => t.Text)));
        }
        var stored = saved.Single();
        var json = JsonSerializer.Serialize(stored.Content, Store.Compact);
        Check(stored.Content.Team[0].Choice?.Effort == "medium" && stored.Content.Text == text && stored.Content.Controller == "prices" &&
            !json.Contains("127.0.0") && !json.Contains("SealedKey") && !json.Contains("Arguments") && !json.Contains("AutoDispatch") && fake.Calls.IsEmpty,
            "saved inputs contain the selected coordinator and choices without a connection, key or permission");
        await ui.Press("新建任务");
        Check(Brief().Text.Length == 0 && !ui.Text("替换当前草稿"), "unchanged saved work needs no discard prompt");
        var settings = store.ReadSettings(); settings.WorkingFolder = ExampleFolder("Next");
        shell = new Workbench(store, settings, fake); await ui.Layout();
        await ui.Press("快速查找");
        await ui.Shot("quick-find-zh", 1210, 778);
        Input("QuickQuery").Text = "草稿箱"; await ui.Layout();
        await ui.Press("草稿箱");
        Input("FindDraft").Text = "other"; await ui.Layout();
        Check(ui.Text("没有匹配的草稿"), "draft shelf search reports no matches");
        Input("FindDraft").Text = "价格清单"; await ui.Layout();
        await ui.Shot("drafts-small-zh", 880, 570);
        await ui.Press("预览草稿 · " + title);
        await ui.Shot("draft-preview-zh", 1176, 802);
        await ui.Press("恢复到协作台");
        Check(Brief().Text == text && Combo("DraftCoordinator").SelectedIndex == 1 && ui.Text(ExampleFolder("Demo")) && ui.Text("order-planner") &&
            ui.Text("本次 · 中") && fake.Calls.IsEmpty, "restore after restart preserves content, folder, coordinator and task-only choices without dispatch");
        await ui.Shot("workspace-zh", 1320, 884);
        await ui.Shot("workspace-small-zh", 880, 570);
        Brief().Text += " 已修订";
        await ui.Press("新建任务"); await ui.Press("先保存"); await ui.Press("更新草稿");
        Check(Brief().Text == "" && new DraftBook(store).List().Single().Content.Text.EndsWith("已修订"),
            "save-first updates the prior version before replacing the draft");
        settings.Agents.RemoveAt(1);
        shell = new Workbench(store, settings, fake); await ui.Layout();
        await ui.Press("草稿箱"); await ui.Press("预览草稿 · " + title);
        Check(ui.Text("无法接入的成员将留空"), "a missing connection is identified before restore");
        await ui.Press("恢复到协作台");
        Check(ui.Text("2 / 6") && !ui.Text("Birch Lab") && fake.Calls.IsEmpty, "removed agent is not silently substituted");
        await ui.Press("开始协作");
        Check(Combo("DraftCoordinator").SelectedIndex == -1 && ui.Text("原主控不可用") && fake.Calls.IsEmpty,
            "restoring a draft without its coordinator requires a new choice before submission");
        Combo("DraftCoordinator").SelectedIndex = 1; await ui.Layout();
        Check(Combo("DraftCoordinator").SelectedIndex == 1, "a replacement planner can be selected explicitly");
        await ui.Press("草稿箱"); await ui.Press("预览草稿 · " + title);
        await ui.Press("删除草稿"); await ui.Press("确认删除"); await ui.Press("返回");
        Check(new DraftBook(store).List().Count == 0 && Brief().Text.EndsWith("已修订"), "deleting a saved copy leaves the editor untouched");
    }

    private static async Task TestDraftPrivacy()
    {
        var store = new Store(Path.Combine(sandbox, "draft privacy"));
        var settings = new Settings { Chinese = false, Agents = CoordinatorTeam(), DefaultHistoryMode = HistoryMode.Temporary };
        settings.Agents.AddRange(Agent.Initial().Where(a => a.Local));
        var fake = new Fixture();
        var shell = new Workbench(store, settings, fake);
        var ui = new DesktopView(() => shell);
        await ui.Layout();
        TextBox Editor() => Walk<TextBox>(shell).Single(t => AutomationProperties.GetName(t) == "Shared brief");
        Editor().Text = "unsent-private";
        await ui.Press("Save draft");
        Check(ui.Text("stay out of Drafts") && !File.Exists(new DraftBook(store).FilePath), "explicit save is blocked for temporary sessions");
        await ui.Press("Offline demo"); await ui.Press("New task");
        Check(ui.Text("My agents has unsaved edits") && !ui.Text("Save first"), "switching through demo mode protects the underlying temporary draft");
        await ui.Press("Cancel"); await ui.Press("My agents");
        var host = new Window();
        var args = new CancelEventArgs();
        shell.OnClosing(host, args);
        await ui.Layout();
        Check(args.Cancel && ui.Text("Save before exiting") && !ui.Text("Save first"), "closing with temporary edits requires explicit discard");
        await ui.Press("Cancel");
        await ui.Press("Quick find");
        await ui.Shot("quick-find-small-en", 880, 570);
        await ui.Press("Drafts");
        Check(!ui.Text("unsent-private") || !ui.Buttons().Any(b => AutomationProperties.GetName(b).Contains("unsent-private")),
            "quick navigation never indexes unsent task text");
        await ui.Press("Back");
        Check(Editor().Text == "unsent-private" && !Directory.EnumerateFiles(store.History).Any() && fake.Calls.IsEmpty,
            "privacy mode remains memory-only throughout draft navigation");
        host.Close();
    }
}
