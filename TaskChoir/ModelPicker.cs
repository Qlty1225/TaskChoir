using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using static TaskChoir.Ui;
using static TaskChoir.Words;

namespace TaskChoir;

internal sealed partial class Workbench
{
    private Agent DraftAgent(Agent original) =>
        draft.Choices.TryGetValue(original.Id, out var choice) ? choice.Apply(original) : original;

    private Agent[] DraftRoster() => prefs.Agents.Select(DraftAgent).ToArray();

    private static string ModelName(Agent a) => a.Model.Length == 0 ? T("客户端默认", "Client default") : a.Model;

    // Only label a reported DSH route. Never synthesize IDs or assume
    // that one route has access because another route is configured.
    private static (string Route, string Model) HarnessId(string id)
    {
        if (id.Length is >= 5 and <= 160 && id[0] == '[')
        {
            try
            {
                var pair = System.Text.Json.JsonSerializer.Deserialize<string[]>(id);
                if (pair is ["deepseek-account" or "deepseek-official", { Length: > 0 }] &&
                    !pair[1].Any(char.IsControl)) return (pair[0], pair[1]);
            }
            catch (System.Text.Json.JsonException) { }
        }
        return ("", "");
    }

    internal static string HarnessSource(string id) => HarnessId(id).Route switch
    {
        "deepseek-account" => T("登录账户 · deepseek-account", "Signed-in account · deepseek-account"),
        "deepseek-official" => T("API 密钥 · deepseek-official", "API key · deepseek-official"),
        _ => ""
    };

    private static string ShortModelName(Agent a)
    {
        if (a.Kind != Adapter.DeepSeekHarness) return ModelName(a);
        var (route, model) = HarnessId(a.Model);
        if (route.Length == 0) return ModelName(a);
        string source = route == "deepseek-account" ? T("登录账户", "Account") : T("API 密钥", "API key");
        return source + " · " + (model == "deepseek-flash" ? "Flash" : model);
    }

    internal static string RequestLabel(Agent a) => ModelName(a) + "   ·   " +
        T("推理 ", "Effort ") + ModelOptions.Label(a.Effort) + (a.Effort.Length > 0 ? $" ({a.Effort})" : "");

    private static IEnumerable<string> ModelIds(string text) =>
        text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct();

    // Explicit examples only. Never select one on behalf of the user or
    // probe local programs, credentials or remote model lists while editing.
    private static string[] Examples(Adapter kind) => kind switch
    {
        Adapter.Codex => ["gpt-6-luna", "gpt-6.1-terra", "gpt-6.2-sol", "gpt-6.3-astra"],
        Adapter.Claude => ["haiku", "sonnet", "opus"],
        Adapter.DeepSeek => ["deepseek-flash", "deepseek-v4-pro"],
        Adapter.Kimi or Adapter.KimiIntl => ["kimi-k3.1-pro"],
        Adapter.Grok => ["grok-4.3", "grok-4.6", "grok-4.7"],
        _ => []
    };

    internal static UIElement ModelSelector(Agent original, TextBox input, string hint)
    {
        input.Name = "ModelId";
        var menu = new ContextMenu();
        var saved = ModelIds(original.ModelList).Prepend(original.Model).Where(id => id.Length > 0).Distinct().ToList();
        var examples = Examples(original.Kind).Except(saved).ToArray();
        void Item(string title, string id)
        {
            var item = new MenuItem { Header = Txt(title, 13), MaxWidth = 440 };
            item.Click += (_, _) => input.Text = id;
            menu.Items.Add(item);
        }
        if (!original.IsApi) Item(T("客户端默认", "Client default"), "");
        foreach (string value in saved) Item(value, value);
        if (examples.Length > 0)
        {
            if (menu.Items.Count > 0) menu.Items.Add(new Separator());
            menu.Items.Add(new MenuItem { Header = T("示例 · 以账户权限为准", "Examples · access varies"), IsEnabled = false });
            foreach (string value in examples) Item(value, value);
        }
        var field = Hint(input, hint);
        if (menu.Items.Count == 0) return field;
        var choose = Btn(T("选择型号", "Choose ID"), () => menu.IsOpen = true, "\uE70D", "soft", true);
        choose.Name = "SelectModel";
        choose.Height = 34;
        choose.Margin = new Thickness(7, 0, 0, 0);
        choose.ContextMenu = menu;
        menu.PlacementTarget = choose;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        return Spread(field, choose);
    }

    internal static (UIElement Field, Func<string> Selected, Action<ListedModel[]> Bind) EffortSelector(Agent a, TextBox input,
        bool compact = false)
    {
        var label = T("推理强度", "Reasoning effort");
        string[] values = [];
        ListedModel[] directory = [];
        string selected = a.Effort;
        var strength = Pick([], -1, i => selected = values[i], label);
        strength.Name = "ReasoningEffort";
        var note = Txt("", 12, Muted, false, true);
        void Refresh()
        {
            string id = input.Text.Trim();
            var entry = directory.FirstOrDefault(m => m.Id == id);
            var choices = ModelOptions.Choices(a.Kind, id, entry);
            bool supported = choices.Count > 0;
            if (values.Length == 0 || !values.Skip(1).SequenceEqual(choices))
            {
                values = ["", .. choices];
                int index = Array.IndexOf(values, selected);
                strength.ItemsSource = values.Select(v => v.Length == 0 || !Zh ? ModelOptions.Label(v) :
                    ModelOptions.Label(v) + "   ·   " + v).ToArray();
                // A stale Harness level needs an explicit choice. Loading a
                // matching directory can make the original selection valid.
                strength.SelectedIndex = a.Kind == Adapter.DeepSeekHarness && supported ? index : Math.Max(0, index);
                if (strength.SelectedIndex >= 0) selected = values[strength.SelectedIndex];
            }
            strength.IsEnabled = supported;
            note.Text = entry?.Levels != null
                ? !supported ? T("该型号没有返回可识别的档位，将跟随客户端默认值。", "No recognized levels for this model. Using the client default.")
                  : T("可选档位来自本次客户端查询。", "Levels supplied by this client lookup.") +
                    (entry.DefaultLevel is { } d ? T($" 客户端列出的参考档位为 {d}。", $" The client listed {d} as its reference level.") : "")
                : a.Kind is Adapter.Kimi or Adapter.KimiIntl && !supported
                ? T("Kimi K3 系列可指定推理强度。其他型号沿用服务默认值。", "Kimi K3 IDs allow explicit effort. Other models use provider defaults.")
                : !supported
                ? T("这个接入方式暂未适配推理强度。可更换模型 ID。", "Effort control is unavailable for this connection. You can still change the ID.")
                : a.IsAcp
                ? T("指定档位时，先核对客户端的会话配置。若客户端未提供或未确认该档位，将停止发送。",
                    "An explicit level must be offered and confirmed by the ACP session before the brief is sent.")
                : T("跟随默认时不传推理参数。可用档位取决于具体模型和客户端版本，较高档位可能更慢或更贵。",
                    "Default omits effort. Support depends on the model and client version. Higher effort may take more time or cost more.");
            if (a.Kind == Adapter.DeepSeekHarness)
            {
                if (entry?.Levels == null)
                    note.Text = T("显示 Harness 常用档位。可读取客户端型号，查看此型号实际支持的档位。",
                        "Common Harness levels are shown. List client models to check this model’s available levels.");
                if (id == a.Model && a.Effort.Length > 0 && !choices.Contains(a.Effort))
                    note.Text += T($" 当前配置的 {a.Effort} 不在列表中，请重新选择。",
                        $" The saved level {a.Effort} is missing. Choose a new level.");
                string source = HarnessSource(id);
                note.Text += "\n" + (source.Length > 0 ? source :
                    T("请读取客户端型号，核对登录账户与 API 密钥对应的型号。", "List client models to check account and API-key options."));
            }
        }
        input.TextChanged += (_, _) => Refresh();
        Refresh();
        if (compact) strength.ToolTip = note;
        UIElement Field()
        {
            if (compact) return strength;
            var panel = Col(Labeled(label, strength), Space(6), note);
            if (a.Kind != Adapter.DeepSeekHarness) return panel;
            var example = Btn(T("填入登录账户示例 · Flash / 低", "Fill account example · Flash / low"), () =>
            {
                const string account = """["deepseek-account","deepseek-flash"]""";
                var listed = directory.FirstOrDefault(m => m.Id == account);
                if (listed?.Levels != null && !listed.Levels.Contains("low"))
                {
                    note.Text = T("本次查询未返回该示例的低档位，请按列表选择。", "Low is unavailable for this example in the current listing.");
                    return;
                }
                input.Text = account;
                strength.SelectedIndex = Array.IndexOf(values, "low");
            }, style: "link", small: true);
            example.ToolTip = T("只填入示例，不会调用客户端。以你的客户端列表和账户权限为准。",
                "Fill these fields without starting the client. Check availability in your client.");
            example.HorizontalAlignment = HorizontalAlignment.Left;
            panel.Children.Add(example);
            return panel;
        }
        string Read() => strength.SelectedIndex >= 0 ? selected : throw new InvalidOperationException(
            T($"请为「{a.Label}」重新选择推理强度，也可以选择跟随默认。",
                $"Choose an available effort level or the default for {a.Label}."));
        return (Field(), Read, items => { directory = items; Refresh(); });
    }

    private IEnumerable<(Agent Member, string Problem)> DraftLevelIssues(IEnumerable<string>? requested = null)
    {
        var ids = requested ?? draft.Seats.Select(s => s.AgentId);
        if (requested == null && !ManagedDraft && draft.Lead != "") ids = ids.Append(draft.Lead);
        foreach (string id in ids.Distinct())
        {
            if (!byId.TryGetValue(id, out var original)) continue;
            var agent = DraftAgent(original);
            if (agent.Effort.Length == 0) continue;
            var entry = draft.CheckedModels.TryGetValue(id, out var checkedModel) &&
                checkedModel.Folder == draft.Folder && checkedModel.Entry.Id == agent.Model ? checkedModel.Entry : null;
            if (entry?.Levels == null && agent.Kind != Adapter.DeepSeekHarness) continue;
            var levels = ModelOptions.Choices(agent.Kind, agent.Model, entry);
            if (levels.Contains(agent.Effort)) continue;
            string list = string.Join(" / ", levels.Prepend(ModelOptions.Label("")));
            yield return (original, T($"{agent.Label} 的推理强度 {agent.Effort} 不在当前列表中。请选择 {list}，或重新读取型号。",
                $"{agent.Label} does not list {agent.Effort} effort. Choose {list} or refresh the model list."));
        }
    }

    private bool CheckDraftLevels(IEnumerable<string>? requested = null)
    {
        foreach (var (member, problem) in DraftLevelIssues(requested))
        {
            TuneModel(member, problem);
            return false;
        }
        return true;
    }

    private void TuneTeam(bool defaults = false)
    {
        var ids = draft.Seats.Select(s => s.AgentId).ToList();
        if (!ManagedDraft && draft.Lead.Length > 0 && !ids.Contains(draft.Lead)) ids.Add(draft.Lead);
        if (ids.Count == 0 || sample) return;
        var panel = Col(Txt(T("一次核对所有接收方。只修改本次任务，取消时保留原选择。",
            "Review all recipients together. Changes apply to this task only. Cancel to keep the original choices."), 13, Muted, false, true));
        var rows = new List<(Agent Original, TextBox Model, Func<string> Level)>();
        foreach (var id in ids)
        {
            var original = byId[id];
            var current = defaults ? original : DraftAgent(original);
            var input = Input(current.Model, T("模型 ID", "Model ID") + " · " + original.Label, 160);
            var models = ModelSelector(original, input, current.IsApi ? original.Provider!.ModelHint : T("客户端默认", "Client default"));
            var strength = EffortSelector(current, input, true);
            if (!defaults && draft.CheckedModels.TryGetValue(original.Id, out var prior) && prior.Folder == draft.Folder)
                strength.Bind([prior.Entry]);
            var levels = (ComboBox)strength.Field;
            levels.Width = 154;
            levels.Margin = new Thickness(12, 0, 0, 0);
            AutomationProperties.SetName(levels, T("推理强度", "Effort") + " · " + original.Label);
            AutomationProperties.SetAutomationId(input, "BatchModel." + id);
            AutomationProperties.SetAutomationId(levels, "BatchEffort." + id);
            var who = ManagedDraft && ids.IndexOf(id) == ControllerIndex() ? T("主控", "Coordinator") :
                !ManagedDraft && id == draft.Lead ? T("汇总", "Synthesis") : T("成员", "Member");
            var title = Spread(Row(Avatar(original, 27), X(9), Pill(who), X(9)), Txt(original.Label, 14, Ink, true), true);
            title.ToolTip = original.Label;
            var saved = Txt(T("成员默认  ·  ", "Default  ·  ") + RequestLabel(original), 12, Muted);
            saved.MaxWidth = 340; saved.ToolTip = saved.Text;
            panel.Children.Add(Space(7));
            panel.Children.Add(Box(Col(Spread(title, saved), Space(7), Spread(models, levels)), Light, 10, 9, Clear));
            rows.Add((original, input, strength.Selected));
        }
        panel.Children.Add(Space(8));
        panel.Children.Add(Txt(T("右列为推理强度。不可选时沿用服务默认值。需要读取客户端的型号列表时，使用成员旁的「模型」。",
            "Reasoning effort is on the right. Disabled fields follow the provider. For a live model list, open Model beside a member."), 12, Muted, false, true));
        void Apply() => Safe(() =>
        {
            var reviewed = new List<ModelChoice>();
            foreach (var row in rows)
            {
                var a = row.Original;
                if (byId.GetValueOrDefault(a.Id) != a || !a.Ready)
                    throw new InvalidOperationException(T("请重新检查连接", "Check connection") + "  ·  " + a.Label);
                var chosen = a with { Model = row.Model.Text.Trim(), Effort = row.Level() };
                if (!ModelOptions.Valid(a.Kind, chosen.Model, chosen.Effort))
                {
                    row.Model.Focus(); row.Model.BringIntoView();
                    throw new InvalidOperationException(a.Label + T(" 的模型或推理强度无效。请检查 ID，移除网址与密钥。",
                        " has an invalid model or level. Check the ID and remove URLs or credentials."));
                }
                if (chosen.Model != a.Model || chosen.Effort != a.Effort ||
                    !defaults && draft.Choices.TryGetValue(a.Id, out var prior) && prior == ModelChoice.From(chosen))
                    reviewed.Add(ModelChoice.From(chosen));
            }
            foreach (string id in ids) draft.Choices.Remove(id);
            foreach (var choice in reviewed) draft.Choices[choice.Id] = choice;
            draft.OriginalPair = null;
            CloseDialog(); Draw(true);
            Notify(T("已更新本次模型选择，未调用成员。", "Updated the task model choices. No agents called."));
        });
        Modal(T("本次模型与推理", "Models and effort for this task"), panel,
            Spread(Btn(T("全部恢复默认", "Reset all"), () => Safe(() => TuneTeam(true)), style: "link", small: true),
                Buttons(Btn(T("取消", "Cancel"), CancelDialog, style: "quiet"),
                    Btn(T("应用到本次", "Apply to task"), Apply, style: "main"))), 734);
    }

    private Button TuneButton(Agent original)
    {
        var tune = Btn(T("模型", "Model"), () => Safe(() => TuneModel(original)),
            style: draft.Choices.ContainsKey(original.Id) ? "soft" : "link", small: true);
        tune.Padding = new Thickness(6, 5, 6, 5);
        tune.VerticalAlignment = VerticalAlignment.Center;
        tune.ToolTip = T("模型与推理 · ", "Model and effort · ") + original.Label + "\n" + RequestLabel(DraftAgent(original));
        AutomationProperties.SetName(tune, T("模型与推理 · ", "Model and effort · ") + original.Label);
        AutomationProperties.SetAutomationId(tune, "Tune." + original.Id);
        return tune;
    }

    private void TuneModel(Agent original, string? problem = null)
    {
        var current = DraftAgent(original);
        var model = Input(current.Model, T("模型 ID", "Model ID"), 160);
        var selector = ModelSelector(original, model, original.IsApi ? original.Provider!.ModelHint :
            T("留空跟随客户端", "Leave blank for the client default"));
        var effort = EffortSelector(current, model);
        ListedModel? checkedModel = null;
        if (draft.CheckedModels.TryGetValue(original.Id, out var prior) && prior.Folder == draft.Folder)
        {
            checkedModel = prior.Entry;
            effort.Bind([checkedModel]);
        }
        var lookup = DirectoryPicker(current, model, models =>
        {
            effort.Bind(models);
            checkedModel = models.FirstOrDefault(m => m.Id == model.Text);
        }, () => original with { Model = model.Text.Trim() });
        var summary = Col(Spread(Row(Avatar(original, 36), X(12)), Col(Txt(original.Label, 15, Ink, true),
                Txt(Method(original.Kind), 12, Muted)), true),
            Space(9), Txt(T("成员默认   ", "Saved default   ") + RequestLabel(original), 12.5, Muted, false, true));
        var panel = Col(Box(summary, Light, 10, 13, Clear), Space(16),
            Labeled(current.IsApi ? T("模型 ID", "Model ID") : T("模型 ID · 可选", "Model ID · optional"), selector),
            lookup.Field, Space(15), effort.Field, Space(15), Rule(), Space(12),
            Txt(T("本次选择适用于这位成员参与的所有步骤，包括主控规划、复核和汇总。新建任务会恢复成员默认值。",
                "A task choice covers all steps by this member, including planning, review and synthesis. A new task uses the saved default."), 12.5, Muted, false, true),
            Space(5), Txt(T("可在「成员与连接」中编辑常用型号。手动选择不会发起调用。",
                "Edit saved IDs in Connections. Manual selection sends no request."), 12, Muted, false, true));
        if (problem != null)
        {
            panel.Children.Insert(0, Space(10));
            panel.Children.Insert(0, Box(Txt(problem, 13.5, Red, true, true), "#FFF1F2", 10, 12, Clear));
        }
        void Finish()
        {
            draft.OriginalPair = null;
            CloseDialog();
            Draw(true);
        }
        void Apply(bool save)
        {
            if (byId.GetValueOrDefault(original.Id) != original)
                throw new InvalidOperationException(T("成员已变化，请重新选择。", "The agent changed. Select it again."));
            var chosen = original with { Model = model.Text.Trim(), Effort = effort.Selected() };
            ModelOptions.Check(chosen);
            if (save)
            {
                UpdateRoster(prefs.Agents.Select(a => a.Id == original.Id ? chosen : a).ToList());
                draft.Choices.Remove(original.Id);
            }
            else draft.Choices[original.Id] = ModelChoice.From(chosen);
            if (checkedModel is { Levels: not null } && checkedModel.Id == chosen.Model)
                draft.CheckedModels[chosen.Id] = (draft.Folder, checkedModel);
            Finish();
        }
        var reset = Btn(T("恢复默认", "Reset"), () => { draft.Choices.Remove(original.Id); Finish(); }, style: "link", small: true);
        reset.IsEnabled = current.ForTask;
        var save = Btn(T("设为成员默认", "Save default"), () => Safe(() => Apply(true)));
        save.IsEnabled = !queue.Busy;
        Modal(T("模型与推理", "Model and reasoning"), panel,
            Spread(reset, Buttons(Btn(T("取消", "Cancel"), CancelDialog, style: "quiet"), save,
                Btn(T("仅用于本次", "Use for task"), () => Safe(() => Apply(false)), style: "main"))), 568);
    }
}
