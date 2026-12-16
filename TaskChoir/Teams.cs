using System.Windows;
using System.Windows.Controls;
using static TaskChoir.Ui;
using static TaskChoir.Words;

namespace TaskChoir;

internal sealed partial class Workbench
{
    private static List<(string Name, string[] Roles)> RoleSets() => [
        (T("缺陷修复","Bug fix"), [
            T("定位根因，给出最小代码补丁并解释改动。","Identify the root cause and propose a minimal patch."),
            T("构造最小复现，核对修复前后的实际输出。","Reproduce the bug and compare outputs before and after the fix."),
            T("编写边界用例，检查回归风险和遗漏的输入。","Write boundary tests and check for regressions.")]),
        (T("方案对比","Decision brief"), [
            T("提出可执行的方案，说明最小成本和关键假设。","Propose a practical plan with costs and assumptions."),
            T("寻找反例、失败条件与更便宜的替代办法。","Find counterexamples, failure modes, and cheaper options."),
            T("定义验收标准，并比较收益、代价与不确定性。","Define acceptance criteria and compare benefits, costs, and uncertainty.")]),
        (T("代码评审","Code review"), [
            T("独立检查功能正确性与边界条件，引用源文件位置。","Check correctness and boundary cases. Cite file locations."),
            T("检查回归风险和测试缺口，给出最小可复现用例。","Look for regressions and missing tests. Provide minimal test cases."),
            T("评估可维护性和性能，按影响排序给出修改建议。","Assess maintainability and performance. Prioritize changes by impact.")]),
        (T("文稿审校","Editorial review"), [
            T("逐条核对证据与表述，列出缺少支持的结论。","Check claims against evidence and flag unsupported conclusions."),
            T("重组结构，使论点、因果和限制更清晰。","Restructure the argument. Make assumptions and limits explicit."),
            T("按目标读者润色示例段落，保留事实和语气。","Edit a sample for the intended reader. Preserve facts and voice.")]),
        (T("功能开发","Feature development"), [
            T("梳理需求，设计接口和验收标准。","Define the interface and acceptance criteria."),
            T("基于现有约束，给出可直接审阅的实现代码。","Propose reviewable code that fits the existing constraints."),
            T("补充单元测试、集成测试和兼容性检查。","Add unit tests, integration scenarios and compatibility checks.")])
    ];
    private void Roles()
    {
        if (draft.Seats.Count == 0) { Notify(T("请先选择成员。", "Select members first.")); return; }
        var list = Col(Txt(T("点击一组分工替换当前成员的指令，可继续编辑。", "Pick a set to replace the current roles. Edit afterwards."), 13, Muted, false, true), Space(16));
        foreach (var (name, roles) in RoleSets())
        {
            var notes = Col(Txt(name, 15, Ink, true));
            for (int i = 0; i < draft.Seats.Count; i++)
            {
                notes.Children.Add(Space(5));
                notes.Children.Add(Txt(byId[draft.Seats[i].AgentId].Label + "  ·  " + roles[i % roles.Length], 12.5, Muted, false, true));
            }
            list.Children.Add(Click(notes, () =>
            {
                for (int i = 0; i < draft.Seats.Count; i++) draft.Seats[i] = draft.Seats[i] with { Instruction = roles[i % roles.Length] };
                CloseDialog(); Draw(true);
            }, px: 15, py: 13)); list.Children.Add(Space(9));
        }
        Modal(T("选择分工示例", "Role ideas"), list, width: 560);
    }

    private void SaveTeam()
    {
        if (draft.Seats.Count == 0) { Notify(T("请先选择参与成员。", "Select your team first.")); return; }
        string caption = T("团队名称", "Team name");
        var field = Input("", caption, 40);
        void Save()
        {
            var name = field.Text.Trim();
            if (name.Length == 0 || prefs.Teams.Any(t => t.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException(T("请填写未使用的团队名称。", "Choose a unique team name."));
            var item = new Recipe(name, draft.Mode, [.. draft.Seats], draft.Lead, draft.Limit);
            prefs.Teams.Add(item);
            try { SavePrefs(); } catch { prefs.Teams.Remove(item); throw; }
            CloseDialog(); Notify(T("已保存到团队预设。", "Team saved."));
        }
        Modal(T("保存团队预设", "Save team"), Col(Labeled(caption, Hint(field, T("例如  ·  独立审稿组", "For example, Peer reviewers"))), Space(12),
            Txt(T("保存成员、分工、顺序、并发与汇总选项。任务正文和工作目录不随预设保存。", "Saves members, roles, ordering, concurrency and synthesis. Excludes the brief and working folder."), 13, Muted, false, true)),
            Buttons(Btn(T("取消", "Cancel"), CancelDialog, style: "quiet"), Btn(T("保存", "Save"), () => Safe(Save), style: "main")));
    }
    private UIElement TeamPage()
    {
        var list = Col(Spread(Txt(T("复用你的协作方式", "Reusable teams"), 23, Ink, true), Btn(T("导入模板", "Import team"), OpenTemplate, "\uE8B5", "soft")), Space(6),
            Txt(T("在协作台选择成员、编辑分工后点击「保存团队」。载入预设将保留当前任务正文。", "Select members and assignments in Workspace, then Save team. Loading a team keeps your draft text."), 13, Muted, false, true), Space(20));
        if (prefs.Teams.Count == 0)
            list.Children.Add(Box(Spread(Col(Txt(T("还没有保存的团队", "No saved teams yet"), 16, Ink, true), Space(5), Txt(T("先为一项常见工作组合成员。", "Start with a task you do often."), 13, Muted)), Btn(T("去协作台", "Workspace"), () => Go(View.Compose), "\uE72A", "main"))));
        foreach (var recipe in prefs.Teams)
        {
            bool missing = recipe.Seats.Any(s => !byId.ContainsKey(s.AgentId)) || (recipe.Lead != "" && !byId.ContainsKey(recipe.Lead));
            var del = IconBtn("\uE74D", T("移除预设", "Delete team"), () => Confirm(T("移除预设？", "Delete this preset?"),
                Txt(T("保留任务记录与成员配置。", "Sessions and connections stay intact."), 14, Muted), T("移除", "Delete"), () =>
                {
                    int index = prefs.Teams.IndexOf(recipe); prefs.Teams.RemoveAt(index);
                    try { SavePrefs(); } catch { prefs.Teams.Insert(index, recipe); throw; }
                    Draw();
                }, true));
            var apply = Btn(T("载入团队", "Load team"), () =>
            {
                if (sample) SampleMode(false);
                draft.Seats = [.. recipe.Seats.Where(s => byId.ContainsKey(s.AgentId))];
                draft.Mode = recipe.Flow; draft.Limit = recipe.Limit; draft.Lead = byId.ContainsKey(recipe.Lead) ? recipe.Lead : "";
                Go(View.Compose);
                if (missing) Notify(T("已跳过被移除的成员，请重新检查分工。", "Removed agents skipped. Review assignments."));
            }, "\uE72A", "soft", true);
            var export = Btn(T("导出模板", "Export team"), () => ExportTemplate(recipe), "\uE896", "plain", true);
            var group = Col(Spread(Txt(recipe.Name, 16, Ink, true), Buttons(del, export, apply)), Space(4), Txt(recipe.Flow.Caption() + "   ·   " + T("并发 ", "Concurrency ") +
                (recipe.Flow == Flow.Relay ? 1 : recipe.Limit) + (recipe.Lead != "" && byId.ContainsKey(recipe.Lead) ? "   ·   " + T("汇总 ", "Synthesis ") + byId[recipe.Lead].Label : ""), 13, Muted), Space(12), Rule());
            foreach (var s in recipe.Seats)
            {
                group.Children.Add(Space(12));
                if (!byId.TryGetValue(s.AgentId, out var a)) { group.Children.Add(Txt(T("成员已移除", "Removed member"), 13, Red)); continue; }
                var left = Row(Avatar(a, 30), X(10), Txt(a.Label, 13, Ink, true), X(20));
                group.Children.Add(Spread(left, Txt(s.Instruction.Length == 0 ? T("独立完成", "Independent") : s.Instruction, 13, Muted, false, true), true));
            }
            list.Children.Add(Box(group)); list.Children.Add(Space(12));
        }
        list.Children.Add(Space(26)); list.Children.Add(Txt(T("分工灵感", "Role ideas"), 17, Ink, true)); list.Children.Add(Space(12));
        foreach (var (name, roles) in RoleSets())
        {
            var apply = Btn(T("分配角色", "Assign"), () => InspectTemplate(new TeamFile(1, name, "Parallel", roles, 3, 1)), style: "link", small: true);
            list.Children.Add(Box(Col(Spread(Txt(name, 14, Ink, true), apply), Space(5), Txt(string.Join("\n", roles), 13, Muted, false, true))));
            list.Children.Add(Space(9));
        }
        return list;
    }
    private UIElement Preferences()
    {
        var timeout = Pick(Enumerable.Range(1, 60).Select(n => n + T(" 分钟", " min")), prefs.TimeoutMinutes - 1, i => Safe(() => { prefs.TimeoutMinutes = i + 1; SavePrefs(); }), T("单项时限", "Time limit"));
        timeout.Width = 125;
        return Col(Row(Logo(57), X(16), Col(Txt("TaskChoir", 25, Ink, true), Txt(T("Windows 桌面版", "Windows desktop") + "  ·  " + App.ProductVersion, 13, Muted))),
            Space(24), Box(Col(Spread(Txt(T("界面语言", "Language"), 14, Ink, true), LanguagePicker()),
            Space(14), Rule(), Space(14), Spread(Col(Txt(T("单次调用时限", "Time limit per call"), 14, Ink, true), Txt(T("下一次协作生效", "Applies to the next run"), 12, Muted)), timeout))),
            Space(20), Txt(T("数据和权限", "Data and permissions"), 16, Ink, true), Space(10),
            Box(Col(HistoryLocation(), Space(14), Rule(), Space(14),
                Txt(T("连接与密钥", "Connections and keys"), 14, Ink, true), Space(6),
                Txt(T("连接配置和团队预设保存在本机。API 密钥使用 Windows 用户数据保护加密，不随记录目录迁移。",
                    "Connections and team presets stay on this PC. Saved keys use Windows user protection and are never copied with history."), 13, Muted, false, true),
                Space(14), Rule(), Space(14), Txt(T("外部工具", "External providers"), 14, Ink, true), Space(7),
                Txt(T("桌面程序不启动网页服务。只有你确认执行的真实任务会调用所选客户端或 API。接力与复核会把其他成员的输出作为上下文。工作目录无法约束已授权的工具。",
                    "No web server. Only confirmed live jobs invoke your chosen clients or APIs. Relay and review include other answers. Working folders cannot restrict previously granted tool access."), 13, Muted, false, true))),
            Space(24), Txt(T("快捷键", "Shortcuts"), 16, Ink, true), Space(12),
            Box(Col(Spread(Txt(T("新建任务", "New task")), Pill("Ctrl + N")), Space(10), Spread(Txt(T("开始协作", "Start session")), Pill("Ctrl + Enter")), Space(10), Spread(Txt(T("任务记录", "History")), Pill("Ctrl + H")))));
    }
}
