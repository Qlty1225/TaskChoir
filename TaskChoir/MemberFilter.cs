using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using static TaskChoir.Ui;
using static TaskChoir.Words;

namespace TaskChoir;

internal sealed partial class Workbench
{
    private enum MemberGroup { All, Ready, Chosen, Starred, Setup }

    private sealed class MemberFilter
    {
        public string Query = "";
        public MemberGroup Group;
        public double Offset;
        public void Reset() { Query = ""; Group = 0; Offset = 0; }
    }

    private readonly MemberFilter rosterFilter = new(), connectionFilter = new();
    private Draft? UserDraft => sample ? beforeSample : draft;
    private bool Participating(Agent a) => UserDraft?.Seats.Any(s => s.AgentId == a.Id) == true;

    private IEnumerable<Agent> MemberOrder() => prefs.Agents.Where(a => !a.Local)
        .OrderByDescending(a => a.Ready).ThenByDescending(a => prefs.Starred.Contains(a.Id));

    private bool Accepts(MemberFilter filter, Agent a)
    {
        bool included = filter.Group switch
        {
            MemberGroup.Ready => a.Ready,
            MemberGroup.Setup => !a.Ready,
            MemberGroup.Chosen => Participating(a),
            MemberGroup.Starred => prefs.Starred.Contains(a.Id),
            _ => true
        };
        if (!included || string.IsNullOrWhiteSpace(filter.Query)) return included;
        var model = UserDraft?.Choices.GetValueOrDefault(a.Id)?.Model;
        var index = string.Join(" ", a.Label, a.Transport, Method(a.Kind), a.Model, a.ModelList, model);
        return filter.Query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .All(word => index.Contains(word, StringComparison.CurrentCultureIgnoreCase));
    }

    private UIElement MemberSearch(MemberFilter state, Action changed, bool compact)
    {
        var query = Input(state.Query, compact ? T("搜索参与成员", "Find participants") : T("搜索连接", "Find connections"), 140);
        var id = compact ? "Roster" : "Connections";
        pageQuery = query;
        query.Name = id + "Search";
        AutomationProperties.SetAutomationId(query, query.Name);
        query.FontSize = compact ? 12.5 : 14;
        query.Padding = new Thickness(10, 4, 29, 4);
        var clear = IconBtn("\uE711", T("清除成员筛选", "Clear member filters"), () => { });
        var options = new[] { T("全部", "All"), T("已配置", "Ready"), T("已选", "Selected"), T("常用", "Starred"), T("待接入", "Set up") };
        var picker = Pick(options, (int)state.Group, _ => { }, compact ? T("参与成员筛选", "Participant filter") : T("筛选连接", "Filter connections"));
        picker.Name = id + "Filter";
        AutomationProperties.SetAutomationId(picker, picker.Name);
        picker.Width = compact ? (Zh ? 83 : 92) : 144;
        picker.FontSize = compact ? 12.5 : 13.5;
        picker.Margin = new Thickness(7, 0, 0, 0);
        void VisibilityForReset() => clear.Visibility = state.Query.Length > 0 || state.Group != MemberGroup.All ? Visibility.Visible : Visibility.Collapsed;
        bool reset = false;
        void Refresh()
        {
            if (reset) return;
            state.Query = query.Text; state.Group = (MemberGroup)Math.Max(0, picker.SelectedIndex);
            state.Offset = 0;
            VisibilityForReset();
            changed();
        }
        clear.HorizontalAlignment = HorizontalAlignment.Right;
        clear.VerticalAlignment = VerticalAlignment.Center;
        clear.Width = 26; clear.Height = 26;
        clear.Margin = new Thickness(0, 0, 3, 0);
        clear.Click += (_, _) =>
        {
            reset = true; query.Clear(); picker.SelectedIndex = 0; reset = false;
            Refresh(); query.Focus();
        };
        query.TextChanged += (_, _) => Refresh();
        picker.SelectionChanged += (_, _) => Refresh();
        VisibilityForReset();
        var text = Hint(query, compact ? T("成员或模型", "Agent or ID") :
            T("按成员、服务商、模型 ID 或 CLI / ACP / API 查找", "Search agent, provider, model ID or CLI / ACP / API"));
        text.Children.Add(clear);
        return Spread(text, picker);
    }

    private Button StarButton(Agent member)
    {
        bool marked = prefs.Starred.Contains(member.Id);
        var caption = (marked ? T("取消常用", "Unstar") : T("设为常用", "Star")) + " · " + member.Label;
        var button = IconBtn(marked ? "\uE735" : "\uE734", caption, () => Safe(() =>
        {
            var old = prefs.Starred;
            prefs.Starred = [.. old];
            if (marked) prefs.Starred.Remove(member.Id);
            else prefs.Starred.Add(member.Id);
            try { SavePrefs(); }
            catch { prefs.Starred = old; throw; }
            Draw(true);
        }), marked ? "soft" : "quiet");
        button.ToolTip = caption + "\n" + T("只改变列表顺序，不会自动加入任务。", "Changes list order only. Never selects an agent for a task.");
        return button;
    }

    private void SelectFromConnections(Agent a)
    {
        if (sample) SampleMode(false);
        Toggle(a);
    }
}
