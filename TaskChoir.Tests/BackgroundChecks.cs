using System.IO;
using System.Windows.Automation;
using System.Windows.Controls;
using static TaskChoir.Words;

namespace TaskChoir.Tests;

internal static partial class Checks
{
    private static async Task TestBackgroundViews()
    {
        Zh = true;
        var store = new Store(Path.Combine(sandbox, "typing-in-background"));
        var settings = new Settings { Chinese = true, Agents = [A("review")] };
        var gates = Enumerable.Range(0, 7).Select(_ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).ToArray();
        int started = 0;
        var runner = new Fixture(async (request, cancellation) =>
        {
            var gate = gates[started++];
            request.Trace!.Update(f => f with { Submitted = DateTimeOffset.UtcNow, HttpStatus = 200 });
            await gate.Task.WaitAsync(cancellation);
            request.Trace.TextReceived();
            return new Output("reply-" + request.Original);
        });
        var queue = new SessionQueue(store, runner);
        var shell = new Workbench(store, settings, queue);
        var ui = new DesktopView(() => shell);
        TextBox Find(string name) => Walk<TextBox>(shell).Single(b => b.Name == name || AutomationProperties.GetName(b) == name);
        bool Has(string name) => ui.Buttons().Any(b => AutomationProperties.GetName(b) == name);
        Session Submit(int i)
        {
            var run = Conductor.Create("讨论第 " + i + " 份草案", store.Workspace, Flow.Parallel, 1,
                [new Seat("review")], "", settings.Agents, true, HistoryMode.Encrypted);
            queue.Submit(run, settings.Agents, WaitPolicy.From(settings));
            return run;
        }
        async Task Advance(int i)
        {
            gates[i].SetResult();
            await ui.Until(() => runner.Calls.Count > i + 1 || !queue.Busy);
        }
        await ui.Layout();
        var sessions = Enumerable.Range(0, 7).Select(Submit).ToArray();
        try
        {
            await ui.Press("协作台");
            Check(queue.Count == 6 && started == 1 && Has("加入队列"), "workspace reflects pending work before background changes");
            var briefing = Find("共同任务");
            var role = Find("REVIEW 分工");
            var roster = Find("RosterSearch");
            briefing.AppendText("保留正在编辑的下一轮说明");
            briefing.Select(2, 4);
            role.AppendText("对照报表");
            role.Select(1, 2);
            roster.Text = "review";
            roster.Select(1, 3);
            await ui.Layout();
            Check(queue.Move(sessions[6], -1), "one pending call can be moved while composing");
            await ui.Layout();
            Check(Find("共同任务") == briefing && Find("REVIEW 分工") == role && Find("RosterSearch") == roster,
                "reordering keeps the exact editor, assignment and roster input instances attached");
            queue.Withdraw(sessions[6]);
            await ui.Layout();
            Check(queue.Count == 5 && ui.Text("5 项排队") && Find("REVIEW 分工").SelectedText == "照报" &&
                Find("RosterSearch").SelectedText == "evi", "withdrawal updates queue counts without resetting selections");
            await Advance(0);
            Check(queue.Active == sessions[1] && ui.Text("4 项排队") && Find("共同任务") == briefing &&
                briefing.SelectedText == "正在编辑" && Find("REVIEW 分工") == role && role.SelectedText == "照报",
                "automatic job transition leaves the brief and assignment selection intact");
            briefing.SelectedText = "刚刚更新";
            Check(briefing.CanUndo, "input has a live undo stack after an automatic transition");
            await Advance(1);
            Check(Find("共同任务") == briefing && briefing.CanUndo, "second transition keeps undo history");
            briefing.Undo();
            Check(briefing.Text == "保留正在编辑的下一轮说明", "undo reverses only the latest edit");
            await ui.Press("任务记录");
            var search = Find("HistorySearch");
            search.Text = "讨论";
            search.Select(1, 1);
            await Advance(2);
            await ui.Until(() => ui.Text("本页 7 条"));
            Check(Find("HistorySearch") == search && search.SelectedText == "论" && ui.Text("本页 7 条") && Has("回到运行任务"),
                "asynchronous history refresh keeps the current query and selection while results update");
            await ui.Press("回到运行任务");
            Check(queue.Active == sessions[3] && ui.Text(sessions[3].Text), "the active-session shortcut tracks the next live job");
            await ui.Press("成员与连接");
            var connections = Find("ConnectionsSearch");
            connections.Text = "rev"; connections.SelectAll();
            await Advance(3);
            Check(Find("ConnectionsSearch") == connections && connections.SelectedText == "rev" && ui.Text("最近一次") &&
                !Has("验证调用"), "connection results refresh without losing the search field or enabling tests early");
            await ui.Press("调用记录");
            var query = Find("CallFilter");
            query.Text = "review"; query.Select(0, 3);
            await Advance(4);
            Check(Find("CallFilter") == query && query.SelectedText == "rev" && Has("回到运行任务"),
                "the call log keeps its live query and navigation during a transition");
            await ui.Press("协作台");
            briefing = Find("共同任务");
            briefing.Select(2, 4);
            gates[5].SetResult();
            await queue.Completion.WaitAsync(TimeSpan.FromSeconds(6)); await ui.Layout();
            Check(Find("共同任务") == briefing && briefing.SelectedText == "正在编辑" && Find("REVIEW 分工").Text == "对照报表" &&
                Find("RosterSearch").Text == "review" && Has("开始协作") && !Has("加入队列") && !Has("查看队列"),
                "the final completion updates the footer in place and retains all draft edits");
            briefing.Clear(); await ui.Layout();
            Check(ui.Text("下一步，写下共同任务") && runner.Calls.Count == 6 && !queue.Busy, "refreshed footer still reacts to new edits without any call");
            var last = Submit(7);
            await ui.Press("成员与连接");
            connections = Find("ConnectionsSearch"); connections.SelectAll();
            gates[6].SetResult();
            await queue.Completion.WaitAsync(TimeSpan.FromSeconds(6)); await ui.Layout();
            Check(Find("ConnectionsSearch") == connections && connections.SelectedText == "rev" && !Has("回到运行任务") &&
                Has("验证调用") && last.Done, "after the last job connection checks unlock without reconstructing their search surface");
            Check(store.Load().Count(x => x.Done) == 7 && started == 7, "all seven approved calls reached the fixture exactly once");
        }
        finally
        {
            foreach (var gate in gates) gate.TrySetResult();
            await queue.Completion.WaitAsync(TimeSpan.FromSeconds(6));
        }
    }
}
