using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using Microsoft.Win32;
using static TaskChoir.Ui;
using static TaskChoir.Words;

namespace TaskChoir;

internal sealed partial class Workbench
{
    private static string Method(Adapter kind) => Providers.Get(kind) is { } provider
        ? provider.Title + " · " + provider.Format : kind.ToString();
    private UIElement Connections()
    {
        var note = T($"点击「添加成员」可搜索 {Providers.All.Count} 种接入方式。已配置表示信息已填写，实际权限在运行时确认。",
            $"Search {Providers.All.Count} connection options with Add agent. Configured means the fields are present. Access is checked when you run it.");
        var box = Col(Spread(Txt(T("我的成员", "My agents"), 23, Ink, true), Btn(T("添加成员", "Add agent"), () => EditAgent(null), "\uE710", "main")),
            Space(7), Txt(note, 13, Muted, false, true), Space(20));
        foreach (var a in prefs.Agents.Where(a => !a.Local))
        {
            bool on = a.Ready;
            var left = Spread(Row(Avatar(a, 45), X(14)), Col(Txt(a.Label, 15, Ink, true), Space(3), Txt(Method(a.Kind) + (a.Model.Length > 0 ? "  ·  " + a.Model : ""), 12.5, Muted)), true);
            var actions = Row(Pill(on ? T("已配置", "Configured") : T("待接入", "Set up"), on ? "#E4F8F0" : Light, on ? Mint : Muted),
                X(13), Btn(on ? T("编辑", "Edit") : T("接入", "Connect"), () => EditAgent(a), style: on ? "plain" : "soft", small: true));
            var row = Col(Spread(left, actions));
            if (a.Role.Length > 0) { row.Children.Add(Space(10)); row.Children.Add(Txt(a.Role, 13, Muted, false, true)); }
            box.Children.Add(Box(row, White, 12, 17)); box.Children.Add(Space(10));
        }
        box.Children.Add(Space(10));
        box.Children.Add(Txt(T("API 成员只接收文本。CLI / ACP 使用本机独立安装的工具，可能读取所选项目。所有连接都只在确认运行后调用。",
            "API members receive text only. Installed CLI / ACP tools may read your project. No calls until you confirm a run."), 13, Muted, false, true));
        return box;
    }

    private void EditAgent(Agent? original, Adapter? chosen = null)
    {
        if (active != null) { Notify(T("请在本次协作结束后编辑连接。", "Edit connections after this run finishes.")); return; }
        if (original == null && chosen == null) { ChooseProvider(); return; }
        var kind = original?.Kind ?? chosen!.Value;
        var provider = Providers.Get(kind);
        if (provider == null) { Notify(T("无法识别这项连接。", "Unknown connection.")); return; }
        var a = original is null ? new Agent { Kind = kind } : original with { };
        if (original == null)
        {
            string basis = kind switch
            {
                Adapter.Codex => "Codex", Adapter.Gemini => "Gemini", Adapter.Anthropic => "Claude",
                Adapter.OpenAi or Adapter.OpenAiResponses => "OpenAI", Adapter.DeepSeek => "DeepSeek",
                _ => provider.Title
            };
            a.Name = basis;
            for (int number = 2; prefs.Agents.Any(x => x.Label.Equals(a.Name, StringComparison.OrdinalIgnoreCase)); number++)
                a.Name = basis + " " + number;
            if (!a.IsApi && provider.Address != "" && kind != Adapter.DeepSeekHarness)
            {
                a.Location = Agent.Locate(provider.Address + ".exe");
                if (provider.HasLauncher && a.Location.Length == 0) a.Location = Agent.Locate(provider.Address + ".cmd");
            }
            if (provider.CustomUrl) a.Location = provider.Address;
        }
        var label = Row(Avatar(a, 34), X(11), Txt(provider.Title, 15, Ink, true), X(10), Pill(provider.Format));
        UIElement type = original == null ? Spread(label, Btn(T("重新选择", "Change"), ChooseProvider, style: "link", small: true)) : label;
        var name = Input(a.Name, T("成员名称", "Display name"), 40);
        var model = Input(a.Model, T("模型 ID", "Model ID"), 160);
        var location = Input(a.Location, T("程序路径或接口", "Executable or endpoint"), 1800);
        var args = Input(a.Arguments, T("启动参数", "Startup arguments"), 1600, true);
        var role = Input(a.Role, T("默认分工", "Default assignment"), 2000, true);
        var fields = Col(type, Space(14), Labeled(T("成员名称", "Display name"), name), Space(14));
        var pw = new PasswordBox { Padding = new Thickness(9, 8, 9, 8), BorderBrush = Paint(BorderColor), MaxLength = 4000, FontSize = 14 };
        AutomationProperties.SetName(pw, "API key");
        var clearKey = new CheckBox { Content = T("移除已保存的密钥", "Clear saved key"), Foreground = Paint(Muted) };
        if (a.IsApi)
        {
            if (provider.CustomUrl)
            {
                string caption = provider.Group == ProviderGroup.Local ? T("本机完整接口地址", "Full loopback URL") :
                    T("完整接口地址 · HTTPS 或本机", "Full URL · HTTPS or loopback");
                fields.Children.Add(Labeled(caption, Hint(location, T("填写完整请求地址，包括接口路径", "Include the full request path"))));
            }
            else if (provider.HasResource)
            {
                var resource = kind switch
                {
                    Adapter.Bedrock => T("AWS 区域", "AWS region"),
                    Adapter.Azure => T("Azure 资源名称", "Azure resource name"),
                    _ => T("百炼业务空间 ID · 可选", "Workspace ID · optional")
                };
                var example = kind switch
                {
                    Adapter.Bedrock => "us-east-1", Adapter.Azure => "my-resource",
                    _ => T("留空使用公共域名", "Leave blank for the shared host")
                };
                fields.Children.Add(Labeled(resource, Hint(location, example)));
                var endpoint = Txt("", 12, Muted, false, true);
                void Preview()
                {
                    string resolved = provider.Resolve(location.Text.Trim());
                    endpoint.Text = resolved == "" ? provider.Address : resolved;
                }
                location.TextChanged += (_, _) => Preview();
                Preview(); fields.Children.Add(Space(6)); fields.Children.Add(endpoint);
            }
            else fields.Children.Add(Txt(a.Host, 12, Muted, false, true));
            fields.Children.Add(Space(12));
            fields.Children.Add(Labeled(T("模型 ID", "Model ID"), Hint(model, provider.ModelHint)));
            fields.Children.Add(Space(12));
            fields.Children.Add(Labeled("API key" + (a.SealedKey.Length > 0 ? T(" · 留空保留现有密钥", " · Blank keeps the saved key") : ""), pw));
            fields.Children.Add(Space(6));
            if (a.SealedKey.Length > 0) fields.Children.Add(clearKey);
            string env = a.Setting.Length > 0 ? T($" 也可以设置 {a.Setting}。", $" Or set {a.Setting}.") : T(" 无需鉴权的接口可留空。", " Leave blank for endpoints without authentication.");
            fields.Children.Add(Txt(T("密钥由当前 Windows 用户加密保存。", "Keys are encrypted for this Windows user.") + env, 12, Muted, false, true));
        }
        else
        {
            void Browse()
            {
                var dialog = new OpenFileDialog { Filter = provider.HasLauncher ? provider.Title + "|" + provider.Address + ".cmd;*.exe" : "Executable|*.exe" };
                if (dialog.ShowDialog(Window.GetWindow(this)) == true) location.Text = dialog.FileName;
            }
            var path = Spread(location, Buttons(Btn(T("浏览", "Browse"), () => Safe(Browse), "\uE8B7", small: true)));
            fields.Children.Add(Labeled(T("本机程序", "Local executable"), path));
            string explain = kind switch
            {
                Adapter.Codex => T("选择 codex.exe。使用临时只读会话。", "Select codex.exe. Sessions are ephemeral and read-only."),
                Adapter.DeepSeekHarness => T("选择 dsh.cmd 或 dsh.exe，使用固定参数 --profile acp。先在客户端配置模型。", "Choose dsh.cmd or dsh.exe. Runs --profile acp. Configure the model in its client first."),
                Adapter.Claude => T("选择 claude.exe。以无工具模式运行。", "Select claude.exe. Tools are disabled."),
                _ when provider.HasLauncher => T($"请选择 {provider.Address}.exe 或 {provider.Address}.cmd。固定参数为 {provider.Option}。请先在客户端登录。",
                    $"Select {provider.Address}.exe or {provider.Address}.cmd. Starts with {provider.Option}. Sign in through the client first."),
                _ => T("仅限支持 ACP v1 标准输入输出的可信本机程序。", "Trusted local ACP v1 stdio executable only.")
            };
            fields.Children.Add(Space(6)); fields.Children.Add(Txt(explain, 12, Muted, false, true));
            if (kind == Adapter.DeepSeekHarness)
            {
                fields.Children.Add(Space(7));
                fields.Children.Add(Btn(T("查找已安装的 Harness", "Find installed Harness"), () => Safe(() =>
                {
                    var path = FindHarness();
                    if (path.Length != 0) location.Text = path; else Notify(T("未在常用位置找到，请手动浏览。", "No match in standard locations. Browse manually."));
                }), "\uE721", "soft", true));
            }
            if (kind == Adapter.Acp)
            {
                fields.Children.Add(Space(12)); fields.Children.Add(Labeled(T("固定参数 · 每行一个，不要填写密钥", "Fixed arguments · one per line, no secrets"), args));
            }
            fields.Children.Add(Space(12)); fields.Children.Add(Labeled(T("指定模型 · 可选", "Model override · optional"), Hint(model, T("默认使用客户端设置", "Use client settings"))));
        }
        fields.Children.Add(Space(12)); fields.Children.Add(Labeled(T("默认分工 · 可选", "Default assignment · optional"), Hint(role, T("例如，独立检查补丁并编写回归测试", "Review the patch and write regression tests."), 11, 9)));
        void Save()
        {
            a.Name = name.Text.Trim(); a.Location = location.Text.Trim().Trim('"'); a.Model = model.Text.Trim(); a.Role = role.Text.Trim();
            if (a.Name.Length == 0 || prefs.Agents.Any(x => x.Id != a.Id && x.Label.Equals(a.Name, StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException(T("请输入未被占用的成员名称。", "Choose a unique name."));
            if (a.IsApi)
            {
                if (!provider.Allows(a.Host) || a.Model.Length == 0)
                    throw new ArgumentException(T("请核对完整接口地址与模型 ID。", "Check the full endpoint URL and model ID."));
                if (!string.IsNullOrWhiteSpace(pw.Password)) a.SealedKey = Store.Seal(pw.Password.Trim());
                else if (clearKey.IsChecked == true || (original != null && original.Host != a.Host)) a.SealedKey = "";
            }
            else
            {
                if (!ProcessAdapter.Allowed(a) || !File.Exists(a.Location)) throw new ArgumentException(T("请选择受支持的本地程序。", "Select a supported local executable."));
                a.Arguments = kind == Adapter.Acp ? args.Text : "";
            }
            var next = prefs.Agents.ToList();
            if (original == null) next.Insert(next.TakeWhile(x => !x.Local).Count(), a);
            else next[next.IndexOf(original)] = a;
            UpdateRoster(next);
            if (a.Ready && view == View.Compose && !sample && draft.Seats.Count < 6 && !draft.Seats.Any(x => x.AgentId == a.Id)) draft.Seats.Add(new Seat(a.Id, a.Role));
            CloseDialog(); Draw(true); Notify(T("连接配置已保存，未调用外部服务。", "Saved locally. No external calls made."));
        }
        var actions = Buttons(Btn(T("取消", "Cancel"), CancelDialog, style: "quiet"), Btn(T("保存连接", "Save connection"), () => Safe(Save), style: "main"));
        UIElement footer = actions;
        if (original != null)
        {
            var del = Btn(T("移除", "Remove"), () => Confirm(T("移除此成员？", "Remove this agent?"), Txt(T("将清除此连接与保存的密钥。已有任务和其他成员不会删除。",
                "Removes this connection and saved key. Existing sessions and other agents are kept."), 14, Muted, false, true), T("移除成员", "Remove"), () =>
                {
                    UpdateRoster(prefs.Agents.Where(x => x.Id != a.Id).ToList());
                    draft.Seats.RemoveAll(s => s.AgentId == a.Id); beforeSample?.Seats.RemoveAll(s => s.AgentId == a.Id);
                    if (draft.Lead == a.Id) draft.Lead = ""; Draw();
                }, true), style: "danger", small: true);
            footer = Spread(del, actions);
        }
        Modal(original == null ? T("添加成员", "Add agent") : T("配置连接", "Edit connection"), fields, footer, 548);
    }
    private void UpdateRoster(List<Agent> next)
    {
        var old = prefs.Agents; prefs.Agents = next;
        try { SavePrefs(); } catch { prefs.Agents = old; throw; }
        Reindex();
    }
    private static string FindHarness()
    {
        foreach (string cmd in new[] { "dsh.cmd", "dsh.exe" })
        {
            var command = Agent.Locate(cmd);
            if (command.Length > 0) return command;
        }
        // Only called from the user's Find button. Do not start a client or
        // scan project folders, conversations, credentials or account quotas.
        var bases = new List<string>{Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Programs")};
        foreach (var drive in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed))
            bases.Add(Path.Combine(drive.RootDirectory.FullName, "Program Files"));
        var candidates = bases.Distinct().SelectMany(root => new[] { "DeepSeek Harness", "DeepSeekHarness", "deepseek-harness" }.Select(name => Path.Combine(root, name))).ToList();
        foreach (var root in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            using var programs = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
            if (programs == null) continue;
            foreach (var id in programs.GetSubKeyNames())
            {
                using var app = programs.OpenSubKey(id);
                var name = app?.GetValue("DisplayName") as string;
                if (name?.Contains("DeepSeek", StringComparison.OrdinalIgnoreCase) != true || !name.Contains("Harness", StringComparison.OrdinalIgnoreCase)) continue;
                if (app?.GetValue("InstallLocation") is string install && Path.IsPathFullyQualified(install) && !install.StartsWith(@"\\")) candidates.Add(install);
            }
        }
        foreach (var folder in candidates.Distinct())
        {
            string file = Path.Combine(folder, "resources", "runtime", "cli", "bin", "dsh.cmd");
            if (File.Exists(file)) return file;
        }
        return "";
    }
}
