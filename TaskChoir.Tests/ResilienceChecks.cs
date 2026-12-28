using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using static TaskChoir.Words;

namespace TaskChoir.Tests;

internal static partial class Checks
{
    private static async Task TestResilience()
    {
        await TestAcpShutdown();
        await TestShortCards();
        await TestStartOrder();
        await TestDispatchCheckpoint();
        await TestDraftIsolation();
        await TestBulkStop();
        await TestQueuePagination();
        TestHistoryIsolation();
        await TestIndexVerification();
        await TestFigureIsolation();
        await TestReaderBoundaries();
        await TestTableBudget();
    }

    private static async Task TestBulkStop()
    {
        var store = new Store(Path.Combine(sandbox, "bulk-stop"));
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var runner = new Fixture(async (_, token) =>
        {
            using var onStop = token.Register(() => stopped.TrySetResult());
            started.TrySetResult();
            await Task.Delay(Timeout.Infinite, token);
            return new Output("unexpected");
        });
        var queue = new SessionQueue(store, runner);
        var team = new[] { A("lead") };
        var policy = new WaitPolicy(WaitMode.Fixed, TimeSpan.FromSeconds(30));
        Session Job(int i) => Conductor.Create($"task {i}", store.Workspace, Flow.Parallel, 1,
            [new Seat("lead")], "", team, true, HistoryMode.Encrypted);
        var jobs = Enumerable.Range(0, 26).Select(Job).ToArray();
        foreach (var run in jobs) queue.Submit(run, team, policy);
        var completion = queue.Completion;
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var seen = new HashSet<string>();
        bool signaled = true;
        var commits = new List<Session[]>();
        var updates = new List<int>();
        queue.IndexSavedAsync = batch =>
        {
            if (batch[0] != jobs[0]) commits.Add(batch.ToArray());
            return Task.CompletedTask;
        };
        queue.BatchWithdrawn += batch => updates.Add(batch.Count);
        queue.Changed += (r, c) =>
        {
            if (c != RunChange.Withdrawn) return;
            signaled &= stopped.Task.IsCompleted && queue.Count == 0 && !queue.Resume();
            if (!seen.Add(r.Id)) throw new Exception("duplicate withdrawal");
        };
        queue.Pause();
        using (File.Open(Path.Combine(store.History, jobs[2].Id + ".json"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            queue.StopAll();
            queue.StopAll();
            await completion.WaitAsync(TimeSpan.FromSeconds(10));
            Check(signaled && stopped.Task.IsCompleted && seen.Count == 25 && !queue.Busy && !queue.Paused &&
                runner.Calls.Count == 1 && jobs.All(j => j.Parts.Single().Status == Step.Cancelled && !j.InQueue),
                "batch stop notifies the active call before withdrawals, detaches the whole queue and drains exactly once");
            Check(updates.SequenceEqual([8, 8, 8, 1]) && commits.Select(b => b.Length).SequenceEqual([8, 17]) &&
                commits.SelectMany(b => b).SequenceEqual(jobs.Skip(1)),
                "withdrawals keep eight-item progress but coalesce later index writes in queue order");
            Check(jobs[2].SaveFailed && jobs.Count(r => r.SaveFailed) == 1, "batch cancellation retains an unsaved item for recovery");
        }
        Check(queue.Save(jobs[2]) && store.Load().Count(r => r.Parts[0].Status == Step.Cancelled) == jobs.Length &&
            runner.Calls.Count == 1, "all withdrawals survive reopening after manual save");
    }

    private static async Task TestQueuePagination()
    {
        var store = new Store(Path.Combine(sandbox, "queue-pages"));
        var settings = new Settings { Chinese = true, Agents = [A("one")] };
        var runner = new Fixture(async (_, token) =>
        {
            await Task.Delay(Timeout.Infinite, token);
            return new Output("unexpected");
        });
        var queue = new SessionQueue(store, runner);
        for (int i = 0; i <= 25; i++)
            queue.Submit(Conductor.Create($"queue row {i}", store.Workspace, Flow.Parallel, 1, [new Seat("one")], "",
                settings.Agents, true, HistoryMode.Temporary), settings.Agents, WaitPolicy.From(settings));
        try
        {
            var shell = new Workbench(store, settings, queue);
            var ui = new DesktopView(() => shell);
            await ui.Layout();
            var button = ui.Buttons().Single(b => b.Name == "TaskQueue");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await ui.Layout();
            Button[] Rows() => ui.Buttons().Where(b => AutomationProperties.GetName(b) == "撤回排队").ToArray();
            var before = Rows();
            Check(before.Length is > 1 and <= 12, "large queues render a bounded page of controls");
            var first = queue.Pending.First();
            await ui.Press("推后一位");
            Check(Rows()[1] == before[0] && queue.Pending.ElementAt(1) == first, "reorder preserves row controls and task identity");
            await ui.Press("末页");
            var last = queue.Pending.Last();
            var tail = Rows().Last();
            tail.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await ui.Layout();
            Check(!last.InQueue && queue.Count == 24 && runner.Calls.Count == 1,
                "paged withdrawal acts on the last job without starting another");
        }
        finally { queue.StopAll(); await queue.Completion; }
    }

    private static async Task TestDraftIsolation()
    {
        var left = new Store(Path.Combine(sandbox, "draft-a"));
        var right = new Store(Path.Combine(sandbox, "draft-b"));
        var book = new DraftBook(left);
        var other = new DraftBook(right);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var alias = Path.Combine(left.History, ".", Path.GetFileName(book.FilePath).ToUpperInvariant());
        var lockOwner = new PrivateList<SavedDraft>(alias, [], 1, () => new InvalidDataException());
        var shell = new Workbench(left, new Settings { Chinese = true, Agents = [A("draft")] }, new Fixture());
        var ui = new DesktopView(() => shell);
        await ui.Layout();
        Walk<System.Windows.Controls.TextBox>(shell).Single(t =>
            System.Windows.Automation.AutomationProperties.GetName(t) == "共同任务").Text = "pending input";
        await ui.Press("保存草稿");
        var writer = Task.Run(() => lockOwner.Update("TaskChoir.DraftBook.v1", "busy", () =>
        {
            entered.TrySetResult();
            if (!release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException();
        }));
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var input = new DraftContent("independent", right.Workspace, [], null, Flow.Parallel, false, "", false, 1, HistoryMode.Plain, false);
            other.Save("separate", input);
            Check(other.List() is [{ Content.Text: "independent" }], "independent history folders can save at the same time");
            Reject(() => book.Save("alias", input), "case and dot aliases cannot bypass a live draft writer");
            await ui.Press("保存");
            Check(book.List().Count == 0, "the UI preserves a busy draft until its own writer releases the lock");
        }
        finally { release.Set(); await writer; }
        await ui.Until(() => book.List().Count == 1);
        Check(book.List() is [{ Content.Text: "pending input" }], "the draft dialog retries a short conflict without losing the input");
    }

    private static async Task TestStartOrder()
    {
        var store = new Store(Path.Combine(sandbox, "start-order"));
        var policy = new WaitPolicy(WaitMode.Fixed, TimeSpan.FromSeconds(30));
        Agent[] team = [A("one"), A("two")];
        var run = Conductor.Create("order", store.Workspace, Flow.Parallel, 2,
            [new Seat("one"), new Seat("two")], "", team, true, HistoryMode.Encrypted);
        using var release = new ManualResetEventSlim();
        var starting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var overlapping = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var answers = new TaskCompletionSource<Output>(TaskCreationOptions.RunContinuationsAsynchronously);
        var runner = new Fixture((request, token) =>
        {
            if (request.Agent.Id == "one")
            {
                starting.TrySetResult();
                if (!release.Wait(TimeSpan.FromSeconds(10), token)) throw new TimeoutException();
            }
            else overlapping.TrySetResult();
            return answers.Task.WaitAsync(token);
        });
        var queue = new SessionQueue(store, runner);
        queue.Submit(run, team, policy);
        bool ordered;
        try
        {
            await starting.Task.WaitAsync(TimeSpan.FromSeconds(8));
            ordered = run.Parts[1].Status == Step.Queued && run.Parts[1].Calls.Count == 0 &&
                Store.ReadSession(store.History, run.Id).Parts[1].QueuedAtExit;
            release.Set();
            await overlapping.Task.WaitAsync(TimeSpan.FromSeconds(8));
        }
        finally
        {
            release.Set();
            answers.TrySetResult(new Output("complete"));
            await queue.Completion.WaitAsync(TimeSpan.FromSeconds(10));
        }
        Check(ordered && run.Done && runner.Peak == 2,
            "persistent dispatch waits for the earlier client to start, without waiting for its answer");
    }

    private static async Task TestDispatchCheckpoint()
    {
        Zh = true;
        var store = new Store(Path.Combine(sandbox, "intent"));
        Agent[] team = [A("one"), A("two"), A("three")];
        var seats = team.Select(a => new Seat(a.Id)).ToList();
        var policy = new WaitPolicy(WaitMode.Fixed, TimeSpan.FromSeconds(15));
        foreach (var mode in new[] { HistoryMode.Plain, HistoryMode.Encrypted })
        foreach (var flow in new[] { Flow.Parallel, Flow.Relay, Flow.Review })
        foreach (int allowed in new[] { 0, 1 })
        {
            var run = Conductor.Create("payment", store.Workspace, flow, 3, seats, "", team, true, mode);
            var runner = new Fixture();
            var queue = new SessionQueue(store, runner);
            FileStream? block = null;
            int failures = 0;
            queue.Changed += (r, change) =>
            {
                if (change == RunChange.SaveFailed)
                {
                    failures++;
                    // Even if storage recovers on the very next checkpoint, the
                    // failed dispatch and its siblings require fresh approval.
                    block?.Dispose();
                }
                if (change == RunChange.Progress && block == null &&
                    r.Parts.Count(p => p.Status == Step.Running) == allowed)
                    block = File.Open(Path.Combine(store.History, r.Id + ".json"), FileMode.Open, FileAccess.Read, FileShare.Read);
            };
            try
            {
                queue.Submit(run, team, policy);
                await queue.Completion.WaitAsync(TimeSpan.FromSeconds(8));
            }
            finally { block?.Dispose(); }
            var loaded = Store.ReadSession(store.History, run.Id);
            Check(failures == 1 && runner.Calls.Count == allowed && run.Count == allowed && !run.Active &&
                loaded.Parts.Sum(p => p.Calls.Count) == allowed && loaded.Parts.All(p => p.Checkpoint == null) &&
                loaded.Parts.Skip(allowed).All(p => p.Began == null) && queue.Save(run) && runner.Calls.Count == allowed,
                $"{mode} {flow} stops at the failed start checkpoint after {allowed} authorized calls, including after a save retry");
        }

        var auto = CoordinatorTeam();
        var participants = auto.Select(a => new Seat(a.Id, a.Role)).ToList();
        foreach (var mode in new[] { HistoryMode.Plain, HistoryMode.Encrypted })
        foreach (int completed in new[] { 1, 3, 5 })
        {
            var run = Director.Create("三件商品，满百免邮，核算总价。", store.Workspace, 2, participants, "lead", auto, mode, 1, true);
            var runner = CoordinatorRunner();
            var queue = new SessionQueue(store, runner);
            FileStream? block = null;
            bool failedOnce = false;
            queue.Changed += (r, c) =>
            {
                if (c == RunChange.SaveFailed) { failedOnce = true; block?.Dispose(); }
                if (c == RunChange.Progress && block == null && r.Parts.Count(p => p.Status == Step.Done) == completed &&
                    r.Parts.Any(p => p.Status == Step.Queued))
                    block = File.Open(Path.Combine(store.History, r.Id + ".json"), FileMode.Open, FileAccess.Read, FileShare.Read);
            };
            try
            {
                queue.Submit(run, auto, policy);
                await queue.Completion.WaitAsync(TimeSpan.FromSeconds(10));
                var reopened = Store.ReadSession(store.History, run.Id);
                Check(failedOnce && !run.SaveFailed && runner.Calls.Count == completed && !run.Active && !run.AutoDispatch &&
                    Director.Valid(reopened) && reopened.Parts.Sum(p => p.Calls.Count) == completed,
                    $"{mode} coordinator blocks new calls after a transient write failure at step {completed+1}");
            }
            finally { block?.Dispose(); }
        }

        var original = Conductor.Create("old queued record", store.Workspace, Flow.Parallel, 1, seats, "", team, true);
        store.Write(original);
        var recovered = Store.ReadSession(store.History, original.Id);
        Check(recovered.Parts.All(p => !p.QueuedAtExit && p.Status == Step.Cancelled && p.Error.Contains("待核查")) &&
            SessionStatus.From(recovered).Included(HistoryFilter.Action),
            "legacy queued steps with no durable send evidence warn about uncertain submission");

        var failed = Conductor.Create("manual retry", store.Workspace, Flow.Parallel, 1, [seats[0]], "", team, true);
        var first = new SessionQueue(store, new Fixture((_, _) => throw new InvalidOperationException("offline")));
        first.Submit(failed, team, policy);
        await first.Completion;
        var part = failed.Parts.Single();
        var prior = part.Latest;
        var retryRunner = new Fixture();
        var retry = new SessionQueue(store, retryRunner);
        FileStream? held = null;
        retry.Changed += (r, c) =>
        {
            if (c == RunChange.Progress && held == null && part.Status == Step.Queued)
                held = File.Open(Path.Combine(store.History, r.Id + ".json"), FileMode.Open, FileAccess.Read, FileShare.Read);
        };
        try
        {
            retry.Submit(failed, team, policy, retry: part);
            await retry.Completion;
            Check(failed.SaveFailed && retryRunner.Calls.IsEmpty && part.Latest == prior && part.Calls.Count == 1 &&
                part.Status == Step.Failed && part.Began == null && part.Attempt == 1, "an unsaved retry does not create a phantom receipt or lose the previous one");
        }
        finally { held?.Dispose(); }
        Reject(() => retry.Submit(failed, team, policy, retry: part), "unsaved retries require saving first");
        Check(retry.Save(failed) && retryRunner.Calls.IsEmpty, "saving alone never retries a failed call");
        retry.Submit(failed, team, policy, retry: part);
        await retry.Completion;
        Check(failed.Done && retryRunner.Calls.Count == 1 && part.Calls.Count == 2 && part.Latest?.Id != prior?.Id &&
            part.Latest?.Attempt == 2 && part.Attempt == 2,
            "a separately approved retry gets a new receipt");
    }
}
