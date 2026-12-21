using Microsoft.Win32;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using static TaskChoir.Ui;
using static TaskChoir.Words;

namespace TaskChoir;

internal sealed partial class Workbench
{
    private void ExportTemplate(Recipe item)
    {
        string json = TeamFile.FromRecipe(item).Encode();
        var content = Col(Txt(T("导出名称、分工、协作方式、并发上限和角色位置。请检查指令中的隐私信息。连接、模型和授权留在本机。额外的汇总成员需重新选择。",
        "Exports the name, roles, workflow, concurrency and role positions. Review private details. Connections, models and permissions stay local. Reassign external synthesizers."), 13, Muted, false, true),
            Space(12), Box(Readable(json, 13, 290), Light, 10, 10, Clear));
        Confirm(T("导出便携模板", "Export portable team"), content, T("选择保存位置", "Save as"), () =>
        {
            var dialog = new SaveFileDialog { FileName = "team.choir.json", Filter = "TaskChoir|*.choir.json", DefaultExt = ".choir.json" };
            if (dialog.ShowDialog(Window.GetWindow(this)) == true)
            {
                File.WriteAllText(dialog.FileName, json, new UTF8Encoding(false)); Notify(T("已保存模板。", "Team exported."));
            }
        });
    }

    private void OpenTemplate() => Safe(() =>
    {
        var dialog = new OpenFileDialog { Filter = "TaskChoir|*.choir.json;*.json" };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        if (new FileInfo(dialog.FileName).Length > 100000) throw new InvalidDataException(T("模板文件过大。", "Template exceeds 100 KB."));
        InspectTemplate(TeamFile.Parse(File.ReadAllText(dialog.FileName, new UTF8Encoding(false, true))));
    });

    internal void InspectTemplate(TeamFile plan)
    {
        var choices = prefs.Agents.Where(x => x.Ready && !x.Local).ToArray();
        var assignments = new List<ComboBox>();
        string note = plan.Coordinator > 0
            ? T("主控协作  ·  请选择主控和候选成员。分工偏好需要再次勾选才会分享。", "Coordinator  ·  Choose a planner and candidates. Sharing hints requires another opt-in.")
            : Enum.Parse<Flow>(plan.Workflow).Caption() + "  ·  " + T("请检查所有指令，并为每项分工指定本机成员。", "Review each instruction and assign your own agents.");
        var panel = Col(Txt(plan.Name, 17, Ink, true, true), Space(6), Txt(note, 13, Muted, false, true));
        bool enough = choices.Length >= plan.Roles.Length;
        if (!enough)
        {
            panel.Children.Add(Space(12));
            panel.Children.Add(Txt(T($"需要 {plan.Roles.Length} 个已配置成员。可先查看分工，再前往连接管理。",
                $"Requires {plan.Roles.Length} configured agents. Review the assignments and set up connections."), 13, Red, false, true));
        }
        for (int i = 0; i < plan.Roles.Length; i++)
        {
            var pick = Pick(choices.Select(x => x.Label), i < choices.Length ? i : -1, _ => { }, T("分配成员", "Assign agent"));
            assignments.Add(pick); panel.Children.Add(Space(14));
            string header = T("角色 ", "Role ") + (i + 1) + (plan.Coordinator == i + 1 ? T("  ·  主控", "  ·  Coordinator") :
                plan.Synthesis == i + 1 ? T("  ·  兼任汇总", "  ·  also synthesizes") : "");
            var fallback = plan.Coordinator > 0 ? T("由主控分析任务并分工", "Plan and assign by goal") : T("独立作答", "Independent answer");
            panel.Children.Add(Box(Col(Txt(header, 13, Violet, true), Space(5), Readable(plan.Roles[i].Length == 0 ? fallback : plan.Roles[i], 13, 105), Space(10), pick), Light, 10, 11, Clear));
        }
        void Apply() => Safe(() =>
        {
            if (!enough) { Go(View.Agents); return; }
            if (assignments.Any(x => x.SelectedIndex < 0)) throw new ArgumentException(T("请选择成员。", "Select an agent for each role."));
            var recipe = plan.Bind(assignments.Select(b => choices[b.SelectedIndex]).ToList());
            UseTeam(recipe, null);
        });
        Modal(T("检查团队模板", "Review team template"), panel,
            Buttons(Btn(T("取消", "Cancel"), CancelDialog, style: "quiet"), Btn(enough ? T("用于草稿", "Apply to draft") : T("连接成员", "Set up agents"), Apply, style: "main")), 570);
    }
}
