using System.IO;
using System.Text.Json;
using System.Windows.Automation;
using System.Windows.Controls;
using static TaskChoir.Words;

namespace TaskChoir.Tests;

internal static partial class Checks
{
    private static async Task TestMembers()
    {
        bool before = Zh;
        try
        {
            Zh = true;
            TestPresetFiles();
            await TestMemberSearch();
            await TestManagedPresets();
            await TestBatchModels();
        }
        finally { Zh = before; }
    }

    private static async Task TestBatchModels()
    {
        var store = new Store(Path.Combine(sandbox, "batch-models"));
        var settings = new Settings { Chinese = true, Agents = CoordinatorTeam(), DefaultHistoryMode = HistoryMode.Encrypted,
            WorkingFolder = ExampleFolder("Orders") };
        store.Write(settings);
        var fake = CoordinatorRunner();
        var queue = new SessionQueue(store, fake);
        var shell = new Workbench(store, settings, queue);
        var ui = new DesktopView(() => shell);
        TextBox Brief() => Walk<TextBox>(shell).Single(t => AutomationProperties.GetName(t) == "共同任务");
        TextBox Model(string id) => Walk<TextBox>(shell).Single(b => AutomationProperties.GetAutomationId(b) == "BatchModel." + id);
        ComboBox Level(string id) => Walk<ComboBox>(shell).Single(b => AutomationProperties.GetAutomationId(b) == "BatchEffort." + id);
        await ui.Layout();
        Brief().Text = "核对商品小计与运费，按满百免邮规则计算应付金额。";
        await ui.Press("模型设置");
        Model("lead").Text = "changed";
        Model("prices").Text = "https://invalid.example/";
        await ui.Press("应用到本次");
        Check(ui.Text("Birch Lab 的模型或推理强度无效") && fake.Calls.IsEmpty, "invalid batch model identifies the affected member before applying");
        await ui.Press("取消"); await ui.Press("模型设置");
        Check(Model("lead").Text == "test" && Model("prices").Text == "test", "invalid choices cannot partially apply another model");
        Model("lead").Text = "planner"; Level("lead").SelectedIndex = 2;
        Model("prices").Text = "calculator"; Level("prices").SelectedIndex = 1;
        Model("shipping").Text = "delivery"; Level("shipping").SelectedIndex = 3;
        await ui.Shot("team-models-zh", 1190, 795);
        await ui.Shot("team-models-small-zh", 880, 570);
        await ui.Press("应用到本次");
        Check(ui.Text("planner") && ui.Text("calculator") && ui.Text("delivery") &&
            store.ReadSettings().Agents.All(a => a.Model == "test" && a.Effort == "") && fake.Calls.IsEmpty, "batch edits affect only the task");
        await ui.Press("模型设置"); await ui.Press("全部恢复默认");
        Check(Level("shipping").SelectedIndex == 0 && Model("lead").Text == "test", "batch reset can be reviewed before applying");
        await ui.Press("取消");
        await ui.Press("保存团队");
        Walk<TextBox>(shell).Single(t => t.Name == "TeamName").Text = "结算小组";
        await ui.Press("保存");
        await ui.Press("模型设置"); await ui.Press("全部恢复默认"); await ui.Press("应用到本次");
        Check(!ui.Text("本次 · ") && !ui.Text("calculator") && !ui.Text("delivery"), "one action can explicitly reset all task overrides");
        shell = new Workbench(store, store.ReadSettings(), queue = new SessionQueue(store, fake));
        await ui.Layout();
        Brief().Text = "核对商品小计与运费，按满百免邮规则计算应付金额。";
        await ui.Press("团队预设"); await ui.Press("载入团队");
        await ui.Press("开始协作");
        var auto = Walk<CheckBox>(shell).Single(b => b.Name == "CoordinatorAutomatic");
        Check(auto.IsChecked == false, "a restarted team still asks before full dispatch");
        auto.IsChecked = true;
        auto.RaiseEvent(new System.Windows.RoutedEventArgs(CheckBox.ClickEvent));
        await ui.Press("核对主控与范围");
        Check(ui.Text("请求模型 planner") && ui.Text("推理 中 (medium)") && ui.Text("请求模型 calculator") &&
            ui.Text("推理 低 (low)") && ui.Text("请求模型 delivery") && ui.Text("推理 高 (high)") && fake.Calls.IsEmpty,
            "confirmation reflects the restored team models without making any calls");
        await ui.Press("授权本次自动执行");
        await queue.Completion.WaitAsync(TimeSpan.FromSeconds(12));
        var run = store.Load().Single();
        Check(run.Done && run.Choices?.Length == 3 && fake.Calls.Count == 6 && fake.Calls.All(c =>
            (c.Agent.Id, c.Agent.Model, c.Agent.Effort) is ("lead", "planner", "medium") or ("prices", "calculator", "low") or ("shipping", "delivery", "high")),
            "the preset survives restart and routes every planning, work, review and synthesis call with the requested ID and level");
        await ui.Press("协作台"); await ui.Press("模型设置");
        Check(Level("lead").SelectedIndex == 0 && Model("prices").Text == "test", "preset models expire with their submitted task");
    }

    private static void TestPresetFiles()
    {
        var old = JsonSerializer.Deserialize<Recipe>("""
            {"Name":"old","Seats":[{"AgentId":"one"},{"AgentId":"two"}],"Limit":2,"Flow":"Relay","Lead":"one"}
            """, Store.Compact)!;
        Check(old.WellFormed() && !old.Managed && old.Models == null && !old.ConfirmHandoffs && TeamFile.FromRecipe(old).Version == 1,
            "pre-upgrade team remains a manual workflow without pinned models or new consent");
        var actors = CoordinatorTeam();
        var team = new Recipe("Dispatch", Flow.Parallel, actors.Select(a => new Seat(a.Id)).ToList())
        {
            Controller = actors[1].Id, Models = actors.Select(a => ModelChoice.From(a with { Model = "local-id", Effort = "medium" })).ToArray()
        };
        var portable = TeamFile.FromRecipe(team);
        string encoded = portable.Encode();
        Check(team.WellFormed() && portable.Version == 2 && portable.Coordinator == 2 &&
            !new[] { "lead", "prices", "Birch Lab", "local-id", "medium", "127.0.0", "AutoDispatch", "SealedKey" }.Any(s => encoded.Contains(s)),
            "coordinator template exports positions without connections, model choices or permissions");
        var bound = TeamFile.Parse(encoded).Bind([A("x"), A("y"), A("z")]);
        Check(bound.Controller == "y" && bound.Models == null && bound.Seats[2].AgentId == "z", "coordinator role binds to a new local team by position");
        foreach (var bad in new[] { portable with { Coordinator = 0 }, portable with { Coordinator = 4 },
                     portable with { Version = 1 }, portable with { Synthesis = 1 }, portable with { Roles = ["only"] },
                     portable with { Workflow = "Review" }, portable with { Version = 3 } })
            Reject(() => TeamFile.Parse(bad.Encode()), "invalid portable coordinator or incompatible schema rejected");
        Reject(() => TeamFile.Parse(encoded.Insert(1, "\"AutoDispatch\":true,")), "a template cannot opt the user into automatic execution");
        Reject(() => TeamFile.Parse(encoded.Insert(1, "\"Models\":[],")), "portable data cannot specify local model choices");
        Check(!(team with { Controller = "absent" }).WellFormed() && !(team with { Lead = "lead" }).WellFormed() &&
            !(team with { Models = [new("absent", Adapter.Compatible, "foreign", "high")] }).WellFormed() &&
            !(team with { Models = [ModelChoice.From(actors[1]), ModelChoice.From(actors[1])] }).WellFormed(),
            "local presets reject invalid coordinator and unrelated model bindings");
        var replacements = actors.ToDictionary(a => a.Id);
        replacements["prices"] = A("next");
        var fixedTeam = team.Reassign(replacements);
        Check(fixedTeam.Controller == "next" && fixedTeam.Models?.Length == 2 && fixedTeam.Models.All(m => m.Id != "next") &&
            team.Controller == "prices" && team.Models.Length == 3, "replacing a coordinator does not transfer its model to another connection or edit the original");
        replacements["prices"] = actors[0];
        Reject(() => team.Reassign(replacements), "one replacement cannot fill two previously distinct positions");
        replacements.Remove("prices");
        Reject(() => team.Reassign(replacements), "all assignments are required before applying a repaired team");
    }

    private static async Task TestMemberSearch()
    {
        var store = new Store(Path.Combine(sandbox, "member search"));
        List<Agent> agents = [.. CoordinatorTeam(), .. Enumerable.Range(4, 9).Select(i => A("agent" + i) with { Model = "small-" + i }),
            new Agent { Id = "empty", Name = "Client pending", Kind = Adapter.Acp }];
        agents[9].ModelList = "team-light\nfast-model";
        var settings = new Settings { Chinese = true, Agents = agents, WorkingFolder = ExampleFolder("Orders") };
        store.Write(settings);
        var fake = new Fixture();
        var shell = new Workbench(store, settings, fake);
        var ui = new DesktopView(() => shell);
        TextBox Query(string prefix) => Walk<TextBox>(shell).Single(b => b.Name == prefix + "Search");
        ComboBox Group(string prefix) => Walk<ComboBox>(shell).Single(b => b.Name == prefix + "Filter");
        TextBox Brief() => Walk<TextBox>(shell).Single(t => AutomationProperties.GetName(t) == "共同任务");
        bool Has(string name) => ui.Buttons().Any(b => AutomationProperties.GetName(b) == name);
        int RosterSize() => ui.Buttons().Count(b => AutomationProperties.GetName(b).StartsWith("模型与推理 · "));
        await ui.Layout();
        Brief().Text = "核对商品报价，另列物流费用，按来源逐一对照。";
        string goal = Brief().Text;
        Query("Roster").Text = "api FAST-model"; await ui.Layout();
        Check(RosterSize() == 1 && Has("模型与推理 · AGENT10"), "participant search matches transport and a saved model ID independent of case");
        await ui.Press("AGENT10");
        Check(ui.Text("4 / 6") && Query("Roster").Text == "api FAST-model" && Brief().Text == goal, "selection through filtered results keeps the goal and query");
        await ui.Press("清除成员筛选");
        Group("Roster").SelectedIndex = 2; await ui.Layout();
        Check(RosterSize() == 4, "selected filter only shows participants");
        await ui.Shot("roster-zh", 1320, 884);
        await ui.Shot("roster-small-zh", 880, 570);
        Query("Roster").Text = "missing"; await ui.Layout();
        Check(RosterSize() == 0 && ui.Text("此筛选下没有成员"), "zero results provide a clear way back");
        await ui.Press("清除成员筛选");
        Check(RosterSize() == 12 && Group("Roster").SelectedIndex == 0 && Query("Roster").Text == "", "clearing removes both filter and query");
        await ui.Press("成员与连接");
        Query("Connections").Text = "small-8"; await ui.Layout();
        Check(ui.Text("显示 1 / 13") && Has("设为常用 · AGENT8"), "connection filtering finds a particular configured model");
        await ui.Press("设为常用 · AGENT8");
        Check(store.ReadSettings().Starred.SetEquals(["agent8"]) && Has("加入本次协作 · AGENT8") && !Has("移出本次协作 · AGENT8"),
            "starring a member never changes the draft team");
        await ui.Press("加入本次协作 · AGENT8");
        Check(Has("移出本次协作 · AGENT8") && ui.Text("已选 5/6"), "user can select a member directly from Connections");
        await ui.Press("清除成员筛选");
        Group("Connections").SelectedIndex = 3; await ui.Layout();
        Check(ui.Text("显示 1 / 13") && Has("取消常用 · AGENT8"), "starred group returns the saved favorite");
        Group("Connections").SelectedIndex = 4; await ui.Layout();
        Check(ui.Text("显示 1 / 13") && ui.Text("Client pending"), "incomplete profiles can be isolated without launching anything");
        Group("Connections").SelectedIndex = 2; await ui.Layout();
        await ui.Shot("connections-zh", 1320, 884);
        await ui.Shot("connections-small-zh", 880, 570);
        await ui.Press("回到协作台  ·  已选 5/6");
        Check(Brief().Text == goal && ui.Text("5 / 6") && fake.Calls.IsEmpty, "connection edits return to the same unsubmitted draft");
        await ui.Press("AGENT9"); await ui.Press("AGENT11");
        Check(ui.Text("6 / 6") && ui.Text("最多同时选择") && fake.Calls.IsEmpty, "search and direct use still enforce the six-member limit");
        shell = new Workbench(store, store.ReadSettings(), fake); await ui.Layout();
        var first = ui.Buttons().Select(AutomationProperties.GetName).First(name => name.StartsWith("模型与推理 · "));
        Group("Roster").SelectedIndex = 2; await ui.Layout();
        Check(first == "模型与推理 · AGENT8" && !Has("模型与推理 · AGENT8") && Has("模型与推理 · Orchid Studio") &&
            RosterSize() == 3, "on restart favorites sort first but never change the default participants");
    }

    private static async Task TestManagedPresets()
    {
        var store = new Store(Path.Combine(sandbox, "managed presets"));
        var settings = new Settings { Chinese = true, Agents = CoordinatorTeam(), WorkingFolder = ExampleFolder("Orders") };
        store.Write(settings);
        var fake = new Fixture();
        var shell = new Workbench(store, settings, fake);
        var ui = new DesktopView(() => shell);
        TextBox Brief() => Walk<TextBox>(shell).Single(t => AutomationProperties.GetName(t) == "共同任务");
        TextBox Input(string id) => Walk<TextBox>(shell).Single(t => t.Name == id);
        ComboBox Selector(string id) => Walk<ComboBox>(shell).Single(t => AutomationProperties.GetAutomationId(t) == id);
        CheckBox Option(string id) => Walk<CheckBox>(shell).Single(t => AutomationProperties.GetAutomationId(t) == id);
        await ui.Layout();
        Brief().Text = "这个任务不会进入团队预设。";
        Selector("DraftCoordinator").SelectedIndex = 1; await ui.Layout();
        await ui.Press("模型与推理 · Birch Lab");
        Input("ModelId").Text = "planner-team";
        Walk<ComboBox>(shell).Single(t => t.Name == "ReasoningEffort").SelectedIndex = 2;
        await ui.Press("仅用于本次");
        await ui.Press("保存团队"); Input("TeamName").Text = "报价复核";
        Check(Option("TeamModels").IsChecked == true && Option("TeamRoles").IsChecked == false,
            "explicit model choices can be saved without sharing unused role hints");
        await ui.Shot("save-managed-zh", 1168, 824);
        await ui.Shot("save-managed-small-zh", 880, 570);
        await ui.Press("保存");
        var recipe = store.ReadSettings().Teams.Single();
        var saved = JsonSerializer.Serialize(recipe, Store.Compact);
        Check(recipe.Managed && recipe.Controller == "prices" && recipe.Models?.Length == 3 &&
            recipe.Seats.All(s => s.Instruction == "") && !saved.Contains("这个任务") && !saved.Contains("127.0.0") &&
            !saved.Contains("Orders") && !saved.Contains("SealedKey"), "local team saves choices and coordinator without text, folder, credentials or endpoints");
        await ui.Press("新建任务"); await ui.Press("继续");
        Brief().Text = "任务甲，保留新目标。";
        await ui.Press("团队预设");
        Input("TeamSearch").Text = "unrelated"; await ui.Layout();
        Check(ui.Text("没有匹配的团队"), "a saved team search does not return unrelated presets");
        Input("TeamSearch").Text = "planner-team"; await ui.Layout();
        await ui.Shot("teams-managed-zh", 1240, 830);
        await ui.Press("导出模板");
        var export = Walk<TextBox>(shell).Single(t => t.IsEnabled && t.IsReadOnly).Text;
        Check(TeamFile.Parse(export).Coordinator == 2 && !export.Contains("planner-team"), "portable preview excludes locally remembered choices");
        await ui.Press("取消"); await ui.Press("载入团队");
        Check(Brief().Text == "任务甲，保留新目标。" && Selector("DraftCoordinator").SelectedIndex == 1 &&
            ui.Text("planner-team") && ui.Text("本次 · 中") && ui.Text(ExampleFolder("Orders")), "load restores planner and levels while keeping the current goal and directory");
        await ui.Press("开始协作");
        Check(Walk<CheckBox>(shell).Single(t => t.Name == "CoordinatorAutomatic").IsChecked == false && fake.Calls.IsEmpty,
            "presets never authorize automatic dispatch");
        await ui.Press("取消"); await ui.Press("保存团队");
        Input("TeamName").Text = "报价复核 2";
        await ui.Press("另存团队");
        Check(store.ReadSettings().Teams.Select(t => t.Name).SequenceEqual(["报价复核", "报价复核 2"]), "save-as keeps the original team");
        await ui.Press("保存团队"); Input("TeamName").Text = "独立复核";
        Option("TeamModels").IsChecked = false; await ui.Press("更新团队");
        Check(store.ReadSettings().Teams[1] is { Name: "独立复核", Models: null }, "explicit update can follow current defaults");
        settings = store.ReadSettings();
        settings.Agents.RemoveAt(1);
        settings.Agents.Add(A("alternative") with { Name = "Cedar Studio", Model = "replacement" });
        shell = new Workbench(store, settings, fake); await ui.Layout();
        await ui.Press("团队预设"); await ui.Press("补全成员");
        Check(Selector("Substitute1").SelectedIndex == -1, "a removed coordinator cannot silently become another member");
        Selector("Substitute1").SelectedIndex = 0; await ui.Press("使用此组合");
        Check(ui.Text("不同的已配置成员"), "duplicate replacement remains on the repair dialog");
        Selector("Substitute1").SelectedIndex = 2;
        await ui.Shot("replace-team-zh", 1024, 690);
        await ui.Press("使用此组合");
        Check(Selector("DraftCoordinator").SelectedIndex == 1 && ui.Text("Cedar Studio") && ui.Text("replacement") &&
            !ui.Text("planner-team") && settings.Teams[0].Controller == "prices", "replacement uses a fresh connection and does not mutate the saved preset");
        var hinted = TeamFile.Parse((TeamFile.FromRecipe(recipe) with { Roles = ["candidate", "guide", "audit"] }).Encode());
        shell.InspectTemplate(hinted); await ui.Layout();
        await ui.Press("用于草稿");
        Check(Selector("DraftCoordinator").SelectedIndex == 1 && Option("CoordinatorShareRoles").IsChecked == false &&
            fake.Calls.IsEmpty, "imported role hints require an independent opt-in before sharing");
        settings.Chinese = false;
        shell = new Workbench(store, settings, fake); await ui.Layout();
        await ui.Shot("roster-small-en", 880, 570);
        await ui.Press("Connections"); await ui.Shot("connections-small-en", 880, 570);
        await ui.Press("Teams"); await ui.Shot("teams-small-en", 880, 570);
    }
}
