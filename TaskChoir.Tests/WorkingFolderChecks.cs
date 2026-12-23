using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using static TaskChoir.Words;

namespace TaskChoir.Tests;

internal static partial class Checks
{
    private static async Task TestWorkingFolders(string? external = null)
    {
        // The optional folder is only used as the working directory of the
        // echo fixtures. No file is created, enumerated or read there.
        Zh = true;
        var local = new Store(Path.Combine(sandbox, "folder-prefs"));
        string location = external == null ? Directory.CreateDirectory(Path.Combine(sandbox, "项目 空间")).FullName :
            Store.RequireFolder(external);
        string archive = Directory.CreateDirectory(Path.Combine(sandbox, "separate history")).FullName;
        string custom = Directory.CreateDirectory(Path.Combine(sandbox, "draft only")).FullName;
        string missing = Path.Combine(sandbox, "unavailable-drive");
        string settings = Path.Combine(local.Root, "settings.json");
        File.WriteAllText(settings, """{"Chinese":true,"DefaultHistoryMode":"Encrypted"}""");
        var prefs = local.ReadSettings();
        Check(local.WorkingFolder(prefs) == local.Workspace && prefs.WorkingFolder == "" && local.UsingDefaultHistory,
            "settings predating a separate working folder retain the original workspace");
        string host = Path.Combine(AppContext.BaseDirectory, "TaskChoir.Tests.exe");
        Agent[] agents = [new() { Id = "echo-cli", Name = "CLI fixture", Kind = Adapter.Codex, Location = host },
            new() { Id = "echo-acp", Name = "ACP fixture", Kind = Adapter.Acp, Location = host, Arguments = "--acp" }];
        prefs.Agents = [..agents, ..prefs.Agents.Where(a => a.Local)];
        local.Write(prefs);
        var queue = new SessionQueue(local, new AgentRunner());
        var shell = new Workbench(local, prefs, queue);
        var ui = new DesktopView(() => shell);
        T Named<T>(string id) where T : FrameworkElement => Walk<T>(shell).Single(e => AutomationProperties.GetAutomationId(e) == id);
        TextBox Field(string name) => Walk<TextBox>(shell).Single(e => AutomationProperties.GetName(e) == name && !e.IsReadOnly);
        string PathShown() => Named<TextBlock>("DraftWorkingFolder").Text;
        TextBox PathInput() => Named<TextBox>("WorkingFolderPath");
        CheckBox Scope() => Named<CheckBox>("WorkingFolderScope");
        const string brief = "synthetic brief folder-echo";
        await ui.Layout();
        Field("共同任务").Text = brief;
        await ui.Press("偏好设置");
        Check(Named<TextBox>("DefaultWorkingFolder").Text == local.Workspace && ui.Text("任务记录保存位置") &&
            ui.Text(local.DefaultHistory), "two folder controls have distinct labels and paths");
        await ui.Press("更改记录目录");
        Field("记录目录").Text = archive;
        await ui.Press("确认切换");
        Check(local.History == archive && local.WorkingFolder(local.ReadSettings()) == local.Workspace, "history switch alone never points a client at stored replies");
        await ui.Press("更改工作目录");
        Check(Scope().IsChecked == true, "a draft following default settings is included by default");
        PathInput().Text = "relative";
        await ui.Press("应用目录");
        Check(ui.Text("工作目录不可用") && prefs.WorkingFolder == "", "relative path cannot replace the default");
        PathInput().Text = missing;
        await ui.Press("应用目录");
        Check(!Directory.Exists(missing) && local.WorkingFolder(local.ReadSettings()) == local.Workspace, "invalid work path does not get created or saved");
        PathInput().Text = "\"" + location + "\"";
        using (File.Open(settings, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            await ui.Press("应用目录");
            Check(prefs.WorkingFolder == "" && ui.Text("无法保存工作目录"), "failed settings write reverts changes without altering the draft");
        }
        await ui.Press("应用目录");
        await ui.Shot("folder-settings-zh", 1140, 820);
        Check(prefs.WorkingFolder == location && local.ReadSettings().WorkingFolder == location && local.History == archive &&
            Named<TextBox>("DefaultWorkingFolder").Text == location, "saving an absolute working folder persists independently of history");
        await ui.Press("协作台");
        Check(PathShown() == location && Field("共同任务").Text == brief, "current unsent draft changes folder and preserves text");
        await ui.Press("手动分工");
        await ui.Press("开始协作");
        Check(ui.Text("确认本次协作") && Walk<TextBlock>(shell).Any(t=>t.Text == location && t.IsEnabled), "confirmation shows actual working folder");
        await ui.Press("更改目录");
        Check(!queue.Busy && local.Load().Count == 0 && PathInput().Text == location && Scope().IsChecked == false,
            "change from confirmation leaves the request unsubmitted");
        PathInput().Text = custom;
        await ui.Press("应用目录");
        Check(PathShown() == custom && local.ReadSettings().WorkingFolder == location, "one-task override does not overwrite the default");
        await ui.Press("偏好设置");
        await ui.Press("更改工作目录");
        Check(Scope().IsChecked == false, "changing the default keeps an explicit override unless selected");
        await ui.Press("取消");
        await ui.Press("协作台");
        await ui.Press("工作目录");
        await ui.Press("使用默认工作目录");
        await ui.Press("应用目录");
        await ui.Press("开始协作");
        await ui.Shot("folder-confirm-zh", 1100, 800);
        await ui.Press("确认发送");
        await queue.Completion.WaitAsync(TimeSpan.FromSeconds(25));
        var seen = local.Load().Single();
        await ui.Layout();
        Check(Named<TextBox>("SessionFolder").Text == location && ui.Text("本次工作目录"),
            "CLI and ACP session details show the exact working folder outside the collapsed brief");
        var cli = seen.Parts.Single(p=>p.AgentId == agents[0].Id);
        var acp = seen.Parts.Single(p=>p.AgentId == agents[1].Id);
        Console.WriteLine($"Folder fixture · session={seen.Folder} · CLI={cli.Answer} · ACP process|session={acp.Answer}");
        Check(seen.Done && seen.Folder == location && seen.Storage == HistoryMode.Encrypted && cli.Answer == location &&
              acp.Answer == location + "|" + location && seen.Parts.All(p=>p.Calls.Count == 1) &&
              File.Exists(Path.Combine(archive, seen.Id+".json")) && !Directory.EnumerateFiles(local.DefaultHistory).Any(),
              "both actual child working directories and ACP session cwd match the draft; the encrypted receipt stays in history");
        var again = new Store(local.Root);
        prefs = again.ReadSettings();
        var fixture = new Fixture();
        shell = new Workbench(again, prefs, fixture);
        await ui.Layout();
        Check(PathShown() == location && again.History == archive && again.Load().Single().Folder == location, "restart retains both independent folders");
        await ui.Press("新建任务");
        Check(PathShown() == location, "new task uses saved working folder");
        Field("共同任务").Text = brief;
        await ui.Press("开始协作");
        await ui.Press("调整范围"); await ui.Press("核对主控与范围");
        Check(ui.Text("确认主控协作") && Walk<TextBlock>(shell).Any(t=>t.Text==location && t.IsEnabled), "coordinator planning uses the same project folder");
        await ui.Press("取消"); await ui.Press("取消");
        await ui.Press("偏好设置");
        await ui.Press("更改工作目录");
        Scope().IsChecked = false;
        PathInput().Text = custom;
        await ui.Press("应用目录");
        await ui.Press("协作台");
        Check(PathShown()==location && prefs.WorkingFolder==custom && fixture.Calls.IsEmpty, "opt out keeps this draft, future tasks use the changed folder");
        await ui.Press("新建任务"); await ui.Press("继续");
        Check(PathShown()==custom && again.Load().Single().Folder == location, "new task changes without rewriting the completed task");
        await ui.Press("本地示例");
        await ui.Press("偏好设置");
        await ui.Press("更改工作目录");
        PathInput().Text = location;
        await ui.Press("应用目录");
        await ui.Press("协作台");
        await ui.Press("我的 Agent");
        Check(PathShown() == location, "updating defaults while viewing a demo affects the saved draft only");
        await ui.Press("工作目录");
        PathInput().Text = custom;
        Scope().IsChecked = true;
        await ui.Press("应用目录");
        Check(again.ReadSettings().WorkingFolder == custom && PathShown()==custom, "explicit opt-in can make a draft override the default");
        Directory.Move(custom, custom + "-detached");
        prefs = again.ReadSettings();
        shell = new Workbench(again, prefs, fixture);
        await ui.Layout();
        Field("共同任务").Text = brief;
        await ui.Press("手动分工");
        await ui.Press("开始协作");
        Check(PathShown()==custom && ui.Text("请选择可用的本地工作目录") && fixture.Calls.IsEmpty &&
            !Directory.Exists(custom), "missing drive after restart blocks client launches instead of using another directory");
        await ui.Press("偏好设置");
        await ui.Press("恢复工作区"); await ui.Press("应用目录");
        Check(again.ReadSettings().WorkingFolder == "" && again.History==archive, "reset working folder preserves custom history");
        await ui.Press("更改工作目录");
        PathInput().Text = location;
        await ui.Press("应用目录");
        await ui.Press("恢复默认"); await ui.Press("确认切换");
        Check(again.ReadSettings().WorkingFolder == location && again.UsingDefaultHistory &&
            File.Exists(Path.Combine(archive, seen.Id+".json")), "reset history preserves working folder and original records");
        prefs.Chinese = false;
        shell = new Workbench(again, prefs, fixture);
        await ui.Layout(880,570);
        await ui.Press("Settings"); await ui.Shot("folder-settings-en",880,570);
        await ui.Press("Change working folder");
        await ui.Shot("folder-edit-en",880,570);
        Check(PathInput().Text==location && ui.Text("Default working folder") && fixture.Calls.IsEmpty,
            "English compact editor has the same initial folder and sends nothing");
        await ui.Press("Cancel");
    }
}
