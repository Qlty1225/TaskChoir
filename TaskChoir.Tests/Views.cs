using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using static TaskChoir.Words;

namespace TaskChoir.Tests;

internal static partial class Checks
{
    private static IEnumerable<T> Walk<T>(DependencyObject parent) where T : DependencyObject
    {
        if (parent is T typed) yield return typed;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            foreach (var x in Walk<T>(VisualTreeHelper.GetChild(parent, i))) yield return x;
    }
    private static async Task TestViews()
    {
        var output = Environment.GetEnvironmentVariable("TASKCHOIR_SNAPSHOTS");
        if (!string.IsNullOrEmpty(output)) Directory.CreateDirectory(output);
        var local = new Store(Path.Combine(sandbox, "views"));
        var config = new Settings { Chinese = true };
        foreach (var a in config.Agents.Where(a => !a.Local)) a.Location = "";
        Zh = true;
        Workbench shell = new(local, config);
        async Task Layout(int w = 1280, int h = 810)
        {
            shell.Width = w; shell.Height = h;
            for (int i = 0; i < 3; i++)
            {
                shell.Measure(new Size(w, h)); shell.Arrange(new Rect(0, 0, w, h)); shell.UpdateLayout();
                await Dispatcher.Yield(DispatcherPriority.Background);
            }
        }
        async Task Shot(string file, int w = 1280, int h = 810)
        {
            await Layout(w, h);
            if (string.IsNullOrEmpty(output)) return;
            var bmp = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            bmp.Render(shell); var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bmp));
            using var stream = File.Create(Path.Combine(output, file + ".png")); encoder.Save(stream);
        }
        IEnumerable<Button> Buttons() => Walk<Button>(shell).Where(b => b.IsEnabled);
        bool Text(string s) => Walk<TextBlock>(shell).Any(b => b.Text.Contains(s)) || Walk<TextBox>(shell).Any(b => b.Text.Contains(s));
        ComboBox Language(string id = "SidebarLanguage") =>
            Walk<ComboBox>(shell).Single(p => AutomationProperties.GetAutomationId(p) == id);
        bool ShowsLanguage(string name, string id = "SidebarLanguage")
        {
            var picker = Language(id);
            var caption = Walk<TextBlock>(picker).Single(t => t.Name == "currentLanguage");
            return picker.SelectedItem as string == name && caption.Text == name && caption.ActualWidth >= caption.DesiredSize.Width;
        }
        async Task Press(string name)
        {
            var button = Buttons().FirstOrDefault(b => AutomationProperties.GetName(b) == name || Walk<TextBlock>(b).Any(t => t.Text == name));
            if (button == null) throw new Exception("Missing button: " + name + " / " + string.Join(", ", Buttons().Select(b => AutomationProperties.GetName(b))));
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await Layout();
        }
        await Shot("welcome");
        Check(Text("创建协作任务") && Text("参与成员") && Text("接入首个 Agent"), "native WPF dashboard renders");
        Check(ShowsLanguage("简体中文") && Language().Items.Count == 2, "Chinese sidebar shows the active language");
        var option = new ComboBoxItem { Style = Language().ItemContainerStyle, Content = "简体中文" };
        option.ApplyTemplate();
        var mark = Walk<TextBlock>(option).Single(t => t.Name == "check");
        bool hidden = mark.Visibility == Visibility.Hidden;
        option.IsSelected = true;
        Check(hidden && mark.Visibility == Visibility.Visible, "the language menu marks only the current choice");
        await Layout(890, 575);
        Check(ShowsLanguage("简体中文"), "Chinese language caption fits a compact window");
        await Press("本地示例"); await Shot("offline");
        Language().SelectedItem = "English"; await Layout();
        Check(ShowsLanguage("English") && Text("Fix C# pagination") && !local.ReadSettings().Chinese, "sidebar saves English and updates the untouched demo");
        var edited = "My edits · 请保留";
        Walk<TextBox>(shell).First(b => b.AcceptsReturn).Text = edited;
        Language().SelectedItem = "简体中文"; await Layout();
        Check(ShowsLanguage("简体中文") && Text(edited) && Text("本地文本检查") && Text("风险检查") && local.ReadSettings().Chinese, "language changes preserve a customized draft and text analysis mode");
        await Press("还原示例");
        Check(Text("本机规则") && Text("不执行输入代码") && Text("运行本地示例") && Text("问题复现") && Text("回归测试"), "offline development demo is labeled");
        await Press("运行本地示例");
        for (int i = 0; i < 100 && !Text("3 / 3"); i++) await Task.Delay(15);
        await Shot("results");
        Check(local.Load().Single().Done && Text("代码修复") && Text("问题复现") && Text("回归测试"), "full offline flow renders three development results");
        var answers = local.Load().Single().Parts.Select(p => p.Answer).ToArray();
        Check(answers[0].Contains("Skip((page - 1) * pageSize)") && answers[0].Contains("ID 21–40"), "documented patch and second page");
        Check(answers[1].Contains("重复 19 条") && answers[1].Contains("ID 2–21") && answers[1].Contains("ID 2–20"), "documented reproduction and overlap");
        Check(answers[2].Contains("4/4") && answers[2].Contains("ID 41–45") && answers[2].Contains("空列表"), "documented boundary checks");
        await Press("任务记录"); await Shot("history");
        await Press("成员与连接"); await Shot("connections");
        await Press("添加成员"); await Shot("providers-zh");
        TextBox Search() => Walk<TextBox>(shell).Single(b => AutomationProperties.GetAutomationId(b) == "ProviderSearch");
        ComboBox Category() => Walk<ComboBox>(shell).Single(b => AutomationProperties.GetAutomationId(b) == "ProviderGroup");
        int Entries() => Buttons().Count(b => AutomationProperties.GetAutomationId(b).StartsWith("Provider."));
        Check(Entries() == Providers.All.Count, "the connection picker lists every provider");
        Search().Text = "千问"; Category().SelectedItem = "国内模型"; await Layout();
        Check(Entries() == 1 && Text("通义千问 · 北京"), "filter the native picker by provider and region");
        await Press("通义千问 · 北京");
        var workspace = Walk<TextBox>(shell).Single(b => AutomationProperties.GetName(b) == "程序路径或接口");
        workspace.Text = "ws-example"; await Layout();
        Check(Text("ws-example.cn-beijing.maas.aliyuncs.com"), "shows the resolved workspace address in the connection editor");
        await Press("重新选择");
        Search().Text = "Anthropic Claude"; await Layout();
        await Press("Anthropic Claude"); await Shot("editor");
        Check(Text("api.anthropic.com/v1/messages") && Text("ANTHROPIC_API_KEY"), "Claude API shows its native protocol and credential source");
        await Press("重新选择"); Category().SelectedItem = "本地模型"; await Layout();
        Check(Entries() == 4, "only local servers appear in the local model group");
        await Press("Ollama");
        var modelField = Walk<TextBox>(shell).Single(b => AutomationProperties.GetName(b) == "模型 ID");
        modelField.Text = "example-model"; await Press("保存连接");
        Check(local.ReadSettings().Agents.Single(a => a.Kind == Adapter.Ollama) is { Ready: true, Host: "http://127.0.0.1:11434/v1/chat/completions" }, "saving a local model needs no key or model call");
        await Press("添加成员");
        await Press("取消");
        await Press("团队预设"); await Shot("teams");
        await Press("偏好设置"); await Shot("settings");
        Check(Text("Windows 桌面版  ·  " + App.ProductVersion) && Text("v" + App.ProductVersion), "version matches the desktop assembly");
        Check(Text("任务记录保存位置") && Text(local.DefaultHistory), "settings show exact history folder");
        await Press("更改位置");
        var folder = Walk<TextBox>(shell).Single(b => AutomationProperties.GetName(b) == "记录目录");
        folder.Text = Path.Combine(sandbox, "absent");
        await Press("确认切换");
        Check(local.UsingDefaultHistory && Text("请选择可用的记录目录"), "invalid folder leaves the dialog open and preserves settings");
        folder.Text = Directory.CreateDirectory(Path.Combine(sandbox, "自定义 记录")).FullName;
        var copyHistory = Walk<CheckBox>(shell).Single(b => b.Content?.ToString()?.StartsWith("复制当前") == true);
        Check(copyHistory.IsChecked == false, "copying history requires explicit selection");
        copyHistory.IsChecked = true;
        await Press("确认切换");
        Check(Text("自定义 记录") && local.Load().Single().Done && !local.UsingDefaultHistory &&
            local.ReadSettings().HistoryFolder == folder.Text, "history folder changes and copies from the settings dialog");
        await Press("恢复默认"); await Press("确认切换");
        Check(local.UsingDefaultHistory && local.Load().Single().Done && local.ReadSettings().HistoryFolder == "", "restore default from settings");
        Check(ShowsLanguage("简体中文") && ShowsLanguage("简体中文", "SettingsLanguage"), "both language pickers agree in Chinese");
        Language("SettingsLanguage").SelectedItem = "English"; await Layout();
        Check(ShowsLanguage("English") && ShowsLanguage("English", "SettingsLanguage") && Text("Time limit per call"), "both language pickers agree in English");
        Language().SelectedItem = "简体中文"; await Layout();
        Check(ShowsLanguage("简体中文", "SettingsLanguage") && Text("单次调用时限"), "sidebar synchronizes the settings language");
        await Press("协作台"); Language().SelectedItem = "English"; await Shot("english");
        Check(Text("New task") && Text("Start session"), "runtime language switch");
        Zh = true;
        shell = new Workbench(local, local.ReadSettings());
        await Layout();
        Check(ShowsLanguage("English") && Text("New task") && !Zh, "saved language restored when the workspace reopens");
        var englishStore = new Store(Path.Combine(sandbox, "en"));
        shell = new Workbench(englishStore, config);
        await Layout(); await Press("Connections"); await Press("Add agent"); await Shot("providers-en");
        Check(Entries() == Providers.All.Count && Text("Google Gemini") && Text("OpenAI Responses"), "English picker includes direct and local connections");
        await Press("Cancel"); await Press("Workspace");
        await Press("Offline demo"); await Shot("offline-en"); await Shot("narrow", 890, 575);
        Check(ShowsLanguage("English"), "English language caption fits a compact window");
        await Press("Run offline");
        for (int i = 0; i < 120 && !Text("3 / 3"); i++) await Task.Delay(15);
        await Shot("results-en", 1320, 900);
        Check(englishStore.Load().Single().Done && Text("Regression tests"), "second language demo and persisted history");
        Check(Text("19 duplicate records") && Text("ID 21–40") && Text("4/4 checks") &&
            Text("ID 41–45"), "English sample matches its documented output");
        var setup = new Settings { Agents = [A("developer") with { Name = "Developer" }, A("reviewer") with { Name = "Reviewer" }, A("tester") with { Name = "Test engineer" }, .. config.Agents.Where(a => a.Local)] };
        var fixture = new Fixture();
        shell = new Workbench(new Store(Path.Combine(sandbox, "synthetic")), setup, fixture);
        await Layout();
        var brief = Walk<TextBox>(shell).First(b => b.AcceptsReturn);
        brief.Text = "Fix a C# paging bug. With tasks.Skip(page - 1).Take(pageSize), page 2 repeats 19 of the first 20 records. Propose a patch and regression tests.";
        await Press("Peer review"); await Press("Role ideas"); await Shot("roles-en");
        await Press("Bug fix");
        await Shot("ready-en");
        await Press("Start session"); await Shot("confirmation");
        Check(fixture.Calls.Count == 0 && Text("Confirm session"), "no requests before explicit user confirmation");
        await Press("Cancel"); Check(fixture.Calls.Count == 0, "cancel confirmation sends nothing");
        await Press("Start session"); await Press("Send");
        for (int i = 0; i < 150 && !Text("6 / 6"); i++) await Task.Delay(20);
        await Shot("peer-en");
        Check(fixture.Calls.Count == 6 && !Text("reply-alpha") && Text("reply-developer"), "peer round through native controls with fixture adapters");
        var check = Walk<CheckBox>(shell).First(b => b.Content?.ToString() == "Use next");
        check.IsChecked = true; check.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await Layout();
        await Press("Next round");
        Check(Text("reply-developer") && !Text("reply-tester") && fixture.Calls.Count == 6, "carry only selected outputs into an unsent draft");
        setup.Chinese = true;
        setup.Agents[0].Name = "后端开发"; setup.Agents[1].Name = "代码审查"; setup.Agents[2].Name = "测试工程师";
        shell = new Workbench(new Store(Path.Combine(sandbox, "zh")), setup, fixture);
        await Layout();
        Walk<TextBox>(shell).First(b => b.AcceptsReturn).Text = "修复 C# 分页查询。当前使用 tasks.Skip(page - 1).Take(pageSize)，每页 20 条时，第 2 页有 19 条重复。请给出最小补丁和回归测试。";
        await Press("交叉复核"); await Press("分工示例"); await Press("缺陷修复");
        await Shot("ready-zh"); await Shot("ready-zh-small", 920, 640);
        await Press("保存团队");
        Walk<TextBox>(shell).First(b => b.IsEnabled).Text = "缺陷修复组";
        await Press("保存"); await Press("团队预设");
        Check(Text("缺陷修复组") && Text("导出模板"), "native team creation and template action");
        await Press("载入团队"); await Press("顺序接力");
        var up = Buttons().First(b => AutomationProperties.GetName(b) == "上移");
        up.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await Layout();
        var roles = Walk<TextBox>(shell).Select(field => AutomationProperties.GetName(field))
            .Where(name => name.EndsWith("分工")).ToArray();
        Check(roles.Length==3 && roles[0].StartsWith("代码审查") && roles[1].StartsWith("后端开发"), "native relay reorder controls");
        var imported = new Store(Path.Combine(sandbox, "imported"));
        imported.Write(new Session
        {
            Text = "Inherited task", Folder = imported.Workspace, Flow = Flow.Parallel, Limit = 1, Offline = true,
            Parts = [new Part { AgentId = "developer", Name = "Developer", Role = "", Phase = Phase.Work, Status = Step.Failed }]
        });
        var blocked = new Fixture();
        shell = new Workbench(imported, setup, blocked);
        await Layout();
        await Press("Inherited task"); await Press("只重试此项");
        Check(Text("原连接不可用") && blocked.Calls.Count == 0, "a history file cannot label an external profile as an offline retry");
    }
}
