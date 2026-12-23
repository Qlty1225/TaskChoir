using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using static TaskChoir.Words;

namespace TaskChoir.Tests;

internal static partial class Checks
{
    private static async Task TestAmendment()
    {
        Zh = true;
        var members = CoordinatorTeam();
        members[0] = members[0] with { Model = "demo-planner", Effort = "high" };
        members[1] = members[1] with { Model = "demo-analyst", Effort = "medium" };
        members[2] = members[2] with { Model = "demo-review", Effort = "medium" };
        var store = new Store(Path.Combine(sandbox, "steering"));
        var config = new Settings { Chinese = true, Agents = members, DefaultHistoryMode = HistoryMode.Encrypted,
            WorkingFolder = ExampleFolder("Orders") };
        var issued = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var allow = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var runner = CoordinatorRunner(before: async (request, token) =>
        {
            if (issued.TrySetResult()) await allow.Task.WaitAsync(token);
        });
        var queue = new SessionQueue(store, runner);
        DeskWindow? window = null;
        var mic = new SpeechFixture();
        var shell = new Workbench(store, config, queue)
        {
            ScreenCapture = new ArtificialCapture(), DictationFactory = () => mic,
            BindDeskHotkey = (_, _) => null, PresentDesk = w => window = w
        };
        var ui = new DesktopView(() => shell);
        bool Has(string name) => ui.Buttons().Any(b => AutomationProperties.GetName(b) == name);
        Button Save() => Walk<Button>(shell).Single(b => b.Name == "SaveAmendment");
        TextBox Note() => Walk<TextBox>(shell).Single(b => b.Name == "AmendmentText");
        async Task Choose(int index)
        {
            var pick = Walk<CheckBox>(shell).Single(b => b.Name == "AmendStep" + index);
            pick.IsChecked = !pick.IsChecked;
            pick.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
            await ui.Layout();
        }
        await ui.Layout();
        const string goal = "3 件商品，每件 40 元。运费 6 元，满 100 元免邮。请列出计算过程，给出最终应付金额。";
        const string extra = "标明金额单位。";
        Walk<TextBox>(shell).Single(t => AutomationProperties.GetName(t) == "共同任务").Text = goal;
        await ui.Shot("workspace-goal-zh", 1260, 770);
        await ui.Press("交给主控"); await ui.Press("授权本次自动执行");
        try
        {
            await issued.Task.WaitAsync(TimeSpan.FromSeconds(4));
            var run = queue.Active!;
            Check(queue.Engine?.AutoDispatching == true && ui.Text("自动执行中。主控分工后直接调用成员") && runner.Calls.Count == 1,
                "the active plan makes the next automatic handoff visible before work starts");
            Check(Director.HeldAssignments(run).Length == 0 && Has("接管并补充"),
                "running steps are read only and display a separate takeover action");
            await ui.Press("桌面助手");
            var panel = window!.Guide;
            await DeskLayout(panel);
            var question = Walk<TextBox>(panel).Single(t => t.Name == "DeskQuestion");
            var amend = Walk<Button>(panel).Single(b => b.Name == "DeskTeamAmend");
            Check(Walk<TextBlock>(panel).Any(t => t.Name == "DeskTeamPhase" && t.Text.Contains("主控规划")) &&
                !Walk<TextBlock>(panel).Any(t => t.Text.Contains(goal)) && question.Text.Length == 0 && runner.Calls.Count == 1,
                "the assistant shows the live stage without copying a team prompt into chat");
            question.Text = "请核对免邮门槛。";
            await DeskLayout(panel, "team-live-zh");
            await DeskLayout(panel, "team-live-small-zh", 384, 530);
            amend.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await ui.Layout();
            Check(queue.Engine?.PauseRequested == true && runner.Calls.Count == 1 && !Save().IsEnabled &&
                Note().Text == question.Text && Has("开始听写"),
                "takeover from a side question waits for the current call and carries only typed text");
            Note().CaretIndex = Note().Text.Length;
            await ui.Press("开始听写");
            mic.Send(extra);
            await ui.Layout();
            Check(!Save().IsEnabled && Note().Text.Contains(extra), "an active microphone cannot authorize an edit");
            allow.TrySetResult();
            await queue.Completion.WaitAsync(TimeSpan.FromSeconds(6));
            await ui.Layout();
            Check(run.Parts.Count == 3 && run.Parts.Skip(1).All(p => p.Status == Step.Waiting) &&
                !Save().IsEnabled && runner.Calls.Count == 1 && Note().Text.Contains(extra),
                "a planning result populates choices without replacing the dictated amendment or issuing a worker call");
            await ui.Press("停止听写");
            Check(!Save().IsEnabled, "a multi-member plan requires explicit recipients");
            await Choose(2);
            Check(Save().IsEnabled && Note().Text.Contains(extra), "an unsent dependent step can receive a note");
            string message = Note().Text;
            Note().Text = "password=example-test-only";
            Check(!Save().IsEnabled, "credential-like text disables saving and stays out of disk history");
            Note().Text = new string('x', 1999);
            Check(!Save().IsEnabled, "combined assignment and requirement length is checked without truncation");
            Note().Text = message;
            await ui.Shot("team-amend-zh", 1090, 800);
            await ui.Shot("team-amend-small-zh", 880, 570);
            var receipt = JsonSerializer.Serialize(run.Parts[0], Store.Compact);
            var first = run.Parts[1]; var second = run.Parts[2];
            await ui.Press("保存补充");
            var saved = store.Load().Single();
            Check(runner.Calls.Count == 1 && saved.Text == goal && Director.Valid(saved) &&
                saved.Parts[2].Role.EndsWith(extra) && saved.Parts[2].Dispatch is { Edited: true, Inputs: [1] } &&
                run.Parts[1] == first && run.Parts[2].Id != second.Id && saved.Parts[2].Status == Step.Waiting &&
                JsonSerializer.Serialize(saved.Parts[0], Store.Compact) == receipt,
                "the history change affects only the chosen held work and preserves its inputs and planning receipt");
            Reject(() => Director.Amend(store, run, [second], extra), "an earlier choice cannot overwrite the newly saved change");
            Reject(() => Director.Amend(store, run, [run.Parts[0]], extra), "a finished planning step cannot be amended");
            Reject(() => Director.Amend(store, run, [first, first], extra), "duplicate step selection is refused");
            Reject(() => Director.Amend(store, run, [first, run.Parts[2]], new string('x', 1968)),
                "a multi-step length failure cannot partially commit");
            Check(run.Parts[1] == first, "no earlier step is replaced when another choice fails");
            await ui.Press("检查并转交"); await ui.Press("确认转交");
            await queue.Completion.WaitAsync(TimeSpan.FromSeconds(6)); await ui.Layout();
            Check(runner.Calls.Count == 2 && !runner.Calls.Last().Prompt.Contains(extra) && Has("补充要求"),
                "an unrelated upstream worker never receives a later worker's note");
            await ui.Press("检查并转交"); await ui.Press("确认转交");
            await queue.Completion.WaitAsync(TimeSpan.FromSeconds(6)); await ui.Layout();
            Check(runner.Calls.Count == 3 && runner.Calls.Last().Prompt.Contains(extra) &&
                run.Parts[^1] is { Status: Step.Waiting, Phase: Phase.Review },
                "only an explicit handoff puts the user's added note in the chosen request and review stays held");
            await ui.Press("补充要求");
            Note().Text = "先核对配送费用";
            await ui.Press("取消");
            Check(!run.Parts[^1].Role.Contains("先核对配送费用") && Has("补充要求"), "cancel discards the edit and retains the hold");
            await ui.Press("补充要求");
            Note().Text = "请列出验收依据";
            await ui.Press("保存补充");
            Check(Director.Prompt(run, run.Parts[^1], null).Contains("请列出验收依据") && runner.Calls.Count == 3,
                "a note to the reviewer is included in the preview and produces no new call");
            var stale = store.Load().Single();
            Director.Amend(store, run, [run.Parts[^1]], "只列可核对内容");
            store.Write(run);
            Reject(() => Director.Amend(store, stale, [stale.Parts[^1]], extra),
                "a stale window cannot overwrite a competing note");
            Check(store.Load().Single().Parts[^1].Role.Contains("只列可核对内容"),
                "the competing amendment remains on disk after stale rejection");
            for (int i = 0; i < 3; ++i)
            {
                await ui.Press("检查并转交"); await ui.Press("确认转交");
                await queue.Completion.WaitAsync(TimeSpan.FromSeconds(6)); await ui.Layout();
            }
            var result = store.Load().Single();
            Check(result.Done && result.Parts[^1].Answer == "最终应付金额 120 元" &&
                runner.Calls.Count == 6 && runner.Calls.ElementAt(3).Prompt.Contains("只列可核对内容"),
                "review, limited rework and synthesis complete after the amendment with six approved calls");
            await ui.Shot("team-result-zh", 1220, 820);
        }
        finally { allow.TrySetResult(); shell.CloseDesk(); }
    }
}
