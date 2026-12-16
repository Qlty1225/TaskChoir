using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using static TaskChoir.Words;
using static TaskChoir.Ui;

namespace TaskChoir;

internal sealed partial class Workbench
{
    private sealed class Draft
    {
        public string Text = "", Folder = "", Lead = "";
        public int Limit = 3;
        public Flow Mode;
        public List<Seat> Seats = [];
    }
    private Draft draft = new();
    private Draft? beforeSample;
    private bool sample;
    private string demoText = "";
    private void ResetDraft()
    {
        sample = false; beforeSample = null;
        draft = new Draft { Folder = store.Workspace };
        DefaultTeam();
    }
    private void SampleMode(bool open)
    {
        if (open == sample) return;
        if (open)
        {
            beforeSample = draft;
            draft = new Draft { Text = demoText = Offline.Sample, Folder = store.Workspace, Seats = prefs.Agents.Where(a => a.Local).Select(a => new Seat(a.Id)).ToList() };
        }
        else { draft = beforeSample ?? new Draft { Folder = store.Workspace }; beforeSample = null; }
        sample = open; Draw();
    }
    private FrameworkElement ComposeBar()
    {
        Button Mode(bool demo, string label, string icon)
        {
            var on = demo == sample;
            var b = Btn(label, () => SampleMode(demo), icon, on ? "plain" : "quiet", true);
            if (on) { b.Background = Paint(White); b.BorderBrush = Paint("#E1E3EE"); }
            return b;
        }
        var modes = Box(Row(Mode(false, T("我的 Agent", "My agents"), "\uE716"), Mode(true, T("本地示例", "Offline demo"), "\uE768")), Light, 11, 3, Clear);
        modes.VerticalAlignment = VerticalAlignment.Center;
        return modes;
    }
    private UIElement Compose()
    {
        bool pagination = sample && PaginationDemo.PageSize(draft.Text) > 0;
        var title = Txt(T("创建协作任务", "Create a session"), 24, Ink, true);
        var hint = Txt(T("给出共同目标，再为每位成员分配工作。", "Set a shared goal, then assign each member a role."), 13, Muted, false, true);
        void DescribeDemo()
        {
            title.Text = pagination ? T("修复 C# 分页查询", "Fix C# pagination") : T("本地文本检查", "Offline text checks");
            hint.Text = pagination
                ? T("试改 pageSize（2–22），观察重复条数和边界用例。只运行内置逻辑，不执行输入代码。",
                    "Try a pageSize of 2–22. Only the built-in simulation runs. Pasted code is never executed.")
                : T("自定义文本使用规则提取行动项、风险和数字。点击「还原示例」返回分页练习。",
                    "Custom text uses action, risk and number rules. Select Reset for the pagination exercise.");
        }
        if (sample) DescribeDemo();
        var header = Col(title, Space(3), hint, Space(14));
        var left = Col(header, Composer(), Space(18));
        if (!sample)
        {
            left.Children.Add(Txt(T("协作方式", "Workflow"), 15, Ink, true)); left.Children.Add(Space(11));
            left.Children.Add(Columns(Enum.GetValues<Flow>().Select(FlowButton).ToList(), 10));
            left.Children.Add(Space(16));
        }
        var assignments = new Border { Child = Assignments() };
        left.Children.Add(assignments);
        left.Margin = new Thickness(0, 0, 23, 0);
        var roster = new Border { Child = Roster() };
        var right = Col(roster, Space(14), LaunchCard());
        if (sample && composer != null)
            composer.TextChanged += (_, _) =>
            {
                bool next = PaginationDemo.PageSize(draft.Text) > 0;
                if (pagination == next) return;
                pagination = next;
                DescribeDemo();
                assignments.Child = Assignments();
                roster.Child = Roster();
            };
        var frame = new Grid();
        frame.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        frame.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(.446, GridUnitType.Star), MinWidth = 249, MaxWidth = 319 });
        Grid.SetColumn(right, 1); frame.Children.Add(left); frame.Children.Add(right);
        return frame;
    }

    private UIElement Composer()
    {
        string title = T("共同任务", "Shared brief");
        var field = Input(draft.Text, title, 64000, true);
        composer = field; field.Height = sample ? 177 : 93; field.Padding = new Thickness(1, 3, 1, 6);
        field.BorderThickness = new Thickness(0); field.Background = Paint(Clear); field.FontSize = 15;
        field.SetValue(TextBlock.LineHeightProperty, 24.0);
        var counter = Txt(field.Text.Length.ToString("N0") + " / 64,000", 11.5, Soft);
        field.TextChanged += (_, _) => { draft.Text = field.Text; counter.Text = field.Text.Length.ToString("N0") + " / 64,000"; };
        var input = Hint(field, T("描述任务、要求和希望交付的内容…", "Describe the goal, constraints and expected output…"), 1, 3);
        var actions = Row(Btn(T("添加文本", "Attach text"), () => Safe(Attach), "\uE723", "quiet", true));
        if (!sample)
        {
            var directory = Btn(T("工作目录", "Folder"), () => Safe(Folder), "\uE8B7", draft.Folder == store.Workspace ? "quiet" : "soft", true);
            directory.ToolTip = draft.Folder; actions.Children.Add(directory);
        }
        else actions.Children.Add(Btn(T("还原示例", "Reset"), () => field.Text = demoText = Offline.Sample, "\uE777", "quiet", true));
        var line = Spread(Row(Symbol("\uE70F", 14, Violet), X(7), Txt(title, 13, Ink, true)), counter);
        var block = Col(line, Space(10), input, Rule(), Space(8), Spread(actions, IconBtn("\uE894", T("清空输入", "Clear input"), () => { field.Clear(); field.Focus(); })));
        var card = Box(block, White, 14, 0); card.Padding = new Thickness(17, 15, 14, 10);
        field.GotKeyboardFocus += (_, _) => card.BorderBrush = Paint("#9084F7");
        field.LostKeyboardFocus += (_, _) => card.BorderBrush = Paint(BorderColor);
        return card;
    }
    private void Attach()
    {
        var dialog = new OpenFileDialog { Filter = T("文本文件", "Text files") + "|*.txt;*.md;*.csv;*.json;*.tsv;*.log;*.cs;*.js;*.py;*.r;*.yml", Multiselect = true };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        var text = new StringBuilder(draft.Text);
        foreach (string file in dialog.FileNames)
        {
            if (new FileInfo(file).Length > 240000) throw new InvalidDataException(T("单个文件过大，请选择片段。", "File too large. Attach an excerpt instead."));
            string content = File.ReadAllText(file, new UTF8Encoding(false, true));
            if (content.Contains('\0')) throw new InvalidDataException(T("仅支持纯文本。", "Use plain text files."));
            text.Append("\n\n[").Append(Path.GetFileName(file)).Append("]\n").Append(content);
            if (text.Length > 64000) throw new InvalidDataException(T("任务与附件合计不能超过 64,000 字符。", "Text and files must fit 64,000 characters."));
        }
        composer!.Text = text.ToString().Trim();
        Notify(T("已将文本加入任务，可直接检查和删改。", "Text inserted. Review or edit it before sending."));
    }
    private void Folder()
    {
        var dialog = new OpenFolderDialog { Title = T("选择工作目录", "Working folder"), InitialDirectory = draft.Folder };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) { draft.Folder = dialog.FolderName; Draw(true); Notify(draft.Folder); }
    }
    private UIElement FlowButton(Flow flow)
    {
        bool on = draft.Mode == flow;
        string note = flow switch
        {
            Flow.Review => T("先独立作答，再互审", "Answer, then audit"),
            Flow.Relay => T("按顺序传递成果", "Pass work forward"),
            _ => T("同时独立处理", "Work independently")
        };
        var top = Spread(Motif(flow, on), on ? Symbol("\uE73E", 13, Violet) : X(10));
        var card = Click(Col(top, Space(8), Txt(flow.Caption(), 14, on ? Violet : Ink, true), Space(2), Txt(note, 12, Muted, false, true)), () =>
        {
            draft.Mode = flow; Draw(true);
        }, on ? "#F1EFFF" : White, on ? "#9889F6" : BorderColor, 13, 11);
        card.VerticalContentAlignment = VerticalAlignment.Top;
        AutomationProperties.SetName(card, flow.Caption()); return card;
    }
    private string MemberLabel(Agent a) => a.Local && PaginationDemo.PageSize(draft.Text) > 0 ? PaginationDemo.Label(a.Kind) : a.Label;
    private string LocalRole(Agent a) => PaginationDemo.PageSize(draft.Text) > 0 ? PaginationDemo.Role(a.Kind) : a.Kind switch
    {
        Adapter.Actions => T("提取负责人、待办和截止日期所在的行", "Find owners, actions and deadlines"),
        Adapter.Risks => T("提取依赖、阻塞和风险提示", "Identify risks, blockers and dependencies"),
        _ => T("列出数字及其原文位置", "List numbers with source lines")
    };
    private UIElement Assignments()
    {
        var results = Col();
        var controls = Row();
        if (!sample)
        {
            controls.Children.Add(Btn(T("分工示例", "Role ideas"), Roles, "\uE734", "link", true));
            controls.Children.Add(Btn(T("保存团队", "Save team"), SaveTeam, "\uE74E", "plain", true));
        }
        results.Children.Add(Spread(Txt(T("成员分工", "Assignments"), 15, Ink, true), controls)); results.Children.Add(Space(10));
        if (draft.Seats.Count == 0)
        {
            results.Children.Add(Box(Txt(T("在成员列表中勾选已配置的 Agent。也可先使用右上角的本地示例。", "Select configured agents or try the offline demo in the upper right."), 13, Muted, false, true)));
            return results;
        }
        for (int i = 0; i < draft.Seats.Count; i++)
        {
            int at = i;
            var seat = draft.Seats[at];
            var a = byId[seat.AgentId];
            var label = Spread(Row(Avatar(a, 32), X(10)), Txt(MemberLabel(a), 13.5, Ink, true), true);
            var remove = Row();
            if (draft.Mode == Flow.Relay)
            {
                void Move(int n)
                {
                    (draft.Seats[at], draft.Seats[n]) = (draft.Seats[n], draft.Seats[at]);
                    Draw(true);
                }
                if (at > 0) remove.Children.Add(IconBtn("\uE74A", T("上移", "Move up"), () => Move(at - 1)));
                if (at < draft.Seats.Count - 1) remove.Children.Add(IconBtn("\uE74B", T("下移", "Move down"), () => Move(at + 1)));
            }
            remove.Children.Add(IconBtn("\uE711", T("移出本次协作", "Remove from this run"), () => Toggle(a)));
            FrameworkElement inside;
            if (sample) inside = Txt(LocalRole(a), 12.5, Muted, false, true);
            else
            {
                var role = Input(seat.Instruction, a.Label + T(" 分工", " assignment"), 2000);
                role.FontSize = 13; role.TextChanged += (_, _) =>
                {
                    int pos = draft.Seats.FindIndex(s => s.AgentId == seat.AgentId);
                    if (pos >= 0) draft.Seats[pos] = seat with { Instruction = role.Text };
                };
                inside = Hint(role, T("留空则独立完成整个任务", "Blank = solve the whole brief"));
            }
            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(154) });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            row.Children.Add(label); row.Children.Add(inside); row.Children.Add(remove);
            Grid.SetColumn(inside, 1); Grid.SetColumn(remove, 2);
            label.Margin = new Thickness(0, 0, 10, 0);
            label.ToolTip = a.Label;
            row.SizeChanged += (_, _) =>
            {
                bool stacked = row.ActualWidth < (draft.Mode == Flow.Relay ? 510 : 403);
                Grid.SetColumn(inside, stacked ? 0 : 1);
                Grid.SetRow(inside, stacked ? 1 : 0);
                Grid.SetColumnSpan(inside, stacked ? 3 : 1);
                Grid.SetColumnSpan(label, stacked ? 2 : 1);
                inside.Margin = stacked ? new Thickness(0, 9, 0, 0) : new Thickness(0, 0, 4, 0);
            };
            var box = Box(row, White, 11, 0);
            box.Padding = new Thickness(13, 10, 9, 10); box.Margin = new Thickness(0, 0, 0, 8);
            results.Children.Add(box);
        }
        return results;
    }

    private void Toggle(Agent a)
    {
        if (!a.Ready) { EditAgent(a); return; }
        if (draft.Seats.RemoveAll(x => x.AgentId == a.Id) == 0)
        {
            if (draft.Seats.Count >= 6) { Notify(T("最多同时选择 6 个成员。", "Select up to six members.")); return; }
            draft.Seats.Add(new Seat(a.Id, a.Role));
        }
        Draw(true);
    }
    private UIElement Roster()
    {
        var choices = prefs.Agents.Where(a => a.Local == sample).ToList();
        var list = Col();
        foreach (var member in choices)
        {
            bool on = draft.Seats.Any(s => s.AgentId == member.Id), ready = member.Ready;
            var desc = member.Local ? member.Transport : member.Transport + "  ·  " + (ready ? T("已配置", "Configured") : T("待接入", "Set up"));
            string label = MemberLabel(member);
            var text = Col(Txt(label, 13.5, Ink, true), Txt(desc, 11.5, ready ? Mint : Muted));
            var left = Spread(Row(Avatar(member, 34), X(10)), text, true);
            var choice = Click(Spread(left, ready ? CheckMark(on) : Symbol("\uE76C", 12, Muted)), () => Toggle(member), on ? "#F4F2FF" : White, Clear, 9, 9);
            choice.ToolTip = label + " · " + (ready ? T("切换选中状态", "Toggle selection") : T("配置连接", "Configure connection"));
            AutomationProperties.SetName(choice, $"{label} {desc}");
            choice.Margin = new Thickness(0, 0, 0, 2); list.Children.Add(choice);
        }
        var heading = Spread(Row(Txt(T("参与成员", "Members"), 15, Ink, true), X(8), Pill($"{draft.Seats.Count} / 6")),
            sample ? X(0) : IconBtn("\uE710", T("添加成员", "Add member"), () => EditAgent(null), "soft"));
        heading.Margin = new Thickness(5, 0, 4, 0);
        var scroll = Scroll(list); scroll.MaxHeight = 300;
        var roster = Col(heading, Space(11), scroll);
        if (!sample)
        {
            roster.Children.Add(Space(4)); roster.Children.Add(Rule()); roster.Children.Add(Space(5));
            roster.Children.Add(Spread(Btn(T("连接管理", "Manage"), () => Go(View.Agents), "\uE713", "quiet", true),
                Btn(T("载入团队", "Load team"), () => Go(View.Teams), style: "link", small: true)));
        }
        return Box(roster, White, 14, 12);
    }
    private UIElement LaunchCard()
    {
        var panel = Col();
        if (!sample)
        {
            var options = prefs.Agents.Where(a => !a.Local && a.Ready).ToList();
            var labels = options.Select(a => a.Label).Prepend(T("仅保留独立结果", "Keep individual results")).ToArray();
            int pick = options.FindIndex(a => a.Id == draft.Lead) + 1;
            if (pick == 0) draft.Lead = "";
            var lead = Pick(labels, pick, i => { draft.Lead = i == 0 ? "" : options[i - 1].Id; Draw(true); }, T("汇总成员", "Synthesis by"));
            panel.Children.Add(Labeled(T("最终汇总", "Final synthesis"), lead)); panel.Children.Add(Space(15));
        }
        var limit = Pick(Enumerable.Range(1, 6).Select(n => n.ToString()), draft.Mode == Flow.Relay ? 0 : draft.Limit - 1, i => draft.Limit = i + 1, T("并发上限", "Concurrency"));
        limit.Width = 73; limit.IsEnabled = draft.Mode != Flow.Relay;
        panel.Children.Add(Spread(Txt(T("并发上限", "Concurrency"), 13, Muted, true), limit));
        panel.Children.Add(Space(14)); panel.Children.Add(Rule()); panel.Children.Add(Space(14));
        var count = draft.Seats.Count * (draft.Mode == Flow.Review ? 2 : 1) + (draft.Lead.Length > 0 ? 1 : 0);
        bool noConnections = !sample && !prefs.Agents.Any(a => !a.Local && a.Ready);
        string detail = sample ? T("仅本机运行，无需密钥", "Local only · No key") :
            noConnections ? T("可先在右上角免费试跑本地示例", "Try the offline demo above") :
            T($"预计调用 {count} 次 · 发送前确认", $"{count} planned calls · Confirm first");
        panel.Children.Add(Txt(detail, 12, Muted, false, true)); panel.Children.Add(Space(10));
        bool busy = active != null;
        var go = Btn(busy ? T("查看进行中的任务", "Show active session") : sample ? T("运行本地示例", "Run offline") :
            noConnections ? T("接入首个 Agent", "Connect an agent") : T("开始协作", "Start session"),
            RequestRun, busy ? "\uE916" : noConnections ? "\uE710" : "\uE768", "main"); go.Height = 45; go.ToolTip = "Ctrl+Enter";
        panel.Children.Add(go);
        return Box(panel, White, 14, 17);
    }
    private void RequestRun() => Safe(() =>
    {
        if (active != null) { Go(View.Run, active); return; }
        if (!sample && !prefs.Agents.Any(a => !a.Local && a.Ready)) { Go(View.Agents); return; }
        if (string.IsNullOrWhiteSpace(draft.Text)) { composer?.Focus(); Notify(T("请先输入共同任务。", "Enter your task.")); return; }
        var r = Conductor.Create(draft.Text, draft.Folder, draft.Mode, draft.Limit, draft.Seats, draft.Lead, prefs.Agents, true);
        if (r.Offline) { Start(r); return; }
        var content = SendScope(r, r.Parts);
        Confirm(T("确认本次协作", "Confirm session"), content, T("确认发送", "Send"), () => Start(r));
    });
    private UIElement SendScope(Session r, IEnumerable<Part> steps)
    {
        var targets = steps.Select(p => byId[p.AgentId]).DistinctBy(a => a.Id).ToList();
        var lines = Col(Txt(T("以下成员将收到任务全文和文本附件，可能产生费用。", "These members receive the brief and attached text. Charges may apply."), 14, Ink, false, true), Space(12));
        foreach (var a in targets)
        {
            string address = a.IsApi ? new Uri(a.Host).Authority : a.Location;
            lines.Children.Add(Txt(a.Label + "   ·   " + (a.Model.Length == 0 ? a.Transport : a.Model), 13, Ink, true, true));
            lines.Children.Add(Txt(address, 12, Muted, false, true)); lines.Children.Add(Space(7));
        }
        if (targets.Any(a => !a.IsApi))
        {
            lines.Children.Add(Txt(T("工作目录", "Working folder"), 13, Ink, true));
            lines.Children.Add(Txt(r.Folder, 12, Muted, false, true));
            lines.Children.Add(Txt(T("本机客户端沿用自身权限，工作目录不能隔离文件。请仅使用可信程序和目录。", "Local clients keep their own permissions. The folder is not a sandbox. Use trusted tools only."), 12, Red, false, true));
        }
        if (r.Flow != Flow.Parallel || r.Parts.Any(p => p.Phase == Phase.Synthesis))
            lines.Children.Add(Txt(T("接力、复核或汇总还会转交前序答复。", "Relay, review and synthesis also share earlier outputs."), 13, Violet, false, true));
        lines.Children.Add(Space(10));
        lines.Children.Add(Box(Readable(r.Text, 13, 105), Light, 10, 10, Clear)); return lines;
    }
}
