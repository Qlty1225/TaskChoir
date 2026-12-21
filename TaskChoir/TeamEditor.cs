using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using static TaskChoir.Ui;
using static TaskChoir.Words;

namespace TaskChoir;

internal sealed partial class Workbench
{
    private void SaveTeam() => Safe(() =>
    {
        if (draft.Seats.Count == 0 || (ManagedDraft || draft.Mode != Flow.Parallel) && draft.Seats.Count < 2)
        {
            Notify(T("请先为当前协作方式选择足够的参与成员。", "Select enough members for this workflow first."));
            return;
        }
        bool managed = ManagedDraft;
        if (managed && draft.NeedsController) { Notify(T("请先重新选择主控。", "Select a new coordinator first.")); return; }
        var previous = draft.Preset is { } prior && prefs.Teams.Contains(prior) ? prior : null;
        var controller = managed ? draft.Seats[ControllerIndex()].AgentId : "";
        string caption = T("团队名称", "Team name");
        var field = Input(previous?.Name ?? "", caption, 64);
        field.Name = "TeamName";
        var roles = new CheckBox
        {
            Content = managed ? T("保存已有分工偏好", "Keep role hints") : T("保存成员分工", "Keep role descriptions"),
            IsChecked = !managed || draft.ShareRoles
        };
        AutomationProperties.SetAutomationId(roles, "TeamRoles");
        bool hasRoles = draft.Seats.Any(s => !string.IsNullOrWhiteSpace(s.Instruction));
        roles.Visibility = hasRoles ? Visibility.Visible : Visibility.Collapsed;
        var names = draft.Seats.Select(s => s.AgentId).ToList();
        if (!managed && draft.Lead.Length > 0 && !names.Contains(draft.Lead)) names.Add(draft.Lead);
        var members = names.Select(id => DraftAgent(byId[id])).ToArray();
        var pin = new CheckBox
        {
            Content = T("记住每位成员的模型和推理强度", "Remember each model and reasoning level"),
            IsChecked = members.Any(a => a.ForTask)
        };
        AutomationProperties.SetAutomationId(pin, "TeamModels");
        var header = managed ? T("主控协作", "Coordinator") : draft.Mode.Caption();
        var summary = Col(Txt(header + "   ·   " + T($"{draft.Seats.Count} 位成员", $"{draft.Seats.Count} members"), 14, Ink, true));
        foreach (var a in members)
        {
            string role = a.Id == controller ? T("主控", "Coordinator") :
                !managed && a.Id == draft.Lead ? T("汇总", "Synthesis") : T("成员", "Member");
            summary.Children.Add(Space(6));
            summary.Children.Add(Txt(role + "   ·   " + a.Label + "   ·   " + RequestLabel(a), 12.5, Muted, false, true));
        }
        var mode = Txt("", 12.5, Muted, false, true);
        void Explain() => mode.Text = pin.IsChecked == true
            ? T("载入时覆盖该团队的本次选择。跟随默认的字段继续由客户端或接口决定。",
                "Loading replaces this team's task choices. Default fields still follow the client or provider.")
            : T("载入时保留同一任务对同一成员的选择，其余跟随成员默认值。",
                "Keeps existing choices for the same agent in this draft. Others use member defaults.");
        pin.Click += (_, _) => Explain();
        Explain();
        var content = Col(Labeled(caption, Hint(field, T("例如  ·  独立审稿组", "For example, Peer reviewers"))), Space(13),
            Box(summary, Light, 10, 13, Clear), Space(13), pin, Space(5), mode, Space(11), roles, Space(9),
            Txt(T("团队配置保存在本机设置中。请勿在名称或分工中填写密钥。任务正文、工作目录和执行授权不会保存到团队。",
                "Presets stay in local settings. Keep secrets out of names and roles. Briefs, folders and permissions are excluded."), 12.5, Muted, false, true));
        void Save(bool update) => Safe(() =>
        {
            string name = field.Text.Trim();
            bool taken = prefs.Teams.Any(t => !(update && ReferenceEquals(t, previous)) && string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase));
            if (name.Length == 0 || name.Any(char.IsControl) || taken)
                throw new ArgumentException(T("请填写未使用的团队名称。", "Choose a unique team name."));
            var seats = draft.Seats.Select(s => roles.IsChecked == true ? s : new Seat(s.AgentId)).ToList();
            if (SensitiveText.Detected(name) || seats.Any(s => SensitiveText.Detected(s.Instruction)))
                throw new ArgumentException(T("名称或分工可能含有密钥。请先移除，或取消保存分工。", "Remove possible credentials from the name or roles, or uncheck role saving."));
            var item = new Recipe(name, managed ? Flow.Parallel : draft.Mode, seats, managed ? "" : draft.Lead, draft.Limit)
            {
                Controller = controller,
                Models = pin.IsChecked == true ? members.Select(ModelChoice.From).ToArray() : null,
                ConfirmHandoffs = !managed && draft.ConfirmHandoffs
            };
            if (!item.WellFormed()) throw new ArgumentException(T("请检查成员、分工与模型。", "Check members, roles and models."));
            var old = prefs.Teams;
            var next = old.ToList();
            if (update && previous != null) next[next.IndexOf(previous)] = item;
            else next.Add(item);
            prefs.Teams = next;
            try { SavePrefs(); } catch { prefs.Teams = old; throw; }
            draft.Preset = item;
            teamQuery = "";
            CloseDialog();
            Notify(T("已保存到团队预设。", "Team saved."));
        });
        var cancel = Btn(T("取消", "Cancel"), CancelDialog, style: "quiet");
        var save = Btn(previous == null ? T("保存", "Save") : T("更新团队", "Update team"), () => Save(previous != null), style: "main");
        Modal(T("保存团队预设", "Save team"), content, previous == null ? Buttons(cancel, save) :
            Buttons(cancel, Btn(T("另存团队", "Save new team"), () => Save(false)), save), 558, focus: field);
        field.SelectAll();
    });

    private void UseTeam(Recipe recipe, Recipe? origin, bool rebound = false)
    {
        if (!recipe.WellFormed()) { Notify(T("无法读取此团队预设。", "Invalid team preset.")); return; }
        if (recipe.Participants().Any(id => !recipe.Available(id, byId))) { RepairTeam(recipe); return; }
        if (sample) SampleMode(false);
        var keep = recipe.Participants().ToHashSet();
        foreach (var key in draft.Choices.Keys.ToArray())
            if (recipe.Models != null || rebound || !keep.Contains(key)) draft.Choices.Remove(key);
        draft.CheckedModels.Clear();
        foreach (var choice in recipe.Models ?? []) draft.Choices[choice.Id] = choice;
        draft.OriginalPair = null; draft.Preset = origin;
        draft.Seats = [.. recipe.Seats]; draft.Lead = recipe.Lead;
        draft.Mode = recipe.Flow; draft.Limit = recipe.Limit;
        draft.Coordinate = recipe.Managed; draft.Controller = recipe.Controller;
        draft.NeedsController = false;
        draft.ShareRoles = false;
        draft.ConfirmHandoffs |= recipe.ConfirmHandoffs;
        rosterFilter.Reset();
        Go(View.Compose);
        Notify(T("已载入团队，未发送任务。", "Team loaded. Nothing sent.") + "  ·  " + recipe.Name);
    }

    private void RepairTeam(Recipe recipe)
    {
        var ids = recipe.Participants();
        var available = MemberOrder().Where(a => a.Ready).ToList();
        var fields = new Dictionary<string, ComboBox>();
        var body = Col(Txt(recipe.Name, 16, Ink, true, true), Space(7),
            Txt(T("原连接已移除、不可用或类型已变化。请为缺少的位置选择成员。替补采用自己的默认模型。原预设保持不变，载入后可以另存或更新。",
                "Some connections changed or are unavailable. Choose replacements. They use their own defaults. You can update the saved team after loading."), 13, Muted, false, true));
        bool enough = available.Count >= ids.Length;
        for (int i = 0; i < ids.Length; i++)
        {
            var id = ids[i];
            bool present = recipe.Available(id, byId);
            var picker = Pick(available.Select(a => a.Label), present ? available.FindIndex(a => a.Id == id) : -1,
                _ => { }, T("选择替补", "Choose replacement"));
            AutomationProperties.SetAutomationId(picker, $"Substitute{i}");
            fields[id] = picker;
            string role = recipe.Controller == id ? T("主控", "Coordinator") :
                recipe.Lead == id ? T("汇总", "Synthesis") : T($"成员 {i + 1}", $"Member {i + 1}");
            string description = recipe.Seats.FirstOrDefault(s => s.AgentId == id)?.Instruction ?? "";
            body.Children.Add(Space(13));
            body.Children.Add(Labeled(role + (present ? "" : T("  ·  待选择", "  ·  Choose")), picker));
            if (description.Length > 0) body.Children.Add(Readable(description, 12, 60));
        }
        if (!enough)
        {
            body.Children.Add(Space(10));
            body.Children.Add(Txt(T($"需要 {ids.Length} 位已配置成员。", $"{ids.Length} configured agents required."), 13, Red, true, true));
        }
        void Apply() => Safe(() =>
        {
            if (!enough) { Go(View.Agents); return; }
            var bindings = fields.Where(kv => kv.Value.SelectedIndex >= 0).ToDictionary(kv => kv.Key, kv => available[kv.Value.SelectedIndex]);
            UseTeam(recipe.Reassign(bindings), recipe, true);
        });
        Modal(T("补全团队成员", "Replace unavailable members"), body, Buttons(
            Btn(T("取消", "Cancel"), CancelDialog, style: "quiet"),
            Btn(enough ? T("使用此组合", "Use team") : T("连接成员", "Set up agents"), Apply, style: "main")), 580);
    }
}
