using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using static TaskChoir.Words;

namespace TaskChoir.Tests;

internal static partial class Checks
{
    private static async Task TestAddProgram()
    {
        Zh = true;
        var root = Directory.CreateDirectory(Path.Combine(sandbox, "installed tools")).FullName;
        string FileNamed(string name)
        {
            string path = Path.Combine(root, name);
            File.WriteAllText(path, "inert test path");
            return path;
        }
        var named = Providers.All.Where(p => p.Group == ProviderGroup.Clients && p.Kind != Adapter.Acp).ToList();
        Check(named.Count == 10 && named.All(p => Providers.ForProgram(FileNamed(p.Address.ToUpperInvariant() + ".exe")) == p) &&
              named.Where(p => p.HasLauncher).All(p => Providers.ForProgram(FileNamed(p.Address + ".cmd")) == p),
            "file picker recognizes ten named client executables and only the fixed matching launchers");
        string other = FileNamed("Example Studio.exe");
        Check(Providers.ForProgram(other).Kind == Adapter.Acp, "a browsed unlisted executable enters the ACP editor");
        Reject(() => Providers.ForProgram(FileNamed("other.cmd")), "arbitrary command scripts stay outside the launcher allowlist");
        Reject(() => Providers.ForProgram(FileNamed("other.gguf")), "weights are not executable clients");
        Reject(() => Providers.ForProgram(Path.Combine(root, "missing.exe")), "missing program is not offered as a valid client");
        var store = new Store(Path.Combine(sandbox, "program-picker"));
        var prefs = new Settings { Chinese = true, Agents = Enumerable.Range(1, 6).Select(i => A("agent" + i)).ToList() };
        store.Write(prefs);
        string? selected = null;
        var calls = new Fixture();
        var shell = new Workbench(store, prefs, calls) { SelectProgram = () => selected };
        var ui = new DesktopView(() => shell);
        bool Has(string name) => ui.Buttons().Any(b => AutomationProperties.GetName(b) == name);
        TextBox Search() => Walk<TextBox>(shell).Single(t => AutomationProperties.GetAutomationId(t) == "ProviderSearch");
        TextBox Field(string title) => Walk<TextBox>(shell).Single(t => t.IsEnabled && AutomationProperties.GetName(t) == title);
        await ui.Layout();
        await ui.Press("添加成员"); await ui.Press("浏览本机程序");
        Check(Has("浏览本机程序") && Search().Text == "" && prefs.Agents.Count == 6, "cancelling Browse leaves the catalog unchanged");
        Search().Text = "unlisted-local-client-4242";
        await ui.Layout();
        Check(Has("其他 ACP 客户端") && Has("本地模型服务") && Has("自定义接口") && Has("浏览本机程序"),
            "an unmatched search shows local exe and API alternatives");
        await ui.Press("本地模型服务");
        Check(Search().Text == "" && Has("Ollama") && Has("LM Studio"), "local server shortcut clears stale search terms");
        selected = other;
        await ui.Press("浏览本机程序");
        Check(Field("程序路径或接口").Text == other && Field("成员名称").Text == "Example Studio" && ui.Text("列表外程序按 ACP 接入") &&
            Has("读取客户端型号"), "the chosen path and name are visible with the unlisted ACP requirement");
        Field("启动参数").Text = "--acp\n--stdio";
        Field("模型 ID").Text = "test-family/large";
        Walk<ComboBox>(shell).Single(x => x.Name == "ReasoningEffort").SelectedIndex = 2;
        await ui.Press("保存连接");
        var saved = store.ReadSettings();
        Check(saved.Agents.Count == 7 && saved.Agents.Last() is { Kind: Adapter.Acp, Name: "Example Studio", Ready: true,
                Model: "test-family/large", Effort: "medium" } added && added.Location == other &&
            added.Arguments.ReplaceLineEndings("\n") == "--acp\n--stdio" && Has("模型与推理 · Example Studio") && calls.Calls.IsEmpty,
            "a seventh independent agent with a custom model can be added by path without a client launch");
        await ui.Press("成员与连接");
        selected = Path.Combine(root, "gemini.cmd");
        await ui.Press("浏览本机程序");
        Check(ui.Text("Gemini CLI") && Field("程序路径或接口").Text == selected && ui.Text("--acp") &&
            !Walk<PasswordBox>(shell).Any(p => p.IsEnabled), "browsing Gemini selects its local CLI and never substitutes the API preset");
        await ui.Press("取消");
        selected = Path.Combine(root, "dsh.cmd");
        await ui.Press("浏览本机程序");
        Check(ui.Text("DeepSeek Harness") && ui.Text("--profile acp") && Field("程序路径或接口").Text == selected &&
            calls.Calls.IsEmpty && store.Load().Count == 0, "a manually chosen named launcher is previewed with fixed arguments and makes no calls");
        await ui.Press("取消");
        saved.Chinese = false;
        shell = new Workbench(store, saved, calls) { SelectProgram = () => null };
        await ui.Layout();
        await ui.Press("Add member");
        await ui.Shot("program-picker-en", 1100, 750);
        Check(Has("Browse local app") && ui.Text("Installed CLI tools"), "English picker exposes the local file action");
        await ui.Press("Cancel");
        Zh = true;
    }
}
