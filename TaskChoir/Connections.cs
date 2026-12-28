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
        ? provider.Title.Contains(provider.Format, StringComparison.OrdinalIgnoreCase) ? provider.Title : provider.Title + " · " + provider.Format
        : kind.ToString();
    private UIElement Connections()
    {
        var note = T($"可搜索 {Providers.All.Count} 种接入方式。点击「验证调用」发送一条随机指令，核对回复和模型来源。",
            $"Browse {Providers.All.Count} connection options. Use Test call to send a unique challenge and inspect the reply and model source.");
        var box = Col(Spread(Txt(T("我的成员", "My agents"), 23, Ink, true), Buttons(AddProgram(), Btn(T("添加成员", "Add agent"), () => EditAgent(null), "\uE710", "main"))),
            Space(7), Txt(note, 13, Muted, false, true), Space(20));
        var latest = new Dictionary<string, AttemptEntry>();
        var lookup = new Border();
        string? progress = null;
        var choices = MemberOrder().ToList();
        var list = Col();
        var count = Txt("", 12.5, Muted, true, true);
        UIElement AgentRow(Agent a)
        {
            bool on = a.Ready;
            var left = Spread(Row(Avatar(a, 45), X(14)), Col(Txt(a.Label, 15, Ink, true), Space(3),
                Txt(Method(a.Kind) + (on ? "  ·  " + RequestLabel(a) : ""), 12.5, Muted, false, true)), true);
            left.Margin = new Thickness(0, 0, 12, 0);
            var actions = Row(StarButton(a), X(6));
            if (latest.TryGetValue(a.Id, out var last))
            {
                actions.Children.Add(Btn(T("调用记录", "Activity"), () => OpenActivity(a.Id), style: "link", small: true));
                actions.Children.Add(X(5));
            }
            if (on)
            {
                var selected = Participating(a);
                var use = Btn(selected ? T("已选", "Selected") : T("选用", "Select"), () => SelectFromConnections(a),
                    selected ? "\uE73E" : "\uE710", selected ? "soft" : "plain", true);
                AutomationProperties.SetName(use, (selected ? T("移出本次协作", "Deselect") : T("加入本次协作", "Select")) + " · " + a.Label);
                use.ToolTip = T("切换协作台的参与成员，不发送任务", "Change the draft team without sending");
                actions.Children.Add(use); actions.Children.Add(X(6));
                var verify = Btn(T("验证调用", "Test call"), () => CheckConnection(a), "\uE768", "soft", true);
                verify.IsEnabled = !queue.Busy;
                actions.Children.Add(verify);
            }
            else actions.Children.Add(Pill(T("待接入", "Set up"), Light, Muted));
            actions.Children.Add(X(9));
            actions.Children.Add(Btn(on ? T("编辑", "Edit") : T("接入", "Connect"), () => EditAgent(a), style: "plain", small: true));
            var row = Col(Spread(left, actions));
            if (on || last != null)
            {
                row.Children.Add(Space(11));
                row.Children.Add(Txt(last == null
                    ? progress ?? T("已配置 · 尚无调用记录", "Configured · No calls recorded")
                    : T("最近一次", "Last attempt") + "  " + last.Facts.Started.ToLocalTime().ToString("MM-dd HH:mm") +
                        "   ·   " + CallOutcome(last.Facts) + "   ·   " + ModelLine(last.Facts), 12.5, Muted, false, true));
            }
            if (a.Role.Length > 0) { row.Children.Add(Space(10)); row.Children.Add(Txt(a.Role, 13, Muted, false, true)); }
            var card = Box(row, White, 12, 17);
            card.Margin = new Thickness(0, 0, 0, 10);
            return card;
        }
        void Render(bool reset)
        {
            list.Children.Clear();
            foreach (var member in choices.Where(m => Accepts(connectionFilter, m))) list.Children.Add(AgentRow(member));
            count.Text = T($"显示 {list.Children.Count} / {choices.Count} 位成员    ·    {choices.Count(a => a.Ready)} 位已配置",
                $"Showing {list.Children.Count} of {choices.Count} agents    ·    {choices.Count(a => a.Ready)} configured");
            if (list.Children.Count == 0)
                list.Children.Add(Box(Txt(T("未找到匹配成员。试试其他关键词，或清除筛选后添加连接。",
                    "No matches. Try other keywords or clear the filters and add a connection."), 14, Muted, false, true)));
            if (reset) currentScroll?.ScrollToTop();
        }
        var search = MemberSearch(connectionFilter, () => Render(true), false);
        int selectedCount = UserDraft?.Seats.Count ?? 0;
        var go = Btn(T($"回到协作台  ·  已选 {selectedCount}/6", $"Workspace  ·  {selectedCount}/6 selected"), () =>
        {
            if (sample) SampleMode(false);
            rosterFilter.Reset();
            Go(View.Compose);
        }, "\uE72A", "link", true);
        box.Children.Add(search); box.Children.Add(Space(9));
        box.Children.Add(Spread(count, go)); box.Children.Add(lookup); box.Children.Add(Space(11)); box.Children.Add(list);
        async void LoadRecent()
        {
            CancelHistorySearch();
            var token = (historySearch = new CancellationTokenSource()).Token;
            var agents = byId.Keys.ToHashSet();
            lookup.Child = null;
            latest = [];
            try
            {
                var read = records.QueryAttempts(null, (calls, ordered) =>
                {
                    var result = new Dictionary<string, AttemptEntry>();
                    foreach (var attempt in calls)
                    {
                        if (agents.Contains(attempt.AgentId) && (!result.TryGetValue(attempt.AgentId, out var prior) ||
                            prior.Facts.Started < attempt.Facts.Started)) result[attempt.AgentId] = attempt;
                        if (ordered && result.Count == agents.Count) break;
                    }
                    return result;
                });
                if (records.Count > 100)
                {
                    progress = T("正在读取最近调用…", "Loading recent calls…");
                    Render(false);
                    var recent = await Task.Run(() => read(token), token);
                    if (token.IsCancellationRequested) return;
                    latest = recent;
                }
                else latest = read(token);
                progress = null;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
            catch (Exception e) when (Store.UnreadableRecord(e))
            {
                if (token.IsCancellationRequested) return;
                progress = T("暂时无法读取调用记录", "Recent calls unavailable");
                lookup.Child = Btn(T("重新加载最近调用", "Reload recent calls"), LoadRecent, style: "soft", small: true);
            }
            Render(false);
        }
        refreshQueuePage = change =>
        {
            if (change is RunChange.Reordered or RunChange.QueueState || change == RunChange.Withdrawn && queue.Busy) return;
            LoadRecent();
        };
        LoadRecent();
        box.Children.Add(Space(10));
        box.Children.Add(Txt(T("API 成员接收文本。CLI / ACP 客户端可能读取所选项目。读取型号和发送任务分别确认。",
            "API members receive text. CLI and ACP tools may read your project. Model lookups and tasks require separate confirmation."), 13, Muted, false, true));
        return box;
    }

    private void EditAgent(Agent? original, Adapter? chosen = null, string? selectedPath = null)
    {
        if (queue.Busy) { Notify(T("请在队列清空后编辑连接。", "Edit connections after the queue is clear.")); return; }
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
            if (kind == Adapter.Acp && selectedPath != null) basis = Short(Path.GetFileNameWithoutExtension(selectedPath), 34);
            a.Name = basis;
            for (int number = 2; prefs.Agents.Any(x => x.Label.Equals(a.Name, StringComparison.OrdinalIgnoreCase)); number++)
                a.Name = basis + " " + number;
            if (selectedPath != null) a.Location = selectedPath;
            else if (!a.IsApi && provider.Address != "" && kind != Adapter.DeepSeekHarness)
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
        var effort = EffortSelector(a, model);
        var common = Input(a.ModelList, T("常用模型 ID", "Saved model IDs"), 3200, true);
        common.Name = "SavedModels";
        var models = Col(Labeled(a.IsApi ? T("模型 ID", "Model ID") : T("指定模型 · 可选", "Model override · optional"),
                ModelSelector(a, model, a.IsApi ? provider.ModelHint : T("默认使用客户端设置", "Use client settings"))),
            Space(8), new Expander
            {
                Header = Txt(T("常用型号 · 每行一个模型 ID", "Saved choices · one model ID per line"), 12, Violet, true),
                Content = Col(Space(5), Hint(common, T("保存后可在协作台选择。请勿填写密钥。",
                    "Pick these IDs in the workspace. Keep secrets out."), 11, 9))
            }, Space(12), effort.Field);
        var location = Input(a.Location, T("程序路径或接口", "Executable or endpoint"), 1800);
        var args = Input(a.Arguments, T("启动参数", "Startup arguments"), 1600, true);
        var role = Input(a.Role, T("默认分工", "Default assignment"), 2000, true);
        var fields = Col(type, Space(14), Labeled(T("成员名称", "Display name"), name), Space(14));
        var pw = new PasswordBox { Padding = new Thickness(9, 8, 9, 8), BorderBrush = Paint(BorderColor), MaxLength = 4000, FontSize = 14 };
        AutomationProperties.SetName(pw, "API key");
        var clearKey = new CheckBox { Content = T("移除已保存的密钥", "Clear saved key"), Foreground = Paint(Muted) };
        Agent LookupTarget()
        {
            var candidate = a with
            {
                Model = model.Text.Trim(), Location = location.Text.Trim().Trim('"'),
                Arguments = kind == Adapter.Acp ? args.Text : ""
            };
            if (a.IsApi)
            {
                if (!string.IsNullOrWhiteSpace(pw.Password)) candidate.SealedKey = Store.Seal(pw.Password.Trim());
                else if (clearKey.IsChecked == true || original?.Host != candidate.Host) candidate.SealedKey = "";
            }
            return candidate;
        }
        var lookup = DirectoryPicker(a, model, effort.Bind, LookupTarget);
        location.TextChanged += (_, _) => lookup.Reset();
        args.TextChanged += (_, _) => lookup.Reset();
        pw.PasswordChanged += (_, _) => lookup.Reset();
        clearKey.Click += (_, _) => lookup.Reset();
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
            fields.Children.Add(models);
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
            if (selectedPath != null)
            {
                fields.Children.Add(Space(6));
                fields.Children.Add(Txt(kind == Adapter.Acp
                    ? T("列表外程序按 ACP 接入。请核对程序支持该协议，并填写它需要的固定参数。", "Unlisted programs use ACP. Check protocol support and add required arguments.")
                    : T("已按文件名预选接入方式。请核对程序来源和协议，选中文件不会启动程序。", "The filename suggested this connection. Check the source and protocol. The program has not started."),
                    12, Violet, true, true));
            }
            string explain = kind switch
            {
                Adapter.Codex => T("选择 codex.exe。以只读模式运行，可在发送前选择是否保留原生会话。", "Select codex.exe. Runs read-only. Review native history before sending."),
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
            fields.Children.Add(Space(12)); fields.Children.Add(models);
        }
        fields.Children.Add(lookup.Field);
        fields.Children.Add(Space(12)); fields.Children.Add(Labeled(T("默认分工 · 可选", "Default assignment · optional"), Hint(role, T("例如，独立检查补丁并编写回归测试", "Review the patch and write regression tests."), 11, 9)));
        void Save()
        {
            a.Name = name.Text.Trim(); a.Location = location.Text.Trim().Trim('"'); a.Model = model.Text.Trim(); a.Role = role.Text.Trim();
            a.Effort = effort.Selected();
            ModelOptions.Check(a);
            var ids = ModelIds(common.Text).ToArray();
            if (ids.Length > 20 || ids.Any(id => !ModelOptions.Valid(a.Kind, id, "")))
                throw new ArgumentException(T("最多保存 20 个常用模型 ID，每行一个。请检查 ID 并移除网址或密钥。",
                    "Save up to 20 IDs, one per line. Check the IDs and remove any URLs or credentials."));
            a.ModelList = string.Join("\n", ids);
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
            connectionFilter.Reset();
            rosterFilter.Reset();
            draft.CheckedModels.Remove(a.Id);
            beforeSample?.CheckedModels.Remove(a.Id);
            if (original != null && (a.Model != original.Model || a.Effort != original.Effort || a.Location != original.Location))
            {
                draft.Choices.Remove(a.Id);
                beforeSample?.Choices.Remove(a.Id);
            }
            if (a.Ready && view == View.Compose && !sample && draft.Seats.Count < 6 && !draft.Seats.Any(x => x.AgentId == a.Id))
            {
                draft.ShareRoles = false;
                draft.Seats.Add(new Seat(a.Id, a.Role));
            }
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
                    draft.Choices.Remove(a.Id); beforeSample?.Choices.Remove(a.Id);
                    draft.CheckedModels.Remove(a.Id); beforeSample?.CheckedModels.Remove(a.Id);
                    if (draft.OriginalPair?.Any(s => s.AgentId == a.Id) == true) draft.OriginalPair = null;
                    if (beforeSample?.OriginalPair?.Any(s => s.AgentId == a.Id) == true) beforeSample.OriginalPair = null;
                    if (draft.Lead == a.Id) draft.Lead = ""; Draw();
                }, true), style: "danger", small: true);
            footer = Spread(del, actions);
        }
        Modal(original == null ? T("添加成员", "Add agent") : T("配置连接", "Edit connection"), fields, footer, 548);
    }
    private void UpdateRoster(List<Agent> next)
    {
        var old = prefs.Agents; var favorites = prefs.Starred;
        prefs.Agents = next;
        var ids = next.Select(a => a.Id).ToHashSet();
        prefs.Starred = favorites.Where(ids.Contains).ToHashSet();
        try { SavePrefs(); } catch { prefs.Agents = old; prefs.Starred = favorites; throw; }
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
