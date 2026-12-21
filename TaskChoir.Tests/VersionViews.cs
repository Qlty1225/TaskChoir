using System.IO;
using System.Windows.Automation;
using System.Windows.Controls;
using static TaskChoir.Words;

namespace TaskChoir.Tests;

internal static partial class Checks
{
    private static async Task TestVersionViews()
    {
        Zh = true;
        var store = new Store(Path.Combine(sandbox, "version-ui"));
        var agents = OrderAgents();
        var first = Checkout(agents);
        await new Conductor(VersionRunner(), TimeSpan.FromSeconds(10)).Execute(first, agents);
        store.Write(first);
        var pristine = File.ReadAllBytes(Path.Combine(store.History, first.Id + ".json"));
        var settings = new Settings { Chinese = true, Agents = agents, DefaultHistoryMode = HistoryMode.Encrypted };
        var runner = VersionRunner();
        var shell = new Workbench(store, settings, runner);
        var ui = new DesktopView(() => shell);
        bool Has(string label) => ui.Buttons().Any(x => AutomationProperties.GetName(x) == label);
        TextBox Field(string name) => Walk<TextBox>(shell).Single(c => c.Name == name);
        TextBox Draft() => Walk<TextBox>(shell).First(c => c.AcceptsReturn && !c.IsReadOnly);
        async Task Setup()
        {
            await ui.Press("变更需求");
            Field("VersionRole1").Text = "运费 0";
            for (int i = 0; i < 3; i++)
            {
                Walk<ComboBox>(shell).Single(c => c.Name == "VersionTest" + i).SelectedIndex = 1;
                Field("VersionLiteral" + i).Text = new[] { "商品小计 120 元", "运费 0 元", "应付 120 元" }[i];
            }
        }
        await ui.Layout();
        Draft().Text = "保留原来没有发送的草稿";
        await ui.Press(first.Title);
        await Setup();
        await ui.Shot("version-editor-zh", 880, 570);
        await ui.Press("预览影响");
        await ui.Shot("version-zh", 1080, 845);
        Check(ui.Text("重跑 2 步") && ui.Text("沿用 1 步") && ui.Text("原依赖 #1, #2") &&
            ui.Text("运费 6") && ui.Text("运费 0") && runner.Calls.IsEmpty && store.Load().Count == 1,
            "impact preview displays old and new roles, dependency numbers, calls and reuse without side effects");
        await ui.Press("返回编辑");
        Check(Field("VersionRole1").Text == "运费 0" && Field("VersionLiteral2").Text == "应付 120 元",
            "returning from preview preserves edits and all checks");
        await ui.Press("预览影响"); await ui.Press("核对发送");
        Check(ui.Text("共 1 步") && !Has("确认转交") && runner.Calls.IsEmpty,
            "first consent is limited to the one immediately runnable member");
        await ui.Press("取消");
        Check(Has("返回编辑") && ui.Text("运费 0") && runner.Calls.IsEmpty,
            "cancelling recipient review returns to the unsent impact preview without losing changes");
        await ui.Press("取消");
        Check(store.Load().Count == 1 && runner.Calls.IsEmpty, "cancelling new version submission preserves the source alone");
        await Setup();
        await ui.Press("预览影响"); await ui.Press("核对发送"); await ui.Press("确认发送");
        await ui.Until(() => Has("检查并转交"));
        Check(runner.Calls.Count == 1 && runner.Calls.Single().Agent.Id == "post" && ui.Text("沿用原答复") &&
            ui.Text("待核对 1"), "the desktop revision performs only the changed independent work before approval");
        await ui.Press("检查并转交"); await ui.Press("取消");
        Check(runner.Calls.Count == 1 && Has("检查并转交"), "cancelling synthesis leaves it pending");
        await ui.Press("检查并转交"); await ui.Press("确认转交");
        await ui.Until(() => ui.Text("文字检查通过 3"));
        await ui.Shot("version-result-zh", 880, 570);
        var next = store.Load().Single(r => r.Id != first.Id);
        Check(next.Done && next.Parts[^1].Answer == "应付 120 元" && runner.Calls.Count == 2 &&
            pristine.SequenceEqual(File.ReadAllBytes(Path.Combine(store.History, first.Id + ".json"))),
            "confirmed synthesis completes v2 with two new calls and byte-identical v1");
        await ui.Press("核对版本");
        await ui.Shot("version-audit-zh", 1080, 845);
        Check(ui.Text("上一版原件与记录的来源一致") && ui.Text("文字检查通过 3") && ui.Text("新回执匹配 2"),
            "audit checks the saved parent, matching new receipts and text expectations");
        await ui.Press("打开上一版");
        Check(ui.Text("应付 126 元") && !Has("核对版本"), "parent navigation reads the old total without creating a copy");
        await ui.Press("协作台");
        Check(Draft().Text == "保留原来没有发送的草稿", "a separate version submission preserves the user's unsent draft");
        settings.Chinese = false;
        shell = new Workbench(store, settings, runner);
        await ui.Layout();
        await ui.Press(next.Title);
        await ui.Press("Check version");
        await ui.Shot("version-audit-en", 880, 570);
        Check(ui.Text("The parent matches") && ui.Text("Text checks passed 3") && ui.Text("Reused 1"),
            "the English compact audit reads persisted Chinese version evidence");
        await ui.Press("Close"); await ui.Press("Revise brief");
        Walk<CheckBox>(shell).Single(c => c.Name == "VersionRerun2").IsChecked = true;
        await ui.Press("Preview impact");
        await ui.Shot("version-preview-en", 880, 570);
        Check(ui.Text("To rerun 1") && ui.Text("To reuse 2") && Has("Save for review"),
            "a synthesis-only change advertises local saving before any sharing");
        await ui.Press("Save for review");
        await ui.Until(() => Has("Review handoff"));
        var saved = store.Load().Single(r => RequirementVersion.Number(r) == 3);
        Check(runner.Calls.Count == 2 && saved.Chinese && saved.Parts[^1].Status == Step.Waiting &&
            saved.Parts.All(p => p.Calls.Count == 0) && ui.Text("No calls in this version yet"),
            "saving a dependency-only version records no calls and preserves its prompt language");
        store.Delete(next);
        await ui.Press("Check version");
        Check(!Has("Open parent") && ui.Text("parent is missing or changed"),
            "a removed parent is disclosed without presenting a false match");
        Zh = true;
    }
}
