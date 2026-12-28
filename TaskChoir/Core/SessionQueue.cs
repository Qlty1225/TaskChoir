using System.IO;
using static TaskChoir.Words;

namespace TaskChoir;

internal enum RunChange { Added, Started, Progress, Finished, Withdrawn, SaveFailed, Saved, Reordered, QueueState }

// The application owns this queue. Its owner and the conductor serialize state
// transitions on the same synchronization context. No window or control is needed.
internal sealed class SessionQueue(Store store, IRunner runner, TimeProvider? time = null)
{
    private sealed record Job(Session Run, Agent[] Roster, WaitPolicy Policy, Part? Retry, Part[]? Approved, AnswerSlice[]? Selection,
        Part? Recheck = null, bool PauseAfterRetry = false);
    private List<Job> pending = [];
    internal Task WithdrawalCompletion { get; private set; } = Task.CompletedTask;
    private bool stopping;
    internal int Withdrawing { get; private set; }
    internal event Action<IReadOnlyList<Session>>? BatchWithdrawn;
    internal Func<IReadOnlyList<Session>, Task>? IndexSavedAsync { get; set; }
    private TaskCompletionSource? paused;
    private bool draining;
    internal bool Paused => paused != null;
    private (CallFacts? Call, WaitReport? Wait)[] saved = [];
    internal Session? Active { get; private set; }
    internal Conductor? Engine { get; private set; }
    internal IRunner Runner => runner;
    internal bool Busy => Active != null || pending.Count > 0 || Withdrawing > 0;
    internal int Count => pending.Count;
    internal IEnumerable<Session> Pending => pending.Select(x => x.Run);
    internal Task Completion { get; private set; } = Task.CompletedTask;
    internal event Action<Session, RunChange>? Changed;
    internal event Action? Pulse;

    internal void Submit(Session run, IReadOnlyList<Agent> agents, WaitPolicy policy,
        Part? retry = null, IReadOnlyList<Part>? approved = null, AnswerSlice[]? selection = null, bool pauseAfterRetry = false)
    {
        if (pauseAfterRetry && retry == null) throw new ArgumentException(nameof(pauseAfterRetry));
        bool fresh = retry == null && approved == null;
        if (stopping) throw new InvalidOperationException(T("正在停止任务，请稍后再试。", "Stopping sessions. Try again shortly."));
        if (run.SaveFailed) throw new InvalidOperationException(T("请先补存任务记录，再确认发送。", "Save the session before confirming another call."));
        if (Active?.Id == run.Id || pending.Any(j => j.Run.Id == run.Id) ||
            fresh && run.Revision == null && (run.Parts.Count == 0 || run.Parts.Any(p => p.Status != Step.Queued || p.Calls.Count != 0)) ||
            !fresh && (Busy || run.Active))
            throw new InvalidOperationException(T("任务状态已改变，请重新检查。", "The session changed. Check its status again."));
        if (!Enum.IsDefined(policy.Mode) || policy.Interval <= TimeSpan.Zero || policy.Interval > TimeSpan.FromDays(1))
            throw new ArgumentOutOfRangeException(nameof(policy));
        agents = run.ResolveModels(agents);
        ImageRepair.CheckRoute(run, agents);
        if (run.Revision != null) RequirementVersion.Guard(store, run, agents, fresh);
        if (run.Coordinator != null) Director.Guard(store, run, agents, retry, approved);
        if (run.Project != null) ProjectRun.Guard(store, run, agents, policy, retry, approved);
        var job = new Job(run, agents.Where(a => run.Parts.Any(p => p.AgentId == a.Id) ||
                run.Coordinator?.Team.Any(m => m.Id == a.Id) == true ||
                run.Project is { Led: true } project && project.Team.Any(m => m.Id == a.Id))
            .Select(a => a with { }).ToArray(), policy, retry, approved?.ToArray(), selection?.ToArray(), PauseAfterRetry: pauseAfterRetry);
        // Do not accept a persistent job when its original destination is offline.
        run.CheckpointBeforeSend = !run.Temporary;
        store.Write(run, overwrite: !fresh || run.Revision == null && run.Coordinator == null && run.Project == null);
        run.Waiting = policy;
        run.InQueue = true;
        pending.Add(job);
        if (fresh) Changed?.Invoke(run, RunChange.Added);
        if (!draining) Completion = Drain();
    }

    // A hold only affects the boundary between jobs. Existing calls and their
    // timers are untouched, and no pending approval survives an application exit.
    internal bool Pause()
    {
        if (Paused || pending.Count == 0) return false;
        paused = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Changed?.Invoke(pending[0].Run, RunChange.QueueState);
        return true;
    }

    private void Release()
    {
        var signal = paused;
        paused = null;
        signal?.TrySetResult();
    }

    internal bool Resume()
    {
        if (!Paused || pending.Count == 0) return false;
        Release();
        Changed?.Invoke(pending[0].Run, RunChange.QueueState);
        return true;
    }

    internal bool Move(Session run, int direction)
    {
        if (!run.InQueue || direction is not (-1 or 1)) return false;
        int index = pending.FindIndex(j => j.Run == run);
        int to = index + direction;
        if (index < 0 || to < 0 || to >= pending.Count) return false;
        (pending[index], pending[to]) = (pending[to], pending[index]);
        Changed?.Invoke(run, RunChange.Reordered);
        return true;
    }

    internal bool Withdraw(Session run)
    {
        var index = pending.FindIndex(j => j.Run == run);
        if (index < 0) return false;
        pending.RemoveAt(index);
        if (pending.Count == 0) Release();
        CancelPending(run);
        return true;
    }

    private void CancelPending(Session run)
    {
        MarkWithdrawn(run);
        Save(run);
        Changed?.Invoke(run, RunChange.Withdrawn);
    }

    private static void MarkWithdrawn(Session run)
    {
        run.InQueue = false;
        run.ProjectGrant = null;
        run.AutoDispatch = false;
        foreach (var p in run.Parts.Where(p => p.Status == Step.Queued))
        {
            p.Status = Step.Cancelled;
            p.Error = T("已从队列移除，未发送请求。", "Removed from the queue. No request was sent.");
        }
    }

    // This job has no roster and can only run local checks. It cannot issue
    // a retry or authorize automatic repairs.
    internal void Recheck(Session run, Part part)
    {
        if (stopping || Busy || run.Project == null || !run.Parts.Contains(part) || part.Status != Step.Done ||
            !ProjectRun.NeedsCheck(run, part) || !RequirementVersion.Evidence(run, part)) throw ProjectRun.Invalid();
        ProjectRun.CheckCurrent(store, run);
        if (run.Project.Verifier is { } spec)
        {
            using var handle = spec.Locked();
        }
        pending.Add(new Job(run, [], run.Project.Budget, null, null, null, part));
        if (!draining) Completion = Drain();
    }

    // Hold first. Cancellation can wake the dispatcher and end the active
    // session before its caller has returned. Preserve queued approvals.
    internal void Interrupt()
    {
        var current = Engine;
        Pause();
        current?.StopAll();
    }

    internal void StopAll()
    {
        if (stopping || !Busy) return;
        // Detach before cancellation can wake the drain. No observer can
        // resume, reorder or dispatch a job from the withdrawn snapshot.
        stopping = true;
        var detached = pending;
        pending = [];
        Withdrawing = detached.Count;
        Release();
        Engine?.StopAll();
        if (detached.Count > 0) WithdrawalCompletion = WithdrawBatches(detached);
    }

    private InvalidOperationException?[] WriteWithdrawals(Session[] batch)
    {
        // The files are independent. Keep both memory use and I/O bounded,
        // and report failures on the owner in the original queue order.
        if (batch.Count(r => !r.Temporary) < 2 ||
            batch.Select(r => r.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count() != batch.Length)
            return batch.Select(WriteRecord).ToArray();

        var errors = new InvalidOperationException?[batch.Length];
        Parallel.For(0, batch.Length, new ParallelOptions { MaxDegreeOfParallelism = 2 },
            i => errors[i] = WriteRecord(batch[i]));
        return errors;
    }

    private async Task WithdrawBatches(List<Job> jobs)
    {
        // Flush the first page promptly even for a new catalog. Keep progress
        // events small while amortizing subsequent index transactions.
        const int indexBatchSize = 64;
        var saved = new List<Session>(indexBatchSize);
        foreach (var batch in jobs.Select(j => j.Run).Chunk(8))
        {
            foreach (var run in batch) MarkWithdrawn(run);
            var errors = await Task.Run(() => WriteWithdrawals(batch));
            for (int i = 0; i < batch.Length; i++)
            {
                RecordSave(batch[i], errors[i]);
                Changed?.Invoke(batch[i], RunChange.Withdrawn);
            }
            if (IndexSavedAsync is { } updateIndex)
            {
                saved.AddRange(batch);
                if (Withdrawing == jobs.Count || saved.Count >= indexBatchSize || Withdrawing == batch.Length)
                {
                    await updateIndex(saved.ToArray());
                    saved.Clear();
                }
            }
            Withdrawing -= batch.Length;
            BatchWithdrawn?.Invoke(batch);
        }
        Changed?.Invoke(jobs[^1].Run, RunChange.QueueState);
    }

    internal bool Adjust(string partId, bool unlimited)
    {
        if (Active?.Project != null || Engine?.AdjustWait(partId, unlimited) != true) return false;
        Checkpoint();
        return true;
    }

    // Save progress after an interval, not on every token. A manual extension
    // and every change of step are checkpointed immediately.
    internal void Checkpoint(bool force = false)
    {
        if (Active is not { Temporary: false } run) return;
        var current = run.Parts.Select(p => (p.Latest, p.Calls.LastOrDefault()?.Watch?.Read().Report)).ToArray();
        if (!force && !run.SaveFailed && current.SequenceEqual(saved)) return;
        foreach (var p in run.Parts)
            p.Checkpoint = p.Status == Step.Running && p.Calls.LastOrDefault() is { Watch: { } watch } trace
                ? watch.Capture(trace.Data.Id) : null;
        if (Save(run)) saved = current;
    }

    internal bool Save(Session run) => RecordSave(run, WriteRecord(run));

    private InvalidOperationException? WriteRecord(Session run)
    {
        try { store.Write(run); return null; }
        catch (InvalidOperationException error) { return error; }
    }

    private bool RecordSave(Session run, InvalidOperationException? error)
    {
        bool failed = run.SaveFailed;
        if (error != null)
        {
            bool changed = run.RecordTooLarge != (error is RecordTooLargeException);
            run.RecordTooLarge = error is RecordTooLargeException;
            run.SaveFailed = true;
            if (run == Active) Engine?.BlockDispatch();
            if (!failed || changed) Changed?.Invoke(run, RunChange.SaveFailed);
            return false;
        }
        run.RecordTooLarge = false;
        run.SaveFailed = false;
        if (failed) Changed?.Invoke(run, RunChange.Saved);
        return true;
    }

    private async Task Monitor(PeriodicTimer timer)
    {
        while (await timer.WaitForNextTickAsync())
        {
            Checkpoint();
            Pulse?.Invoke();
        }
    }

    private async Task Drain()
    {
        draining = true;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        var monitor = Monitor(timer);
        bool storageInterrupted = false;
        try
        {
            while (pending.Count > 0)
            {
                if (paused is { } hold)
                {
                    await hold.Task;
                    // Order, authorization or pause state may have changed again.
                    continue;
                }
                var job = pending[0];
                pending.RemoveAt(0);
                var run = Active = job.Run;
                run.InQueue = false;
                var engine = Engine = new Conductor(runner, job.Policy, time);
                saved = [];
                void Progress()
                {
                    Checkpoint(force: true);
                    Changed?.Invoke(run, RunChange.Progress);
                }
                engine.Changed += Progress;
                try
                {
                    Changed?.Invoke(run, RunChange.Started);
                    if (stopping)
                    {
                        CancelPending(run);
                        continue;
                    }
                    // A removable history folder may have gone away while queued.
                    if (!Save(run)) throw new InvalidOperationException();
                    if (storageInterrupted && !run.Temporary && job.Recheck == null)
                    {
                        foreach (var p in run.Parts.Where(p => p.Status == Step.Queued))
                        {
                            p.Status = Step.Failed;
                            p.Error = Conductor.StorageStop;
                        }
                        continue;
                    }
                    if (job.Recheck == null && run.Project?.Revision != null)
                    {
                        try { ProjectVersions.Guard(store, run); }
                        catch (Exception e) when (e is InvalidOperationException or UnauthorizedAccessException or IOException)
                        {
                            foreach (var p in run.Parts.Where(p => p.Active))
                            {
                                p.Status = Step.Cancelled;
                                p.Error = T("来源或磁盘已改变，未提交本版。", "Source or disk changed. This version was not sent.");
                            }
                            continue;
                        }
                    }
                    if (job.Recheck != null) await engine.Recheck(run, job.Recheck);
                    else await engine.Execute(run, job.Roster, job.Retry, job.Approved, job.Selection, job.PauseAfterRetry);
                }
                catch (Exception)
                {
                    foreach (var part in run.Parts.Where(p => p.Active))
                    {
                        part.Status = Step.Failed;
                        part.Error = run.SaveFailed
                            ? T("记录目录不可用，未发起本次调用。", "History folder unavailable. No call was started.")
                            : T("本次协作意外中止。", "Session interrupted.");
                    }
                }
                finally
                {
                    engine.Changed -= Progress;
                    run.ProjectGrant = null;
                    run.AutoDispatch = false;
                    Checkpoint(force: true);
                    storageInterrupted |= engine.DispatchBlocked;
                    // Do not leave the job or announce completion until the
                    // history owner has indexed it or recorded a pending update.
                    if (IndexSavedAsync != null) await IndexSavedAsync([run]);
                    Active = null;
                    Engine = null;
                    saved = [];
                    new FailureJournal(store).Record(run);
                    Changed?.Invoke(run, RunChange.Finished);
                }
            }
        }
        finally
        {
            timer.Dispose();
            try { await WithdrawalCompletion; }
            finally
            {
                Withdrawing = 0;
                stopping = false;
                draining = false;
                await monitor;
            }
        }
    }
}
