using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using static TaskChoir.Ui;
using static TaskChoir.Words;

namespace TaskChoir;

internal sealed partial class Workbench
{
    private Session ManualSession() => Conductor.Create(draft.Text, draft.Folder, draft.Mode, draft.Limit, draft.Seats,
        draft.Lead, DraftRoster(), true, draft.Storage, draft.ConfirmHandoffs);

    private Seat[] CoordinatorSeats() =>
        draft.Seats.Select(s => draft.ShareRoles ? s : new Seat(s.AgentId)).ToArray();

    private void ReviewDraft()
    {
        if (sample) return;
        var problems = Col();
        int errors = 0;
        bool managed = ManagedDraft;
        void Edit() { CloseDialog(); currentScroll?.ScrollToTop(); composer?.Focus(); }
        void Team()
        {
            CloseDialog();
            if (!prefs.Agents.Any(a => !a.Local && a.Ready)) EditAgent(null);
            else { currentScroll?.ScrollToTop(); pageQuery?.Focus(); }
        }
        void Models() { CloseDialog(); TuneTeam(); }
        void Folder() { CloseDialog(); EditWorkingFolder(false); }
        void Item(string message, string label, Action change, bool blocking = true)
        {
            if (blocking) errors++;
            var mark = Symbol(blocking ? "\uEA39" : "\uE946", 15, blocking ? Red : "#905018");
            var explanation = Spread(Row(mark, X(9)), Txt(message, 13, Ink, false, true), true);
            var button = Btn(label, () => Safe(change), style: "plain", small: true);
            problems.Children.Add(Box(Spread(explanation, Row(X(10), button)), blocking ? "#FFF1F2" : "#FFF6EB", 10, 11, Clear));
            problems.Children.Add(Space(8));
        }
        if (string.IsNullOrWhiteSpace(draft.Text))
            Item(T("还没有共同任务。", "The brief is empty."), T("填写任务", "Write brief"), Edit);
        if (draft.Seats.Count == 0)
            Item(T("请选择参与成员。", "Choose participants."), T("选择成员", "Choose agents"), Team);
        else if (draft.Seats.Count < 2 && (managed || draft.Mode != Flow.Parallel))
            Item(T("当前方式至少需要两位成员。", "This workflow requires two or more agents."), T("调整成员", "Edit agents"), Team);
        if (managed && draft.NeedsController)
            Item(T("原主控不可用，请重新指定主控。", "The previous coordinator is unavailable."),
                T("指定主控", "Choose lead"), () => { CloseDialog(); currentScroll?.ScrollToBottom(); });
        if (draft.Storage != HistoryMode.Temporary && (store.HistoryUnavailable || !Path.IsPathFullyQualified(store.History) ||
                                                         !Directory.Exists(store.History)))
            Item(T("记录目录不可用。请检查目录或改用临时会话。", "History folder unavailable. Check it or use a temporary session."),
                T("检查记录目录", "Check history"), () => Go(View.Settings));
        var ids = draft.Seats.Select(s => s.AgentId).ToList();
        if (!managed && draft.Lead.Length > 0 && !ids.Contains(draft.Lead)) ids.Add(draft.Lead);
        bool local = ids.Any(id => byId.TryGetValue(id, out var a) && !a.IsApi && !a.Local);
        if (local && (!Path.IsPathFullyQualified(draft.Folder) || !Directory.Exists(draft.Folder)))
            Item(T("本次工作目录不可用。请接回磁盘或重新选择。", "Working folder missing. Reconnect the drive or choose another folder."),
                T("选择工作目录", "Choose folder"), Folder);
        else if (local && TaskPreview.IncludesHistory(draft.Folder, store.History))
            Item(T("记录目录位于工作目录内，本机客户端可能读到历史答复。", "Local clients may read the history inside this working folder."),
                T("调整目录", "Review folders"), () => Go(View.Settings), false);
        foreach (var (member, problem) in DraftLevelIssues())
            Item(problem, T("调整档位", "Change effort"), () => { CloseDialog(); TuneModel(member, problem); });
        TaskPreview? preview = null;
        if (errors == 0)
        {
            try
            {
                var run = managed
                    ? Director.Create(draft.Text, draft.Folder, draft.Limit, CoordinatorSeats(), draft.Seats[ControllerIndex()].AgentId,
                        DraftRoster(), draft.Storage, 1, !HoldDelegation)
                    : ManualSession();
                preview = TaskPreview.For(run, prefs.Agents);
            }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException or DirectoryNotFoundException)
            {
                Item(e.Message, T("检查连接", "Connections"), () => Go(View.Agents));
            }
        }
        bool sensitive = preview == null ? SensitiveText.Detected(draft.Text) :
            TaskPreview.WarnAboutContent(preview.Run, preview.Run.Parts, []);
        if (sensitive)
            Item(T("任务或分工中疑似含有凭据。请移除后再发送。", "Possible credential in the brief or roles. Remove it before sending."),
                T("返回检查", "Review text"), Edit, false);

        string summary = errors > 0 ? T($"有 {errors} 项需要处理", errors == 1 ? "1 item needs attention" : $"{errors} items need attention") :
            problems.Children.Count > 0 ? T("发送前请核对以下提醒", "Review these notes before sending") :
            T("任务配置齐全", "Task configured");
        var body = Col(Spread(Txt(summary, 17, Ink, true, true),
            Pill(T("本机检查 · 未发送", "Local check · Nothing sent"), "#DEF6EE", Mint)), Space(7),
            Txt(T("只检查草稿和本机配置。不会启动客户端、验证账号或产生模型调用。",
                "Checks the draft and local settings only. No client launches, account checks or model calls."), 12.5, Muted, false, true),
            Space(14), problems);
        var close = Btn(T("返回编辑", "Back to editor"), CancelDialog, style: "plain");
        UIElement footer;
        if (preview != null)
        {
            var run = preview.Run;
            var labels = preview.Recipients;
            string calls = managed ? T($"最多 {preview.Calls} 次", $"Up to {preview.Calls}") : T($"计划 {preview.Calls} 次", $"{preview.Calls} planned");
            UIElement Metric(string value, string label) => Col(Txt(value, 16, Ink, true), Space(3), Txt(label, 12, Muted));
            body.Children.Add(Box(Columns([
                Metric(calls, T("模型调用", "Model calls")),
                Metric(preview.Parallelism.ToString(), T("并发上限", "Concurrency")),
                Metric(draft.Storage.Caption(), T("记录方式", "History mode"))
            ]), Light, 11, 14, Clear));
            body.Children.Add(Space(10));
            if (managed) body.Children.Add(Txt(HoldDelegation
                ? T("本次只向主控发送规划请求。后续执行、复核和汇总将逐步确认。",
                    "Send one planning request. Later assignments, review and synthesis wait for approval.")
                : T("授权一次后，主控分工并自动调用成员、复核和汇总。上限含 1 次返工，可在下一步调整。",
                    "Approve once for assignments, worker calls, review and synthesis. Adjust the one-revision limit on the next screen."),
                13, Muted, false, true));
            else body.Children.Add(Txt(run.Workflow + "   ·   " + (!preview.HandsOff ? T("各自作答，不转交", "Independent replies") :
                run.ConfirmHandoffs ? T("每次转交前暂停", "Pause before sharing") : T("自动转交，长答复或敏感内容会暂停", "Automatic sharing pauses for long or sensitive replies")),
                13, Muted, false, true));
            body.Children.Add(Space(12));
            body.Children.Add(Spread(Txt(managed ? T("主控与执行候选", "Coordinator and candidates") : T("任务接收方", "Recipients"), 14, Ink, true),
                Btn(T("调整模型与推理", "Adjust models and effort"), () => Safe(Models), style: "soft", small: true)));
            for (int n = 0; n < labels.Length; n++)
            {
                var agent = labels[n];
                string assignment = managed ? n == 0 ? T("主控", "Coordinator") : T("候选", "Candidate") :
                    string.Join(" / ", run.Parts.Where(p => p.AgentId == agent.Id).Select(p => p.Phase.Caption()));
                var label = Txt(agent.Label, 13.5, Ink, true);
                label.ToolTip = agent.Label;
                var name = Spread(Row(Avatar(agent, 31), X(10)), Col(label, Txt(assignment, 12, Muted)), true);
                var model = Txt(RequestLabel(agent), 12.5, Ink, false, true);
                var endpoint = Txt(agent.IsApi ? new Uri(agent.Host).Authority : agent.Location, 12, Muted);
                endpoint.ToolTip = endpoint.Text;
                var info = Spread(Col(model, endpoint), Row(X(5), Pill(agent.Transport)));
                var line = Columns([name, info], 10);
                line.ColumnDefinitions[0].Width = new GridLength(.62, GridUnitType.Star);
                body.Children.Add(Space(9)); body.Children.Add(line);
                body.Children.Add(Space(9)); body.Children.Add(Rule());
            }
            body.Children.Add(Space(10));
            body.Children.Add(local ?
                Spread(Col(Txt(FolderSummary(run), 12, Muted, true), Space(4), Txt(run.Folder, 13, Ink, false, true)),
                    Row(X(8), Btn(T("修改目录", "Change folder"), Folder, style: "soft", small: true))) :
                Txt(FolderSummary(run), 13, Muted, false, true));
            body.Children.Add(Space(13));
            body.Children.Add(PromptPreview(run, run.Parts, null));
            var next = Btn(managed ? T("核对主控", "Review coordinator") : T("进入发送确认", "Review recipients"), () =>
            {
                CloseDialog();
                RequestRun();
            }, style: "main");
            next.Name = "ReviewNext";
            footer = Buttons(close, next);
        }
        else footer = Buttons(close);
        Modal(T("检查任务", "Check task"), body, footer, 650, focus: close);
    }
}
