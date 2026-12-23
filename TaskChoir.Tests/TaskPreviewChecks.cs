using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using static TaskChoir.Words;

namespace TaskChoir.Tests;

internal static partial class Checks
{
    private static async Task TestTaskPreview()
    {
        Zh = true;
        var store = new Store(Path.Combine(sandbox, "text-preview"));
        var members = CoordinatorTeam();
        var seats = members.Take(2).Select(a => new Seat(a.Id, "check " + a.Name)).ToList();
        var parallel = Conductor.Create("Test draft", store.Workspace, Flow.Parallel, 6, seats, "shipping", members, true);
        var summary = TaskPreview.For(parallel, members);
        Check(summary.Recipients.Length == 3 && summary.Recipients[2].Id == "shipping" && summary.FirstSteps == 2 &&
            summary.Parallelism == 2 && summary.HandsOff && summary.Calls == 3,
            "local overview counts an external synthesizer and the effective parallel limit");
        var chain = Conductor.Create("Relay", store.Workspace, Flow.Relay, 6, seats, "lead", members, true);
        var paths = PromptStep.Describe(chain, chain.Parts);
        Check(TaskPreview.For(chain, members) is { Calls: 3, FirstSteps: 1, Parallelism: 1, Recipients.Length: 2 } &&
            paths[0].Ready && !paths[1].Ready && paths[1].Inputs.SequenceEqual([1]) && paths[2].Inputs.SequenceEqual([1,2]),
            "relay and final synthesis dependencies follow the execution engine exactly");
        bool refused = false;
        try { paths[1].Text(chain, null); } catch (InvalidOperationException) { refused = true; }
        Check(refused, "pending inputs never produce a fictional empty prompt");
        var one = chain.Parts[0]; one.Status = Step.Done; one.Answer = "only this; not this";
        var scope = new[] { AnswerSlice.From(one, 0, 9) };
        var selected = PromptStep.Describe(chain, [chain.Parts[1]]).Single();
        string excerpt = selected.Text(chain, scope);
        Check(selected.Number == 2 && selected.Ready && excerpt.Contains("only this") && !excerpt.Contains("not this") &&
            excerpt == Conductor.BuildPrompt(chain, chain.Parts[1], scope), "handoff preview uses the same exact selected text as delivery");
        one.Answer = "replaced upstream";
        bool stale = false;
        try { selected.Text(chain, scope); } catch (InvalidOperationException) { stale = true; }
        Check(stale, "a stale handoff slice cannot be silently rendered as current");
        var work = ExampleFolder("work");
        var otherRoot = char.ToUpperInvariant(work[0]) == 'Z' ? 'Y' : 'Z';
        Check(TaskPreview.IncludesHistory(work, Path.Combine(work.ToLowerInvariant(), "history")) &&
            TaskPreview.IncludesHistory(work + Path.DirectorySeparatorChar, work) &&
            !TaskPreview.IncludesHistory(work, Path.Combine(work + "er", "history")) &&
            !TaskPreview.IncludesHistory(work, Path.Combine(otherRoot + work[1..], "history")),
            "a history-inside-workspace warning compares full path components, including different drives");

        var runner = CoordinatorRunner();
        string[] models = ["planner", "check-prices", "audit-fees"];
        string[] levels = ["medium", "low", "high"];
        var prefs = new Settings
        {
            Chinese = true, DefaultHistoryMode = HistoryMode.Encrypted, WorkingFolder = ExampleFolder("Demo"),
            Agents = members.Select((a, i) => a with
            {
                Model = models[i], Effort = levels[i], Location = "http://127.0.0.1:11434/v1/chat/completions"
            }).ToList()
        };
        var queue = new SessionQueue(store, runner);
        var shell = new Workbench(store, prefs, queue);
        var ui = new DesktopView(() => shell);
        TextBox Brief() => Walk<TextBox>(shell).Single(b => AutomationProperties.GetName(b) is "共同任务" or "Shared brief");
        T Control<T>(string name) where T : FrameworkElement => Walk<T>(shell).Single(b => b.Name == name && b.IsEnabled);
        bool Visible(string name) => ui.Buttons().Any(b => AutomationProperties.GetName(b) == name);
        async Task<string> Read()
        {
            Control<Expander>("PromptPreview").IsExpanded = true;
            await ui.Layout();
            return Control<TextBox>("PromptText").Text;
        }
        async Task Dismiss()
        {
            if (!shell.HandleShortcut(Key.Escape, ModifierKeys.None)) throw new InvalidOperationException();
            await ui.Layout();
        }

        await ui.Layout(); await ui.Press("检查任务");
        Check(ui.Text("还没有共同任务") && !Visible("核对主控") && runner.Calls.IsEmpty, "an empty draft gives a direct correction and cannot proceed");
        await ui.Press("填写任务");
        const string goal = "核对三件商品的报价，确认满百免邮后应付金额，逐项列出计算依据。";
        Brief().Text = goal;
        await ui.Press("检查任务"); await ui.Shot("preflight-zh", 1200, 860);
        Check(ui.Text("最多 6 次") && ui.Text("本机检查 · 未发送") && ui.Text("主控分工并自动调用成员、复核和汇总") && ui.Text("上限含 1 次返工") &&
            ui.Text("planner") && ui.Text("推理 低 (low)") && ui.Text("推理 高 (high)") &&
            ui.Text("模型接口 · 不使用本地目录") && Visible("调整模型与推理") && runner.Calls.IsEmpty,
            "coordinator overview presents call bounds, candidate effort and no local-folder requirement before contact");
        string plan = await Read();
        Check(plan.Contains(goal) && plan.Contains("Birch Lab") && !plan.Contains("商品定价") && !plan.Contains("11434") &&
            !plan.Contains("planner") && !plan.Contains("E:") && !plan.Contains("audit-fees") && !plan.Contains("物流审核"),
            "planning preview includes candidate names but no role preferences, paths or configured endpoints by default");
        Check(!Directory.EnumerateFileSystemEntries(store.History).Any() && runner.Calls.IsEmpty && !queue.Busy,
            "expanding a local prompt neither saves a record nor queues a request");
        await ui.Press("调整模型与推理");
        var input = Walk<TextBox>(shell).Single(t => AutomationProperties.GetName(t) == "模型 ID · Orchid Studio");
        input.Text = "planner-2";
        await ui.Press("应用到本次");
        await ui.Press("检查任务");
        Check(ui.Text("planner-2") && !ui.Text("planner   ·") && prefs.Agents[0].Model == "planner" && runner.Calls.IsEmpty,
            "the review view can edit this task's models without changing defaults");
        await ui.Press("核对主控");
        Check(Visible("授权本次自动执行") && runner.Calls.IsEmpty, "local review cannot grant consent");
        await ui.Press("调整范围");
        var dispatch = Control<CheckBox>("CoordinatorAutomatic");
        Check(dispatch.IsChecked == true && runner.Calls.IsEmpty,
            "the optional scope editor starts with the proposed automatic workflow");
        dispatch.IsChecked = false;
        dispatch.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
        await ui.Layout();
        await ui.Press("核对主控与范围");
        string frozen = await Read();
        Check(frozen == plan && ui.Text("请求模型 planner-2") && runner.Calls.IsEmpty,
            "the final planner review uses the checked task, assigned model and exact preview");
        await ui.Press("仅发送规划"); await queue.Completion.WaitAsync(TimeSpan.FromSeconds(6)); await ui.Layout();
        Check(runner.Calls.Count == 1 && runner.Calls.Single().Prompt == plan && runner.Calls.Single().Agent.Model == "planner-2" &&
              runner.Calls.Single().Agent.Effort == "medium", "only final confirmation releases the identical prompt with the chosen model and effort");

        var manualStore = new Store(Path.Combine(sandbox,"manual-review"));
        var manual = new Fixture();
        var realQueue = new SessionQueue(manualStore, manual);
        prefs = new Settings { Chinese = true, Agents = CoordinatorTeam(), PauseByDefault = true, DefaultHistoryMode = HistoryMode.Temporary };
        shell = new Workbench(manualStore, prefs, realQueue);
        await ui.Layout(); await ui.Press("手动分工"); await ui.Press("交叉复核");
        Brief().Text = "核对金额、日期和正文";
        await ui.Press("检查任务");
        string firstPrompt = await Read();
        var step = Control<ComboBox>("PromptStep");
        Check(step.Items.Count == 6 && ui.Text("计划 6 次") && ui.Text("每次转交前暂停") &&
            firstPrompt.Contains("计划、复核与汇总"), "peer review exposes six planned steps and only the chosen member's own role");
        step.SelectedIndex = 3; await ui.Layout();
        Check(ui.Text("等待步骤 1, 2, 3") && !Walk<TextBox>(shell).Any(t => t.Name == "PromptText"),
            "choosing a pending review removes the previous prompt and identifies its three prerequisites");
        await ui.Press("进入发送确认");
        Check(manual.Calls.IsEmpty && ui.Text("确认本次协作") && Visible("确认发送"), "manual preflight never skips recipient review");
        await ui.Press("确认发送"); await realQueue.Completion.WaitAsync(TimeSpan.FromSeconds(6)); await ui.Layout();
        Check(manual.Calls.Count == 3 && manual.Calls.Single(r => r.Agent.Id == "lead").Prompt == firstPrompt,
            "initial peer-review prompt matches the request received by the intended member");
        await ui.Press("仅转交此项");
        string shared = await Read();
        Check(shared.Contains("reply-lead") && shared.Contains("reply-prices") && shared.Contains("reply-shipping") && manual.Calls.Count == 3,
            "reviewing a handoff reveals all chosen upstream answers before sending");
        await ui.Press("确认转交"); await realQueue.Completion.WaitAsync(TimeSpan.FromSeconds(6)); await ui.Layout();
        Check(manual.Calls.Count == 4 && manual.Calls.Last().Prompt == shared &&
            !Directory.EnumerateFileSystemEntries(manualStore.History).Any(), "the actual handoff matches the preview and temporary mode leaves no trace");

        await ui.Press("新建任务");
        Brief().Text = "API_KEY=" + Guid.NewGuid().ToString("N");
        await ui.Press("检查任务");
        Check(ui.Text("疑似含有凭据") && manual.Calls.Count == 4, "likely credentials trigger a local warning before recipient review");
        await ui.Press("核对主控"); await ui.Press("调整范围"); await ui.Press("核对主控与范围");
        Check(!Visible("授权本次自动执行") && !Visible("仅发送规划") && Control<CheckBox>("SensitiveAcknowledged").IsChecked == false && manual.Calls.Count == 4,
            "a local warning grants no consent for sharing sensitive text");
        await Dismiss(); await Dismiss();
        Brief().Text = string.Concat(Enumerable.Repeat("检查段落😀", 6000));
        await ui.Press("检查任务"); await Read();
        var pages = Control<ComboBox>("PromptSegment");
        var streamed = new List<string>();
        for (int i = 0; i < pages.Items.Count; i++)
        {
            pages.SelectedIndex = i;
            await ui.Layout(); streamed.Add(Control<TextBox>("PromptText").Text);
        }
        var expected = Director.Create(Brief().Text, manualStore.Workspace, 3, prefs.Agents.Select(m => new Seat(m.Id)).ToList(),
            "lead", prefs.Agents, HistoryMode.Temporary, 1, false);
        Check(streamed.Count > 2 && streamed.All(t => t.Length <= TextLimits.Page && !char.IsHighSurrogate(t[^1])) &&
            string.Concat(streamed) == Conductor.BuildPrompt(expected, expected.Parts.Single()),
            "long multilingual prompts page without cutting emoji or changing the original text");
        await Dismiss(); Brief().Clear();

        var localClient = new Agent { Id = "local", Kind = Adapter.Codex, Name = "Example client",
            Location = Path.Combine(AppContext.BaseDirectory, "TaskChoir.Tests.exe") };
        var offline = new Fixture();
        var unavailable = new Settings { Chinese = true, Agents = [localClient], WorkingFolder = Path.Combine(sandbox, "absent") };
        shell = new Workbench(manualStore, unavailable, offline);
        await ui.Layout(); Brief().Text = "检查目录"; await ui.Press("检查任务");
        Check(ui.Text("本次工作目录不可用") && !Visible("进入发送确认") && offline.Calls.IsEmpty, "missing client folders have a dedicated blocking fix");
        await ui.Press("选择工作目录"); await ui.Press("使用默认工作目录");
        Walk<TextBox>(shell).Single(t => AutomationProperties.GetAutomationId(t) == "WorkingFolderPath").Text = manualStore.Root;
        await ui.Press("应用目录"); await ui.Press("检查任务");
        Check(ui.Text("记录目录位于工作目录内") && ui.Text("本次工作目录") && Visible("进入发送确认") &&
            !File.Exists(Path.Combine(manualStore.Root, "settings.json")) && offline.Calls.IsEmpty,
            "the folder fix is draft-only and a nested history directory shows a privacy warning");
        var missing = new Store(Path.Combine(sandbox, "preview-muted-history"));
        var location = Directory.CreateDirectory(Path.Combine(sandbox, "preview-detach")).FullName;
        var english = new Settings { Chinese = false, Agents = CoordinatorTeam() };
        missing.SwitchFolder(english, location, [], false);
        Directory.Delete(location);
        shell = new Workbench(missing, english, offline);
        await ui.Layout(); Walk<TextBox>(shell).First(b => b.AcceptsReturn && !b.IsReadOnly).Text = "Review the report.";
        await ui.Press("Check task"); await ui.Shot("preflight-fix-en", 880, 570);
        Check(ui.Text("History folder unavailable") && !Visible("Review coordinator") && offline.Calls.IsEmpty,
            "a disconnected history drive prevents local review from suggesting a send");
        await Dismiss();
        Control<ComboBox>("SessionStorage").SelectedIndex = (int)HistoryMode.Temporary;
        await ui.Press("Check task"); await ui.Shot("preflight-small-en", 880, 570);
        Check(Visible("Review coordinator") && ui.Text("Temporary") && offline.Calls.IsEmpty && !Directory.Exists(location),
            "an explicit temporary draft needs no history drive, client or model call for local review");
    }
}
