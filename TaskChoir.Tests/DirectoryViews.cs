using System.Windows.Automation;
using System.Windows.Controls;
using static TaskChoir.Words;

namespace TaskChoir.Tests;

internal static partial class Checks
{
    private static async Task TestDirectoryView(Store store, Agent coder, Agent acp, string folder)
    {
        var prefs = new Settings { Chinese = true, Agents = [coder, acp, A("offline")], WorkingFolder = folder };
        var fixture = new Fixture();
        var shell = new Workbench(store, prefs, fixture);
        var ui = new DesktopView(() => shell);
        bool Has(string title) => ui.Buttons().Any(b => AutomationProperties.GetName(b) == title);
        ComboBox Effort() => Walk<ComboBox>(shell).Single(b => b.Name == "ReasoningEffort");
        TextBox Id() => Walk<TextBox>(shell).Single(b => b.Name == "ModelId");
        await ui.Layout();
        Walk<TextBox>(shell).Single(t => AutomationProperties.GetName(t) == "共同任务").Text = "private-brief";
        await ui.Press("模型与推理 · Codex fixture");
        await ui.Press("读取客户端型号");
        Check(Has("确认读取") && ui.Text(folder) && ui.Text(coder.Location) && !Has("使用型号 coder-2") && fixture.Calls.IsEmpty,
            "client model lookup previews the executable and working folder first");
        await ui.Press("返回");
        Check(Has("读取客户端型号") && Id().Text == "manual", "back from model lookup preserves the unsent draft");
        await ui.Press("读取客户端型号");
        await ui.Press("确认读取");
        await ui.Until(() => Has("使用型号 coder-2"));
        await ui.Shot("directory-list-zh", 1160, 800);
        Check(Has("使用型号 coder-1") && Has("使用型号 coder-2") && !Has("使用型号 hidden") && Id().Text == "manual",
            "reading client options does not automatically replace a model");
        Walk<TextBox>(shell).Single(t => t.Name == "FilterModels").Text = "Lite";
        await ui.Layout();
        Check(Has("使用型号 coder-1") && !Has("使用型号 coder-2"), "model picker searches client display names");
        await ui.Press("使用型号 coder-1");
        Check(Id().Text == "coder-1" && Effort().Items.Count == 2 && Effort().Items[1].ToString()!.Contains("low") &&
            Effort().SelectedIndex == 0, "the selected model has exactly its advertised levels and the option to omit effort");
        Effort().SelectedIndex = 1;
        await ui.Press("仅用于本次");
        await ui.Press("模型与推理 · Codex fixture");
        Check(Id().Text == "coder-1" && Effort().Items.Count == 2 && Effort().SelectedIndex == 1,
            "reopening the same draft retains the selected model's checked levels without another client launch");
        await ui.Press("取消");
        await ui.Press("模型与推理 · ACP fixture");
        await ui.Press("读取客户端型号"); await ui.Press("确认读取");
        await ui.Until(() => Has("使用型号 service/larger"));
        await ui.Press("使用型号 service/larger");
        await ui.Press("读取客户端型号");
        Id().Text = "changed";
        await ui.Layout();
        Check(!Has("确认读取"), "a changed ACP model ID invalidates pending approval");
        Id().Text = "service/larger";
        await ui.Press("读取客户端型号");
        Check(ui.Text("在空会话切换并核对档位") && ui.Text("service/larger"), "ACP review names the exact model to inspect in an empty session");
        await ui.Press("确认读取");
        await ui.Until(() => Has("使用型号 service/larger"));
        await ui.Press("使用型号 service/larger");
        Check(Effort().Items.Count == 4 && Effort().Items[1].ToString()!.Contains("medium") &&
            Effort().Items[3].ToString()!.Contains("max"), "ACP choices refresh after reviewing the requested model");
        await ui.Press("取消");
        await ui.Press("模型与推理 · OFFLINE");
        await ui.Press("读取接口型号");
        Check(ui.Text("GET  http://127.0.0.1:1/v1/models") && Has("确认读取"), "model API lookup displays its precise destination before opt-in");
        await ui.Press("取消");
        await ui.Press("成员与连接");
        await ui.Press("编辑");
        await ui.Press("读取客户端型号");
        var path = Walk<TextBox>(shell).Single(t => AutomationProperties.GetName(t) == "程序路径或接口");
        path.Text = "";
        await ui.Layout();
        Check(!Has("确认读取") && Has("读取客户端型号"), "editing the reviewed executable invalidates the pending approval");
        await ui.Press("取消");
        Check(fixture.Calls.IsEmpty && store.Load().Count == 0 && coder.Model == "manual" && acp.Model == "",
            "directory reads create no TaskChoir sessions or model calls and do not save defaults");
        prefs.Agents[1] = acp with { Arguments = "--directory-wait" };
        shell = new Workbench(store, prefs, fixture);
        await ui.Layout();
        await ui.Press("模型与推理 · ACP fixture");
        await ui.Press("读取客户端型号"); await ui.Press("确认读取");
        await ui.Press("停止读取");
        await ui.Press("取消");
        await ui.Press("模型与推理 · Codex fixture");
        await ui.Layout();
        Check(Has("读取客户端型号") && !ui.Text("读取失败") && Id().Text == "manual",
            "cancelling a lookup leaves subsequent dialogs independent");
        prefs.Chinese = false;
        shell = new Workbench(store, prefs, fixture);
        await ui.Layout();
        await ui.Press("Model and effort · Codex fixture");
        await ui.Press("List client models");
        Check(Has("Read models") && ui.Text("No brief"), "English model-list confirmation explains what will be sent");
        await ui.Press("Cancel");
        Zh = true;
    }
}
