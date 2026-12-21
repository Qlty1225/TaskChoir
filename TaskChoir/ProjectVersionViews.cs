using System.Windows;
using System.Windows.Controls;
using static TaskChoir.Ui;
using static TaskChoir.Words;

namespace TaskChoir;

internal sealed partial class Workbench
{
    private void StartProjectVersion(Session parent)
    {
        ProjectRun.CheckCurrent(store, parent);
        var plan = parent.Project!;
        var files = Col(Txt(parent.Folder, 13, Ink, true, true), Space(9));
        foreach (var file in plan.Files) files.Children.Add(Txt(file.Path, 12.5, Muted, false, true));
        string baseText = parent.Change?.Stage == ChangeStage.Applied
            ? T("与上次确认写回的文件比较。", "Compare to the last applied files.")
            : T("与原版输入比较。尚未写回的建议不会带入。", "Compare to the previous inputs. Unapplied suggestions stay out.");
        var panel = Col(Txt(baseText + T("仅重新读取下列文件。此处不会调用成员、执行测试或写回项目。",
            " Read only the following files. This step makes no calls, runs no tests and writes no files."), 13, Muted, false, true), Space(11),
            Box(files, Light, 10, 12, Clear));
        void Read()
        {
            var source = ProjectVersions.Capture(store, parent);
            var prior = plan.Team.Select(t => byId.GetValueOrDefault(t.Id)).OfType<Agent>().Where(a => a.Ready && !a.Local).ToArray();
            var selectedId = source.Revision.AppliedPart == null ? null : parent.Parts.Single(p => p.Id == source.Revision.AppliedPart).AgentId;
            var chosen = prior.FirstOrDefault(a => a.Id == selectedId);
            var scope = source.Current.Where((f, i) => source.Revision.Prior[i].MayEdit && source.Changed(i))
                .Select(f => f.Path).ToHashSet();
            if (scope.Count == 0 && source.Revision.Prior.Count(f => f.MayEdit) == 1)
                scope.Add(source.Revision.Prior.Single(f => f.MayEdit).Path);
            EditProjectVersion(new ProjectDraft
            {
                Folder = parent.Folder, Brief = parent.Text, Limit = parent.Limit,
                Minutes = Math.Max(1, (int)Math.Ceiling(plan.Seconds / 60d)), Repair = false,
                Members = chosen == null ? prior : [chosen], Checks = plan.Rules.ToList(),
                Files = source.Current.Select(f => f with { Editable = scope.Contains(f.Path) }).ToList(),
                Verifier = plan.Verifier, Origin = source
            });
        }
        Modal(T("变更文件需求", "Revise project"), panel, Buttons(Btn(T("取消", "Cancel"), CancelDialog, style: "quiet"),
            Btn(T("检查文件变化", "Check file changes"), () => Safe(Read), style: "main")), 610);
    }

    private void EditProjectVersion(ProjectDraft work)
    {
        var source = work.Origin!;
        var version = source.Revision;
        var goal = Input(work.Brief, T("新版需求", "New brief"), TextLimits.Brief, true);
        goal.Name = "FileVersionBrief";
        goal.Height = 96;
        var old = new Expander { Header = T("对照上版需求", "Compare earlier brief"),
            Content = PagedText(source.Parent.Text, 13, 140) };
        var files = Col();
        var choices = new List<(CheckBox Field, string Path)>();
        var people = new WrapPanel();
        var team = new List<(CheckBox Field, Agent Agent)>();
        var members = prefs.Agents.Where(a => a.Ready && !a.Local).OrderByDescending(a =>
            source.Parent.Project!.Team.Any(t => t.Id == a.Id)).ToArray();
        var scope = Txt("", 13, Violet, true, true);
        var action = Btn(T("沿用并核对检查", "Review retained checks"), () => Safe(Next), style: "main");
        void Update()
        {
            int editable = choices.Count(pair => pair.Field.IsChecked == true);
            int selected = team.Count(pair => pair.Field.IsChecked == true);
            action.IsEnabled = editable > 0 && selected is >= 1 and <= 6 && !string.IsNullOrWhiteSpace(goal.Text);
            scope.Text = T($"可改 {editable} 个  ·  锁定 {work.Files.Count - editable} 个  ·  仅调用所选 {selected} 位成员",
                $"{editable} editable  ·  {work.Files.Count - editable} locked  ·  {selected} selected agent(s)");
        }
        int changes = 0;
        for (int i = 0; i < version.Prior.Length; i++)
        {
            var file = work.Files[i];
            bool changed = source.Changed(i);
            if (changed) changes++;
            var pick = new CheckBox
            {
                Name = "VersionEdit" + i, IsChecked = file.Editable, IsEnabled = version.Prior[i].MayEdit,
                Content = Txt(file.Path, 13, Ink, true, true), VerticalContentAlignment = VerticalAlignment.Center
            };
            pick.Checked += (_, _) => Update();
            pick.Unchecked += (_, _) => Update();
            choices.Add((pick, file.Path));
            var condition = changed ? T("磁盘有变化", "Changed on disk")
                : pick.IsEnabled ? T("与上版一致", "Unchanged") : T("只读参考", "Reference");
            files.Children.Add(Spread(pick, Txt(condition, 12.5, changed ? "#995022" : Muted, changed)));
            files.Children.Add(Space(8));
        }
        foreach (var agent in members)
        {
            var earlier = source.Parent.Project!.Team.FirstOrDefault(m => m.Id == agent.Id);
            string suffix = earlier == null ? T("  新成员", "  New")
                : earlier.Route != Participant.Fingerprint(agent) ? T("  连接有变化", "  Connection changed") : "";
            var item = new CheckBox
            {
                Name = "FileVersionAgent" + team.Count, Content = Short(agent.Label, 34) + suffix,
                IsChecked = work.Members.Any(a => a.Id == agent.Id), Margin = new Thickness(0, 2, 14, 7)
            };
            item.Checked += (_, _) => Update(); item.Unchecked += (_, _) => Update();
            team.Add((item, agent)); people.Children.Add(item);
        }
        goal.TextChanged += (_, _) => Update();
        Update();
        var panel = Col(old, Space(8), Labeled(T("新版需求", "New brief"), goal), Space(12),
            Txt(T($"检测到 {changes} 个文件变化。勾选本次允许修改的文件。", $"Changed files {changes}   ·   Select the files that may be edited."), 13, Ink, true, true),
            Space(6), Txt(T("所有原文件仍会作为输入发送，未勾选文件锁定。共同需求和参考文件变化可能影响每份旧方案。",
                "All files remain inputs. Unchecked files are locked. Changed requirements or references may affect every previous proposal."),
                12.5, Muted, false, true), Space(10), Box(files, Light, 10, 12, Clear));
        if (changes != 0)
        {
            var diff = new Expander { Header = T("对照上版与当前磁盘", "Compare earlier and current files") };
            diff.Expanded += (_, _) => diff.Content ??= Delta(source.Before, source.Current);
            panel.Children.Add(Space(7)); panel.Children.Add(diff);
        }
        panel.Children.Add(Space(14));
        panel.Children.Add(Txt(T("本次参评成员", "Participants for this version"), 13, Ink, true));
        panel.Children.Add(Space(9));
        panel.Children.Add(people);
        if (members.Length == 0) panel.Children.Add(Txt(T("请先接入可用成员。", "Configure a member first."), 13, Red));
        panel.Children.Add(Space(7));
        panel.Children.Add(scope);
        void Next()
        {
            var targets = choices.Where(pair => pair.Field.IsChecked == true).Select(pair => pair.Path).ToHashSet();
            work.Files = source.Select(targets).ToList();
            work.Brief = goal.Text.Trim();
            work.Members = team.Where(pair => pair.Field.IsChecked == true).Select(pair => pair.Agent).ToArray();
            if (work.Members.Length < 2 || !work.Members.Any(m => m.Id == work.Lead)) work.Lead = null;
            work.Dispatch = false;
            work.Prices = work.Prices?.For(work.Members);
            foreach (var check in version.Tests)
                if (!targets.Contains(check.Path) && !work.Checks.Contains(check)) work.Checks.Add(check);
            if (work.Checks.Count > 24) throw new InvalidOperationException(T("请减少新增检查，再锁定文件。", "Remove extra checks before locking more files."));
            ConfigureChecks(work);
        }
        Modal(T("变更文件需求", "Revise project") + $"   ·   v{version.Number - 1} → v{version.Number}", panel,
            Buttons(Btn(T("取消", "Cancel"), CancelDialog, style: "quiet"), action), 700);
    }

    private void InspectProjectVersion(Session run)
    {
        var previous = ProjectVersions.Parent(store, run);
        var plan = run.Project!;
        var revision = plan.Revision!;
        var body = Col(Txt(ProjectVersions.Summary(run), 13, Violet, true, true), Space(13),
            Txt(T("上版需求", "Previous brief"), 13, Ink, true), PagedText(previous.Text, 13, 130),
            Space(7), Txt(T("本版需求", "Current brief"), 13, Ink, true), PagedText(run.Text, 13, 130),
            Space(10), Txt(T("本版输入与上版的差异", "Changes in the input files"), 14, Ink, true));
        var diff = Delta(ProjectVersions.Saved(previous), plan.Files);
        body.Children.Add(diff.Children.Count == 0 ? Txt(T("文件内容未变。", "File contents unchanged."), 13, Muted) : diff);
        foreach (var test in revision.Tests.Except(plan.Rules))
            body.Children.Add(Txt("−  " + test.Description(), 13, Red, false, true));
        foreach (var test in plan.Rules.Except(revision.Tests))
            body.Children.Add(Txt("+  " + test.Description(), 13, Mint, false, true));
        body.Children.Add(Space(12));
        body.Children.Add(Txt(T("输入快照 SHA-256   ", "Input SHA-256   ") + ProjectFiles.Key(plan.Files), 12, Muted, false, true));
        Modal(T("核对来源", "Check source"), body, Buttons(Btn(T("返回任务", "Back"), CancelDialog, style: "quiet"),
            Btn(T("打开上一版", "Open previous"), () => Safe(() => Go(View.Run, records.Open(previous.Id))), style: "main")), 690);
    }
}
