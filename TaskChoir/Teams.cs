using System.Windows;
using System.Windows.Controls;
using static TaskChoir.Ui;
using static TaskChoir.Words;

namespace TaskChoir;

internal sealed partial class Workbench
{
    private void SuggestAssignments()
    {
        if (draft.Seats.Count == 0) { Notify(T("请先选择成员。", "Select members first.")); return; }
        if (string.IsNullOrWhiteSpace(draft.Text)) { composer?.Focus(); Notify(T("请先输入共同任务。", "Enter your task.")); return; }
        var catalog = AssignmentPlanner.Catalog();
        var scenario = AssignmentPlanner.Classify(catalog, draft.Text);
        var team = draft.Seats.Select(s => byId[s.AgentId]).ToList();
        var preview = Col();
        List<Seat> planned = [];
        bool custom = draft.Seats.Any(s => s.Instruction.Trim().Length > 0 && s.Instruction != byId[s.AgentId].Role);
        var keep = new CheckBox { Content = T("保留手动填写的分工", "Keep manually edited roles"), IsChecked = custom, VerticalContentAlignment = VerticalAlignment.Center };
        var order = new CheckBox { Content = T("按建议顺序接力", "Use suggested relay order"), VerticalContentAlignment = VerticalAlignment.Center };
        void Refresh()
        {
            preview.Children.Clear();
            planned.Clear();
            var suggestions = AssignmentPlanner.Suggest(scenario, team);
            if (order.IsChecked == true) suggestions = suggestions.OrderBy(s => s.Order).ToList();
            foreach (var s in suggestions)
            {
                var member = byId[s.Seat.AgentId];
                var original = draft.Seats.Single(x => x.AgentId == member.Id);
                bool preserved = keep.IsChecked == true && original.Instruction.Trim().Length > 0 && original.Instruction != member.Role;
                var seat = preserved ? original : s.Seat;
                planned.Add(seat);
                var label = Spread(Txt($"{planned.Count}   {member.Label}", 14, Ink, true),
                    Pill(preserved ? T("已保留", "Kept") : s.Reason));
                preview.Children.Add(Box(Col(label, Space(7), Txt(seat.Instruction, 13, Ink, false, true)), Light, 11, 13, Clear));
                preview.Children.Add(Space(8));
            }
        }
        var picker = Pick(catalog.Select(p => p.Name), catalog.IndexOf(scenario), i =>
        {
            scenario = catalog[i]; Refresh();
        }, T("任务类别", "Task type"));
        var content = Col(Txt(T("根据任务关键词、成员名称和默认分工在本机匹配。仅使用已选成员，应用后仍可编辑。",
            "Uses local rules to match the brief, names and default roles of selected members. You can edit every assignment before sending."), 13, Muted, false, true),
            Space(13), Labeled(T("任务类别", "Task type"), picker), Space(15), preview);
        if (custom) { keep.Click += (_, _) => Refresh(); content.Children.Add(keep); content.Children.Add(Space(10)); }
        if (draft.Mode == Flow.Relay) { order.Click += (_, _) => Refresh(); content.Children.Add(order); }
        Refresh();
        var apply = Btn(T("应用分工", "Apply roles"), () =>
        {
            draft.Seats = [.. planned]; CloseDialog(); Draw(true);
        }, style: "main");
        Modal(T("分工建议", "Suggested roles"), content, Buttons(Btn(T("取消", "Cancel"), CancelDialog, style: "quiet"), apply), 570);
    }

    private void Roles()
    {
        if (draft.Seats.Count == 0) { Notify(T("请先选择成员。", "Select members first.")); return; }
        var list = Col(Txt(T("点击一组分工替换当前成员的指令，可继续编辑。", "Pick a set to replace the current roles. Edit afterwards."), 13, Muted, false, true), Space(16));
        foreach (var scenario in AssignmentPlanner.Catalog())
        {
            string name = scenario.Name;
            var roles = AssignmentPlanner.Duties(scenario);
            var notes = Col(Txt(name, 15, Ink, true));
            for (int i = 0; i < draft.Seats.Count; i++)
            {
                notes.Children.Add(Space(5));
                notes.Children.Add(Txt(byId[draft.Seats[i].AgentId].Label + "  ·  " + roles[i], 12.5, Muted, false, true));
            }
            list.Children.Add(Click(notes, () =>
            {
                for (int i = 0; i < draft.Seats.Count; i++) draft.Seats[i] = draft.Seats[i] with { Instruction = roles[i] };
                CloseDialog(); Draw(true);
            }, px: 15, py: 13)); list.Children.Add(Space(9));
        }
        Modal(T("选择分工示例", "Role ideas"), list, width: 560);
    }

    private string teamQuery = "";
    private UIElement TeamPage()
    {
        var search = Input(teamQuery, T("查找团队", "Search teams"), 128);
        pageQuery = search;
        search.Name = "TeamSearch";
        var list = Col(Spread(Txt(T("复用你的协作方式", "Reusable teams"), 23, Ink, true),
                Btn(T("导入模板", "Import team"), OpenTemplate, "\uE8B5", "soft")), Space(6),
            Txt(T("可保存主控或手动分工。载入后保留任务正文、目录和记录方式，发送前再核对成员。",
                "Reuse a coordinator or manual roles. Loading keeps the brief, folder and history mode. Review members before sending."), 13, Muted, false, true), Space(16));
        if (prefs.Teams.Count == 0)
            list.Children.Add(Box(Spread(Col(Txt(T("还没有保存的团队", "No saved teams yet"), 16, Ink, true), Space(5),
                Txt(T("在协作台选择成员，点「保存团队」。", "Choose agents in Workspace, then Save team."), 13, Muted, false, true)),
                Btn(T("去协作台", "Workspace"), () => Go(View.Compose), "\uE72A", "main"))));
        var results = Col();
        var count = Txt("", 13, Muted, true);
        if (prefs.Teams.Count > 0)
        {
            list.Children.Add(Spread(Hint(search, T("搜索已保存的团队、成员或型号", "Search saved teams, members or models")), Row(X(16), count)));
            list.Children.Add(Space(13));
        }
        list.Children.Add(results);
        void Render()
        {
            results.Children.Clear();
            string q = teamQuery.Trim();
            bool Match(string text) => text.Contains(q, StringComparison.CurrentCultureIgnoreCase);
            foreach (var recipe in prefs.Teams)
            {
                if (!recipe.WellFormed())
                {
                    results.Children.Add(Box(Txt(T("此预设缺少必要的成员或设置。", "This preset has missing members or settings."), 13, Red)));
                    continue;
                }
                if (Match(recipe.Name) || recipe.Participants().Any(id => byId.TryGetValue(id, out var a) && (Match(a.Label) || Match(a.Model))) ||
                    recipe.Models?.Any(m => Match(m.Model)) == true)
                    results.Children.Add(TeamCard(recipe));
            }
            count.Text = $"{results.Children.Count} / {prefs.Teams.Count}";
            if (results.Children.Count == 0 && prefs.Teams.Count > 0)
                results.Children.Add(Box(Txt(T("没有匹配的团队，请换个关键词。", "No team matches. Try another keyword."), 13, Muted)));
        }
        search.TextChanged += (_, _) => { teamQuery = search.Text; Render(); };
        Render();
        var templates = Col();
        foreach (var item in AssignmentPlanner.Catalog())
        {
            string name = item.Name;
            var roles = item.Roles;
            var apply = Btn(T("分配角色", "Assign"), () => InspectTemplate(new TeamFile(1, name, "Parallel", roles, 3, 1)), style: "link", small: true);
            templates.Children.Add(Box(Col(Spread(Txt(name, 14, Ink, true), apply), Space(5), Txt(string.Join("\n", roles), 13, Muted, false, true))));
            templates.Children.Add(Space(9));
        }
        list.Children.Add(Space(16));
        list.Children.Add(Txt(T("手动分工示例", "Manual role examples"), 16, Ink, true));
        list.Children.Add(Space(4));
        list.Children.Add(Txt(T("这些是可选的本地模板。希望由主控安排任务时，在协作台选择「主控协作」。",
            "Optional local templates. To have an agent assign work, select Coordinator in the workspace."), 13, Muted, false, true));
        list.Children.Add(Space(12));
        list.Children.Add(templates);
        return list;
    }

    private UIElement TeamCard(Recipe recipe)
    {
        bool missing = recipe.Participants().Any(id => !recipe.Available(id, byId));
        var del = IconBtn("\uE74D", T("移除预设", "Delete team"), () => Confirm(T("移除预设？", "Delete this preset?"),
            Txt(T("保留任务记录与成员配置。", "Sessions and connections stay intact."), 14, Muted), T("移除", "Delete"), () =>
            {
                int index = prefs.Teams.IndexOf(recipe);
                prefs.Teams.RemoveAt(index);
                try { SavePrefs(); } catch { prefs.Teams.Insert(index, recipe); throw; }
                if (prefs.Teams.Count == 0) teamQuery = "";
                Draw(true);
            }, true));
        var apply = Btn(missing ? T("补全成员", "Replace") : T("载入团队", "Load team"),
            () => Safe(() => UseTeam(recipe, recipe)), "\uE72A", "soft", true);
        var export = Btn(T("导出模板", "Export team"), () => ExportTemplate(recipe), "\uE896", "plain", true);
        var heading = Txt(recipe.Name, 16, Ink, true, true);
        var tags = new WrapPanel();
        tags.Children.Add(Pill(recipe.Managed ? T("主控协作", "Coordinator") : recipe.Flow.Caption()));
        tags.Children.Add(X(8));
        tags.Children.Add(Pill(T("并发 ", "Concurrency ") + (!recipe.Managed && recipe.Flow == Flow.Relay ? 1 : recipe.Limit), Light, Muted));
        if (recipe.Models?.Length > 0)
        {
            tags.Children.Add(X(8));
            tags.Children.Add(Pill(T("已记住模型", "Saved models"), "#E1F6EF", Mint));
        }
        if (recipe.ConfirmHandoffs)
        {
            tags.Children.Add(X(8));
            tags.Children.Add(Pill(T("转交前暂停", "Confirm handoffs"), Light, Muted));
        }
        var group = Col(Spread(heading, Buttons(del, export, apply)), Space(8), tags, Space(12), Rule());
        foreach (var id in recipe.Participants())
        {
            group.Children.Add(Space(12));
            string role = recipe.Controller == id ? T("主控", "Coordinator") :
                recipe.Lead == id ? T("汇总", "Synthesis") : recipe.Managed ? T("执行候选", "Candidate") : T("成员", "Member");
            if (!recipe.Available(id, byId))
            {
                group.Children.Add(Txt(role + T("  ·  原连接不可用", "  ·  Connection unavailable"), 13, Red));
                continue;
            }
            var member = byId[id];
            var choice = recipe.Models?.FirstOrDefault(m => m.Id == id);
            var label = Spread(Row(Avatar(member, 30), X(10)), Txt(member.Label, 13.5, Ink, true), true);
            var desc = choice == null ? T("跟随任务或成员默认", "Task or member default") : RequestLabel(choice.Apply(member));
            group.Children.Add(Columns([label, Txt(role + "  ·  " + desc, 12.5, Muted, false, true)], 10));
            var instruction = recipe.Seats.FirstOrDefault(s => s.AgentId == id)?.Instruction;
            if (!string.IsNullOrWhiteSpace(instruction))
            {
                group.Children.Add(Space(4));
                group.Children.Add(Txt(instruction, 12.5, Muted, false, true));
            }
        }
        var card = Box(group);
        card.Margin = new Thickness(0, 0, 0, 12);
        return card;
    }
}
