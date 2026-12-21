using System.Windows;
using System.Windows.Controls;
using static TaskChoir.Ui;
using static TaskChoir.Words;

namespace TaskChoir;

internal sealed partial class Workbench
{
    private void ProjectPanel(StackPanel page, Session run, bool running)
    {
        if (run.Project is not { } plan) return;
        var rows = Col();
        var buttons = Buttons(Btn(T("验收依据", "Check details"), () => CheckReport(run), style: "link", small: true));
        if (!running && ProjectVersions.CanRevise(run))
            buttons.Children.Add(Btn(T("变更文件需求", "Revise project"), () => Safe(() => StartProjectVersion(run)), style: "soft", small: true));
        if (running && (plan.Repair || plan.Led) && engine is { PauseRequested: false } owner)
            buttons.Children.Add(Btn(plan.Led ? T("接管后续", "Take over") : T("暂停返工", "Hold revisions"), owner.TakeOver, style: "plain", small: true));
        int count = run.Parts.Count(p => ProjectRun.Passed(run, p));
        string original = ProjectRun.Score(plan, plan.Initial, run.Baseline);
        int revised = run.Parts.Count(p => p.Phase == Phase.Refinement && p.Calls.Count != 0);
        var panel = Col(Spread(Txt(T("项目验收", "Project check"), 15, Ink, true), buttons), Space(5),
            Txt(T($"原版 {original} 项   ·   通过方案 {count} 份   ·   返工 {revised} 次",
                $"Baseline {original}   ·   Passing proposals {count}   ·   Revisions {revised}"), 13, Violet, true, true),
            Space(7), Txt(T($"相同的 {plan.Files.Length} 个文件和 {plan.Seconds} 秒时限。", $"Same {plan.Files.Length} files and {plan.Seconds}s limit. ") +
                (plan.Verifier == null ? T("只核对预设文字和 JSON，未运行项目代码。", "Text and JSON checks only. No project code executed.") :
                    running && engine?.CheckingBaseline == true ? T("正在验收原版，尚未提交任务。", "Checking the original before dispatch.") :
                    T("原版回归  ", "Original regression  ") + (run.Baseline?.Label() ?? "—")), 12.5, Muted, false, true),
            Space(8), rows);
        if (plan.Decision != null)
            panel.Children.Insert(2, Txt(plan.Decision.Summary(), 12.5, Violet, false, true));
        if (plan.Revision != null)
            panel.Children.Insert(2, Spread(Txt(ProjectVersions.Summary(run), 12.5, Muted, false, true),
                Btn(T("核对来源", "Check source"), () => Safe(() => InspectProjectVersion(run)), style: "link", small: true)));
        if (plan.Led) ProjectAssignments(rows, run, running);
        foreach (var part in run.Parts)
        {
            var proof = part.Proof;
            bool worker = ProjectLeader.Worker(run, part);
            string role = !plan.Led ? "" : part.Phase == Phase.Planning ? T("规划  ·  ", "Plan  ·  ") :
                worker ? T("分项  ·  ", "Assignment  ·  ") : T("整合  ·  ", "Integration  ·  ");
            string title = role + part.Name + (part.Phase == Phase.Refinement ? T(" · 返工", " · Revised") : "");
            string score = ProjectLeader.Score(run, part);
            string outcome = ProjectLeader.Outcome(run, part);
            var text = Col(Txt(title, 13, Ink, true, true), Space(3),
                Txt(score + outcome + "   ·   " + part.Duration, 12.5, ProjectRun.Passed(run, part) ? Mint :
                    proof == null || part.Checking ? Muted : worker && proof.Passed ? Violet : Red, false, true));
            if (worker) text.Children.Add(Txt(string.Join(" / ", ProjectLeader.Paths(run, part)), 12, Muted, false, true));
            var actions = Buttons();
            if (!running && !run.InQueue && part.Proof != null)
                actions.Children.Add(Btn(T("核对方案", "Inspect"), () => Safe(() => Proposal(run, part)), style: "soft", small: true));
            if (!running && !run.InQueue && !run.SaveFailed && part.Status == Step.Done &&
                ProjectRun.NeedsCheck(run, part))
                actions.Children.Add(Btn(T("本机复验", "Recheck"), () => Safe(() => Recheck(run, part)), style: "plain", small: true));
            rows.Children.Add(Space(7));
            rows.Children.Add(Box(Spread(text, actions), White, 9, 10, Clear));
        }
        if (run.Change is { } change)
        {
            bool applied = change.Stage == ChangeStage.Applied;
            var part = run.Parts.Single(p => p.Id == change.PartId);
            string status = change.Stage switch
            {
                ChangeStage.Applied => T("已写回   ", "Applied   ") + part.Name,
                ChangeStage.Restored => T("已恢复原件", "Originals restored"),
                _ => T("上次写回或恢复被中断，请核对磁盘内容。", "A write was interrupted. Inspect the files.")
            };
            panel.Children.Add(Space(10));
            var entry = Txt(status, 13, Ink, true, true);
            if (change.Stage == ChangeStage.Restored || running || run.InQueue) panel.Children.Add(entry);
            else panel.Children.Add(Spread(entry, Btn(applied ? T("撤销写回", "Undo changes") : T("检查恢复", "Review recovery"),
                () => Safe(() => ConfirmProjectWrites(run, part, true)), style: "plain", small: true)));
        }
        if (engine?.PauseRequested == true && running && (plan.Repair || plan.Led))
            panel.Children.Add(Txt(T("后续转交将等待确认。", "Further handoffs will wait for approval."), 13, Violet, true, true));
        if (!plan.Led && !running && !run.Active && !run.InQueue)
        {
            panel.Children.Add(Space(9));
            panel.Children.Add(Spread(Txt(T("首轮、返工、用量与费用", "Initial results, revisions, usage and cost"), 12.5, Muted, false, true),
                Btn(T("竞技场对比", "Compare results"), () => Safe(() => ShowArena(run)), style: "soft", small: true)));
        }
        page.Children.Add(Box(panel, Light, 12, 14, Clear));
        page.Children.Add(Space(10));
    }

    private static StackPanel CheckList(ProjectPlan plan, ProjectProof? result = null)
    {
        var list = Col();
        for (int i = 0; i < plan.Rules.Length; i++)
        {
            var item = plan.Rules[i];
            string score = plan.Initial.Checks[i] == '1' ? "✓" : "×";
            if (result != null) score += "  →  " + (result.Checks.Length == 0 ? "—" : result.Checks[i] == '1' ? "✓" : "×");
            list.Children.Add(Box(Txt($"{i + 1}.    {score}     {item.Description()}", 12.5, Ink, false, true), Light, 8, 10, Clear));
            list.Children.Add(Space(6));
        }
        return list;
    }

    private void CheckReport(Session run)
    {
        var plan = run.Project!;
        var body = Col(Txt(T("原版检查结果", "Baseline checks"), 14, Ink, true), Space(8), CheckList(plan),
            Space(10), Txt(T("原始文件快照", "Input snapshot"), 14, Ink, true), Space(5),
            Txt(run.Folder, 12, Muted, false, true), Space(6), Txt("SHA-256   " + ProjectFiles.Key(plan.Files), 12, Muted, false, true),
            Space(12), ProjectFileList(plan.Files));
        if (plan.Verifier != null)
        {
            body.Children.Insert(0, Col(ToolSummary(plan.Verifier), Space(10),
                run.Baseline == null ? Txt(T("未执行", "Not run"), 13, Muted) : VerificationDetails(run.Baseline), Space(12)));
        }
        Modal(T("验收依据", "Check details"), body, Buttons(Btn(T("返回任务", "Back to session"), CancelDialog, style: "main")), 675);
    }

    private static StackPanel Delta(SourceFile[] original, SourceFile[] updated)
    {
        var list = Col();
        for (int i = 0; i < original.Length; i++)
        {
            SourceFile a = original[i], b = updated[i];
            if (a == b) continue;
            int first = 0, tail = 0;
            while (first < a.Text.Length && first < b.Text.Length && a.Text[first] == b.Text[first]) first++;
            while (tail < Math.Min(a.Text.Length, b.Text.Length) - first && a.Text[^(tail + 1)] == b.Text[^(tail + 1)]) tail++;
            int line = 1 + a.Text.AsSpan(0, first).Count('\n');
            int from = first == 0 ? 0 : a.Text.LastIndexOf('\n', first - 1) + 1;
            string Range(string text)
            {
                int nextLine = text.IndexOf('\n', text.Length - tail);
                string area = text[from..(nextLine < 0 ? text.Length : nextLine)];
                return area.Length == 0 ? T("（空）", "(empty)") : area;
            }
            list.Children.Add(Space(10));
            list.Children.Add(Txt($"{a.Path}    ·    " + T($"从第 {line} 行起", $"From line {line}"), 13.5, Ink, true, true));
            list.Children.Add(Space(6));
            list.Children.Add(Box(Col(Txt(T("−  变更前", "−  Before"), 12, Red, true), Space(4), PagedText(Range(a.Text), 12.5, 135)), "#FFF1ED", 9, 11, Clear));
            list.Children.Add(Space(5));
            list.Children.Add(Box(Col(Txt(T("+  变更后", "+  After"), 12, Mint, true), Space(4), PagedText(Range(b.Text), 12.5, 135)), "#E4F7F0", 9, 11, Clear));
            var more = new Expander { Header = T("核对完整文件与哈希", "Full files and hashes") };
            more.Expanded += (_, _) => more.Content ??= Col(Txt(a.Digest, 12, Muted, false, true), PagedText(a.Text, 12, 150),
                Space(8), Txt(b.Digest, 12, Muted, false, true), PagedText(b.Text, 12, 150));
            list.Children.Add(Space(6)); list.Children.Add(more);
        }
        return list;
    }

    private void Proposal(Session run, Part part)
    {
        if (!ProjectRun.Audit(run, part)) throw ProjectRun.Invalid();
        var plan = ProjectLeader.Scope(run, part);
        bool worker = ProjectLeader.Worker(run, part);
        var proof = part.Proof!;
        bool measured = proof.Snapshot.Length > 0;
        bool passed = ProjectRun.Passed(run, part);
        string reason = ProjectLeader.Outcome(run, part);
        var title = Txt(reason + "    " + ProjectLeader.Score(run, part), 15, passed ? Mint :
            worker && proof.Passed ? Violet : Red, true, true);
        var panel = Col(title, Space(7), Txt(T($"副本核对 {proof.Millis} ms   ·   修改 {proof.Files} 个文件",
            $"Copy checks {proof.Millis} ms   ·   {proof.Files} file(s) changed"), 12.5, Muted, false, true));
        var buttons = Buttons(Btn(T("返回任务", "Back to session"), CancelDialog, style: "quiet"));
        if (worker)
            panel.Children.Add(Txt(T("本次只核对分工范围，需主控整合后才能验收写回。", "Assignment only. Only a verified integration may be applied."), 13, Violet, true, true));
        if (!worker && plan.Revision != null)
        {
            string audit;
            try { audit = ProjectVersions.Audit(store, run, part); }
            catch (InvalidOperationException) { audit = T("来源已变化或不可用，本版不能写回。", "Source unavailable or changed. Applying is disabled."); passed = false; }
            panel.Children.Add(Space(8));
            panel.Children.Add(Txt(audit, 13, passed ? Mint : Red, true, true));
        }
        if (part.Verification != null)
        {
            panel.Children.Add(Space(8));
            panel.Children.Add(Box(VerificationDetails(part.Verification), Light, 9, 12, Clear));
        }
        if (measured)
        {
            panel.Children.Add(Space(10));
            if (plan.Rules.Length > 0)
                panel.Children.Add(new Expander { Header = T("逐项核对   原版 → 方案", "Per check   Baseline → Proposal"),
                    Content = CheckList(plan, proof), IsExpanded = !proof.Passed });
            var patch = ProjectJudge.Patch(plan.Files, part.Answer);
            if (plan.Led && !worker) panel.Children.Add(CompareContributions(run, patch.Files));
            panel.Children.Add(Delta(plan.Files, patch.Files));
            panel.Children.Add(Space(10));
            panel.Children.Add(Txt("SHA-256   " + proof.Snapshot, 12, Muted, false, true));
        }
        if (passed && run.Temporary)
            panel.Children.Add(Txt(T("临时会话仅可预览，不保留用于撤销的项目原件。", "Preview only. Temporary sessions keep no durable undo copy."), 13, Violet, true, true));
        if (passed && !run.Temporary && !run.SaveFailed && run.Change is null or { Stage: ChangeStage.Restored })
            buttons.Children.Add(Btn(T("检查写回", "Review changes"), () => Safe(() => ConfirmProjectWrites(run, part, false)), style: "main"));
        Modal(T("核对方案  ·  ", "Inspect  ·  ") + Short(part.Name, 28), panel, buttons, 710);
    }

    private void ConfirmProjectWrites(Session run, Part part, bool restore)
    {
        if (view != View.Run || selected != run || queue.Busy) throw new InvalidOperationException(T(
            "请等待当前队列结束后重新核对方案。", "Wait for the current queue to finish and review the proposal again."));
        var plan = ProjectWrite.Preview(store, run, part, restore);
        int count = plan.Modified.Count();
        var warning = Txt(restore
            ? T($"将用加密记录中的原件恢复 {count} 个文件。只恢复与已写回方案完全一致的内容。",
                $"Restore {count} files from the encrypted originals. Only exact matches with the applied proposal can be restored.")
            : T($"将替换以下 {count} 个文件。仅通过所列验收条件，请另行检查代码与项目行为。保留本条加密记录才能撤销。",
                $"Replace {count} files. Only the listed checks passed. Review the code and behavior separately. Keep this encrypted record for undo."),
            13, Red, true, true);
        var body = Col(warning, Space(10), Txt(plan.Folder, 13, Ink, true, true), Space(9),
            Txt(string.Join("\n", plan.Modified.Select(i => plan.Before[i].Path)), 13, Muted, false, true),
            Delta(plan.Before, plan.After));
        var proceed = Btn(restore ? T("确认恢复", "Restore files") : T("确认写回", "Apply changes"), () => Safe(() =>
        {
            if (view != View.Run || selected != run || queue.Busy) throw ProjectRun.Invalid();
            try { ProjectWrite.Commit(store, run, plan); }
            finally { CloseDialog(); records.Refresh(run); Draw(true); }
            Notify(restore ? T("已恢复项目原件。", "Originals restored.") : T("已写回并核对文件。可在任务中撤销。", "Changes applied and verified. Undo is available here."));
        }), style: "main");
        proceed.IsEnabled = false;
        var agree = new CheckBox { Name = "ConfirmProjectWrite", Content = T("已核对目标目录和全部文件差异", "I reviewed the destination and all changes") };
        agree.Checked += (_, _) => proceed.IsEnabled = true;
        agree.Unchecked += (_, _) => proceed.IsEnabled = false;
        Modal(restore ? T("检查恢复", "Review recovery") : T("确认项目写回", "Confirm file changes"), body,
            Col(agree, Space(12), Buttons(Btn(T("取消", "Cancel"), CancelDialog, style: "quiet"), proceed)), 720,
            restore ? null : () => Safe(() => Proposal(run, part)));
    }
}
