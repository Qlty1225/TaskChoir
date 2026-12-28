using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using static TaskChoir.Words;

namespace TaskChoir.Tests;

internal static partial class Checks
{
    private static async Task TestHoldingQueue()
    {
        Zh = true;
        var store = new Store(Path.Combine(sandbox, "queue-hold"));
        var settings = new Settings { Chinese = true, DefaultHistoryMode = HistoryMode.Encrypted, Agents = [A("orchid")] };
        var gates = Enumerable.Range(0, 9).Select(_ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).ToArray();
        int index = 0;
        var runner = new Fixture(async (req, token) =>
        {
            var gate = gates[index++];
            req.Trace!.Update(f => f with { Submitted = DateTimeOffset.UtcNow, HttpStatus = 200 });
            await gate.Task.WaitAsync(token);
            req.Trace.TextReceived();
            return new Output("reviewed " + req.Original);
        });
        var queue = new SessionQueue(store, runner);
        var shell = new Workbench(store, settings, queue);
        var ui = new DesktopView(() => shell);
        bool Has(string name) => ui.Buttons().Any(b => AutomationProperties.GetName(b) == name);
        Session Add(string title)
        {
            var run = Conductor.Create(title, store.Workspace, Flow.Parallel, 1, [new Seat("orchid")], "",
                settings.Agents, true, HistoryMode.Encrypted);
            queue.Submit(run, settings.Agents, WaitPolicy.From(settings));
            return run;
        }
        async Task Finish() { await queue.Completion.WaitAsync(TimeSpan.FromSeconds(6)); await ui.Layout(); }
        try
        {
            await ui.Layout();
            Check(!queue.Pause() && !queue.Resume(), "there is no idle hold that can block an unrelated future session");
            var first = Add("核对各地区销售汇总表");
            Check(!queue.Pause() && queue.Active == first, "the active job cannot be paused in place of a pending job");
            var second = Add("整理新增订单的变化趋势");
            var third = Add("复核退货原因和异常数据");
            var all = queue.Completion;
            await ui.Layout(); await ui.Press("查看队列"); await ui.Press("暂停后续任务");
            Check(queue.Paused && !queue.Pause() && queue.Active == first && !all.IsCompleted &&
                ui.Text("当前任务将继续运行") && Has("继续队列"), "holding pending starts is explicit, idempotent and leaves the live call running");
            gates[0].SetResult();
            await ui.Until(() => queue.Active == null);
            Check(first.Done && queue.Paused && queue.Busy && queue.Active == null && queue.Count == 2 &&
                runner.Calls.Count == 1 && !all.IsCompleted && Has("继续队列"), "the first job completes while the drain waits without allocating another call");
            Check(ui.Text("排队 1") && ui.Text("排队 2") && !ui.Text("排队 3") &&
                ui.Buttons().Count(b => AutomationProperties.GetName(b) == "提前一位") == 1 &&
                ui.Buttons().Count(b => AutomationProperties.GetName(b) == "推后一位") == 1,
                "both ends of a two-item queue expose exactly the available move and consecutive Chinese positions");
            await ui.Shot("queue-hold-zh", 1120, 762);
            await ui.Press("推后一位");
            Check(queue.Pending.SequenceEqual([third, second]) && !queue.Move(third, -1) && runner.Calls.Count == 1,
                "paused jobs can be reprioritized without granting execution");
            await ui.Press("关闭");
            Check(ui.Text("队列已暂停。当前排在第 1 位") && ui.Text("已暂停  ·  2 项排队"), "the pending detail and sidebar show the held state and revised position");
            await ui.Press("协作台");
            Check(Has("加入队列") && Has("查看队列") && !Has("验证成员") && ui.Text("后续暂停"), "workspace offers to enqueue, never to jump a hold");
            var editor = Walk<TextBox>(shell).Single(b => AutomationProperties.GetName(b) == "共同任务");
            editor.Text = "补充核算运费";
            await ui.Press("加入队列");
            Check(ui.Text("确认后会排在队尾") && !ui.Text("确认后按顺序自动开始") && runner.Calls.Count == 1,
                "the confirmation explicitly distinguishes a held submission");
            await ui.Press("确认排队");
            var fourth = queue.Pending.Last();
            Check(queue.Completion == all && fourth.InQueue && queue.Paused && queue.Count == 3 && runner.Calls.Count == 1,
                "submitting to a held queue cannot spawn another drain or start an approved call early");
            await ui.Press("成员与连接");
            Check(!Has("验证调用"), "paused work cannot be bypassed via connection checks");
            await ui.Press("编辑");
            Check(ui.Text("队列清空后编辑连接"), "roster changes are blocked while approved sessions are on hold");
            Check(shell.HandleShortcut(Key.K, ModifierKeys.Control), "quick find opens while no session is currently executing");
            await ui.Layout(); await ui.Press("任务队列");
            Check(Has("继续队列") && Has("撤回排队"), "quick find can always reach a held queue");
            await ui.Press("撤回排队");
            Check(!third.InQueue && third.Parts.Single().Status == Step.Cancelled && queue.Paused && queue.Count == 2 &&
                third.Parts.Single().Calls.Count == 0, "withdrawal during a hold does not release other jobs");
            var copy = new Store(Path.Combine(sandbox, "queue-hold")).Load();
            Check(copy.Count() == 4 && copy.Count(r => r.Parts.Single().Calls.Count == 0 && !r.InQueue && !r.Active) == 3,
                "reopening encrypted records never restores the queue grant");
            Zh = false; await ui.Press("关闭");
            Check(shell.HandleShortcut(Key.K, ModifierKeys.Control), "queue navigation remains reachable after a language change");
            await ui.Layout(); await ui.Press("Queue");
            Check(ui.Text("Queued 1") && ui.Text("Queued 2") && !ui.Text("Queued 3") && Has("Move later") && Has("Move earlier"),
                "English queue positions and arrows use the same ordering");
            await ui.Shot("queue-hold-small-en", 880, 570);
            await ui.Press("Resume queue"); Zh = true;
            // Active is set before the client worker runs. Wait for both
            // milestones, then check the exact count and request identity.
            await ui.Until(() => queue.Active == second && runner.Calls.Count >= 2);
            Check(queue.Active == second && !queue.Paused && !queue.Resume() && runner.Calls.Count == 2 &&
                runner.Calls.Last().Original == second.Text && queue.Count == 1,
                "resume starts exactly the first remaining job and cannot double start it");
            Check(queue.Pause() && queue.Resume() && queue.Pause(), "a repeated hold made before job completion is respected");
            gates[1].SetResult(); await ui.Until(() => queue.Active == null);
            Check(second.Done && !all.IsCompleted && queue.Busy && queue.Paused && runner.Calls.Count == 2,
                "the second boundary still waits after toggling the hold");
            Check(queue.Resume() && queue.Pause(), "a hold restored before the dispatcher runs wins over an earlier wake-up");
            await ui.Layout();
            Check(queue.Paused && runner.Calls.Count == 2, "a stale wake-up never releases the next session");
            queue.Resume(); await ui.Until(() => queue.Active == fourth);
            gates[2].SetResult(); await Finish();
            Check(all.IsCompletedSuccessfully && !queue.Busy && !queue.Paused && fourth.Done && runner.Peak == 1 &&
                runner.Calls.Select(x => x.Original).SequenceEqual([first.Text, second.Text, fourth.Text]),
                "only remaining jobs ran, in order, with one dispatcher and a single completion task");
            await ui.Press("Close");

            Add("stop at a hold"); var discarded = Add("never send");
            queue.Pause();
            gates[3].SetResult(); await ui.Until(() => queue.Active == null);
            queue.StopAll();
            await Finish();
            Check(!queue.Paused && !queue.Busy && discarded.Parts[0].Calls.Count == 0 && runner.Calls.Count == 4,
                "stop and exit clears a fully idle hold and the completion task without sending anything else");
            Add("withdraw last while paused"); var last = Add("withdraw this");
            queue.Pause();
            gates[4].SetResult(); await ui.Until(() => queue.Active == null);
            await ui.Press("成员与连接");
            Check(queue.Withdraw(last), "last pending job can be withdrawn");
            await Finish();
            Check(!queue.Busy && !queue.Paused && runner.Calls.Count == 5 && Has("验证调用"),
                "last withdrawal ends the hold and restores idle tools without a phantom active run");
            var independent = Add("independent"); gates[5].SetResult(); await Finish();
            Check(independent.Done && runner.Calls.Count == 6 && !queue.Paused, "a later session starts normally");
        }
        finally
        {
            Zh = true;
            queue.StopAll();
            foreach (var gate in gates) gate.TrySetResult();
            await queue.Completion.WaitAsync(TimeSpan.FromSeconds(6));
        }
    }
}
