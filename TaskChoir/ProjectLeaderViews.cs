using System.Windows;
using System.Windows.Controls;
using static TaskChoir.Ui;
using static TaskChoir.Words;

namespace TaskChoir;

internal sealed partial class Workbench
{
    private void ProjectAssignments(StackPanel rows, Session run, bool running)
    {
        var plan = run.Project!;
        string message = T("主控  ·  ", "Lead  ·  ") + plan.Team[0].Name +
            T("   分项只核对负责的文件，整合后才可写回。", "   Assigned files are checked separately. Only an integration can be applied.");
        if (!running && run.Routing == null && run.Parts[0].Status == Step.Done)
            message += T(" 当前没有有效分工，请手动分配。", " No valid assignments. Assign the files manually.");
        var note = Txt(message, 12.5, Ink, true, true);
        if (!running && !queue.Busy && ProjectLeader.CanEdit(run))
            rows.Children.Add(Spread(note, Btn(T("调整分工", "Edit assignments"), () => Safe(() => LeaderMapEditor(run)), style: "soft", small: true)));
        else if (!running && !queue.Busy && ProjectLeader.CanPrepare(run))
            rows.Children.Add(Spread(note, Btn(T("准备下一步", "Prepare next step"), () => Safe(() =>
            {
                ProjectRun.CheckCurrent(store, run);
                if (queue.Busy || !ProjectLeader.CanPrepare(run)) throw ProjectRun.Invalid();
                EditFeedback(run, () => ProjectLeader.Advance(run));
            }), style: "soft", small: true)));
        else rows.Children.Add(note);
        if (run.Routing == null) return;
        var assignments = Col();
        foreach (var job in run.Routing.Jobs)
            assignments.Children.Add(Col(Space(6), Txt(plan.Team[job.Slot].Name + "   ·   " + string.Join(" / ", job.Files), 13, Ink, true, true),
                Txt(job.Task, 12.5, Muted, false, true)));
        rows.Children.Add(Space(6));
        rows.Children.Add(new Expander { Header = T("查看分工与任务", "View assignments"), Content = assignments });
    }

    private void LeaderMapEditor(Session run)
    {
        ProjectRun.CheckCurrent(store, run);
        if (!ProjectLeader.CanEdit(run) || queue.Busy) throw ProjectRun.Invalid();
        var plan = run.Project!;
        var jobs = run.Routing?.Jobs ?? [];
        var people = plan.Team.Skip(1).Select((m, i) => $"#{i + 1}   " + m.Name).ToArray();
        var choices = new List<(string Path, ComboBox Member)>();
        var roles = new List<TextBox>();
        var body = Col(Txt(T("每个可改文件指定一名执行者。所有接收者都会看到全部所选文件。只保存分工，确认转交后才会发送。",
            "Choose one owner per editable file. Everyone sees all selected files. Saving assignments does not send them. Review the handoff next."),
            13, Ink, false, true), Space(9),
            new Expander { Header = T("主控原始答复", "Original plan"), Content = PagedText(run.Parts[0].Answer, 12.5, 150) });
        foreach (var file in plan.Files.Where(f => f.Editable))
        {
            var job = jobs.FirstOrDefault(j => j.Files.Contains(file.Path));
            var selection = Pick(people, job == null ? -1 : job.Slot - 1, _ => { }, file.Path);
            selection.Name = "FileOwner" + choices.Count;
            choices.Add((file.Path, selection));
            body.Children.Add(Space(9));
            body.Children.Add(Columns([Txt(file.Path, 13, Ink, true, true), selection]));
        }
        body.Children.Add(Space(12));
        body.Children.Add(Txt(T("未分配文件的成员不会收到任务。", "Workers with no files will not be called."), 12.5, Muted, false, true));
        for (int i = 1; i < plan.Team.Length; i++)
        {
            string text = jobs.FirstOrDefault(job => job.Slot == i)?.Task ??
                T("按共同目标修改所分配的文件。", "Apply the brief to your assigned files.");
            var input = Input(text, people[i - 1], 1000, true);
            input.Name = "FileRole" + i;
            input.Height = 80;
            roles.Add(input);
            body.Children.Add(Space(8));
            body.Children.Add(Labeled(people[i - 1], input));
        }
        void Save()
        {
            if (queue.Busy || !ProjectLeader.CanEdit(run)) throw ProjectRun.Invalid();
            var assigned = choices.GroupBy(pair => pair.Member.SelectedIndex + 1).OrderBy(g => g.Key)
                .Select(g => new FileJob(g.Key, g.Select(pair => pair.Path).ToArray(), g.Key < 1 ? "" : roles[g.Key - 1].Text.Trim())).ToArray();
            if (!ProjectLeader.Covers(plan, assigned))
                throw new InvalidOperationException(T("请为每个文件指定成员，并填写相应任务。", "Select an owner for each file and fill in the corresponding task."));
            ProjectRun.CheckCurrent(store, run);
            EditFeedback(run, () => ProjectLeader.Assign(run, assigned, true));
        }
        Modal(T("调整分工", "Edit assignments"), body, Buttons(Btn(T("取消", "Cancel"), CancelDialog, style: "quiet"),
            Btn(T("保存分工", "Save assignments"), () => Safe(Save), style: "main")), 665);
    }

    private static Expander CompareContributions(Session run, SourceFile[] integrated)
    {
        var rows = Col();
        foreach (var part in ProjectLeader.Contributions(run))
        {
            var scope = ProjectLeader.Scope(run, part);
            var patch = part.Proof?.Snapshot.Length > 0 ? ProjectJudge.Patch(scope.Files, part.Answer).Files : null;
            foreach (var path in ProjectLeader.Paths(run, part))
            {
                var original = scope.Files.Single(f => f.Path == path);
                var proposed = patch?.Single(f => f.Path == path);
                var final = integrated.Single(f => f.Path == path);
                string kind = proposed == null ? T("没有可比补丁", "No comparable patch") :
                    final.Digest == proposed.Digest ? (original.Digest == final.Digest ? T("均未改动", "Both unchanged") :
                        T("保留分项修改", "Matches contribution")) :
                    final.Digest == original.Digest ? T("恢复原文", "Reverted to original") : T("整合有改动", "Changed in integration");
                rows.Children.Add(Txt(path + "   ·   " + part.Name + "   ·   " + kind, 12.5, Ink, true, true));
                if (proposed != null && proposed.Digest != final.Digest)
                    rows.Children.Add(Delta([proposed], [final]));
                rows.Children.Add(Space(8));
            }
        }
        return new Expander { Header = T("对比分项与整合结果", "Compare contributions to integration"), Content = rows };
    }
}
