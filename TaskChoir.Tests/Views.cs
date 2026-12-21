using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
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
    private sealed class DesktopView(Func<Workbench> current)
    {
        // Documentation screenshots must never disclose the build machine's
        // temporary root. Only shorten test labels during detached rendering.
        private sealed class ExampleLabels : IDisposable
        {
            private readonly List<(TextBlock Label, string Original)> labels = [];
            private readonly List<(TextBox Label, string Original)> readers = [];
            internal ExampleLabels(Workbench page, string file, string output)
            {
                static string Shorten(string text) => text
                    .Replace(sandbox, "…", StringComparison.OrdinalIgnoreCase)
                    .Replace(AppContext.BaseDirectory, "…" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
                foreach (var label in Walk<TextBlock>(page).ToArray())
                {
                    string original = label.Text;
                    string replacement = Shorten(original);
                    if (replacement == original) continue;
                    labels.Add((label, original));
                    label.SetCurrentValue(TextBlock.TextProperty, replacement);
                }
                foreach (var reader in Walk<TextBox>(page).Where(t => t.IsReadOnly).ToArray())
                {
                    string original = reader.Text;
                    string replacement = Shorten(original);
                    if (replacement == original) continue;
                    readers.Add((reader, original));
                    reader.SetCurrentValue(TextBox.TextProperty, replacement);
                }
                if (labels.Count + readers.Count > 0) page.UpdateLayout();
                // Editable forms must retain their exact inputs. Flag the shot
                // for exclusion instead of changing its data or printing paths.
                var text = Walk<TextBlock>(page).Select(t => t.Text).Concat(Walk<TextBox>(page).Select(t => t.Text));
                if (text.Any(value => System.Text.RegularExpressions.Regex.IsMatch(value, @"(?<![A-Za-z])[A-Za-z]:[/\\]")))
                    File.AppendAllText(Path.Combine(output, "exclude-paths.txt"), file + Environment.NewLine);
            }
            public void Dispose()
            {
                foreach (var (label, original) in labels) label.SetCurrentValue(TextBlock.TextProperty, original);
                foreach (var (reader, original) in readers) reader.SetCurrentValue(TextBox.TextProperty, original);
            }
        }
        private Workbench shell => current();
        private readonly string? output = Environment.GetEnvironmentVariable("TASKCHOIR_SNAPSHOTS");
        internal async Task Layout(int w = 1280, int h = 810)
        {
            shell.Width = w; shell.Height = h;
            for (int i = 0; i < 3; i++)
            {
                shell.Measure(new Size(w, h)); shell.Arrange(new Rect(0, 0, w, h)); shell.UpdateLayout();
                await Dispatcher.Yield(DispatcherPriority.Background);
            }
        }
        internal async Task Shot(string file, int w = 1280, int h = 810)
        {
            await Layout(w, h);
            if (string.IsNullOrEmpty(output)) return;
            Directory.CreateDirectory(output);
            using var labels = new ExampleLabels(shell, file, output);
            var bmp = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            // A detached Workbench has no HWND. Reproduce its restored WindowChrome
            // clipping in the preview. TestWindowFrame separately checks the real HWND.
            var frame = new DrawingVisual();
            using (var context = frame.RenderOpen())
                context.DrawRoundedRectangle(new VisualBrush(shell) { AutoLayoutContent = false,
                    ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new Rect(0, 0, w, h) }, null,
                    new Rect(0, 0, w, h), App.FrameRadius, App.FrameRadius);
            bmp.Render(frame);
            byte Alpha(int x, int y)
            {
                var pixel = new byte[4];
                bmp.CopyPixels(new Int32Rect(x, y, 1, 1), pixel, 4, 0);
                return pixel[3];
            }
            if (Alpha(0, 0) != 0 || Alpha(w - 1, 0) != 0 || Alpha(w - 1, h - 1) != 0 ||
                Alpha(0, h - 1) != 0 || Alpha(w / 2, h / 2) != 255)
                throw new InvalidDataException("Unexpected preview frame: " + file);
            var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bmp));
            using var stream = File.Create(Path.Combine(output, file + ".png")); encoder.Save(stream);
        }
        internal IEnumerable<Button> Buttons() => Walk<Button>(shell).Where(b => b.IsEnabled && b.Visibility == Visibility.Visible);
        internal bool Text(string s) => Walk<TextBlock>(shell).Any(b => b.Text.Contains(s)) || Walk<TextBox>(shell).Any(b => b.Text.Contains(s));
        internal async Task Press(string name)
        {
            var button = Buttons().FirstOrDefault(b => AutomationProperties.GetName(b) == name || Walk<TextBlock>(b).Any(t => t.Text == name));
            if (button == null) throw new Exception("Missing button: " + name + " / " + string.Join(", ", Buttons().Select(b => AutomationProperties.GetName(b))));
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await Layout();
        }
        internal async Task Until(Func<bool> condition)
        {
            for (int i = 0; i < 140 && !condition(); i++) await Task.Delay(20);
            await Layout();
        }
    }

    private static async Task TestViews()
    {
        var local = new Store(Path.Combine(sandbox, "views"));
        var config = new Settings { Chinese = true };
        foreach (var a in config.Agents.Where(a => !a.Local)) a.Location = "";
        Zh = true;
        Workbench shell = new(local, config);
        var ui = new DesktopView(() => shell);
        Task Layout(int w = 1280, int h = 810) => ui.Layout(w, h);
        Task Shot(string file, int w = 1280, int h = 810) => ui.Shot(file, w, h);
        IEnumerable<Button> Buttons() => ui.Buttons();
        bool Text(string s) => ui.Text(s);
        Task Press(string name) => ui.Press(name);
        Task Until(Func<bool> condition) => ui.Until(condition);
        ComboBox Language(string id = "SidebarLanguage") =>
            Walk<ComboBox>(shell).Single(p => AutomationProperties.GetAutomationId(p) == id);
        bool ShowsLanguage(string name, string id = "SidebarLanguage")
        {
            var picker = Language(id);
            var caption = Walk<TextBlock>(picker).Single(t => t.Name == "currentLanguage");
            return picker.SelectedItem as string == name && caption.Text == name && caption.ActualWidth >= caption.DesiredSize.Width;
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
        await Press("更改记录目录");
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
        await Press("Manual roles"); await Press("Peer review"); await Press("Role ideas"); await Shot("roles-en");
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
        await Press("手动分工"); await Press("交叉复核"); await Press("分工示例"); await Press("缺陷修复");
        await Shot("ready-zh"); await Shot("ready-zh-small", 920, 640);
        var goButton = Buttons().Single(b => b.Name == "StartSession");
        var bottom = goButton.TranslatePoint(new Point(0, goButton.ActualHeight), shell).Y;
        Check(bottom > 550 && bottom <= shell.ActualHeight, "main action stays visible at compact window heights");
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

        async Task Tick(string name)
        {
            var box = Walk<CheckBox>(shell).Single(x => x.Name == name && x.IsEnabled);
            box.IsChecked = box.IsChecked != true;
            box.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Layout();
        }
        var privateStore = new Store(Path.Combine(sandbox, "private-ui"));
        var privateRunner = new Fixture();
        shell = new Workbench(privateStore, setup, privateRunner);
        await Layout();
        const string task = "修复分页重复错误并补回归测试";
        Walk<TextBox>(shell).First(b => b.AcceptsReturn).Text = task;
        await Press("手动分工"); await Press("交叉复核");
        await Press("建议分工"); await Shot("suggest-zh");
        Check(Text("分工建议") && Text("最小代码补丁") && privateRunner.Calls.IsEmpty, "local suggestions preview makes no calls");
        await Press("取消");
        Check(Walk<TextBox>(shell).Where(b => AutomationProperties.GetName(b).EndsWith("分工")).All(b => b.Text.Length == 0), "cancel keeps original assignments");
        var custom = Walk<TextBox>(shell).First(b => AutomationProperties.GetName(b) == "代码审查 分工");
        custom.Text = "请核实兼容性";
        await Press("建议分工"); await Press("应用分工");
        Check(Text("请核实兼容性") && Text("最小代码补丁") && Text("编写边界用例"), "applying roles keeps custom text and fills the other seats");
        ComboBox StorageChoice(string name = "SessionStorage") => Walk<ComboBox>(shell).Single(c => c.Name == name);
        StorageChoice().SelectedIndex = (int)HistoryMode.Temporary; await Tick("ConfirmHandoffs");
        await Shot("controlled-zh");
        await Press("开始协作");
        Check(Text("临时会话不写入") && Text("每一轮转交前") && Text("请核实兼容性") && privateRunner.Calls.IsEmpty, "review scope shows data retention, assigned duties and checkpoints");
        await Press("确认发送");
        await Until(() => Text("检查并转交"));
        await Shot("paused-zh");
        Check(Text("待转交") && privateRunner.Calls.Count == 3 && !Directory.EnumerateFiles(privateStore.History).Any(), "temporary peer round pauses with an empty history folder");
        await Press("仅转交此项"); await Shot("review-handoff-zh");
        Check(Text("检查转交内容") && Walk<Expander>(shell).Count(x => x.IsEnabled && x.Header is TextBlock h &&
            h.Text.StartsWith("转交内容")) == 3, "handoff shows all proposed prior answers");
        await Press("取消");
        Check(privateRunner.Calls.Count == 3 && Text("检查并转交"), "cancelling a handoff leaves it paused");
        await Press("仅转交此项"); await Press("确认转交");
        await Until(() => Text("4 / 6"));
        Check(privateRunner.Calls.Count == 4 && Text("2 项转交"), "one approved reviewer leaves two approvals pending");
        await Press("检查并转交"); await Press("确认转交");
        await Until(() => Text("6 / 6"));
        Check(privateRunner.Calls.Count == 6 && !privateStore.Load().Any(), "remaining reviewers finish without saving a temporary run");
        var useOne = Walk<CheckBox>(shell).First(b => b.Content?.ToString() == "带入下一轮");
        useOne.IsChecked = true;
        useOne.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Press("导出");
        var export = Walk<TextBox>(shell).Single(t => t.Name == "ExportText");
        Check(export.Text.Contains("reply-developer") && !export.Text.Contains("reply-tester") && !export.Text.Contains(task),
            "export preview defaults to the selected answers");
        var scope = Walk<ComboBox>(shell).Single(t => t.Name == "ExportScope");
        scope.SelectedIndex = 1;
        await Layout();
        Check(export.Text.Contains(task) && export.Text.Contains("reply-tester"), "export scope can include the whole report");
        export.Text = "local preview edits";
        await Press("取消");
        Check(Text(task) && !Text("local preview edits") && !privateStore.Load().Any(), "editing a cancelled preview leaves temporary answers intact");
        await Press("任务记录");
        Check(!Text(task) && Text("临时会话 · ") && Text("全部协作") && Text("共 0 条记录") &&
            !Directory.EnumerateFileSystemEntries(privateStore.History).Any(), "history and sidebar hide temporary brief");
        var tempLink = Buttons().Single(b => Walk<TextBlock>(b).Any(t => t.Text.StartsWith("临时会话 · ")));
        tempLink.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await Layout();
        await Press("重新编辑");
        Check(StorageChoice().SelectedIndex == (int)HistoryMode.Temporary &&
            Walk<CheckBox>(shell).Single(b => b.Name == "ConfirmHandoffs").IsChecked == true, "edit again carries privacy choices forward");
        var body = Walk<TextBox>(shell).First(b => b.AcceptsReturn);
        body.Text = "API_KEY=" + Guid.NewGuid().ToString("N");
        await Press("开始协作");
        bool CanSend() => Buttons().Any(b => AutomationProperties.GetName(b) == "确认发送");
        Check(Text("疑似密钥") && !CanSend() && privateRunner.Calls.Count == 6, "sensitive text requires a second explicit check");
        await Tick("SensitiveAcknowledged");
        Check(CanSend() && privateRunner.Calls.Count == 6, "checking acknowledgement alone never sends");
        await Press("取消");
        body.Text = task;
        await Press("本地示例"); await Press("运行本地示例");
        await Until(() => Text("3 / 3"));
        Check(Text("临时会话") && !Directory.EnumerateFiles(privateStore.History).Any(), "offline temporary runs honor the no-history setting");
        await Press("清除会话"); await Press("清除会话");
        Check(Text("创建协作任务") && !Text("回归测试 ·"), "clear temporary run returns to workspace");
        var encryptedStore = new Store(Path.Combine(sandbox, "encrypted-ui"));
        shell = new Workbench(encryptedStore, setup, new Fixture());
        await Layout();
        await Press("偏好设置");
        StorageChoice("DefaultStorage").SelectedIndex = (int)HistoryMode.Encrypted;
        await Press("新建任务");
        await Press("手动分工");
        Check(StorageChoice().SelectedIndex == (int)HistoryMode.Encrypted &&
            encryptedStore.ReadSettings().DefaultHistoryMode == HistoryMode.Encrypted, "default protection reaches a new task and survives restart");
        Walk<TextBox>(shell).First(b => b.AcceptsReturn).Text = task;
        await Press("开始协作");
        Check(Text("当前 Windows 账户加密"), "live confirmation explains Windows protection");
        await Press("确认发送");
        await Until(() => Text("3 / 3"));
        Check(Text("本机记录已加密") && encryptedStore.Load().Single().Storage == HistoryMode.Encrypted, "UI stores a protected session");
        await Press("任务记录");
        var find = Walk<TextBox>(shell).Single(t => AutomationProperties.GetName(t) == "搜索记录");
        find.Text = "reply-tester"; await Until(() => Text("加密保存") && !Text("正在筛选记录"));
        Check(!Text("暂无匹配") && Text("加密保存"), "history search finds decrypted answer text");
        find.Text = "nothing-in-this-run"; await Until(() => Text("暂无匹配"));
        Check(Text("暂无匹配"), "answer search filters nonmatching sessions");

        var log = new Store(Path.Combine(sandbox, "call-log-ui"));
        var backend = A("example") with { Name = "后端开发（模拟接口）", Model = "demo-code" };
        var review = A("audit") with { Name = "代码审查（模拟接口）", Model = "demo-check" };
        var checkAgent = new Agent { Name = "测试客户端（模拟）", Kind = Adapter.Codex,
            Location = Path.Combine(AppContext.BaseDirectory, "TaskChoir.Tests.exe") };
        var examples = new Settings { Chinese = true, Agents = [backend, review, checkAgent] };
        using var fakeApi = new HttpClient(new MockHttp(async message =>
        {
            using var json = JsonDocument.Parse(await message.Content!.ReadAsStringAsync());
            string content = json.RootElement.GetProperty("messages")[0].Text("content");
            bool audit = json.RootElement.Text("model") == "demo-check";
            bool probe = content.StartsWith("这是连接验证");
            string answer = probe ? content[^15..] : audit ? "模拟复核结果\n检查第 1 页、末页与整页边界。" : "模拟开发结果\n按 (page - 1) * pageSize 计算偏移量。";
            var resp = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(new
                {
                    id = probe ? "demo-response-017" : audit ? "demo-response-002" : "demo-response-001",
                    model = audit ? null : "demo-code-2026-11", model_version = audit ? null : "2026-11-01",
                    usage = new { prompt_tokens = 32, completion_tokens = 12 },
                    choices = new[] { new { finish_reason = "stop", message = new { content = answer } } }
                }))
            };
            resp.Headers.Add("x-request-id", probe ? "demo-request-017" : audit ? "demo-request-002" : "demo-request-001");
            return resp;
        }));
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var transport = new Fixture(async (req, token) =>
        {
            if (req.Agent.Kind != Adapter.Compatible) throw new Exception("UI tests must not launch installed tools.");
            if (req.Prompt.StartsWith("这是连接验证")) await gate.Task.WaitAsync(token);
            return await ApiAdapter.Run(req, token, fakeApi);
        });
        shell = new Workbench(log, examples, transport);
        await Layout();
        const string draftText = "【模拟记录】修复 C# 分页查询并检查边界条件";
        Walk<TextBox>(shell).First(b => b.AcceptsReturn).Text = draftText;
        await Press("调用记录");
        Check(Text("还没有调用记录") && transport.Calls.IsEmpty, "history page is empty before any test or external run");
        await Press("前往成员与连接"); await Press("验证调用");
        Check(Text("仅发送一条随机验证指令") && Text("TC-") && !Text(draftText) && transport.Calls.IsEmpty,
            "test preview shows the exact challenge and excludes unsent draft");
        await Press("取消");
        Check(transport.Calls.IsEmpty && !log.Load().Any(), "cancelling a connection check creates neither a call nor a log");
        await Press("验证调用"); await Press("发送验证");
        await Until(() => transport.Calls.Count == 1);
        await Press("查看回执");
        Check(Text("正在记录本次调用") && !Buttons().Any(b => AutomationProperties.GetName(b) == "导出回执"),
            "open live call view waits for the final result before export");
        gate.SetResult();
        await Until(() => Text("demo-request-017"));
        Check(Text("校验码一致") && Text("demo-code-2026-11") && Text("2026-11-01") && Text("请求与回报") &&
            transport.Calls.Count == 1 && transport.Calls.Single().Prompt.EndsWith(log.Load().Single().Parts[0].Challenge),
            "live receipt updates with challenge, source and model mismatch after one explicit send");
        await Shot("receipt-zh"); await Shot("receipt-small-zh", 890, 575);
        await Press("本轮对话");
        Check(Text("请勿读取文件") && Text("收到的答复") && Text("核对 SHA-256"), "conversation view reconstructs a matching outbound prompt and received answer");
        await Press("时间与用量"); await Shot("call-times-zh");
        Check(Text("收到响应头") && Text("输出 tokens"), "timing view explains local milestones and usage");
        await Press("会话核对"); await Shot("compare-zh");
        Check(Text("与记录的摘要一致") && Text("不含厂商签名") && Text("请求 ID 和时间"),
            "session check explains both evidence and its limits");
        await Press("导出回执");
        var receiptText = Walk<TextBox>(shell).Single(t => t.Name == "ReceiptJson");
        Check(receiptText.IsReadOnly && receiptText.Text.Contains("demo-request-017") &&
            !receiptText.Text.Contains("TC-") && !receiptText.Text.Contains(draftText), "export preview contains metadata only");
        await Press("返回详情"); await Press("关闭"); await Shot("verification-zh");
        await Press("返回协作台");
        Check(Text(draftText) && transport.Calls.Count == 1, "a test does not clear the existing draft or send it to the agent");
        await Press("验证成员"); await Press("验证已勾选的 3 位成员");
        var codes = Walk<TextBox>(shell).Where(t => t.Text.StartsWith("这是连接验证")).Select(t => t.Text[^15..]).Distinct().ToList();
        Check(codes.Count == 3 && Text("发送 3 次验证") && Text("并发上限 3") && transport.Calls.Count == 1,
            "group preview exposes every challenge and total charges before confirmation");
        await Press("取消");
        StorageChoice().SelectedIndex = (int)HistoryMode.Temporary;
        await Press("验证成员"); await Press(backend.Name);
        Check(Text("临时会话不写入") && transport.Calls.Count == 1, "quick verification honors the current draft's privacy mode without sending");
        await Press("取消");
        StorageChoice().SelectedIndex = (int)HistoryMode.Plain;
        await Press("手动分工"); await Press("移出本次协作"); // first seat
        await Press("移出本次协作"); // second seat
        await Press("开始协作");
        Check(Walk<CheckBox>(shell).Single(b => b.Name == "KeepNativeHistory").IsChecked == true, "plain CLI confirmation exposes native session retention");
        await Tick("KeepNativeHistory"); await Press("取消");
        StorageChoice().SelectedIndex = (int)HistoryMode.Encrypted;
        await Press("开始协作");
        Check(Walk<CheckBox>(shell).Single(b => b.Name == "KeepNativeHistory") is { IsEnabled: false, IsChecked: false },
            "encrypted CLI confirmation cannot enable native copies");
        await Press("取消");
        StorageChoice().SelectedIndex = (int)HistoryMode.Plain;
        await Press("移出本次协作");
        await Press(backend.Name); await Press(review.Name);
        await Press("开始协作"); await Press("确认发送"); await Until(() => Text("2 / 2"));
        Check(Text("收到答复 2 次") && Text("接口返回") && Text("未回报模型") && transport.Calls.Count == 3,
            "per-agent output differentiates a reported ID and an unknown model");
        await Shot("live-results-zh");
        await Press("本次调用");
        Check(Text("当前任务") && !Text("第 2 次"), "session drill-down scopes receipts to the chosen task");
        await Press("全部调用"); await Shot("calls-zh"); await Shot("calls-small-zh", 890, 575);
        var search = Walk<TextBox>(shell).Single(t => t.Name == "CallFilter");
        search.Text = "demo-request-017"; await Layout();
        int VisibleReceipts() => Buttons().Count(b => AutomationProperties.GetName(b).StartsWith("调用详情 · "));
        Check(VisibleReceipts() == 1, "search by server request ID locates one receipt");
        search.Text = ""; await Layout();
        var filterCalls = Walk<ComboBox>(shell).Single(t => t.Name == "CallStatus");
        filterCalls.SelectedIndex = 3; await Layout();
        Check(VisibleReceipts() == 1 && Text("未回报模型"), "missing-model filter separates unknown ID from known IDs");
        filterCalls.SelectedIndex = 0; await Layout();
        await Press("调用详情 · " + review.Name);
        Check(Text("demo-check") && Text("未提供") && Text("没有可核对的模型标识"), "missing model fields never reuse request values");
        await Press("关闭"); await Press("成员与连接"); await Shot("connections-zh");
        Check(Text("最近一次") && Text("尚无调用记录"), "connection summaries distinguish configured and observed clients");
        await Press("调用记录");
        Language().SelectedIndex = 1; await Layout(); await Shot("calls-en", 1040, 720);
        await Press("Call details · " + backend.Name);
        await Shot("receipt-en", 1000, 720);
        Check(Text("Model version") && Text("API response") && Text("Request ID"), "receipt UI follows the selected language");
        await Press("Close");
        var batchLog = new Store(Path.Combine(sandbox, "group-check"));
        shell = new Workbench(batchLog, new Settings { Chinese = true, Agents = [backend, review] }, transport);
        await Layout(); Walk<TextBox>(shell).First(t => t.AcceptsReturn).Text = draftText;
        await Press("验证成员"); await Press("验证已勾选的 2 位成员"); await Shot("batch-confirm-zh");
        await Press("发送 2 次验证"); await Until(() => Text("匹配 2/2"));
        await Shot("batch-zh");
        var batch = batchLog.Load().Single();
        Check(batch.Parts.Count == 2 && batch.Matched == 2 && Text("校验码一致 2") &&
            batch.Parts.All(p => p.Answer == p.Challenge) && batch.Parts.All(p => !p.Answer.Contains(draftText)),
            "desktop group check verifies the two independent responses and reports the per-member result");
        await Press("再次验证");
        Check(batch.Parts.All(p => !Walk<TextBox>(shell).Any(t => t.Text.StartsWith("这是连接验证") && t.Text.Contains(p.Challenge))),
            "repeated group check rotates each code");
        await Press("取消"); await Press("返回协作台"); Check(Text(draftText), "group test preserves the shared draft");
        var nativeLog = new Store(Path.Combine(sandbox, "native-log"));
        var codexFixture = checkAgent with { Name = "Codex（模拟会话）" };
        var nativeTask = Conductor.Create("【模拟记录】检查分页逻辑", nativeLog.Workspace, Flow.Parallel, 1,
            [new(codexFixture.Id, "复现分页问题")], "", [codexFixture], true);
        var nativePart = nativeTask.Parts[0];
        string prompt = Conductor.BuildPrompt(nativeTask, nativePart);
        var stopped = CallTrace.Begin(codexFixture, 1, true, prompt);
        stopped.Complete(Step.Cancelled, "", "");
        var matching = CallTrace.Begin(codexFixture, 2, true, prompt);
        string thread = Guid.NewGuid().ToString();
        matching.Data = matching.Data with
        {
            Target = "demo-codex.exe", Submitted = DateTimeOffset.UtcNow, FirstTextAt = DateTimeOffset.UtcNow,
            SessionId = thread, SessionOpened = DateTimeOffset.UtcNow
        };
        nativePart.Answer = "模拟答复 · 第 2 页重复了 19 条。";
        nativePart.Status = Step.Done; nativePart.Attempt = 2;
        matching.Complete(Step.Done, nativePart.Answer, "");
        var codeHome = Path.Combine(sandbox, "native-ui");
        var recordDir = Directory.CreateDirectory(Path.Combine(codeHome, "sessions", matching.Data.Started.ToLocalTime()
            .ToString("yyyy/MM/dd", System.Globalization.CultureInfo.InvariantCulture)));
        var transcript = Path.Combine(recordDir.FullName, "rollout-ui-" + thread + ".jsonl");
        File.WriteAllLines(transcript, [
            JsonSerializer.Serialize(new { type = "session_meta", payload = new { session_id = thread, cli_version = "0.0.1-demo", model_provider = "fixture" } }),
            """{"type":"turn_context","payload":{"turn_id":"demo-turn-01","model":"demo-code"}}""",
            JsonSerializer.Serialize(new { type = "event_msg", payload = new { type = "user_message", message = prompt + "\r\n" } }),
            JsonSerializer.Serialize(new { type = "event_msg", payload = new { type = "task_complete", last_agent_message = nativePart.Answer } })
        ]);
        CodexRecord.Observe(matching, nativePart.Answer, codeHome);
        nativePart.Calls.AddRange([stopped, matching]); nativeLog.Write(nativeTask);
        var before = Environment.GetEnvironmentVariable("CODEX_HOME");
        try
        {
            Environment.SetEnvironmentVariable("CODEX_HOME", codeHome);
            shell = new Workbench(nativeLog, new Settings { Chinese = true, Agents = [codexFixture] }, new Fixture());
            await Layout();
            await Press("调用记录"); await Press("调用详情 · " + codexFixture.Name);
            Check(Text("会话模型") && Text("0.0.1-demo") && Text("turn_context.model") && Text("未提供"),
                "desktop separates CLI version and session model from missing backend version");
            await Press("会话核对"); await Press("重新核对文件"); await Until(() => Text("重新核对了同一线程"));
            Check(Text("指令 一致") && Text("答复 一致") && Text("定位原生会话文件"),
                "native file verification works after restart using only the recorded ID and digests");
            await Shot("native-zh");
            Walk<ComboBox>(shell).Single(t => t.Name == "CallAttempt").SelectedIndex = 0; await Layout();
            Check(Text("你停止了本次执行") && !Text("定位原生会话文件"), "attempt picker identifies the original stopped attempt");
            await Press("关闭");
            nativePart.Answer = "altered";
            nativeLog.Write(nativeTask);
            shell = new Workbench(nativeLog, new Settings { Chinese = true, Agents = [codexFixture] }, new Fixture());
            await Layout(); await Press("调用记录"); await Press("调用详情 · " + codexFixture.Name);
            Check(Text("当前答复与回执摘要不符"), "receipt warns immediately if stored answer was edited");
        }
        finally { Environment.SetEnvironmentVariable("CODEX_HOME", before); }
    }
}
