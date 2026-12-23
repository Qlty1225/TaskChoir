using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using static TaskChoir.Ui;
using static TaskChoir.Words;

namespace TaskChoir;

internal sealed partial class Workbench
{
    private bool CanDelegate => ManagedDraft && draft.Seats.Count >= 2 && !draft.NeedsController;
    private bool HoldDelegation => draft.ConfirmHandoffs;

    private static UIElement PlanningTeam(Coordination coordinator, List<Agent> targets)
    {
        bool details = coordinator.Team.Any(m => m.Candidate != null);
        var panel = Col(Txt(details ?
            T("主控看到任务、候选姓名、已选偏好及候选的接入方式、模型 ID 和推理强度。",
                "The coordinator sees the brief, candidate names, shared preferences, channels, model IDs and effort.") :
            T("主控看到任务、候选姓名和已选偏好。候选模型配置未附上。",
                "The coordinator sees the brief, candidate names and shared preferences. Model details excluded."),
            12.5, Muted, false, true), Space(9));
        foreach (var (m, i) in coordinator.Team.Select((m, i) => (m, i)))
        {
            Agent? target = targets.FirstOrDefault(t => t.Id == m.Id);
            string model = m.Candidate is { } info ? "   ·   " + info.Channel + "   ·   " +
                (info.Model == "" ? T("客户端默认", "Client default") : info.Model) + "   ·   " +
                ModelOptions.Label(info.Effort) + (info.Effort == "" ? "" : " (" + info.Effort + ")") :
                target == null ? "" : "   ·   " + T("请求模型 ", "Requested model ") + RequestLabel(target);
            bool harness = target?.Kind == Adapter.DeepSeekHarness && HarnessSource(target.Model).Length > 0;
            var who = harness
                ? Col(Txt(m.Name + "   ·   " + ShortModelName(target!) + "   ·   " +
                    T("推理 ", "Effort ") + ModelOptions.Label(target!.Effort) +
                    (target.Effort == "" ? "" : " (" + target.Effort + ")"), 13, Ink, true, true),
                    Txt((m.Candidate?.Channel is { } channel ? channel + "   ·   " : "") +
                        T("请求模型 ", "Requested model ") + target.Model, 12.5, Muted, false, true))
                : Col(Txt(m.Name + model, 13, Ink, true, true));
            if (m.Brief.Length > 0) who.Children.Add(Txt(m.Brief, 12.5, Ink, false, true));
            if (target != null)
                who.Children.Add(Txt(target.IsApi ? new Uri(target.Host).Authority : target.Location, 12, Muted, false, true));
            var badge = i == 0 ? Pill(T("主控", "Lead")) : Pill("#" + i, Light, Muted);
            badge.VerticalAlignment = VerticalAlignment.Top;
            panel.Children.Add(Spread(Row(badge, X(10)), who, true));
            panel.Children.Add(Space(9));
        }
        return panel;
    }

    private void DelegateBrief() => Safe(() =>
    {
        if (!CanDelegate || layer.Visibility == Visibility.Visible) return;
        if (string.IsNullOrWhiteSpace(draft.Text))
        {
            composer?.Focus();
            Notify(T("请先输入共同任务。", "Enter your task."));
            return;
        }
        if (CheckDraftLevels()) ReviewDelegation();
    });

    // Both Start and Delegate reach the same review. Preparing a review
    // never grants dispatch, even when the draft suggests automatic mode.
    private void ReviewDelegation()
    {
        if (draft.NeedsController)
        {
            Notify(T("原主控不可用，请先重新选择主控。", "Original coordinator unavailable. Choose a replacement first."));
            return;
        }
        if (!CanDelegate) { CoordinatorSetup(ControllerIndex(), 1, !HoldDelegation); return; }
        ReviewCoordination(ControllerIndex(), 1, !HoldDelegation, quick: true);
    }

    private static string CallLimit(int workers, int budget) => T(
        $"最多 {3 + workers + budget} 次调用   ·   主控 3 次，执行最多 {workers} 次，返工最多 {budget} 次",
        $"Up to {3 + workers + budget} calls   ·   Coordinator 3   ·   Workers {workers}   ·   Revision limit {budget}");

    private void ReviewCoordination(int leader, int budget, bool automatic, bool quick, bool shareModels = false)
    {
        if (!CanDelegate || leader < 0 || leader >= draft.Seats.Count || quick && automatic && HoldDelegation)
            throw new InvalidOperationException(T("请重新核对成员和暂停设置。", "Review the team and hold settings again."));
        var seats = CoordinatorSeats();
        var r = Director.Create(draft.Text, draft.Folder, draft.Limit, seats, seats[leader].AgentId,
            DraftRoster(), draft.Storage, budget, automatic, shareModels);
        string warning = automatic ? T("确认一次后，主控将直接调用选中的成员，自动复核、按需返工并汇总。只在下列团队内转交，遇到长答复、疑似凭据或无效计划会暂停。可随时接管。",
            "One approval covers assignments, worker calls, review, revisions and synthesis within this team. Take over anytime. Long replies, likely credentials or invalid plans pause dispatch.") :
            T("只向主控发送规划请求，其他步骤将等你确认。", "Only the coordinator receives a planning request. All later calls wait for approval.");
        if (queue.Busy) warning += T(" 本任务将排队，可在启动前撤回。", " Queued. Withdraw before startup.");
        void EditScope() { CloseDialog(); Safe(() => CoordinatorSetup(leader, budget, automatic, shareModels)); }
        var share = new CheckBox
        {
            Name = "ShareCandidateModels", IsChecked = shareModels, VerticalAlignment = VerticalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center, Foreground = Paint(Ink),
            Content = Txt(T("让主控参考候选模型配置", "Share candidate model details"), 13, Ink, true, true)
        };
        AutomationProperties.SetName(share, T("让主控参考候选模型配置", "Share candidate model details"));
        // A new preview also clears any earlier credential acknowledgment. A
        // change in data shared with the lead cannot inherit a prior consent.
        share.Click += (_, _) => Safe(() =>
        {
            share.IsChecked = shareModels;
            ReviewCoordination(leader, budget, automatic, quick, !shareModels);
        });
        var edits = Spread(share, Btn(T("调整范围", "Adjust scope"), EditScope, style: "soft", small: true));
        ConfirmSend(r, r.Parts, T("确认主控协作", "Confirm coordination"),
            automatic ? T("授权本次自动执行", "Authorize this run") : T("仅发送规划", "Send plan request"), () => Start(r),
            CallLimit(seats.Length - 1, budget) + "\n" + warning +
                T("\n只读文本任务。另行确认的重试不计入上限。", "\nRead-only text task. Separately approved retries are additional."),
            back: quick ? null : () => CoordinatorSetup(leader, budget, automatic, shareModels), editFolder: true, planActions: edits);
    }

    private void CoordinatorSetup(int leader, int budget, bool auto, bool shareModels = false)
    {
        if (sample || string.IsNullOrWhiteSpace(draft.Text))
            throw new InvalidOperationException(T("请先输入共同任务。", "Enter a shared brief first."));
        var seats = CoordinatorSeats();
        if (seats.Length < 2 || seats.Any(s => !byId.TryGetValue(s.AgentId, out var a) || !a.Ready || a.Local))
        {
            Modal(T("主控协作", "Coordinator"), Txt(T("请在协作台选择至少两位已接入成员。第一位可以负责规划，其他成员执行具体工作。",
                "Select at least two configured members in the workspace. Pick one to plan the work and others to carry it out."), 14, Ink, false, true),
                Buttons(Btn(T("返回协作台", "Back to workspace"), CancelDialog, style: "main")), 475);
            return;
        }
        if (leader < 0) leader = Math.Max(0, Array.FindIndex(seats, s => s.AgentId == draft.Lead));
        var names = seats.Select(s => byId[s.AgentId].Label).ToArray();
        var pick = Pick(names, leader, _ => { }, T("主控成员", "Coordinator"));
        pick.Name = "CoordinatorChoice";
        var cap = Pick(Enumerable.Range(0, seats.Length).Select(n => n.ToString()), budget, _ => { }, T("返工上限", "Revision limit"));
        cap.Name = "CoordinatorBudget";
        var autoRun = new CheckBox
        {
            Name = "CoordinatorAutomatic", IsChecked = auto, VerticalContentAlignment = VerticalAlignment.Center,
            Content = T("本次允许按主控计划自动执行和转交", "Allow automatic dispatch and handoffs for this run")
        };
        var total = Txt("", 13, Violet, true, true);
        var workers = Txt("", 13, Ink, false, true);
        var explanation = Txt("", 13, Muted, false, true);
        void Refresh()
        {
            int n = seats.Length - 1;
            workers.Text = T("执行候选   ", "Workers   ") + string.Join("  ·  ", names.Where((_, i) => i != pick.SelectedIndex));
            total.Text = CallLimit(n, cap.SelectedIndex);
            explanation.Text = autoRun.IsChecked == true
                ? T("确认后可在列出的成员间自动传递答复。运行期间可接管。遇到长答复、疑似凭据或无法识别的计划会暂停。",
                    "After confirmation, replies may be shared automatically within this team. Take over during a run. Long inputs, likely credentials or invalid plans pause dispatch.")
                : T("先只调用主控规划。每批执行、复核、返工和汇总前都将暂停，你可以检查内容、更改未发出的分工。",
                    "Only planning starts. Review each wave, assessment, revision and final synthesis before sending. You can edit unsent assignments.");
        }
        pick.SelectionChanged += (_, _) => Refresh();
        cap.SelectionChanged += (_, _) => Refresh();
        autoRun.Click += (_, _) => Refresh();
        Refresh();
        var panel = Col(Txt(draft.ShareRoles
                ? T("主控将参考本次分工偏好，自行决定谁来执行每个子任务。", "The coordinator considers role preferences when assigning tasks.")
                : T("主控根据目标分析子任务，自行选人、安排先后顺序，再复核并汇总。未附带手动分工。",
                    "The coordinator plans from the goal, assigns work, sets dependencies, reviews and synthesizes. Manual roles are excluded."), 13, Muted, false, true),
            Space(13), Columns([Labeled(T("主控成员", "Coordinator"), pick), Labeled(T("返工上限", "Revision limit"), cap)]),
            Space(12), workers, Space(12), Box(Col(total, Space(7), Txt(T("不含你另行确认的手动重试。每次实际调用都可能产生费用。",
                "Manual retries need separate approval and are additional. Each real call may incur charges."), 12.5, Muted, false, true)), Tint, 10, 12, Clear),
            Space(15), autoRun, Space(7), explanation, Space(11),
            Txt(T("此模式处理文本，成员按只读要求工作。主控的判断仍需核实。", "This workflow requests read-only text work. Verify the coordinator's conclusions."), 12, Muted, false, true));
        void Review() => ReviewCoordination(pick.SelectedIndex, cap.SelectedIndex, autoRun.IsChecked == true, false, shareModels);
        Modal(T("主控协作", "Coordinator"), panel, Buttons(Btn(T("取消", "Cancel"), CancelDialog, style: "quiet"),
            Btn(T("核对主控与范围", "Review team and scope"), () => Safe(Review), style: "main")), 625);
    }

    private void CoordinatorPanel(StackPanel page, Session run, bool running)
    {
        if (run.Coordinator is not { } c) return;
        bool needsInput = !running && !run.Done && run.Parts.All(p => p.Status == Step.Done);
        var name = Txt(T("主控   ", "Coordinator   ") + c.Team[0].Name, 14, Ink, true, true);
        var actions = Buttons();
        if (running && engine is { } owner && !owner.PauseRequested)
            actions.Children.Add(Btn(T("接管后续步骤", "Take over"), owner.TakeOver, style: "soft", small: true));
        if (CanAmend(run))
            actions.Children.Add(Btn(running && engine?.PauseRequested == false ? T("接管并补充", "Take over & edit") :
                T("补充要求", "Add note"), () => Safe(() => AmendAssignments(run)), "\uE720", "soft", true));
        if (!running && !run.SaveFailed && Director.Editable(run) is { } source)
            actions.Children.Add(Btn(source.Phase == Phase.Planning ? T("手动分派", "Assign manually") : T("调整返工", "Adjust revisions"),
                () => Safe(() => EditDispatch(run, source)), style: "soft", small: true));
        // A process may exit after the last receipt was flushed but before the
        // next wave was appended. Materialize the missing holds without sending.
        bool gap = needsInput && run.Parts[^1].Phase is Phase.Work or Phase.Refinement;
        if (gap && !run.SaveFailed)
            actions.Children.Add(Btn(T("准备下一步", "Prepare next step"), () => Safe(() =>
            {
                Director.CheckCurrent(store, run);
                EditFeedback(run, () => Director.Advance(run));
            }), style: "soft", small: true));
        int calls = run.Parts.Sum(p => p.Calls.Count);
        int submitted = run.Parts.Sum(p => p.Calls.Count(c => c.Data.Submitted != null));
        var panel = Col(Spread(name, actions), Space(5),
            Txt(T($"尝试 {calls} 次，已提交 {submitted} 次   ·   返工 {run.Parts.Count(p => p.Phase == Phase.Refinement)}/{c.ReworkBudget}   ·   计划上限 {c.Maximum} 次",
                $"Attempts {calls}   ·   Submitted {submitted}   ·   Revisions {run.Parts.Count(p => p.Phase == Phase.Refinement)}/{c.ReworkBudget}   ·   Plan limit {c.Maximum}"), 12.5, Muted, false, true));
        if (running && !run.SaveFailed && engine is { PauseRequested: false } current)
        {
            string mode = current.AutoDispatching
                ? T("自动执行中。主控分工后直接调用成员，按计划复核和汇总。", "Automatic dispatch is on. Workers, review and synthesis follow the plan.")
                : T("逐步确认中。本批结束后，未发送的任务将等待确认。", "Step-by-step mode. Further handoffs wait for approval.");
            panel.Children.Add(Space(6));
            panel.Children.Add(Txt(mode, 13, current.AutoDispatching ? Mint : Violet, true, true));
        }
        if (needsInput || running && engine?.PauseRequested == true || run.Done)
        {
            panel.Children.Add(Space(6));
            string reason = gap ? T("当前批次已完成。可准备下一步，核对后再发送。", "This wave finished. Prepare the next step for review.")
                : needsInput
                ? T("未生成可用的下一步。请核对主控答复并手动分派，系统不会自动重试。",
                    "No usable next step. Review the coordinator's reply and assign work manually. No automatic retries.")
                : running ? T("已接管。当前请求仍会完成，新步骤等待确认。", "You took over. Current requests may finish. Later steps await approval.")
                : T("主控已汇总。请按证据核实结论。", "Synthesis received. Check its conclusions against the evidence.");
            panel.Children.Add(Txt(reason, 13, needsInput ? Red : Violet, true, true));
        }
        panel.Children.Add(Space(6));
        panel.Children.Add(new Expander { Header = T("调度与依赖", "Assignments and dependencies"),
            Content = PagedText(Director.Summary(run), 13, 230) });
        page.Children.Add(Box(panel, Light, 10, 13, Clear));
        page.Children.Add(Space(10));
    }

    private void EditDispatch(Session run, Part source)
    {
        Director.CheckCurrent(store, run);
        bool planning = source.Phase == Phase.Planning;
        var config = run.Coordinator!;
        var fields = new List<Func<JobSpec?>>();
        var list = Col(Txt(planning
            ? T("勾选执行成员，写下各自工作。依赖栏填写排在前面的成员编号，用逗号分开，独立任务留空。",
                "Check the workers and edit their tasks. For dependencies, enter earlier worker numbers separated by commas. Leave blank for independent work.")
            : T($"每位成员只收到自己的原答复和修订要求。最多选择 {config.ReworkBudget} 位，全部不选时进入待汇总。",
                $"Each worker receives their own answer and revision request. Select at most {config.ReworkBudget}. Select none to proceed to synthesis."),
            13, Muted, false, true));
        var pending = run.Parts.Skip(run.Parts.IndexOf(source) + 1).Where(p => p.Phase != Phase.Synthesis).ToArray();
        var pool = planning ? Enumerable.Range(1, config.Team.Length - 1) :
            run.Parts.Where(p => p.Phase == Phase.Work).Select(p => p.Dispatch!.Slot);
        foreach (var slot in pending.Select(p => p.Dispatch!.Slot).Concat(pool).Distinct())
        {
            var item = pending.FirstOrDefault(p => p.Dispatch!.Slot == slot);
            var member = config.Team[slot];
            var chosen = new CheckBox { Name = "AssignSlot" + slot, Content = $"#{slot}   " + member.Name, IsChecked = item != null };
            var role = Input(item?.Role ?? (planning ? member.Brief : ""), member.Name, 2000, true);
            role.Height = 80; role.Name = "AssignTask" + slot;
            var deps = Input(item == null ? "" : string.Join(",", item.Dispatch!.Inputs.Select(j => run.Parts[j].Dispatch!.Slot)),
                T("依赖编号", "Depends on"), 24);
            deps.Name = "AssignInputs" + slot;
            var row = Col(chosen, Space(8), role);
            if (planning)
            {
                row.Children.Add(Space(7));
                row.Children.Add(Spread(Row(Txt(T("依赖编号", "Depends on"), 12, Muted), X(9)), deps, true));
            }
            list.Children.Add(Space(10)); list.Children.Add(Box(row, Light, 10, 12, Clear));
            fields.Add(() =>
            {
                if (chosen.IsChecked != true) return null;
                var after = planning ? deps.Text.Replace('，', ',').Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Select(n => int.TryParse(n, out int x) ? x : -1).ToArray() : [];
                return new(slot, role.Text.Trim(), after);
            });
        }
        void Save()
        {
            Director.CheckCurrent(store, run);
            var jobs = fields.Select(f => f()).OfType<JobSpec>().ToList();
            EditFeedback(run, () => Director.ReplacePlan(run, source, jobs));
        }
        Modal(planning ? T("手动分派", "Assign manually") : T("调整返工", "Adjust revisions"), list, Buttons(
            Btn(T("取消", "Cancel"), CancelDialog, style: "quiet"),
            Btn(T("保存并等待确认", "Save and hold"), () => Safe(Save), style: "main")), 620);
    }
}
