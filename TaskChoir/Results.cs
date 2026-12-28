using System.Windows;
using System.Windows.Controls;
using static TaskChoir.Ui;
using static TaskChoir.Words;

namespace TaskChoir;

internal sealed partial class Workbench
{
    private readonly HashSet<string> carry = [];
    private string filter = "";
    private string SessionLabel(Session r) => r.Temporary ? T("临时会话", "Temporary") + " · " + r.Created.ToString("HH:mm:ss") :
        prefs.HideRecentTitles ? HistoryTime(r.Created) : marks.Title(r.Id, r.Title);
    private void Start(Session session, Part? retry = null, IReadOnlyList<Part>? approved = null, AnswerSlice[]? selection = null,
        bool pauseAfterRetry = false) =>
        queue.Submit(session, prefs.Agents, session.Waiting ?? WaitPolicy.From(prefs), retry, approved, selection, pauseAfterRetry);

    private void OnRunChanged(Session session, RunChange change) => Safe(() =>
    {
        if (change == RunChange.Reordered)
        {
            refreshQueuePosition?.Invoke();
            refreshQueueMove?.Invoke(session);
            return;
        }
        bool refreshIndex = change is RunChange.Finished or RunChange.Withdrawn or RunChange.Saved;
        if (refreshIndex && view == View.Activity) CancelHistorySearch();
        if (change is RunChange.Added or RunChange.Started or RunChange.SaveFailed) records.Pin(session);
        if (queue.Withdrawing > 0 && change is RunChange.Withdrawn or RunChange.SaveFailed or RunChange.Progress) return;
        // The queue already awaited its final index write. A single
        // withdrawal or a manual save still has to update the catalog here.
        if (refreshIndex && change != RunChange.Finished) records.Refresh(session);
        if (queue.Withdrawing > 0 && change == RunChange.Finished)
        {
            if (active == null) clock.Stop();
            return;
        }
        if (change == RunChange.Added)
        {
            if (session.Temporary) temporaryRuns.Insert(0, session);
            if (!session.Probe && session.Repair == null && session.Revision == null && session.Project?.Revision == null)
            {
                if (sample) { draft = beforeSample ?? NewDraft(); beforeSample = null; sample = false; }
                else
                {
                    RestorePair();
                    draft.Text = ""; draft.Source = null; draft.SourceFile = ""; draft.Cleared = null;
                    draft.Selection = draft.SelectionLength = 0; draft.TextOffset = 0;
                    draft.Choices.Clear(); draft.CheckedModels.Clear(); draft.RequirementEdit = null;
                }
            }
            carry.Clear();
            selected = session;
            historyReturn = null;
            view = View.Run;
        }
        if (change == RunChange.Started) alerted.Clear();
        RefreshDeskTeam();
        refreshAmendment?.Invoke();
        if (inTray) return;
        if (change == RunChange.Started) clock.Start();
        if (active == null && change != RunChange.Added) clock.Stop();
        refreshFragment?.Invoke();
        refreshDetail?.Invoke();
        refreshCalls?.Invoke(refreshIndex || change == RunChange.QueueState);
        bool structural = change != RunChange.Progress;
        refreshQueue?.Invoke();
        if (view == View.Run && selected == session) refreshSteps?.Invoke();
        if (view == View.Run && (selected == session || structural)) Draw(change != RunChange.Added);
        else if (structural)
        {
            // Keep the live editor, input-method composition, selection, search
            // controls and their undo stacks attached across background jobs.
            if (view == View.Activity && records.Count > 100)
            {
                // Let the selected receipt filter and input resume before
                // laying out the recent-session list. A navigation supersedes it.
                var prior = side.Child;
                _ = Dispatcher.InvokeAsync(() =>
                {
                    if (view == View.Activity && prior == side.Child && !inTray) Safe(Sidebar);
                }, System.Windows.Threading.DispatcherPriority.Background);
            }
            else Sidebar();
            refreshHeader?.Invoke();
            refreshQueuePage?.Invoke(change);
        }
        if (change == RunChange.SaveFailed)
            Notify(session.RecordTooLarge ? RecordTooLargeException.Explanation :
                T("进度未保存，请检查记录目录。", "Progress could not be saved. Check your history folder."));
        if (change == RunChange.Finished && !session.SaveFailed && (selected != session || view != View.Run))
            Notify(SessionLabel(session) + " · " + session.Status);
    });
    private void Retry(Session r, Part p) => Safe(() =>
    {
        if (queue.Busy) throw new InvalidOperationException(T("请等待当前协作结束。", "Wait for the active run to finish."));
        if (!CanRetry(r, p)) throw new InvalidOperationException(T("当前步骤无法重试，请检查任务状态。", "Check the session state before retrying."));
        var candidates = Conductor.RetrySteps(r, p);
        bool canResume = !p.SubmissionUncertain && candidates.Count > 1 && CanResumeAfterRetry(r);
        void ReviewScope(bool resume)
        {
            List<Part> steps = resume ? candidates : [p];
            if (steps.Any(x => !byId.TryGetValue(x.AgentId, out var a) || !r.ModelFor(a).Ready || a.Local != r.Offline))
                throw new InvalidOperationException(T("原连接不可用，请将所需结果带入新任务。", "A connection is unavailable. Continue in a new session."));
            if (r.Offline) { Start(r, p); return; }
            string note = r.Project != null ? T("仅重试此项，使用原快照和原时限。后续返工需另行确认。",
                    "Retry only this call using the original snapshot and budget. Further revisions require approval.") :
                resume ? T("使用当前连接重试。成功后可继续以下尚未发送的依赖步骤，仍会执行长答复和凭据检查。",
                    "Retry with current connections. Eligible unsent steps below can follow. Long or sensitive replies still require review.") :
                T("仅授权重试当前步骤。后续转交将暂停，先前完成的答复会保留。",
                    "Retry only this step. Later handoffs will wait for approval. Completed replies stay intact.");
            if (p.SubmissionUncertain)
                note = T("旧记录无法确认上次请求是否已发送。请先核查客户端和上游记录，再次发送可能重复计费。",
                    "The previous submission is uncertain. Check local and provider history first. Sending again could incur duplicate charges.") + "\n" + note;
            void Review(AnswerSlice[]? slices) =>
                ConfirmSend(r, steps, T("重试这一项？", "Retry this step?"), T("确认重试", "Retry"),
                    () => Start(r, p, selection: slices, pauseAfterRetry: !resume), note, slices);
            SelectForSend(r, [p], p.Calls.LastOrDefault()?.Shared, Review);
        }
        if (canResume) ChooseRetryScope(r, p, candidates, ReviewScope);
        else ReviewScope(false);
    });
    private void Handoff(Session r, Part? only = null) => Safe(() =>
    {
        if (queue.Busy || r.Offline) throw new InvalidOperationException(T("请在队列结束后转交。", "Wait until the queue is clear before sharing."));
        var steps = Conductor.ReadyHandoffs(r).Where(p => only == null || p == only).ToList();
        SelectForSend(r, steps, null, slices =>
            ConfirmSend(r, steps, T("检查转交内容", "Review handoff"), T("确认转交", "Share now"),
                () => Start(r, approved: steps, selection: slices), T("展开下方答复可检查所选内容。取消后仍会停在当前步骤。", "Expand each answer to review what will be shared. Cancelling keeps this step on hold."), slices));
    });
    private void Copy(string text) => Safe(() =>
    {
        if (CopyReplyText != null) CopyReplyText(text);
        else Clipboard.SetText(text);
        Notify(T("已复制到剪贴板。", "Copied."));
    });
    private void Export(Session r) => Safe(() =>
    {
        var completed = r.Parts.Where(p => p.Status == Step.Done).ToList();
        var scopes = new List<(string Title, HashSet<string>? Ids)>();
        void AddAnswers(string label, IEnumerable<Part> parts)
        {
            var ids = parts.Select(p => p.Id).ToHashSet();
            if (ids.Count > 0) scopes.Add((label, ids));
        }
        AddAnswers(T("仅勾选的答复", "Selected answers only"), completed.Where(p => carry.Contains(p.Id)));
        scopes.Add((T("完整报告", "Full report"), null));
        AddAnswers(T("全部已完成答复", "Completed answers only"), completed);
        AddAnswers(T("仅最终汇总", "Final synthesis only"), completed.Where(p => p.Phase == Phase.Synthesis));
        ReviewReport($"TaskChoir-{r.Created:yyyyMMdd-HHmm}-{r.Id[..5]}",
            scopes.Select(s => (s.Title, (Func<string>)(() => Store.Report(r, s.Ids)))).ToList());
    });
    private void Continue(Session r, bool include)
    {
        var chosen = r.Parts.Where(p => p.Status == Step.Done && carry.Contains(p.Id)).ToList();
        string text = r.Text;
        if (include)
        {
            if (chosen.Count == 0) { Notify(T("先勾选要带入下一轮的结果。", "Select results to carry forward.")); return; }
            string Compose(AnswerSlice[]? range, bool original) =>
                T("请根据以下材料继续完成任务。", "Continue this task using the selected material.") +
                (original ? T("\n\n原始任务\n", "\n\nOriginal brief\n") + r.Text : "") +
                "\n\n" + string.Join("\n\n", AnswerSlice.ResolveAll(chosen, range).Select(x => $"【{x.Part.Name} · {x.Part.Phase.Caption()}】\n{x.Text}"));
            text = Compose(null, true);
            if (text.Length > TextLimits.Brief)
            {
                SelectMaterial(chosen, null, true, (range, original) => Compose(range, original).Length,
                    (range, original) => { CloseDialog(); Edit(Compose(range, original)); });
                return;
            }
        }
        if (text.Length > TextLimits.Brief) { Notify(T("任务超过 64,000 字符。", "Brief exceeds 64,000 characters.")); return; }
        Edit(text);
        void Edit(string material) => EditFromSession(r, material, !include);
    }
    private void EditFromSession(Session r, string material, bool offlineDemo) => AskDiscard(() =>
    {
        ResetDraft();
        if (!r.Offline)
        {
            draft.Seats = (r.Project?.Led == true ? r.Project.Team : r.Coordinator?.Team)?.Where(m => byId.ContainsKey(m.Id)).Select(m => new Seat(m.Id, m.Brief)).ToList()
                ?? r.Parts.Where(p => p.Phase == Phase.Work && byId.ContainsKey(p.AgentId)).Select(p => new Seat(p.AgentId, p.Role)).ToList();
            draft.Folder = r.Folder; draft.Mode = r.Flow; draft.Limit = r.Limit;
            draft.CustomFolder = true;
            draft.Coordinate = r.Coordinator != null;
            draft.Controller = r.Coordinator?.Team[0].Id ?? "";
            draft.NeedsController = r.Coordinator != null && !draft.Seats.Any(s => s.AgentId == draft.Controller);
            draft.ShareRoles = r.Coordinator != null && draft.Seats.Any(s => s.Instruction.Length > 0);
            draft.Lead = r.Project != null || r.Coordinator != null ? "" : r.Parts.FirstOrDefault(p => p.Phase == Phase.Synthesis)?.AgentId ?? "";
        }
        else if (offlineDemo) SampleMode(true);
        if (r.Storage != HistoryMode.Plain && draft.Storage != HistoryMode.Temporary) draft.Storage = r.Storage;
        // A coordinator's ConfirmHandoffs protects the stored graph. It is
        // not a preference for new drafts, which require fresh authorization.
        draft.ConfirmHandoffs = r.Coordinator == null ? r.ConfirmHandoffs : prefs.PauseByDefault;
        draft.Text = material; Go(View.Compose); composer?.Focus();
    });
    private void Delete(Session r)
    {
        if (r.Temporary)
        {
            Confirm(T("清除临时会话？", "Clear temporary session?"),
                Txt(T("将从当前窗口移除任务和答复。已导出的文件和外部服务的记录会保留。", "Removes this session from the window. Exports and external records remain."), 14, Muted, false, true),
                T("清除会话", "Clear session"), () => { temporaryRuns.Remove(r); selected = null; carry.Clear(); Go(View.Compose); }, true);
            return;
        }
        Confirm(T("删除本地记录？", "Delete this local session?"),
            Txt(r.Change is { Stage: not ChangeStage.Restored }
                ? T("删除记录会一并删除加密原件，无法再从这里撤销写回。磁盘上的项目文件和外部会话保持不变。",
                    "Deleting this record removes the encrypted originals and the undo option. Project files and external sessions will stay as they are.")
                : T("删除后无法在本机恢复，外部客户端的会话和计费记录不会受影响。", "This cannot be undone locally. External sessions and billing are unaffected."), 14, Muted, false, true),
            T("删除记录", "Delete session"), () => DeleteSavedSession(r), true);
    }
    private static Border RunStatus(Session r)
    {
        if (r.Probe && r.Parts.Count == 1 && r.Parts[0].Latest is { } call) return CallBadge(call);
        if (r.Probe && !r.Active)
        {
            bool all = r.Matched == r.Parts.Count;
            return Pill(T($"匹配 {r.Matched}/{r.Parts.Count}", $"Matched {r.Matched}/{r.Parts.Count}"), all ? "#DEF6EE" : "#FFF1E5", all ? Mint : "#A75410");
        }
        return StatusBadge(SessionStatus.From(r));
    }

    private UIElement ResultPage(Session r, bool deferTools)
    {
        bool running = active == r;
        var ballot = UserFeedback.BallotFor(r);
        bool hidden = ballot?.State == Preference.Pending;
        var tools = Row();
        if (r.InQueue) tools.Children.Add(Btn(T("撤回排队", "Withdraw"), () => queue.Withdraw(r), "\uE711", "danger", true));
        else if (running)
        {
            var owner = engine;
            tools.Children.Add(Btn(T("查看队列", "View queue"), ShowQueue, "\uE8FD", "soft", true));
            tools.Children.Add(X(6));
            tools.Children.Add(Btn(T("停止本任务", "Stop session"), () => owner?.StopAll(), "\uE71A", "danger", true));
        }
        else
        {
            if (r.Probe)
            {
                var available = r.Parts.Select(p => byId.GetValueOrDefault(p.AgentId)).OfType<Agent>().ToList();
                if (available.Count == r.Parts.Count && available.All(a => a.Ready && !a.Local))
                    tools.Children.Add(Btn(T("再次验证", "Test again"), () => Safe(() =>
                        CheckConnections(r.ResolveModels(available), r.Storage, r.Limit)), "\uE72C", "soft", true));
                tools.Children.Add(X(6));
                tools.Children.Add(Btn(T("返回协作台", "Workspace"), () => Go(View.Compose), "\uE80F", "plain", true));
            }
            else if (!hidden)
            {
                tools.Children.Add(Btn(T("重新编辑", "Edit again"), () => Continue(r, false), "\uE70F", "plain", true));
                tools.Children.Add(X(6));
                tools.Children.Add(Btn(T("导出", "Export"), () => Export(r), "\uE896", "plain", true));
            }
            tools.Children.Add(X(6)); tools.Children.Add(IconBtn("\uE74D", r.Temporary ? T("清除会话", "Clear session") : T("删除记录", "Delete session"), () => Delete(r)));
        }
        var meta = Row(RunStatus(r), X(10), Txt(r.Workflow + "  ·  " + r.Created.ToString("MM-dd HH:mm"), 12.5, Muted));
        var heading = Txt(r.Temporary ? r.Title : marks.Title(r.Id, r.Title), 22, Ink, true, true);
        var page = Col(Spread(meta, tools), Space(12),
            r.Temporary || r.Active || r.SaveFailed ? heading : Spread(heading, MarkActions(r.Id, r.Title)), Space(9));
        if (heading.Text != r.Title) { page.Children.Add(Txt(r.Title, 13, Muted, false, true)); page.Children.Add(Space(9)); }
        if (running && HideInTray != null)
        {
            page.Children.Add(Txt(T("关闭窗口后任务仍在托盘运行。可再次启动程序返回。", "Closing this window keeps work running in the tray. Launch TaskChoir again to return."), 12, Muted, false, true));
            page.Children.Add(Space(9));
        }
        if (r.InQueue)
        {
            var positionNote = Txt("", 13, Violet, true, true);
            refreshQueuePosition = () =>
            {
                int position = queue.Pending.TakeWhile(other => other != r).Count() + 1;
                int ahead = position - (active == null ? 1 : 0);
                positionNote.Text = queue.Paused ? T($"队列已暂停。当前排在第 {position} 位，尚未发送。继续队列后才会启动。",
                    $"Queue paused. Position {position}. No request will be sent until the queue resumes.") :
                    T($"前面还有 {ahead} 项任务。尚未调用成员，等待时间不计入时限。",
                        $"{ahead} ahead. No calls yet. Queue time is excluded from call limits.");
            };
            refreshQueuePosition();
            page.Children.Add(Box(Spread(positionNote,
                Btn(T("查看队列", "View queue"), ShowQueue, style: "plain", small: true)), Tint, 10, 11, Clear));
            page.Children.Add(Space(10));
        }
        if (r.SaveFailed)
        {
            page.Children.Add(Box(Spread(Txt(r.RecordTooLarge ? RecordTooLargeException.Explanation :
                T("进度未保存。请恢复原记录目录后重试，或先导出结果。",
                "Progress is unsaved. Restore access to the folder and save again, or export the results."), 13, Red, true, true),
                Btn(T("重新保存", "Save again"), () => queue.Save(r), style: "plain", small: true)), "#FFF1E5", 10, 11, Clear));
            page.Children.Add(Space(10));
        }
        if (r.Temporary)
        {
            page.Children.Add(Txt(T("临时会话 · 不写入任务记录，退出后清空。导出会另存文件。", "Temporary session · No history. Cleared on exit. Exports create files."), 13, Violet, true, true));
            page.Children.Add(Space(10));
        }
        else if (r.Storage == HistoryMode.Encrypted)
        {
            page.Children.Add(Txt(T("本机记录已加密 · 导出的报告是明文文件。", "History encrypted for this Windows account. Exports are plain text."), 13, Violet, true, true));
            page.Children.Add(Space(10));
        }
        if (!r.Offline && !hidden)
        {
            page.Children.Add(TaskLocation(r));
            page.Children.Add(Space(10));
        }
        if (!r.Probe && r.Text != r.Title)
        {
            var details = Col(Readable(r.Text, 13, 190));
            page.Children.Add(new Expander { Header = T("查看任务全文", "Full brief"), Content = Box(details, White, 10, 12), Foreground = Paint(Muted), FontSize = 13 });
            page.Children.Add(Space(10));
        }
        if (hidden)
        {
            BlindResults(page, r, ballot!);
            return page;
        }
        if (!r.Probe && !r.InQueue)
        {
            if (deferTools)
            {
                // Reserve room for the reader toolbar while real answer
                // cards are laid out. Never attach tools to a replaced page.
                var slot = new Border { MinHeight = 107, Child = Txt(BriefProgress(r), 13, Muted, true) };
                page.Children.Add(slot);
                _ = Dispatcher.InvokeAsync(() =>
                {
                    if (view != View.Run || selected != r || !slot.IsDescendantOf(this)) return;
                    Safe(() =>
                    {
                        slot.Child = Overview(r);
                        slot.MinHeight = 0;
                    });
                }, System.Windows.Threading.DispatcherPriority.Background);
            }
            else page.Children.Add(Overview(r));
            page.Children.Add(Space(12));
        }
        if (!running && !r.InQueue) ShowRunRecovery(page, r);
        if (!running && !r.InQueue && !r.Probe && r.Project == null)
            ShowArtwork(page, r);
        if (r.Comparison != null)
        {
            page.Children.Add(PreferenceSummary(r, ballot));
            page.Children.Add(Space(10));
        }
        if (!running) ShowPhraseChecks(page, r);
        var version = RequirementVersion.Read(r);
        CoordinatorPanel(page, r, running);
        ProjectPanel(page, r, running);
        AddVersionTools(page, r, version);
        if (r.Offline)
        {
            string method = PaginationDemo.PageSize(r.Text) > 0
                ? T("内置分页测试 · 未调用模型，未修改项目文件", "Built-in pagination checks · No model calls or project edits")
                : T("本地规则分析 · 未调用模型", "Offline rules · No model calls");
            page.Children.Add(Box(Spread(Txt(method, 13, Mint, true, true),
                Btn(T("连接 Agent", "Connect agents"), () => Go(View.Agents), "\uE72A", "plain", true)), "#EBF8F3", 10, 11, Clear));
            page.Children.Add(Space(8));
            int size = PaginationDemo.PageSize(r.Text);
            if (!running && size > 0 && r.Done)
            {
                page.Children.Add(TrialEntry(r, size));
                page.Children.Add(Space(8));
            }
        }
        else
        {
            var calls = r.Parts.SelectMany(p => p.Calls.Select(c => new CallRow(r, p, c))).ToList();
            int replies = calls.Count(c => c.Facts.HasReply);
            string info = T($"调用尝试 {calls.Count} 次   ·   收到答复 {replies} 次", $"{calls.Count} attempt(s)   ·   {replies} replies");
            bool warn = false;
            if (r.Probe && r.Parts.Count > 1)
            {
                int mismatch = r.Parts.Count(p => p.Latest?.ChallengeMatched == false);
                int incomplete = r.Parts.Count - mismatch - r.Matched;
                warn = mismatch > 0 || !running && incomplete > 0;
                info = T($"校验码一致 {r.Matched}   ·   不符 {mismatch}   ·   未完成 {incomplete}",
                    $"Matched {r.Matched}   ·   Mismatched {mismatch}   ·   Incomplete {incomplete}");
            }
            else if (r.Probe)
            {
                var last = r.Parts[0].Latest;
                warn = last?.ChallengeMatched == false || !running && last?.HasReply != true;
                info = r.Parts[0].Challenge + "   ·   " + (last?.ChallengeMatched switch
                {
                    true => T("校验码一致，本次请求收到了对应答复。模型来源见调用详情。", "Matching reply received. Check the model source in Call details."),
                    false => T("已收到答复，但校验码不符。请检查下方原文。", "Reply received. The code differs. Inspect the text below."),
                    _ when !running => T("未完成验证，请查看失败原因。", "Test incomplete. Inspect the failure details."),
                    _ => T("等待有效的校验结果", "Waiting for the check to finish")
                });
            }
            else if (calls.Count == 0)
                info = running || r.InQueue ? T("等待开始调用", "Waiting to start") :
                    version != null ? T("本版尚未发起调用。沿用答复没有新回执。", "No calls in this version yet. Reused answers have no new receipt.") :
                    T("没有可核对的调用回执。旧记录无法补全模型来源。", "No receipts. Model sources cannot be reconstructed for older sessions.");
            UIElement strip = Txt(info, 13, warn ? "#985116" : Violet, true, true);
            if (calls.Count > 0 && (calls.Count == 1 || !r.Temporary))
                strip = Spread(strip, calls.Count == 1
                    ? Btn(T("查看回执", "View receipt"), () => ShowCall(calls[0]), "\uE9D9", "plain", true)
                    : Btn(T("本次调用", "Session calls"), () => OpenActivity(sessionId: r.Id), "\uE9D9", "plain", true));
            page.Children.Add(Box(strip, warn ? "#FFF1E5" : Tint, 10, 11, Clear)); page.Children.Add(Space(12));
        }
        var next = Btn(T("带入下一轮", "Next round"), () => Continue(r, true), "\uE72A", "main", true);
        int Chosen() => r.Parts.Count(p => p.Status == Step.Done && carry.Contains(p.Id));
        void SetNext()
        {
            int n = Chosen();
            next.IsEnabled = n > 0;
            next.Content = Row(Txt(T($"带入下一轮  ·  {n}", $"Next round  ·  {n}"), 12, White, true), X(8), Symbol("\uE72A", 13, White));
        }
        SetNext();
        if (!running && r.Count > 0 && !r.Probe)
        {
            page.Children.Add(Space(8));
            page.Children.Add(Spread(Txt(T("勾选答复可带入新草稿，检查后再发送。", "Select answers to include in a new draft. Nothing is sent automatically."), 12, Muted, false, true), next));
        }
        else if (running && !r.Probe)
            page.Children.Add(Txt(T("每个成员都可以单独停止", "Stop any member individually"), 12, Muted));
        var waiting = Conductor.ReadyHandoffs(r);
        if (!running && waiting.Count > 0)
        {
            bool caution = r.Coordinator != null ? waiting.Any(p => Director.Sensitive(r, p))
                : r.Project?.Led == true ? waiting.Any(p => ProjectLeader.Sensitive(r, p))
                : waiting.SelectMany(p => Conductor.Sources(r, p)).Any(p => SensitiveText.Detected(p.Answer));
            var share = Btn(T("检查并转交", "Review handoff"), () => Handoff(r), "\uE72A", "main", true);
            share.IsEnabled = !queue.Busy;
            bool large = waiting.Any(p => Conductor.ReviewSize(r, p));
            var reason = caution
                ? T("转交内容含疑似凭据，已暂停自动转交。", "Possible credential in the handoff. Sharing is paused.")
                : large ? T("答复或组合指令较长，已暂停。请选择转交范围并核对费用。", "Long reply or combined prompt. Review the scope and cost before sharing.")
                : T($"已暂停，等待你确认 {waiting.Count} 项转交。也可以在下方单独放行。", $"Paused for {waiting.Count} handoff(s). You can also approve individual steps below.");
            page.Children.Add(Space(14));
            page.Children.Add(Box(Spread(Txt(reason, 13, caution ? Red : Violet, true, true), share), caution ? "#FFF1E5" : Tint, 10, 12, Clear));
        }
        var tableCards = ReplyPresentation.TableCards(r);
        // Show a first row with the header. Leave room for input between
        // groups of finished cards. Active controls must be available at once.
        var deferred = new Queue<(Part Part, Border Slot)>();
        bool firstPreview = true;
        FrameworkElement BuildCard(Part p) => (FrameworkElement)AnswerCard(r, p, SetNext,
            tableCards.GetValueOrDefault(p), version?.Steps.Any(s => s.Part == p.Id && s.Cause == ChangeCause.Reuse) == true);
        foreach (var phase in r.Parts.GroupBy(p => p.Phase).OrderBy(g =>
            r.Project?.Led == true ? r.Parts.IndexOf(g.First()) :
            g.Key == Phase.Synthesis && !running ? -1 : r.Coordinator == null ? (int)g.Key : r.Parts.IndexOf(g.First())))
        {
            var batch = phase.ToList();
            page.Children.Add(Space(21));
            string title = phase.Key switch
            {
                Phase.Planning or Phase.Refinement => phase.Key.Caption(),
                Phase.Work when r.Coordinator != null => T("成员执行", "Worker results"),
                Phase.Work when r.Project?.Led == true => T("分文件建议", "Assigned files"),
                Phase.Synthesis when r.Project?.Led == true => T("主控整合", "Lead integration"),
                Phase.Work when r.Project != null => T("原始修改建议", "Original proposals"),
                Phase.Review when r.Coordinator != null => T("主控复核", "Coordinator review"),
                Phase.Work => r.Flow == Flow.Relay ? T("接力结果", "Relay answers") : T("独立结果", "Individual outputs"),
                Phase.Review => T("交叉复核", "Peer review"),
                _ => T("汇总答复", "Final synthesis")
            };
            page.Children.Add(Txt(r.Probe ? T("验证答复", "Test reply") : title, 16, Ink, true)); page.Children.Add(Space(11));
            bool wide = batch.Count > 1 && batch.Any(tableCards.ContainsKey);
            int width = batch.Count == 1 ? 1 : 2;
            var deck = new Grid();
            void Arrange(double available)
            {
                int columns = wide ? 1 : available >= 910 && batch.Count == 3 ? 3 : available >= 620 && batch.Count > 1 ? 2 : 1;
                if (deck.ColumnDefinitions.Count > 0 && width == columns) return;
                width = columns;
                deck.ColumnDefinitions.Clear(); deck.RowDefinitions.Clear();
                for (int i = 0; i < columns; i++) deck.ColumnDefinitions.Add(new ColumnDefinition());
                for (int i = 0; i < batch.Count; i++)
                {
                    if (i % columns == 0) deck.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                    FrameworkElement card = (FrameworkElement)deck.Children[i]; Grid.SetColumn(card, i % columns); Grid.SetRow(card, i / columns);
                    card.Margin = new Thickness(i % columns == 0 ? 0 : 6, 0, i % columns == columns - 1 ? 0 : 6, 12);
                }
            }
            bool crowded = !running && !r.Probe && r.Project == null && batch.Count > 3;
            int firstRow = wide ? 1 : 2;
            foreach (var p in batch)
            {
                bool preview = !running && tableCards.GetValueOrDefault(p);
                bool later = crowded && deck.Children.Count >= firstRow && p.Status == Step.Done;
                FrameworkElement item;
                if (later || preview && !firstPreview)
                {
                    var slot = new Border { MinHeight = 260 };
                    deferred.Enqueue((p, slot));
                    item = slot;
                }
                else item = BuildCard(p);
                if (preview) firstPreview = false;
                item.Focusable = true;
                stepCards[p] = item;
                deck.Children.Add(item);
            }
            Arrange(Math.Max(0, ActualWidth - side.Width - 70));
            deck.SizeChanged += (_, _) => Arrange(deck.ActualWidth);
            page.Children.Add(deck);
        }
        void MoreCards()
        {
            for (int i = 0; i < 3 && deferred.TryDequeue(out var nextCard); i++)
            {
                var (part, slot) = nextCard;
                // Draw clears the slots when a task is switched, deleted or refreshed.
                if (stepCards.GetValueOrDefault(part) != slot) return;
                slot.Child = BuildCard(part);
                slot.MinHeight = 0;
            }
            ScheduleCards();
        }
        void ScheduleCards()
        {
            if (deferred.Count > 0)
                _ = Dispatcher.InvokeAsync(() => Safe(MoreCards), System.Windows.Threading.DispatcherPriority.Background);
        }
        ScheduleCards();
        return page;
    }

    private UIElement AnswerCard(Session session, Part p, Action change, bool preview, bool reused)
    {
        var agent = byId.GetValueOrDefault(p.AgentId) ?? new Agent { Name = p.Name, Kind = Adapter.Compatible };
        var duration = Txt(reused ? T("沿用原答复", "Reused reply") : p.Duration, 11.5, Muted);
        if (p.Status == Step.Running) timers[p] = duration;
        bool done = p.Status == Step.Done;
        var status = session.Probe && p.Latest is { } test ? CallBadge(test) :
            Pill(p.Status.Caption(), done ? "#E5F8F2" : p.Status == Step.Failed ? "#FFEBF1" : p.Active ? Tint : Light, done ? Mint : p.Status == Step.Failed ? Red : p.Active ? Violet : Muted);
        var who = Spread(Row(Avatar(agent, 35), X(10)), Col(Txt(p.Name, 14, Ink, true), Row(Txt(p.Via, 11.5, Muted), X(7), duration)), true);
        var list = Col(Spread(who, status));
        if (p.Dispatch is { } route)
        {
            list.Children.Add(Space(7));
            list.Children.Add(Txt("#" + (session.Parts.IndexOf(p) + 1) + T("   ·   依赖 ", "   ·   Inputs ") +
                RequirementVersion.Inputs(route.Inputs) + (route.Edited ? T("   ·   手动", "   ·   Manual") : ""), 12, Violet, false, true));
        }
        if (session.Probe && session.Parts.Count > 1)
        {
            list.Children.Add(Space(8));
            list.Children.Add(Txt(T("预期校验码  ", "Expected code  ") + p.Challenge, 12, Muted));
        }
        if (p.Latest is { } call)
        {
            list.Children.Add(Space(9));
            var label = call.End == CallEnd.Running && call.ReportedModel == null ? T("调用中", "In progress") : ModelLine(call);
            var model = Txt(label, 12, call.DifferentModel ? "#985116" : Muted, false, true);
            var detail = Btn(T("调用详情", "Call details"), () => ShowCall(new(session, p, p.Calls[^1])), style: "soft", small: true);
            list.Children.Add(Spread(model, Row(X(5), detail)));
        }
        else if (!session.Offline && p.Model.Length != 0)
        {
            list.Children.Add(Space(7));
            list.Children.Add(Txt(T("旧记录 · 模型来源未知  ", "Older record · Unknown source  ") + p.Model, 12, Muted, false, true));
        }
        if (p.Role != "" && !session.Offline)
        {
            list.Children.Add(Space(10)); list.Children.Add(Txt(p.Role, 12.5, Muted, false, true));
        }
        list.Children.Add(Space(12)); list.Children.Add(Rule()); list.Children.Add(Space(13));
        if (done)
        {
            if (p.Adopted != null)
            {
                list.Children.Add(Txt(T("手动采纳的 Codex 原生答复 · 原调用回执已保留",
                    "Accepted from Codex history · Original receipt preserved"), 12, Mint, true, true));
                list.Children.Add(Space(7));
            }
            if (!session.Probe && session.Project == null && !session.Active && p.Status == Step.Done &&
                (p.Phase is Phase.Work or Phase.Synthesis or Phase.Refinement) && AgentArtwork.Parse(p.Answer) != null)
                list.Children.Add(new Expander { Header = T("查看图片源码与说明", "Image source and notes"),
                    Content = PagedText(p.Answer, 13.5, 356) });
            else if (preview)
            {
                list.Children.Add(ReplyPresentation.TablePreview(p.Answer));
                list.Children.Add(Space(6));
                list.Children.Add(Btn(T("查看完整表格", "View full table"), () => OpenReader(session, p), "\uE8A7", "soft", true));
            }
            else list.Children.Add(PagedText(p.Answer, p.Phase == Phase.Synthesis ? 15 : 14, p.Phase == Phase.Synthesis ? 550 : 356,
                format: !session.Probe && session.Project == null && p.Phase != Phase.Planning && p.Status == Step.Done));
            if (p.Latest is { } tokens && (tokens.InputTokens != null || tokens.OutputTokens != null))
            {
                list.Children.Add(Space(10)); list.Children.Add(Txt($"↑ {tokens.InputTokens?.ToString("N0") ?? "—"}   ↓ {tokens.OutputTokens?.ToString("N0") ?? "—"}   tokens", 11.5, Muted));
            }
            else if (p.Latest == null && p.InputTokens + p.OutputTokens > 0)
            {
                list.Children.Add(Space(10)); list.Children.Add(Txt($"↑ {p.InputTokens:N0}   ↓ {p.OutputTokens:N0}   tokens", 11.5, Muted));
            }
            var use = new CheckBox
            {
                Content = T("带入下一轮", "Use next"),
                FontSize = 12,
                Foreground = Paint(Muted),
                VerticalAlignment = VerticalAlignment.Center,
                IsChecked = carry.Contains(p.Id),
                Cursor = System.Windows.Input.Cursors.Hand
            };
            use.Click += (_, _) => { if (use.IsChecked == true) carry.Add(p.Id); else carry.Remove(p.Id); change(); };
            var copy = IconBtn("\uE8C8", T("复制", "Copy"), () => Copy(p.Answer));
            var expand = IconBtn("\uE8A7", T("展开答复", "Expand"), () =>
            {
                if (!session.Probe && AnswerReader.Open(session)?.Items.Any(s => s.Part == p) == true) OpenReader(session, p);
                else Modal(p.Name + " · " + p.Phase.Caption(), PagedText(p.Answer, 14, 510),
                    Buttons(Btn(T("复制", "Copy"), () => Copy(p.Answer), "\uE8C8", "soft"), Btn(T("关闭", "Close"), CancelDialog)), 720);
            });
            list.Children.Add(Space(11)); list.Children.Add(Spread(session.Probe ? X(0) : use, Row(copy, expand)));
            if (UserFeedback.Rateable(session, p))
            {
                list.Children.Add(Space(8));
                list.Children.Add(RatingLine(session, p));
            }
        }
        else if (p.Status == Step.Waiting)
        {
            bool ready = Conductor.ReadyHandoffs(session).Contains(p);
            list.Children.Add(Txt(ready ? T("尚未发送，等待你确认。", "Waiting for your approval. Nothing sent.") :
                T("等待前序答复完成。", "Waiting for earlier answers."), 13, Muted, false, true));
            if (ready && !queue.Busy)
            {
                list.Children.Add(Space(12));
                list.Children.Add(Btn(T("仅转交此项", "Review this step"), () => Handoff(session, p), "\uE72A", "soft", true));
            }
        }
        else
        {
            var text = p.Active ? p.Status == Step.Queued ? T("等待前序任务或空闲名额…", "Waiting for inputs or a free slot…") : T("正在处理共同任务…", "Working on the brief…") : p.Error;
            var stage = Txt(text, 13, p.Status == Step.Failed ? Red : Muted, false, true);
            if (p.Status == Step.Running && p.Latest is { } facts) { stages[p] = stage; stage.Text = CallOutcome(facts); }
            list.Children.Add(stage); list.Children.Add(Space(12));
            if (p.Status == Step.Running && !session.Offline && active == session) list.Children.Add(WaitCard(p));
            if (!p.Active && p.Latest is { } finished && !session.Offline)
            {
                if (!queue.Busy && NativeRecovery.Eligible(session, p))
                {
                    list.Children.Add(Btn(T("核对原生最终答复", "Check for final reply"),
                        () => CheckNativeAnswer(session, p, finished), "\uE73E", "soft", true));
                    list.Children.Add(Space(8));
                }
                if (p.Unfinished is { } fragment && fragment.CallId == finished.Id)
                {
                    list.Children.Add(Btn(T("查看已收到的片段", "View partial reply"), () => ShowFragment(p, fragment), "\uE8A7", "soft", true));
                    list.Children.Add(Space(8));
                }
                else if (Recoverable(finished))
                {
                    list.Children.Add(Btn(T("查找原生片段", "Find native text"), () => ReadNativeFragment(p, finished), "\uE8B7", "soft", true));
                    list.Children.Add(Space(8));
                }
            }
            if (p.Active && active == session) list.Children.Add(Btn(T("停止此项", "Stop step"), () => engine?.Stop(p.Id), "\uE71A", "danger", true));
            else if (!queue.Busy && CanRetry(session, p))
            {
                bool choose = !p.SubmissionUncertain && CanResumeAfterRetry(session) && Conductor.RetrySteps(session, p).Count > 1;
                list.Children.Add(Btn(choose ? T("选择重试范围", "Choose retry scope") : T("只重试此项", "Retry step"),
                    () => Retry(session, p), "\uE72C", "soft", true));
            }
        }
        return Box(list, White, 13, 16, p.Status == Step.Running ? "#AEA3FC" : BorderColor);
    }
}
