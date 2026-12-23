using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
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
        public HistoryMode Storage;
        public bool ConfirmHandoffs;
        public bool CustomFolder;
        public bool? Coordinate;
        public string Controller = "";
        public bool NeedsController;
        public bool ShareRoles;
        public Dictionary<string, ModelChoice> Choices { get; } = [];
        public Dictionary<string, (string Folder, ListedModel Entry)> CheckedModels { get; } = [];
        public List<Seat> Seats = [];
        public Seat[]? OriginalPair;
        public (string Before, string After)? RequirementEdit;
        public SavedDraft? Source;
        public Recipe? Preset;
        public string SourceFile = "";
        public int Selection, SelectionLength;
        public double TextOffset;
        public string? Cleared;
    }
    private Draft draft = new();
    private Draft? beforeSample;
    private bool sample;
    private string demoText = "";
    private void ResetDraft()
    {
        sample = false; beforeSample = null; rosterFilter.Reset();
        draft = NewDraft();
        DefaultTeam();
    }
    private Draft NewDraft() => new()
    {
        Folder = store.WorkingFolder(prefs), Storage = prefs.DefaultHistoryMode, ConfirmHandoffs = prefs.PauseByDefault
    };
    private void SampleMode(bool open)
    {
        if (open == sample) return;
        if (open)
        {
            beforeSample = draft;
            draft = new Draft { Text = demoText = Offline.Sample, Folder = store.Workspace, Storage = draft.Storage,
                Seats = prefs.Agents.Where(a => a.Local).Select(a => new Seat(a.Id)).ToList() };
        }
        else { draft = beforeSample ?? NewDraft(); beforeSample = null; }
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
        bool first = !sample && draft.Seats.Count == 0 && !prefs.Agents.Any(a => !a.Local && a.Ready);
        var title = Txt(T("创建协作任务", "Create a session"), 24, Ink, true);
        var hint = Txt(first ? T("先写下任务，或从下面选择一种开始方式。", "Write a brief or choose how to get started below.") : ManagedDraft
            ? T("写下目标，主控将分析任务、分派工作并验收答复。", "Describe the goal. Your coordinator plans, assigns and reviews the work.")
            : T("选择成员，按需要填写分工。", "Choose agents and optionally assign roles."), 13, Muted, false, true);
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
        var drafts = Btn(T("草稿箱", "Drafts"), () => Safe(ShowDrafts), "\uE8D5", "soft", true);
        drafts.ToolTip = T("查找或继续已保存的草稿", "Find or resume saved drafts");
        var check = Btn(T("检查任务", "Check task"), () => Safe(ReviewDraft), "\uE73E", "plain", true);
        check.Name = "CheckTask";
        check.ToolTip = T("在本机检查成员、模型、工作目录与指令，不调用模型。", "Check recipients, models, folders and prompts locally. No model calls.");
        AutomationProperties.SetHelpText(check, (string)check.ToolTip);
        var header = Col(sample ? title : Spread(title, Row(check, X(7), drafts)), Space(3), hint, Space(14));
        var left = Col(header, Composer(first), Space(18));
        if (sample)
        {
            left.Children.Add(ExerciseEntry());
            left.Children.Add(Space(15));
        }
        if (first) left.Children.Add(FirstSteps());
        else if (!sample)
        {
            left.Children.Add(Spread(Txt(T("协作方式", "Workflow"), 15, Ink, true),
                Btn(T("项目验收", "Project check"), () => Safe(BeginProject), "\uE73E", "soft", true)));
            left.Children.Add(Space(11));
            left.Children.Add(AssignmentModes());
            if (!ManagedDraft)
            {
                left.Children.Add(Space(10));
                left.Children.Add(Columns(Enum.GetValues<Flow>().Select(FlowButton).ToList(), 10));
            }
            left.Children.Add(Space(16));
        }
        var assignments = new Border { Child = first ? null : ManagedDraft ? CoordinatorDraft() : Assignments() };
        left.Children.Add(assignments);
        left.Margin = new Thickness(0, 0, 23, 0);
        var roster = new Border { Child = Roster() };
        var right = Col(roster, Space(14), first ? FirstSettings() : LaunchCard());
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

    private UIElement FirstSteps()
    {
        var card = Col(Txt(T("选择开始方式", "Get started"), 16, Ink, true), Space(11));
        void Entry(string icon, string title, string note, string shade, string color, Action action)
        {
            var mark = Box(Symbol(icon, 19, color), shade, 11, 12, Clear);
            mark.VerticalAlignment = VerticalAlignment.Center;
            var copy = Col(Txt(title, 14.5, Ink, true), Space(3), Txt(note, 12.5, Muted, false, true));
            var b = Click(Spread(Spread(Row(mark, X(14)), copy, true), Row(X(10), Symbol("\uE76C", 12, Muted))),
                () => Safe(action), White, BorderColor, 15, 13);
            AutomationProperties.SetName(b, title);
            AutomationProperties.SetHelpText(b, note);
            card.Children.Add(b); card.Children.Add(Space(9));
        }
        Entry("\uE8B7", T("浏览本机程序", "Browse local app"),
            T("选择已安装的 Codex、Claude Code 等客户端，或支持 ACP 的 EXE。",
                "Choose an installed client such as Codex, Claude Code or another ACP executable."), Tint, Violet, BrowseProgram);
        Entry("\uE753", T("连接 API 或本地模型", "Connect an API or local model"),
            T("按服务商查找接口，也可以连接 Ollama、LM Studio 等本地服务。",
                "Find a provider or use a local server such as Ollama or LM Studio."), "#E1F6EF", Mint, () => EditAgent(null));
        Entry("\uE768", T("先体验一次协作", "Try a session offline"),
            T("用内置示例了解分工和结果。无需账号，不调用外部模型，保留当前输入。",
                "Explore the workflow with built-in examples. No account or external calls. Your brief is kept."), "#E7EEFF", "#3560AB", () => SampleMode(true));
        return card;
    }

    private UIElement FirstSettings()
    {
        var storage = StoragePicker(draft.Storage, mode => draft.Storage = mode, "SessionStorage");
        return Box(Col(Spread(Txt(T("记录方式", "History"), 13, Muted, true), storage), Space(12), Rule(), Space(12),
            Txt(T("协作如何开始", "How it works"), 14, Ink, true), Space(6),
            Txt(T("选 1 位成员独立作答，选 2 位以上可由主控拆解并分派任务。每次发送前都能核对范围。",
                "Choose one agent to answer directly or two or more to delegate with a coordinator. Review the scope before sending."), 13, Muted, false, true),
            Space(8), Btn(T("项目验收规则", "Project rules"), () => Safe(() => RuleMenu(drafting: true)), "\uE73E", "link", true)), White, 14, 16);
    }

    private UIElement Composer(bool first)
    {
        string title = T("共同任务", "Shared brief");
        var field = Input(draft.Text, title, TextLimits.Brief, true);
        composer = field; field.MinHeight = sample ? 177 : 81; field.MaxHeight = sample ? 177 : 153;
        field.Padding = new Thickness(1, 3, 1, 6);
        field.BorderThickness = new Thickness(0); field.Background = Paint(Clear); field.FontSize = 15;
        field.SetValue(TextBlock.LineHeightProperty, 24.0);
        var source = draft;
        SelectRange(field, source.Selection, source.SelectionLength);
        field.SelectionChanged += (_, _) =>
        {
            source.Selection = field.SelectionStart;
            source.SelectionLength = field.SelectionLength;
        };
        double offset = source.TextOffset;
        field.Loaded += (_, _) => { if (offset > 0) field.ScrollToVerticalOffset(offset); };
        field.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, e) =>
        {
            if (field == composer && e.VerticalChange != 0) source.TextOffset = e.VerticalOffset;
        }));
        var counter = Txt(field.Text.Length.ToString("N0") + " / 64,000", 11.5, Muted);
        field.TextChanged += (_, _) =>
        {
            source.Text = field.Text;
            if (field == composer) refreshDraftHint?.Invoke();
            counter.Text = field.Text.Length.ToString("N0") + " / 64,000";
            counter.Foreground = Paint(field.Text.Length >= 60_000 ? Red : Muted);
        };
        var input = Hint(field, T("描述目标和交付要求，或拖入文本、Word、Excel、PPT 文件…", "Describe a goal or drop text, Word, Excel or PowerPoint files…"), 1, 3);
        var actions = new WrapPanel();
        var attach = Btn(T("添加文件", "Add files"), () => Safe(Attach), "\uE723", "quiet", true);
        attach.ToolTip = T("预览并选取文本、DOCX、XLSX 或 PPTX 中的文字", "Preview and select text from plain text, DOCX, XLSX or PPTX");
        actions.Children.Add(attach);
        var voice = Btn(T("语音输入", "Voice input"), Dictate, "\uE720", "soft", true);
        voice.ToolTip = T("本机听写，先核对再插入", "Review local dictation before inserting") + "  ·  Ctrl+M";
        actions.Children.Add(voice);
        if (!sample)
        {
            var directory = Btn(T("工作目录", "Folder"), () => EditWorkingFolder(false), "\uE8B7", draft.CustomFolder ? "soft" : "quiet", true);
            directory.ToolTip = draft.Folder; actions.Children.Add(directory);
            var output = Btn(T("输出格式", "Output format"), ChooseOutputFormat, "\uE8A5", "quiet", true);
            output.ToolTip = T("预览并添加可编辑的排版要求", "Preview and insert editable formatting instructions");
            actions.Children.Add(output);
            var suggest = Btn(T("建议分工", "Suggest roles"), SuggestAssignments, "\uE945", "soft", true);
            suggest.ToolTip = T("在本机预览分工，无需调用模型", "Preview assignments locally, without a model call");
            if (!first && !ManagedDraft) actions.Children.Add(suggest);
            if (!first && CanDelegate)
            {
                var quick = Btn(HoldDelegation ? T("先看计划", "Plan first") : T("交给主控", "Delegate"),
                    DelegateBrief, "\uE8AB", "main", true);
                quick.Name = "DelegateBrief";
                quick.ToolTip = T("核对目标、主控、候选和调用上限", "Review goal, team and call limit") + "  ·  Ctrl+Shift+Enter";
                actions.Children.Add(quick);
            }
        }
        else actions.Children.Add(Btn(T("还原示例", "Reset"), () => field.Text = demoText = Offline.Sample, "\uE777", "quiet", true));
        string Caption() => !sample && AgentArtwork.Requested(field.Text) ? T("共同任务 · Agent 出图", "Shared brief · Image") : title;
        var caption = Txt(Caption(), 13, Ink, true);
        field.TextChanged += (_, _) => caption.Text = Caption();
        var heading = Spread(Row(Symbol("\uE70F", 14, Violet), X(7)), caption, true);
        var line = Spread(heading, EditControls(field, counter));
        var clear = IconBtn("\uE894", T("清空输入", "Clear input"), () =>
        {
            if (field.Text.Length == 0) return;
            draft.Cleared = field.Text;
            field.Clear(); field.Focus();
        });
        var block = Col(line, Space(4), input, Rule(), Space(8), Spread(actions, clear));
        if (draft.Source is { } item)
        {
            block.Children.Add(Space(3));
            block.Children.Add(Txt(T("正在编辑草稿  ·  ", "Editing draft  ·  ") + item.Title, 12, Violet, true));
        }
        if (!sample)
        {
            block.Children.Add(Space(6));
            block.Children.Add(FolderCaption());
            ShowRecall(block, field);
        }
        var card = Box(block, White, 14, 0); card.Padding = new Thickness(17, 9, 14, 10);
        BindFileDrop(card);
        field.GotKeyboardFocus += (_, _) => card.BorderBrush = Paint("#9084F7");
        field.LostKeyboardFocus += (_, _) => card.BorderBrush = Paint(BorderColor);
        return card;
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
            draft.Coordinate = false; draft.Mode = flow; Draw(true);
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
        if (!sample) HistorySuggestionLine(results);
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
        draft.OriginalPair = null;
        if (!a.Ready) { EditAgent(a); return; }
        draft.ShareRoles = false;
        if (draft.Seats.RemoveAll(x => x.AgentId == a.Id) == 0)
        {
            if (draft.Seats.Count >= 6) { Notify(T("最多同时选择 6 个成员。", "Select up to six members.")); return; }
            draft.Seats.Add(new Seat(a.Id, a.Role));
        }
        Draw(true);
    }
    private UIElement Roster()
    {
        var choices = sample ? prefs.Agents.Where(a => a.Local).ToList() : MemberOrder().ToList();
        var list = Col();
        var scroll = Scroll(list);
        scroll.MaxHeight = 280;
        UIElement MemberRow(Agent member)
        {
            bool on = draft.Seats.Any(s => s.AgentId == member.Id), ready = member.Ready;
            var tuned = DraftAgent(member);
            var info = (tuned.ForTask ? T("本次", "Task") : member.Transport) + " · " +
                (tuned.Effort.Length > 0 ? ModelOptions.Label(tuned.Effort) + " · " : "") + ShortModelName(tuned);
            var desc = member.Local ? member.Transport : ready ? info : member.Transport + "  ·  " + T("待接入", "Set up");
            string label = MemberLabel(member);
            UIElement heading = Txt(label, 13.5, Ink, true);
            if (prefs.Starred.Contains(member.Id) && !member.Local)
                heading = Spread(Row(Symbol("\uE735", 11, "#AD6B04"), X(4)), heading, true);
            var text = Col(heading, Txt(desc, 11.5, ready && !member.Local ? Violet : Muted));
            var left = Spread(Row(Avatar(member, 34), X(10)), text, true);
            var choice = Click(Spread(left, ready ? CheckMark(on) : Symbol("\uE76C", 12, Muted)), () => Toggle(member), on ? "#F4F2FF" : White, Clear, 9, 9);
            choice.ToolTip = label + " · " + (ready ? T("切换选中状态", "Toggle selection") : T("配置连接", "Configure connection")) +
                (ready && !member.Local ? "\n" + T("请求模型  ", "Requested model  ") + RequestLabel(tuned) : "");
            AutomationProperties.SetName(choice, $"{label} {desc}");
            choice.Margin = new Thickness(0, 0, 0, 2);
            return ready && !member.Local ? Spread(choice, TuneButton(member)) : choice;
        }
        void Render(bool reset)
        {
            list.Children.Clear();
            foreach (var member in choices.Where(m => sample || Accepts(rosterFilter, m))) list.Children.Add(MemberRow(member));
            if (list.Children.Count == 0)
                list.Children.Add(Box(Txt(T("此筛选下没有成员。请清除筛选或添加成员。", "No members here. Clear filters or add an agent."), 12.5, Muted, false, true), Light, 9, 12, Clear));
            if (reset) scroll.ScrollToTop();
        }
        Render(false);
        if (!sample)
        {
            double offset = rosterFilter.Offset;
            if (offset > 0) scroll.ScrollToVerticalOffset(offset);
            scroll.ScrollChanged += (_, e) =>
            {
                if (e.OriginalSource == scroll && e.VerticalChange != 0) rosterFilter.Offset = e.VerticalOffset;
            };
        }
        var tools = Row();
        if (!sample)
        {
            if (draft.Seats.Count > 0)
            {
                var tune = Btn(T("模型设置", "Models"), () => Safe(() => TuneTeam()), style: "link", small: true);
                tune.ToolTip = T("一次设置本次所有成员的模型与推理强度", "Set the model and effort for each participant at once");
                tune.Padding = new Thickness(5, 5, 5, 5);
                tools.Children.Add(tune);
            }
            tools.Children.Add(IconBtn("\uE710", T("添加成员", "Add member"), () => EditAgent(null), "soft"));
        }
        var heading = Spread(Row(Txt(T("参与成员", "Members"), 15, Ink, true), X(7), Pill($"{draft.Seats.Count} / 6")), tools);
        heading.Margin = new Thickness(5, 0, 4, 0);
        bool search = !sample && (choices.Count > 5 || choices.Any(a => a.Ready) ||
            rosterFilter.Query.Length > 0 || rosterFilter.Group != MemberGroup.All);
        var roster = Col(heading, Space(11));
        if (search)
        {
            roster.Children.Add(MemberSearch(rosterFilter, () => Render(true), true));
            roster.Children.Add(Space(9));
        }
        roster.Children.Add(scroll);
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
        if (!sample && !ManagedDraft)
        {
            var options = prefs.Agents.Where(a => !a.Local && a.Ready).ToList();
            var labels = options.Select(a => a.Label).Prepend(T("仅保留独立结果", "Keep individual results")).ToArray();
            int pick = options.FindIndex(a => a.Id == draft.Lead) + 1;
            if (pick == 0) draft.Lead = "";
            var lead = Pick(labels, pick, i => { draft.Lead = i == 0 ? "" : options[i - 1].Id; Draw(true); }, T("汇总成员", "Synthesis by"));
            panel.Children.Add(Labeled(T("最终汇总", "Final synthesis"), lead)); panel.Children.Add(Space(15));
        }
        bool serial = !ManagedDraft && draft.Mode == Flow.Relay;
        var limit = Pick(Enumerable.Range(1, 6).Select(n => n.ToString()), serial ? 0 : draft.Limit - 1, i => draft.Limit = i + 1, T("并发上限", "Concurrency"));
        limit.Width = 73; limit.IsEnabled = !serial;
        panel.Children.Add(Spread(Txt(T("并发上限", "Concurrency"), 13, Muted, true), limit));
        panel.Children.Add(Space(10));
        var history = StoragePicker(draft.Storage, mode => draft.Storage = mode, "SessionStorage");
        panel.Children.Add(Spread(Txt(T("记录方式", "History"), 13, Muted, true), history));
        if (!sample)
        {
            panel.Children.Add(Space(8));
            panel.Children.Add(Btn(T("项目验收规则", "Project rules"), () => Safe(() => RuleMenu(drafting: true)), "\uE73E", "link", true));
        }
        if (!sample && !ManagedDraft && (draft.Mode != Flow.Parallel || draft.Lead.Length > 0))
        {
            var explanation = T("每次转交前检查接收方与答复，确认后才继续。", "Check the recipients and answers before each handoff.");
            var box = new CheckBox
            {
                Name = "ConfirmHandoffs", IsChecked = draft.ConfirmHandoffs, Content = T("转交答复前暂停", "Pause before sharing"),
                ToolTip = explanation, FontSize = 13,
                Foreground = Paint(Ink), VerticalContentAlignment = VerticalAlignment.Center,
                Cursor = System.Windows.Input.Cursors.Hand
            };
            AutomationProperties.SetAutomationId(box, box.Name);
            AutomationProperties.SetHelpText(box, explanation);
            box.Click += (_, _) => draft.ConfirmHandoffs = box.IsChecked == true;
            panel.Children.Add(Space(12)); panel.Children.Add(box);
        }
        return Box(panel, White, 14, 17);
    }
    private UIElement ComposeFooter()
    {
        var count = draft.Seats.Count * (draft.Mode == Flow.Review ? 2 : 1) + (draft.Lead.Length > 0 ? 1 : 0);
        bool noConnections = !sample && !prefs.Agents.Any(a => !a.Local && a.Ready);
        string detail = sample ? T("仅本机运行，无需密钥", "Local only · No key") :
            noConnections ? T("配置连接不会直接发送任务", "Setup does not send your task") :
            ManagedDraft ? draft.Seats.Count < 2 ? T("请至少选择两位成员", "Select at least two agents") :
                HoldDelegation ? T("仅规划 · 后续逐步确认", "Plan first · Review each step") :
                    T($"一次确认 · 自动执行至汇总 · 最多 {draft.Seats.Count + 3} 次", $"One approval · Up to {draft.Seats.Count + 3} calls") :
            T($"预计调用 {count} 次 · 发送前确认", $"{count} planned calls · Confirm first");
        bool busy = queue.Busy;
        var go = Btn(busy ? T("加入队列", "Add to queue") : sample ? T("运行本地示例", "Run offline") :
            noConnections ? T("接入首个 Agent", "Connect an agent") : T("开始协作", "Start session"),
            RequestRun, busy ? "\uE916" : noConnections ? "\uE710" : "\uE768", "main");
        go.Name = "StartSession"; go.Height = 43; go.MinWidth = 152; go.ToolTip = "Ctrl+Enter";
        var buttons = Row();
        if (busy)
        {
            buttons.Children.Add(Btn(T("查看队列", "View queue"), ShowQueue, "\uE8FD", "soft"));
            buttons.Children.Add(X(10));
        }
        else if (!sample && !noConnections)
        {
            var verify = Btn(T("验证成员", "Test an agent"), PickTestAgent, "\uE9D9", "soft");
            verify.Height = 43; buttons.Children.Add(verify); buttons.Children.Add(X(10));
        }
        else if (!busy && !sample && noConnections)
        {
            buttons.Children.Add(Btn(T("试用本地示例", "Try offline"), () => SampleMode(true), "\uE768", "soft"));
            buttons.Children.Add(X(10));
        }
        buttons.Children.Add(go);
        var line1 = queue.Paused ? T($"后续暂停 · {queue.Count} 项排队", $"On hold · {queue.Count} queued") :
            busy ? T($"正在协作 · {queue.Count} 项排队", $"Running · {queue.Count} queued") : sample ? T("本地示例", "Offline demo") :
            noConnections ? T("尚未配置成员", "No agents configured") :
            ManagedDraft ? T($"主控协作   ·   {draft.Seats.Count} 位成员", $"Coordinator   ·   {draft.Seats.Count} selected") :
            draft.Mode.Caption() + T($"   ·   {draft.Seats.Count} 位成员", $"   ·   {draft.Seats.Count} selected");
        var nextStep = Txt(active != null ? SessionLabel(active) : queue.Paused ?
            T("在队列中选择继续后才会启动", "Resume the queue to start") : detail, 12, Muted);
        if (!busy && !sample && !noConnections && composer is { } input)
        {
            void HintNext()
            {
                var note = string.IsNullOrWhiteSpace(input.Text) ? T("下一步，写下共同任务", "Next, enter the shared brief") :
                    draft.Seats.Count == 0 ? T("下一步，勾选参与成员", "Next, choose participants") : detail;
                nextStep.Text = note; nextStep.ToolTip = note;
            }
            refreshDraftHint = HintNext;
            HintNext();
        }
        var status = Col(Txt(line1, 14, Ink, true), Space(2), nextStep);
        var bar = Spread(status, buttons);
        bar.Margin = new Thickness(29, 12, 29, 12);
        return new Border { Child = new Border { Child = bar, MaxWidth = 1250 },
            BorderThickness = new Thickness(0, 1, 0, 0), BorderBrush = Paint(BorderColor), Background = Paint(White) };
    }
    private void PickTestAgent()
    {
        var available = DraftRoster().Where(x => !x.Local && x.Ready)
            .OrderByDescending(a => draft.Seats.Any(s => s.AgentId == a.Id)).ToArray();
        if (available.Length == 0) { Go(View.Agents); return; }
        void ReviewTests(IReadOnlyList<Agent> targets, int limit)
        {
            if (CheckDraftLevels(targets.Select(a => a.Id))) CheckConnections(targets, draft.Storage, limit);
        }
        if (available.Length == 1) { ReviewTests(available, 1); return; }
        var list = Col(Txt(T("选择要检查的连接。下一步会显示验证指令，确认后才发送。",
            "Choose the connections to check. Review the test requests before sending."), 13, Muted, false, true));
        var team = draft.Seats.Select(s => byId.GetValueOrDefault(s.AgentId)).OfType<Agent>().Select(DraftAgent).ToList();
        if (team.Count >= 2 && team.Count == draft.Seats.Count && team.All(a => a.Ready && !a.Local))
        {
            list.Children.Add(Space(12));
            list.Children.Add(Btn(T($"验证已勾选的 {team.Count} 位成员", $"Test {team.Count} selected agents"),
                () => ReviewTests(team, !ManagedDraft && draft.Mode == Flow.Relay ? 1 : draft.Limit), "\uE716", "soft"));
        }
        foreach (var agent in available)
        {
            string model = RequestLabel(agent);
            var label = Spread(Row(Avatar(agent, 35), X(12)), Col(Txt(agent.Label, 14, Ink, true), Txt(Method(agent.Kind) + "  ·  " + model, 12, Muted)), true);
            var choice = Click(Spread(label, Symbol("\uE76C", 12, Violet)), () => ReviewTests([agent], 1), py: 11);
            AutomationProperties.SetName(choice, agent.Label);
            list.Children.Add(Space(9)); list.Children.Add(choice);
        }
        Modal(T("验证成员", "Test an agent"), list, Buttons(Btn(T("取消", "Cancel"), CancelDialog, style: "quiet")));
    }
    private void RequestRun() => Safe(() =>
    {
        if (!sample && !prefs.Agents.Any(a => !a.Local && a.Ready)) { EditAgent(null); return; }
        if (string.IsNullOrWhiteSpace(draft.Text)) { composer?.Focus(); Notify(T("请先输入共同任务。", "Enter your task.")); return; }
        if (!sample && !CheckDraftLevels()) return;
        if (ManagedDraft)
        {
            ReviewDelegation(); return;
        }
        var r = ManualSession();
        if (r.Offline) { Start(r); return; }
        bool enqueue = queue.Busy;
        ConfirmSend(r, r.Parts, enqueue ? T("加入任务队列", "Queue this session") : T("确认本次协作", "Confirm session"),
            enqueue ? T("确认排队", "Queue session") : T("确认发送", "Send"), () => Start(r),
            enqueue && !queue.Paused ? T("确认后按顺序自动开始。若已有空位则立即发送。排队期间可以撤回，退出程序后不会自动续发。",
                "Starts in order after confirmation, immediately if idle. You can withdraw before it starts. Exiting the app cancels the queue.") : null,
            editFolder: true);
    });
    private void ConfirmSend(Session r, IReadOnlyList<Part> steps, string title, string action, Action send, string? note = null,
        AnswerSlice[]? selection = null, Action? back = null, bool editFolder = false, UIElement? planActions = null)
    {
        if (!ModelChoice.Valid(r) || steps.Count == 0 || steps.Any(p =>
                !byId.TryGetValue(p.AgentId, out var member) || member.Local || !r.ModelFor(member).Ready))
            throw new InvalidOperationException(T("请检查接收成员的连接。", "Check the recipient connections."));
        var targets = steps.Select(p => byId[p.AgentId]).DistinctBy(a => a.Id).ToList();
        bool planning = r.Coordinator != null && steps.Any(p => p.Phase == Phase.Planning);
        bool filePlanning = r.Project?.Led == true && steps.Any(p => p.Phase == Phase.Planning);
        if (planning && r.AutoDispatch) targets = r.Coordinator!.Team.Select(m => byId[m.Id]).ToList();
        if (filePlanning && r.AutoDispatch) targets = r.Project!.Team.Select(m => byId[m.Id]).ToList();
        targets = targets.Select(r.ModelFor).ToList();
        var reviewed = targets.Select(a => a with { }).ToArray();
        var available = steps.SelectMany(p => Conductor.Sources(r, p)).Where(p => p.Status == Step.Done).Distinct().ToList();
        var inputs = AnswerSlice.ResolveAll(available, selection);
        string verify = steps.Count == 1 ? T("本次仅发送一条随机验证指令，可能产生费用。不会附带当前草稿、分工或历史答复。",
            "One short verification request may incur a charge. Your draft, roles and earlier answers are excluded.") :
            T($"共 {steps.Count} 次调用，并发上限 {r.Limit}。每人收到独立的随机码，不附带草稿、分工或其他答复。可能产生费用。",
                $"{steps.Count} calls, up to {r.Limit} at once. Each receives its own code. Drafts, roles and other replies are excluded. Charges may apply.");
        var lines = Col(Txt(r.Probe ? verify : (planning || filePlanning) && r.AutoDispatch ?
            T("以下成员可能收到任务全文、分工和依赖答复。实际调用可能产生费用。", "The following team may receive the brief, assignments and upstream replies. Charges may apply.") :
            r.Repair is { Editing: true } ? T("确认后只调用原出图成员一次，可能产生费用。", "One call to the original agent after confirmation. Charges may apply.") :
            T($"共 {steps.Count} 步。以下成员将收到任务全文和文本附件，可能产生费用。",
            $"{steps.Count} step(s). These members receive the brief and attached text. Charges may apply."), 14, Ink, false, true), Space(12));
        void Notice(string text, string color)
        {
            lines.Children.Add(Txt(text, 13, color, false, true)); lines.Children.Add(Space(10));
        }
        if (queue.Paused)
            Notice(T("队列已暂停。确认后会排在队尾，继续队列后才会启动。", "Queue paused. Confirm to join the end of the queue. Calls will wait until you resume."), Violet);
        if (planning)
        {
            lines.Children.Add(Box(Readable(r.Text, 14, 90), Light, 10, 12, Clear));
            lines.Children.Add(Space(10));
        }
        if (note != null) Notice(note, Violet);
        if (r.Repair is { } repair)
        {
            if (repair.Editing)
            {
                Notice(RevisionScope(repair.Action), Ink);
                if (repair.InputFrame() is { } frame)
                {
                    lines.Children.Add(new Image { Name = "ReviewedArtwork", Source = frame.Picture, MaxHeight = 195 });
                    lines.Children.Add(Space(8));
                    Notice(T("请核对参考图中的隐私信息。接收方需支持看图，发送失败不会自动改用文字重发。",
                        "Check for private details. The selected model needs vision support. There is no automatic text fallback."), Red);
                    if (targets[0].Kind == Adapter.Codex)
                        Notice(T("Codex 会通过临时 PNG 接收参考图，文件在关闭后删除。", "Codex receives a temporary PNG deleted on close."), Muted);
                }
            }
            lines.Children.Add(new Expander
            {
                Header = T("查看将附带的上次答复", "Review previous reply"),
                Content = PagedText(repair.Previous, 13, 180)
            });
            lines.Children.Add(Space(9));
        }
        if (planning)
        {
            if (planActions != null)
            {
                lines.Children.Add(planActions);
                lines.Children.Add(Space(9));
            }
            lines.Children.Add(PlanningTeam(r.Coordinator!, targets));
        }
        CheckBox? blind = null;
        if (UserFeedback.CanPrepare(r))
        {
            blind = new CheckBox
            {
                Name = "BlindReview", IsChecked = false, VerticalContentAlignment = VerticalAlignment.Center,
                Content = T("隐藏署名，按随机顺序盲选答复", "Blind review in random order")
            };
            AutomationProperties.SetAutomationId(blind, blind.Name);
            lines.Children.Add(blind); lines.Children.Add(Space(5));
            Notice(T("同一指令，每人一次。盲选只记录偏好，答复本身可能透露身份。固定分配基线为本次首位成员。模型成本和实际权限可能不同。",
                "One identical prompt per member. Review records a preference. Replies may identify authors. The first member is the fixed baseline. Costs and permissions may differ."), Muted);
        }
        if (!r.Probe && r.Text.Length > 35_000 && steps.Any(p => Conductor.Sources(r, p).Count == 0 &&
            Conductor.BuildPrompt(r, p).Length > TextLimits.AutoPrompt))
            Notice(T("编码后的完整指令超过 24 万字符。请检查模型的上下文上限与费用。",
                "The serialized prompt exceeds 240,000 characters. Check context limits and cost."), "#905018");
        if (selection != null)
        {
            int count = inputs.Sum(x => x.Text.Length);
            Notice(T($"当前提交只含选中的 {inputs.Count} 份答复内容，共 {count:N0} 字符，另有任务和分工。较长指令可能增加费用。请核对下方内容。",
                $"Selected replies {inputs.Count} · {count:N0} characters, plus the brief and instructions. Longer prompts may cost more. Check the material below."), "#905018");
        }
        var wait = r.Project?.Budget ?? r.Waiting ?? WaitPolicy.From(prefs);
        if (r.Project == null && steps.Any(p => p.Latest?.Issue == CallIssue.Timeout))
        {
            wait = wait with { Mode = WaitMode.Notify };
            Notice(T("上次达到时限。本次重试预选「仅提醒，继续等待」。请先核对上游记录，避免重复计费。",
                "A previous call timed out. This retry defaults to reminders only. Check upstream activity to avoid duplicate charges."), "#905018");
        }
        else if (steps.Any(p => p.Latest is { End: CallEnd.Interrupted } or
            { Submitted: not null, End: CallEnd.Cancelled or CallEnd.Failed }))
            Notice(T("上次调用可能已在远端执行。请核对原会话或请求编号，确认需要再次发送，避免重复计费。",
                "The previous request may have run remotely. Check its session or request ID before sending again to avoid duplicate charges."), "#905018");
        if (r.Project is { } plan)
        {
            if (plan.Led)
            {
                if (filePlanning)
                {
                    Notice(T("主控会收到候选姓名。", "The lead receives the candidates' names.") +
                        (r.AutoDispatch ? T("本次授权包含以下全部候选。", " All listed candidates are authorized for this run.") :
                            T("本次只授权主控规划。", " Only planning is authorized now.")), Violet);
                    foreach (var (member, i) in plan.Team.Select((member, i) => (member, i)))
                        Notice((i == 0 ? T("主控  ", "Lead  ") : "#" + i + "  ") + member.Name, Ink);
                }
                Notice(T("所有接收者都能看到所选文件全文。执行者只接收本人的分工，整合时主控接收各分工和最新建议。转交含失败类型与未通过数量。返工只附本人原答复。",
                    "All recipients see the full files. Workers see their own assignments. The lead receives assignments and latest proposals for integration. Handoffs include failure categories and counts. Revisions include only the author's prior answer."), Muted);
            }
            Notice(T($"每次调用固定 {plan.Seconds} 秒。发送下列文件、任务和已列出的转交材料。验收条件留在本机。",
                $"Each call has {plan.Seconds} seconds. Shares the files, brief and any listed handoffs. Test expectations stay local."), Violet);
            lines.Children.Add(ProjectFileList(plan.Files));
            if (plan.Prices != null) lines.Children.Add(PriceDetails(plan));
            Notice(T("每位成员使用单独的临时副本。原项目需在验收后另行确认才能写回。",
                "Each participant gets a separate temporary copy. Writing to the original project needs another confirmation."), Muted);
            if (plan.Verifier is { } verifier)
            {
                lines.Children.Add(Box(ToolSummary(verifier), Light, 10, 11, Clear));
                lines.Children.Add(Space(9));
                Notice(T("本机验收程序可能执行候选代码。只授权你信任的程序和参数。验收输出仅在本机保留，最多保存开头 8 KiB。",
                    "The verifier may execute proposed code. Approve only tools and arguments you trust. The first 8 KiB of output stay local."), Red);
            }
        }
        else lines.Children.Add(Box(WaitPicker(wait, "Run", value => wait = value), Light, 10, 11, Clear));
        lines.Children.Add(Space(12));
        if (r.Temporary)
            Notice(T("临时会话不写入 TaskChoir 历史。外部工具和服务可能保留记录。", "TaskChoir will not save this session. External services and tools may retain it."), Violet);
        else if (r.Storage == HistoryMode.Encrypted)
            Notice(T("本机任务记录将使用当前 Windows 账户加密。外部服务仍可读取发送内容。", "TaskChoir encrypts history for this Windows account. Recipients can read sent content."), Violet);
        else Notice(T("任务和答复会以明文保存在记录目录中。", "The brief and answers will be saved in plain text in your history folder."), Muted);
        foreach (var a in targets.Where(_ => !planning))
        {
            string address = a.IsApi ? new Uri(a.Host).Authority : a.Location;
            string model = RequestLabel(a);
            lines.Children.Add(Txt(a.Label + "   ·   " + T("请求模型 ", "Requested model ") + model, 13, Ink, true, true));
            lines.Children.Add(Txt(address, 12, Muted, false, true));
            if (r.Probe)
            {
                var challenge = steps.Single(p => p.AgentId == a.Id);
                lines.Children.Add(Space(5));
                lines.Children.Add(Box(Readable(Conductor.BuildPrompt(r, challenge), 13, 105), Light, 10, 10, Clear));
                lines.Children.Add(Space(10)); continue;
            }
            foreach (var p in steps.Where(p => p.AgentId == a.Id))
            {
                string step = p.Phase == Phase.Planning ? T("分析目标并安排分工", "Plan and assign the work") :
                    p.Role.Length > 0 ? p.Role : T("完成共同任务", "Complete the brief");
                lines.Children.Add(Txt(p.Phase.Caption() + "  ·  " + step, 12.5, Ink, false, true));
                if (ProjectLeader.OwnsFiles(r, p))
                    lines.Children.Add(Txt(T("可修改  ", "May edit  ") + string.Join(" / ", ProjectLeader.Paths(r, p)), 12.5, Violet, false, true));
                if (p.Dispatch is { } order && !planning)
                    lines.Children.Add(Txt(T("分工偏好  ", "Role preference  ") + r.Coordinator!.Team[order.Slot].Brief +
                        T("   ·   来源 ", "   ·   Inputs ") + RequirementVersion.Inputs(order.Inputs), 12.5, Muted, false, true));
            }
            lines.Children.Add(Space(9));
        }
        bool laterClient = planning && targets.All(a => a.IsApi) && UsesClient(r);
        if (targets.Any(a => !a.IsApi) || laterClient)
        {
            var heading = Txt(laterClient ? T("后续本机成员的工作目录", "Working folder for later local steps") :
                r.Probe ? T("验证工作目录", "Test working folder") : T("工作目录", "Working folder"), 13, Ink, true);
            lines.Children.Add(editFolder ? Spread(heading, Btn(T("更改目录", "Change working folder"), () =>
            {
                CloseDialog();
                EditWorkingFolder(false);
            }, style: "link", small: true)) : heading);
            lines.Children.Add(Txt(r.Project == null ? r.Folder : T("每次调用单独创建临时目录", "Fresh temporary directory for each call"), 13, Violet, true, true));
            if (r.Probe) lines.Children.Add(Txt(T("验证使用独立工作区，不进入你的项目目录。",
                "Tests use a separate workspace outside your selected project."), 12, Muted, false, true));
            lines.Children.Add(Txt(T("本机客户端沿用自身权限，工作目录不能隔离文件。请仅使用可信程序和目录。", "Local clients keep their own permissions. The folder is not a sandbox. Use trusted tools only."), 12, Red, false, true));
        }
        else if (r.Project == null && !r.Offline)
            Notice(T("本次仅调用 API，不使用本地工作目录。", "Only API calls are included in this step. No local working folder is used."), Muted);
        if (r.Project == null && r.Coordinator == null && (r.Flow != Flow.Parallel || r.Parts.Any(p => p.Phase == Phase.Synthesis)))
            Notice(r.ConfirmHandoffs
                ? T("每一轮转交前都会暂停。只有确认过的步骤会收到前序答复。", "Each handoff pauses until you approve its recipients.")
                : T("接力、复核或汇总通常自动转交。单份答复超过 6 万字符或组合指令超过 24 万字符时会暂停核对。",
                    "Relay, review and synthesis normally share earlier outputs. Replies over 60,000 or prompts over 240,000 characters pause for review."), Violet);
        if (!r.Probe && !planning) lines.Children.Add(Box(Readable(r.Text, 13, 105), Light, 10, 10, Clear));
        if (!r.Probe && r.Project == null)
        {
            lines.Children.Add(Space(8));
            lines.Children.Add(PromptPreview(r, steps, selection));
        }
        foreach (var (entry, shared) in inputs)
        {
            lines.Children.Add(Space(8));
            var slice = selection?.FirstOrDefault(s => s.PartId == entry.Id);
            string span = slice == null ? "" : $"  ·  {slice.Start + 1:N0}–{slice.Start + slice.Length:N0}";
            lines.Children.Add(new Expander
            {
                Header = Txt(T("转交内容", "Shared answer") + "  ·  " + entry.Name + "  ·  " + entry.Phase.Caption() + span, 13, Ink, true, true),
                Content = Box(PagedText(ProjectLeader.OwnsFiles(r, entry) && steps.Any(p => p.Phase == Phase.Synthesis) ?
                    string.Join(" / ", ProjectLeader.Paths(r, entry)) + "\n" + entry.Role + "\n\n" + shared :
                    r.Coordinator == null ? shared :
                    T("分工  ", "Assignment  ") + entry.Role + "\n\n" + shared, 13, 220), Light, 10, 10, Clear)
            });
        }
        var footer = Col();
        CheckBox? native = null;
        if (r.Repair?.ReferencePng == null && targets.Any(a => a.Kind is Adapter.Codex or Adapter.Claude))
        {
            bool plain = r.Storage == HistoryMode.Plain;
            native = new CheckBox
            {
                Name = "KeepNativeHistory", IsEnabled = plain,
                IsChecked = plain && (!prefs.DisableNativeDefault && r.Repair == null && r.Revision == null &&
                    r.Parts.All(p => p.Status == Step.Queued) || r.KeepClientHistory),
                Content = T("允许 Codex / Claude Code 保留原生会话", "Allow Codex / Claude Code to keep native sessions")
            };
            footer.Children.Add(native); footer.Children.Add(Space(6));
            footer.Children.Add(Txt(plain
                ? T("客户端可能另存任务和答复。删除工作台记录不会删除客户端副本。", "Clients may store separate transcripts that survive deletion from TaskChoir.")
                : T("加密或临时会话会关闭这两个客户端的原生会话保存。", "Native session storage for these two clients is disabled in encrypted or temporary mode."), 12, Muted, false, true));
            footer.Children.Add(Space(12));
        }
        if (targets.Any(a => a.IsAcp))
            Notice(T("ACP 客户端自行管理会话，能否在客户端历史中查看取决于其实现。", "ACP clients manage their own session history and may not expose it in their UI."), Muted);
        var accept = Btn(action, () => Safe(() =>
        {
            if (reviewed.Any(a => !byId.TryGetValue(a.Id, out var current) || r.ModelFor(current) != a))
                throw new InvalidOperationException(T("连接已更改，请重新核对接收方。", "A connection changed. Review the recipients again."));
            if (r.Project == null && targets.Any(a => !a.IsApi)) Store.RequireFolder(r.Folder);
            if (blind?.IsChecked == true) UserFeedback.Prepare(r);
            if (native != null) r.KeepClientHistory = native.IsChecked == true;
            r.Waiting = wait;
            if (r.Project != null)
                ProjectRun.Authorize(r, steps, r.Parts.All(p => p.Status == Step.Queued && p.Calls.Count == 0));
            CloseDialog(); send();
        }), style: "main");
        var approvals = new List<CheckBox>();
        void Require(CheckBox check)
        {
            approvals.Add(check);
            accept.IsEnabled = false;
            void Update(object? _, RoutedEventArgs __) => accept.IsEnabled = approvals.All(c => c.IsChecked == true);
            check.Checked += Update;
            check.Unchecked += Update;
            footer.Children.Add(check); footer.Children.Add(Space(10));
        }
        if (r.Project?.Verifier != null)
            Require(new CheckBox { Name = "VerifierConsent", Content = T("已核对程序与参数，授权本次受限执行",
                "I reviewed the verifier and authorize this restricted run") });
        if (TaskPreview.WarnAboutContent(r, steps, inputs, filePlanning))
        {
            var check = new CheckBox { Name = "SensitiveAcknowledged", Content = T("已核对内容，仍要发送", "I reviewed the text and still want to send it"), VerticalContentAlignment = VerticalAlignment.Center };
            footer.Children.Add(Txt(T("发现疑似密钥或密码。建议取消并移除敏感内容。", "Possible key or password detected. Cancel to remove it first."), 13, Red, true, true));
            footer.Children.Add(Space(8)); Require(check);
        }
        footer.Children.Add(Buttons(Btn(T("取消", "Cancel"), CancelDialog, style: "quiet"), accept));
        Modal(title, lines, footer, 580, back);
    }
}
