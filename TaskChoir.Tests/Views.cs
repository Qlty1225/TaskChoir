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
        async Task Press(string name)
        {
            var button = Buttons().FirstOrDefault(b => AutomationProperties.GetName(b) == name || Walk<TextBlock>(b).Any(t => t.Text == name));
            if (button == null) throw new Exception("Missing button: " + name + " / " + string.Join(", ", Buttons().Select(b => AutomationProperties.GetName(b))));
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await Layout();
        }
        await Shot("welcome");
        Check(Text("创建协作任务") && Text("参与成员") && Text("接入首个 Agent"), "native WPF dashboard renders");
        await Press("本地示例"); await Shot("offline");
        Check(Text("本地工具") && Text("运行本地示例"), "offline demo is labeled");
        await Press("运行本地示例");
        for (int i = 0; i < 100 && !Text("3 / 3"); i++) await Task.Delay(15);
        await Shot("results");
        Check(local.Load().Single().Done && Text("可能的行动项") && Text("风险提示") && Text("数字片段"), "full offline flow renders three real results");
        await Press("任务记录"); await Shot("history");
        await Press("成员与连接"); await Shot("connections");
        await Press("添加成员"); await Shot("editor");
        await Press("取消");
        await Press("团队预设"); await Shot("teams");
        await Press("偏好设置"); await Shot("settings");
        await Press("协作台"); await Press("English"); await Shot("english");
        Check(Text("New task") && Text("Connect an agent"), "runtime language switch");
        var englishStore = new Store(Path.Combine(sandbox, "en"));
        shell = new Workbench(englishStore, config);
        await Layout(); await Press("Offline demo"); await Shot("offline-en"); await Shot("narrow", 890, 575);
        await Press("Run offline");
        for (int i = 0; i < 120 && !Text("3 / 3"); i++) await Task.Delay(15);
        await Shot("results-en", 1320, 900);
        Check(englishStore.Load().Single().Done && Text("numeric fragments"), "second language demo and persisted history");
        var setup = new Settings { Agents = [A("analyst") with { Name = "Analyst" }, A("critic") with { Name = "Critic" }, A("editor") with { Name = "Editor" }, .. config.Agents.Where(a => a.Local)] };
        var fixture = new Fixture();
        shell = new Workbench(new Store(Path.Combine(sandbox, "synthetic")), setup, fixture);
        await Layout();
        var brief = Walk<TextBox>(shell).First(b => b.AcceptsReturn);
        brief.Text = "We have two weeks to launch a private notes app. Should we start with a small Windows beta or release on all platforms at once? Compare the risks and recommend a path.";
        await Press("Peer review"); await Press("Role ideas"); await Shot("roles-en");
        await Press("Decision brief");
        await Shot("ready-en");
        await Press("Start session"); await Shot("confirmation");
        Check(fixture.Calls.Count == 0 && Text("Confirm session"), "no requests before explicit user confirmation");
        await Press("Cancel"); Check(fixture.Calls.Count == 0, "cancel confirmation sends nothing");
        await Press("Start session"); await Press("Send");
        for (int i = 0; i < 150 && !Text("6 / 6"); i++) await Task.Delay(20);
        await Shot("peer-en");
        Check(fixture.Calls.Count == 6 && !Text("reply-alpha") && Text("reply-analyst"), "peer round through native controls with fixture adapters");
        var check = Walk<CheckBox>(shell).First(b => b.Content?.ToString() == "Use next");
        check.IsChecked = true; check.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await Layout();
        await Press("Next round");
        Check(Text("reply-analyst") && !Text("reply-editor") && fixture.Calls.Count == 6, "carry only selected outputs into an unsent draft");
        Zh = true;
        setup.Agents[0].Name = "方案策划"; setup.Agents[1].Name = "独立评审"; setup.Agents[2].Name = "技术编辑";
        shell = new Workbench(new Store(Path.Combine(sandbox, "zh")), setup, fixture);
        await Layout();
        Walk<TextBox>(shell).First(b => b.AcceptsReturn).Text = "我们还有两周时间准备笔记工具的首次发布。应该先在 Windows 做小规模测试，还是一次推出所有平台？请比较两种方案的风险，给出建议和依据。";
        await Press("交叉复核"); await Press("分工示例"); await Press("方案对比");
        await Shot("ready-zh"); await Shot("ready-zh-small", 920, 640);
        await Press("保存团队");
        Walk<TextBox>(shell).First(b => b.IsEnabled).Text = "产品决策组";
        await Press("保存"); await Press("团队预设");
        Check(Text("产品决策组") && Text("导出模板"), "native team creation and template action");
        await Press("载入团队"); await Press("顺序接力");
        var up = Buttons().First(b => AutomationProperties.GetName(b) == "上移");
        up.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await Layout();
        var roles = Walk<TextBox>(shell).Select(field => AutomationProperties.GetName(field))
            .Where(name => name.EndsWith("分工")).ToArray();
        Check(roles.Length==3 && roles[0].StartsWith("独立评审") && roles[1].StartsWith("方案策划"), "native relay reorder controls");
    }
}
