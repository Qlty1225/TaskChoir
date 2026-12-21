using System.IO;
using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;

namespace TaskChoir.Tests;

internal static partial class Checks
{
    private static async Task TestSessionQueue()
    {
        await TestRestart();
        var store = new Store(Path.Combine(sandbox, "queue"));
        var clock = new TestClock();
        var policy = new WaitPolicy(WaitMode.Fixed, TimeSpan.FromMinutes(2));
        var agent = A("member");
        Session NewJob(string name, HistoryMode mode = HistoryMode.Plain) => Conductor.Create(name,
            Directory.CreateDirectory(Path.Combine(sandbox, name)).FullName, Flow.Parallel, 1, [new(agent.Id)], "", [agent], true, mode);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = NewJob("project-one", HistoryMode.Encrypted);
        var second = NewJob("project-two");
        var third = NewJob("project-three", HistoryMode.Temporary);
        var withdrawn = NewJob("withdrawn");
        var fixture = new Fixture(async (req, token) =>
        {
            var trace = req.Trace!;
            trace.Update(f => f with { Submitted = DateTimeOffset.UtcNow, RequestId = "fixture-request" });
            trace.Progress(CallSignal.Text, "visible checkpoint");
            trace.TextReceived();
            if (req.Original == first.Text)
            {
                started.SetResult();
                await gate.Task.WaitAsync(token);
            }
            return new Output("done " + req.Original);
        });
        var queue = new SessionQueue(store, fixture, clock);
        queue.Submit(first, [agent], policy);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        queue.Submit(second, [agent], policy);
        queue.Submit(withdrawn, [agent], policy);
        queue.Submit(third, [agent], policy);
        agent.Model = "later-change";
        Check(queue.Active == first && queue.Count == 3 && queue.Pending.SequenceEqual([second, withdrawn, third]) &&
            fixture.Calls.Count == 1 && second.InQueue && !second.Parts.Single().Calls.Any() && queue.Engine?.Waiting(second.Parts[0].Id) == null,
            "a windowless queue owns work across folders without starting pending clocks or transports");
        Reject(() => queue.Submit(first, [agent], policy), "duplicate submissions of an active run are refused");
        Reject(() => queue.Submit(second, [agent], policy), "a pending session cannot be queued twice");
        Check(queue.Withdraw(withdrawn) && !queue.Withdraw(withdrawn) && !queue.Withdraw(first) &&
            withdrawn.Parts.Single() is { Status: Step.Cancelled, Calls.Count: 0 } && queue.Count == 2, "withdraw never contacts a client or stops the active job");
        string path = Path.Combine(store.History, first.Id + ".json");
        var before = File.ReadAllBytes(path);
        for (int i = 0; i < 200 && File.ReadAllBytes(path).SequenceEqual(before); i++) await Task.Delay(25);
        var snapshot = store.Load().Single(r => r.Id == first.Id);
        Check(snapshot.Parts.Single() is { Status: Step.Cancelled, Unfinished.Text: "visible checkpoint", Checkpoint: null,
            Latest: { End: CallEnd.Interrupted, RequestId: "fixture-request", Waiting.LastSignal: CallSignal.Text } },
            "a periodic windowless checkpoint restores the original request ID, visible fragment and last activity");
        Check(queue.Adjust(first.Parts.Single().Id, true), "disarming an active limit also checkpoints it immediately");
        var opened = new Store(store.Root).Load();
        Check(opened.Single(r => r.Id == first.Id).Parts.Single().Latest is { Waiting.Unlimited: true, HasReply: false } &&
            opened.Single(r => r.Id == second.Id).Parts.Single() is { Status: Step.Cancelled, Calls.Count: 0 } &&
            opened.Count == 3 && !File.ReadAllText(path).Contains("visible checkpoint") && !File.Exists(Path.Combine(store.History, third.Id + ".json")),
            "restart neither resubmits queued jobs nor exposes encrypted or temporary progress");
        var quiet = File.GetLastWriteTimeUtc(path);
        queue.Checkpoint();
        Check(File.GetLastWriteTimeUtc(path) == quiet, "an unchanged checkpoint does not rewrite history");
        clock.Advance(TimeSpan.FromHours(10));
        gate.SetResult();
        await queue.Completion.WaitAsync(TimeSpan.FromSeconds(8));
        Check(first.Done && second.Done && third.Done && !queue.Busy && queue.Engine == null && queue.Active == null &&
            fixture.Calls.Select(x => x.Folder).SequenceEqual([first.Folder, second.Folder, third.Folder]) &&
            fixture.Calls.All(x => x.Agent.Model == "test") && fixture.Peak == 1, "FIFO jobs run in their original folders with the confirmed profiles");
        Check(store.Load().Single(r => r.Id == first.Id).Parts.Single() is { Status: Step.Done, Unfinished: null, Checkpoint: null } &&
            !Directory.EnumerateFiles(store.History).Any(f => f.Contains(third.Id)), "completed work replaces a checkpoint and temporary work leaves no file");
        Reject(() => queue.Submit(first, [agent], policy), "a completed submission cannot be replayed as a fresh session");

        var canceled = new Fixture(async (req, token) =>
        {
            await Task.Delay(Timeout.Infinite, token);
            return new Output("unreachable");
        });
        var stop = new SessionQueue(store, canceled);
        var running = NewJob("stop-active");
        var remaining = NewJob("stop-pending");
        stop.Submit(running, [agent], policy);
        stop.Submit(remaining, [agent], policy);
        for (int i = 0; i < 100 && canceled.Calls.IsEmpty; i++) await Task.Delay(10);
        stop.StopAll();
        await stop.Completion.WaitAsync(TimeSpan.FromSeconds(5));
        Check(!stop.Busy && canceled.Calls.Count == 1 && running.Parts[0].Latest?.Issue == CallIssue.LocalStop &&
            remaining.Parts[0] is { Status: Step.Cancelled, Calls.Count: 0 }, "exit withdraws waiting work before cancelling the active call");

        var crashed = NewJob("crash");
        var independent = NewJob("independent");
        var fail = new Fixture((req, _) => req.Original == crashed.Text
            ? Task.FromException<Output>(new InvalidOperationException("fixture crashed")) : Task.FromResult(new Output("ok")));
        var isolated = new SessionQueue(store, fail);
        isolated.Submit(crashed, [agent], policy);
        isolated.Submit(independent, [agent], policy);
        await isolated.Completion.WaitAsync(TimeSpan.FromSeconds(5));
        Check(crashed.Parts.Single().Status == Step.Failed && independent.Done && fail.Calls.Count == 2,
            "a failed project never prevents execution of an independent queued project");

        var media = new Store(Path.Combine(sandbox, "queue-drive"));
        var mounted = Directory.CreateDirectory(Path.Combine(sandbox, "queue-media")).FullName;
        media.ChangeHistoryFolder(new Settings { Agents = [] }, mounted, [], false);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var attached = new Fixture(async (r, ct) => { await release.Task.WaitAsync(ct); return new Output("retained"); });
        var removable = new SessionQueue(media, attached);
        var busy = NewJob("before-disconnect");
        var blocked = NewJob("while-disconnected");
        removable.Submit(busy, [agent], policy);
        removable.Submit(blocked, [agent], policy);
        Directory.Move(mounted, mounted + "-unmounted");
        release.SetResult();
        await removable.Completion.WaitAsync(TimeSpan.FromSeconds(5));
        Check(busy.Done && busy.SaveFailed && blocked.SaveFailed && blocked.Parts.Single() is { Status: Step.Failed, Calls.Count: 0 } &&
            attached.Calls.Count == 1 && !Directory.EnumerateFiles(media.DefaultHistory).Any(),
            "a disconnected folder keeps unsaved output in memory, blocks pending delivery and never falls back");
        Directory.Move(mounted + "-unmounted", mounted);
        Check(removable.Save(busy) && removable.Save(blocked) && media.Load().Single(r => r.Id == busy.Id).Done &&
            !busy.SaveFailed && !blocked.SaveFailed && attached.Calls.Count == 1, "saving again after reconnection never reissues the request");
    }

    private static int InterruptAfterCheckpoint()
    {
        var folder = new DirectoryInfo(Environment.CurrentDirectory);
        if (folder.Name != "abrupt-exit" || folder.Parent?.Name.StartsWith("taskchoir-tests-") != true ||
            Directory.EnumerateFileSystemEntries(folder.FullName).Any()) return 4;
        var store = new Store(folder.FullName);
        using var sent = new ManualResetEventSlim();
        var runner = new Fixture(async (req, token) =>
        {
            req.Trace!.Update(f => f with { Submitted = DateTimeOffset.UtcNow, RequestId = "pending-request" });
            req.Trace.Progress(CallSignal.Text, "partial-on-exit");
            sent.Set();
            await Task.Delay(Timeout.Infinite, token);
            return new Output("unreachable");
        });
        var agent = A("controlled");
        var queue = new SessionQueue(store, runner);
        foreach (string title in new[] { "interrupted", "queued" })
        {
            var run = Conductor.Create(title, store.Workspace, Flow.Parallel, 1, [new(agent.Id)], "", [agent], true, HistoryMode.Encrypted);
            queue.Submit(run, [agent], new WaitPolicy(WaitMode.Notify, TimeSpan.FromMinutes(10)));
        }
        if (!sent.Wait(TimeSpan.FromSeconds(5)) || runner.Calls.Count != 1) return 5;
        queue.Checkpoint();
        // Deliberately exit this fixture with one outstanding call and one queued.
        // No chance for graceful cancellation or a final state transition.
        Environment.Exit(27);
        return 0;
    }

    private static async Task TestRestart()
    {
        var folder = Directory.CreateDirectory(Path.Combine(sandbox, "abrupt-exit")).FullName;
        using var process = Process.Start(new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "TaskChoir.Tests.exe"))
        {
            Arguments = "--simulate-interruption", WorkingDirectory = folder, UseShellExecute = false, CreateNoWindow = true
        })!;
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
        var store = new Store(folder);
        var records = store.Load();
        var fixture = new Fixture();
        var shell = new Workbench(store, new Settings { Chinese = false, Agents = [A("controlled")] }, fixture);
        var ui = new DesktopView(() => shell);
        await ui.Layout();
        await ui.Press("interrupted");
        Check(process.ExitCode == 27 && records.Count == 2 && records.Single(r => r.Text == "interrupted").Parts.Single() is
            { Status: Step.Cancelled, Unfinished.Text: "partial-on-exit", Latest: { RequestId: "pending-request", End: CallEnd.Interrupted } } &&
            records.Single(r => r.Text == "queued").Parts.Single() is { QueuedAtExit: true, Calls.Count: 0 } &&
            ui.Text("Not resent") && fixture.Calls.IsEmpty, "fresh desktop after an actual process exit restores encrypted state and never replays work");
    }

    private static async Task TestQueueDesktop()
    {
        var store = new Store(Path.Combine(sandbox, "queue-window"));
        var settings = new Settings { Chinese = true, Agents = [A("fish")] };
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var fixture = new Fixture(async (req, token) =>
        {
            await finish.Task.WaitAsync(token);
            return new Output("finished " + req.Original);
        });
        var queue = new SessionQueue(store, fixture);
        var shell = new Workbench(store, settings, queue);
        var ui = new DesktopView(() => shell);
        var win = App.CreateDesktopWindow(shell);
        win.ShowInTaskbar = false;
        win.ShowActivated = false;
        win.WindowState = WindowState.Normal;
        win.WindowStartupLocation = WindowStartupLocation.Manual;
        win.Left = win.Top = -24000;
        win.Opacity = 0;
        int hides = 0;
        shell.HideInTray = () => { hides++; win.Hide(); return true; };
        void Enter(string brief) => Walk<TextBox>(shell).First(b => b.AcceptsReturn).Text = brief;
        try
        {
            win.Show();
            await Dispatcher.Yield(DispatcherPriority.Background);
            await ui.Layout();
            Enter("项目甲"); await ui.Press("开始协作"); await ui.Press("确认发送");
            await ui.Until(() => fixture.Calls.Count == 1);
            Check(queue.Active?.Text == "项目甲" && ui.Text("关闭窗口后任务仍在托盘运行"), "the native session explains closing to tray");
            await ui.Press("协作台");
            Enter("项目乙"); await ui.Press("加入队列");
            Check(ui.Text("确认后按顺序自动开始") && queue.Count == 0 && fixture.Calls.Count == 1, "queuing external work requires its own confirmation");
            await ui.Press("取消");
            Check(ui.Text("项目乙") && queue.Count == 0 && fixture.Calls.Count == 1, "cancelling queue confirmation keeps the draft and sends nothing");
            await ui.Press("加入队列"); await ui.Press("确认排队");
            Check(queue.Count == 1 && ui.Text("前面还有 1 项任务") && fixture.Calls.Count == 1 &&
                !ui.Buttons().Any(b => AutomationProperties.GetName(b) == "删除记录"), "a pending job shows its position and cannot be deleted while queued");
            await ui.Press("查看队列");
            await ui.Shot("queue-small-zh", 880, 570);
            await ui.Press("撤回排队");
            Check(queue.Count == 0 && fixture.Calls.Count == 1 && !ui.Text("排队 1"), "withdrawal updates the open queue and leaves the other call alone");
            await ui.Press("关闭"); await ui.Press("协作台");
            Enter("项目丙"); await ui.Press("加入队列"); await ui.Press("确认排队");
            win.Close();
            await Dispatcher.Yield(DispatcherPriority.Background);
            Check(hides == 1 && !win.IsVisible && new WindowInteropHelper(win).Handle != IntPtr.Zero &&
                queue.Busy && fixture.Calls.Count == 1 && queue.Count == 1, "the native closing event hides the window without stopping a call");
            using var tray = new DesktopTray(win, shell, queue);
            tray.Prepare();
            tray.Restore();
            Check(win.IsVisible && queue.Pending.Single().Text == "项目丙", "restoring the window reconnects to the same queue");
            shell.RequestExit(win);
            await ui.Layout();
            Check(ui.Text("撤回全部排队任务") && queue.Busy && fixture.Calls.Count == 1, "explicit exit warns before stopping the whole queue");
            await ui.Press("取消");
            win.Close();
            finish.SetResult();
            await queue.Completion.WaitAsync(TimeSpan.FromSeconds(6));
            Check(!win.IsVisible && fixture.Calls.Select(x => x.Original).SequenceEqual(["项目甲", "项目丙"]) &&
                store.Load().Count(x => x.Done) == 2, "two confirmed projects finish in order with the window hidden and no resubmission");
            tray.Restore(); await ui.Layout();
            Check(ui.Text("finished 项目丙") && !queue.Busy, "completed results are visible immediately on return");
        }
        finally
        {
            queue.StopAll();
            finish.TrySetResult();
            await queue.Completion.WaitAsync(TimeSpan.FromSeconds(6));
            win.Close();
        }
    }
}
