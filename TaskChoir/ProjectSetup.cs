using Microsoft.Win32;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using static TaskChoir.Ui;
using static TaskChoir.Words;

namespace TaskChoir;

internal sealed partial class Workbench
{
    private sealed class ProjectDraft
    {
        internal required string Folder, Brief;
        internal required Agent[] Members;
        internal List<SourceFile> Files = [];
        internal List<FileRule> Checks = [];
        internal bool Repair, Temporary, Dispatch;
        internal string? Lead;
        internal int Minutes = 10;
        internal int FocusFile;
        internal ProjectPrices? Prices;
        internal ProjectDecision? Decision;
        internal Agent[] Selected => Decision == null ? Members :
            Members.Where(a => Decision.SelectedRoutes.Contains(Participant.Fingerprint(a))).ToArray();
        internal FileTest Kind;
        internal string Expected = "", Pointer = "";
        internal VerifierSpec? Verifier;
        internal ProjectSource? Origin;
        internal int Limit;
    }

    private void BeginProject()
    {
        if (sample || string.IsNullOrWhiteSpace(draft.Text))
            throw new InvalidOperationException(T("请先填写项目目标。", "Describe the project goal first."));
        if (draft.Seats.Count == 0 || draft.Seats.Any(s => !byId.TryGetValue(s.AgentId, out var a) || a.Local || !a.Ready))
            throw new InvalidOperationException(T("请先选择至少一位已接入的成员。", "Select at least one configured member first."));
        ChooseProjectFiles(new ProjectDraft
        {
            Folder = draft.Folder, Brief = draft.Text, Temporary = draft.Storage == HistoryMode.Temporary,
            Limit = draft.Limit,
            Members = draft.Seats.Select(s => DraftAgent(byId[s.AgentId])).ToArray()
        });
    }

    private static StackPanel ProjectFileList(IEnumerable<SourceFile> files, Action<SourceFile>? remove = null)
    {
        var list = Col();
        foreach (var file in files)
        {
            string scope = file.Editable ? T("可修改", "Editable") : T("参考", "Reference");
            var preview = new Expander
            {
                Header = Txt($"{scope}   ·   {file.Path}    {file.Text.Length:N0} " + T("字符", "chars"), 13, file.Editable ? Ink : Muted, true, true)
            };
            preview.Expanded += (_, _) =>
            {
                preview.Content ??= Col(Space(7), Txt("SHA-256  " + file.Digest, 11.5, Muted, false, true), Space(6),
                    PagedText(file.Text, 12.5, 150));
            };
            list.Children.Add(remove == null ? preview : Spread(preview, IconBtn("\uE711", T("移除 ", "Remove ") + file.Path, () => remove(file))));
            list.Children.Add(Space(8));
        }
        return list;
    }

    private void ChooseProjectFiles(ProjectDraft work)
    {
        var root = Txt(work.Folder, 12, Muted, false, true);
        var rows = Col();
        var summary = Txt("", 13, Violet, true, true);
        var next = Btn(T("设置验收条件", "Set checks"), () => Safe(() =>
        {
            var files = work.Files.ToArray();
            if (!ProjectFiles.Shape(files)) throw ProjectFiles.Invalid();
            ProjectFiles.Verify(work.Folder, files);
            ConfigureChecks(work);
        }), style: "main");
        void Refresh()
        {
            int editable = work.Files.Count(f => f.Editable);
            next.IsEnabled = editable > 0;
            root.Text = work.Folder;
            rows.Children.Clear();
            summary.Text = T($"已选 {work.Files.Count} 个文件    ·    可改 {editable} 个    ·    共 {work.Files.Sum(f => f.Text.Length):N0} 字符",
                $"{work.Files.Count} selected    ·    {editable} editable    ·    {work.Files.Sum(f => f.Text.Length):N0} characters");
            rows.Children.Add(ProjectFileList(work.Files, file =>
            {
                work.Files.Remove(file);
                work.Checks.RemoveAll(t => t.Path == file.Path);
                work.FocusFile = 0;
                Refresh();
            }));
        }
        void PickRoot()
        {
            var dialog = new OpenFolderDialog { Title = T("选择项目目录", "Choose project folder"), InitialDirectory = work.Folder };
            if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
            string folder = ProjectFiles.Root(dialog.FolderName);
            if (folder == work.Folder) return;
            void ReplaceFolder()
            {
                work.Folder = folder; work.Files.Clear(); work.Checks.Clear(); work.FocusFile = 0;
                ChooseProjectFiles(work);
            }
            if (work.Files.Count == 0) { ReplaceFolder(); return; }
            Modal(T("更换项目目录？", "Change project folder?"),
                Txt(T("更换会清空本次选择的文件和检查条件。磁盘内容不变。", "Changing folders clears this selection and these checks. Files on disk stay unchanged."), 14, Ink, false, true),
                Buttons(Btn(T("取消", "Cancel"), CancelDialog, style: "quiet"), Btn(T("更换目录", "Change folder"), ReplaceFolder, style: "main")),
                cancel: () => ChooseProjectFiles(work));
        }
        void AddFiles(IEnumerable<string> paths, bool editable)
        {
            string folder = ProjectFiles.Root(work.Folder);
            var selected = work.Files.ToList();
            foreach (string path in paths)
            {
                if (selected.Count >= ProjectFiles.MaxCount) throw ProjectFiles.Invalid();
                var relative = Path.GetRelativePath(folder, Path.GetFullPath(path, folder)).Replace('\\', '/');
                var file = ProjectFiles.Read(folder, relative, editable);
                if (selected.Any(f => f.Path.Equals(file.Path, StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidOperationException(T("文件已选择。请先移除，再更换权限。", "Already selected. Remove the file to change its scope."));
                selected.Add(file);
            }
            var sorted = selected.OrderBy(f => f.Path, StringComparer.Ordinal).ToArray();
            if (!ProjectFiles.Shape(sorted, requireEditable: false)) throw ProjectFiles.Invalid();
            work.Files = sorted.ToList();
            work.Folder = folder;
            work.FocusFile = 0;
            Refresh();
        }
        void Browse(bool editable)
        {
            var picker = new OpenFileDialog { InitialDirectory = work.Folder, Multiselect = true, CheckFileExists = true,
                Title = editable ? T("选择可修改文件", "Select editable files") : T("选择只读参考文件", "Select reference files") };
            if (picker.ShowDialog(Window.GetWindow(this)) == true) AddFiles(picker.FileNames, editable);
        }
        void Paste()
        {
            var relative = Input("", T("项目相对路径", "Relative paths"), 9000, true);
            relative.Name = "ProjectPaths"; relative.Height = 130;
            var scope = new CheckBox { Name = "AllowEdits", Content = T("允许为这些文件提出修改", "Allow edits to these files") };
            Modal(T("按路径添加", "Add by path"),
                Col(Txt(work.Folder, 12, Muted, false, true), Space(12), Txt(T("每行一个项目内路径，例如 src/main.cs。", "One path per line, for example src/main.cs."), 13, Ink, false, true),
                    Space(10), relative, Space(12), scope), Buttons(Btn(T("取消", "Cancel"), CancelDialog, style: "quiet"),
                    Btn(T("读取所选文件", "Read selection"), () => Safe(() =>
                    {
                        var paths = relative.Text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                        if (paths.Length == 0 || paths.Any(path => !ProjectFiles.Allowed(path.Replace('\\', '/')))) throw ProjectFiles.Invalid();
                        AddFiles(paths, scope.IsChecked == true);
                        ChooseProjectFiles(work);
                    }), style: "main")), 580, () => ChooseProjectFiles(work));
        }
        Refresh();
        var body = Col(Txt(T("每位接收者都能看到所选文件全文。下一步可独立对比，或指定主控按文件分工。", "Every recipient sees all selected files. Next, compare independent proposals or choose a lead to assign files."),
                13, Muted, false, true), Space(12),
            Txt(string.Join("   ·   ", work.Members.Select(a => a.Label)), 14, Ink, true, true), Space(14),
            Box(Col(Spread(Txt(T("项目目录", "Project folder"), 13, Ink, true), Btn(T("选择目录", "Choose folder"), () => Safe(PickRoot), style: "link", small: true)),
                root), Light, 10, 12, Clear), Space(15),
            Row(Btn(T("可修改文件", "Editable files"), () => Safe(() => Browse(true)), "\uE710", "soft", true), X(6),
                Btn(T("参考文件", "Reference files"), () => Safe(() => Browse(false)), "\uE710", "plain", true), X(7),
                Btn(T("按路径添加", "Add by path"), () => Safe(Paste), style: "link", small: true)), Space(10),
            Txt(T("仅选择你愿意分享的 UTF-8 文件。含参考文件在内，最多 32 个、12 万字符、512 KiB。展开可查看原文。",
                "Select UTF-8 files you agree to share. Up to 32 files, 120,000 characters and 512 KiB including references. Expand to inspect."), 12, Muted, false, true),
            Space(12), summary, Space(8), rows);
        Modal(T("项目验收  ·  1  选择文件", "Project check  ·  1  Select files"), body,
            Buttons(Btn(T("取消", "Cancel"), CancelDialog, style: "quiet"), next), 665);
    }

    private static Session ProjectPreview(ProjectDraft work)
    {
        var selected = work.Selected;
        if (work.Decision != null && selected.Length != work.Decision.SelectedRoutes.Length)
            throw new InvalidOperationException(T("连接已变化。请撤销选队后重新读取。", "Connections changed. Undo the selection and check again."));
        return ProjectRun.Create(work.Brief, work.Folder, work.Files.ToArray(), work.Checks.ToArray(), selected,
            work.Limit, work.Minutes * 60, work.Repair, work.Temporary ? HistoryMode.Temporary : HistoryMode.Encrypted,
            work.Verifier, work.Origin?.Revision, work.Prices?.For(selected), work.Decision, work.Lead, work.Dispatch);
    }

    private void ConfigureChecks(ProjectDraft work)
    {
        var tests = Col();
        var headline = Txt("", 13, Violet, true, true);
        var files = work.Files.ToArray();
        var keys = Pick(files.Select(f => f.Path), work.FocusFile, n => work.FocusFile = n, T("检查文件", "Target file"));
        keys.Name = "ProjectTarget";
        var expected = Input(work.Expected, T("预期内容", "Expectation"), 4000, true);
        expected.Name = "ProjectExpected"; expected.Height = 80;
        expected.TextChanged += (_, _) => work.Expected = expected.Text;
        var pointer = Input(work.Pointer, T("JSON 指针", "JSON pointer"), 512);
        pointer.Name = "ProjectPointer";
        pointer.TextChanged += (_, _) => work.Pointer = pointer.Text;
        var jsonPath = Col(Space(7), Hint(pointer, T("JSON 指针，例如 /items/0/amount", "JSON pointer such as /items/0/amount")));
        var value = Col(Space(8), Hint(expected, T("区分大小写。JSON 值要保留引号或原始类型。", "Case-sensitive. Preserve the JSON value type, including quotes for strings.")));
        void TypeChanged(int n)
        {
            work.Kind = (FileTest)n;
            jsonPath.Visibility = work.Kind == FileTest.JsonValue ? Visibility.Visible : Visibility.Collapsed;
            value.Visibility = work.Kind == FileTest.Json ? Visibility.Collapsed : Visibility.Visible;
        }
        var type = Pick(Enum.GetValues<FileTest>().Select(FileRule.Label), (int)work.Kind, TypeChanged, T("验收条件", "Condition"));
        type.Name = "ProjectCondition";
        TypeChanged((int)work.Kind);
        int[] limits = new[] { 1, 3, 5, 10, 15, 30, 60, 120, work.Minutes }.Distinct().Order().ToArray();
        var teamPanel = Col();
        var revise = new CheckBox { Name = "ProjectRepair", IsChecked = work.Repair };
        var dispatch = new CheckBox { Name = "ProjectDispatch", IsChecked = work.Dispatch, Content =
            T("本次允许自动转交分工和整合材料", "Allow automatic handoffs for this run") };
        var cap = Txt("", 12.5, Muted, false, true);
        var leader = Pick(work.Members.Select(m => T("主控分工  ·  ", "Lead  ·  ") + m.Label)
            .Prepend(T("独立对比，同一任务分别作答", "Independent proposals on the same brief")),
            Array.FindIndex(work.Members, m => m.Id == work.Lead) + 1, index =>
            {
                work.Lead = index == 0 ? null : work.Members[index - 1].Id;
                dispatch.IsChecked = false;
                work.Decision = null;
                UpdateCap(); RenderTeam();
            }, T("文件协作方式", "Project workflow"));
        leader.Name = "ProjectLeader";
        var workflow = Col(Labeled(T("文件协作方式", "Project workflow"), leader), Space(10), dispatch, Space(5));
        if (work.Members.Length < 2) workflow.Visibility = Visibility.Collapsed;
        var budget = Pick(limits.Select(n => n + T(" 分钟", " min")), Array.IndexOf(limits, work.Minutes), i =>
        {
            if (work.Minutes == limits[i]) return;
            work.Minutes = limits[i];
            ResetTeam();
        }, T("固定时限", "Time limit"));
        budget.Name = "ProjectBudget";
        var mode = Pick([T("加密保存，可确认写回", "Encrypted, allow reviewed writes"), T("临时会话，仅预览", "Temporary, preview only")],
            work.Temporary ? 1 : 0, i => work.Temporary = i == 1, T("记录方式", "History"));
        mode.IsEnabled = work.Origin == null;
        mode.Name = "ProjectStorage";
        void UpdateCap()
        {
            work.Repair = revise.IsChecked == true;
            bool led = work.Lead != null;
            dispatch.Visibility = led ? Visibility.Visible : Visibility.Collapsed;
            dispatch.IsEnabled = led;
            work.Dispatch = led && dispatch.IsChecked == true;
            revise.Content = led ? T("分项和整合未通过时，各允许返工一次", "Allow one revision per failed assignment and integration") :
                T("未通过时允许原成员自动返工一次", "Allow one automatic revision per failed proposal");
            int max = work.Selected.Length * (work.Repair ? 2 : 1) + (led ? 1 : 0);
            cap.Text = led ? T($"最多 {max} 次调用，手动重试另计。每个可改文件分给一人，分项只核对所属文件。主控整合后统一验收。",
                $"Up to {max} calls plus manual retries. One owner per editable file. Workers get scoped checks. The lead's integrated proposal gets all checks.") +
                (work.Dispatch ? T("本次可自动推进至验收，写回仍须确认。", " Automatic through verification. Writing still needs approval.") :
                    T("本次只先发给主控，每轮转交都需确认。", " Send only to the lead first. Approve each handoff.")) :
                T($"最多 {max} 次调用。返工只转交本人原答复、失败类型和未通过的数量。手动重试需单独确认。",
                $"Up to {max} calls. Revision shares only that worker's own prior output, failure category and count. Manual retries need separate approval.");
        }
        void ResetTeam()
        {
            bool applied = work.Decision != null;
            work.Decision = null;
            UpdateCap();
            if (applied) RenderTeam(T("验收条件或时限已变，恢复原名单。", "Checks or budget changed. Original roster restored."));
        }
        void RenderTeam(string? message = null)
        {
            teamPanel.Children.Clear();
            if (work.Members.Length < 2 || work.Lead != null) return;
            teamPanel.Children.Add(Space(8));
            var names = string.Join("、", work.Selected.Select(a => a.Label));
            var roster = Col(Txt(message ?? (work.Decision == null ? T("当前名单", "Selected members") : T("已采用历史建议", "History selection")),
                12.5, work.Decision == null && message == null ? Muted : Violet, true, true), Space(5),
                Txt(names, 13, Ink, false, true));
            var action = work.Decision == null ?
                Btn(T("按历史选队", "Team advice"), () => Safe(() => ChooseByHistory(work)), style: "soft", small: true) :
                Btn(T("撤销选队", "Undo selection"), () => { work.Decision = null; UpdateCap(); RenderTeam(); }, style: "plain", small: true);
            teamPanel.Children.Add(Box(Spread(roster, action), Light, 9, 12, Clear));
        }
        revise.Click += (_, _) => ResetTeam();
        dispatch.Checked += (_, _) => UpdateCap();
        dispatch.Unchecked += (_, _) => UpdateCap();
        UpdateCap();
        RenderTeam();
        void Review()
        {
            UpdateCap();
            var run = ProjectPreview(work);
            ProjectVersions.Guard(store, run);
            string note = cap.Text + "\n" + (work.Verifier == null ?
                T("当前只核对文字和 JSON，未执行项目代码。", "Only text and JSON checks run. Project code is not executed.") :
                T("先对原件副本执行回归。程序异常时不发起成员调用。", "Run baseline regression first. Tool errors prevent member calls."));
            if (queue.Busy) note += T(" 任务将排队。", " This session will queue.");
            if (work.Origin != null) note = ProjectVersions.Summary(run) + "\n" + note;
            if (work.Decision != null) note = work.Decision.Summary() + "\n" + note;
            ConfirmSend(run, run.Parts, T("确认项目范围", "Confirm project scope"), T("发送并验收", "Send and check"), () => Start(run), note,
                back: () => ConfigureChecks(work));
        }
        var next = Btn(T("核对发送范围", "Review scope"), () => Safe(Review), style: "main");
        void Refresh()
        {
            tests.Children.Clear();
            int passed = 0;
            foreach (var check in work.Checks)
            {
                bool met = check.Evaluate(files.Single(f => f.Path == check.Path).Text);
                if (met) passed++;
                var label = Txt((met ? "✓  " : "×  ") + Short(check.Description(), 135), 12.5, met ? Mint : Ink, false, true);
                label.ToolTip = check.Description();
                bool required = work.Origin?.Revision.Tests.Contains(check) == true && files.Any(f => !f.Editable && f.Path == check.Path);
                tests.Children.Add(Spread(label, required ? Txt(T("保留", "Kept"), 12, Muted) :
                    IconBtn("\uE711", T("移除条件", "Remove check"), () => { work.Checks.Remove(check); ResetTeam(); Refresh(); })));
            }
            headline.Text = work.Checks.Count > 0 ? T($"原版通过 {passed}/{work.Checks.Count} 项", $"Baseline passed {passed}/{work.Checks.Count}") :
                work.Verifier != null ? T("按回归结果验收", "Regression only") : T("请添加条件或回归程序", "Add a check or verifier");
            next.IsEnabled = work.Checks.Count > 0 || work.Verifier != null;
        }
        void Add()
        {
            var test = new FileRule(files[keys.SelectedIndex].Path, work.Kind, work.Kind == FileTest.Json ? "" : expected.Text,
                work.Kind == FileTest.JsonValue ? pointer.Text : "");
            if (!test.Valid(files) || work.Checks.Count >= 24 || work.Checks.Contains(test))
                throw new InvalidOperationException(T("请检查内容、JSON 值和指针。最多 24 项不同的条件。", "Check the text, JSON value and pointer. Up to 24 unique conditions."));
            work.Checks.Add(test);
            ResetTeam();
            expected.Clear();
            pointer.Clear();
            Refresh();
        }
        Refresh();
        void Back()
        {
            work.Decision = null;
            work.Dispatch = false;
            if (work.Origin == null) ChooseProjectFiles(work);
            else EditProjectVersion(work);
        }
        var local = Col();
        if (RuleBook.Exists(store))
            local.Children.Add(Btn(T("从纠错规则添加", "Add from rules"), () => Safe(() =>
                ImportFileRule(work, files[keys.SelectedIndex])), style: "link", small: true));
        var panel = Col(Txt(T("条件保留在本机，每份完整方案都要通过全部检查。", "Checks stay local. Each complete proposal must pass every check."), 13, Muted, false, true), Space(12),
            Columns([keys, type]), jsonPath, value, Space(8),
            Spread(headline, Btn(T("添加条件", "Add check"), () => Safe(Add), "\uE710", "soft", true)), local, tests, Space(12),
            Spread(Txt(work.Verifier == null ? T("可选，运行本机测试", "Optional local regression") :
                Path.GetFileName(work.Verifier.Program) + $"   ·   {work.Verifier.Seconds} s", 13, Ink, true, true),
                Btn(work.Verifier == null ? T("独立回归程序", "Independent verifier") : T("更改程序", "Edit verifier"),
                    () => Safe(() => ChooseVerifier(work)), style: "soft", small: true)), Space(9),
            Rule(), Space(12), Columns([Labeled(T("每次调用上限", "Per-call time limit"), budget), Labeled(T("记录方式", "History"), mode)]),
            Space(13), workflow, revise, Space(6), cap, teamPanel, Space(10), Rule(), Space(8),
            Spread(Txt(work.Prices == null ? T("可选，按回报用量估算费用", "Optional usage estimates") :
                T($"已填 {work.Prices.Rates.Length}/{work.Members.Length} 人单价", $"Rates for {work.Prices.Rates.Length}/{work.Members.Length}") +
                    "   ·   " + work.Prices.Currency, 12.5, Muted, false, true),
                Btn(T("本次单价", "Trial rates"), () => PriceEditor(work), style: "link", small: true)));
        Modal(T("项目验收  ·  2  设定检查", "Project check  ·  2  Define checks"), panel,
            Buttons(Btn(T("上一步", "Back"), Back, style: "quiet"), next), 665, Back);
    }
}
