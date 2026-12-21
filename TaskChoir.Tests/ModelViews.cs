using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using static TaskChoir.Words;

namespace TaskChoir.Tests;

internal static partial class Checks
{
    private static async Task TestEffortRouting()
    {
        var store = new Store(Path.Combine(sandbox, "task-models"));
        var defaults = CoordinatorTeam();
        Agent[] changes = [
            defaults[0] with { Model = "planner", Effort = "medium", ForTask = true },
            defaults[1] with { Effort = "low", ForTask = true },
            defaults[2] with { Model = "worker", Effort = "high", ForTask = true }
        ];
        var policy = new WaitPolicy(WaitMode.Fixed, TimeSpan.FromSeconds(20));
        var seats = changes.Select(a => new Seat(a.Id)).ToList();
        var run = Director.Create("订单总额", store.Workspace, 2, seats, "lead", changes, HistoryMode.Encrypted, 1, true);
        var fixture = CoordinatorRunner();
        var queue = new SessionQueue(store, fixture);
        Check(run.Choices?.Length == 3 && Participant.Fingerprint(changes[1]) != Participant.Fingerprint(defaults[1]),
            "effort participates in the verified route even when model IDs match");
        Reject(() => queue.Submit(run, defaults.Select(a => a.Id == "prices" ? a with { Location = "https://example.invalid/changed" } : a).ToList(), policy),
            "a model override never bypasses a changed endpoint");
        queue.Submit(run, defaults, policy);
        await queue.Completion.WaitAsync(TimeSpan.FromSeconds(10));
        var loaded = Store.ReadSession(store.History, run.Id);
        Check(loaded.Done && fixture.Calls.Count == 6 && fixture.Calls.All(call => changes.Contains(call.Agent)) &&
            loaded.Parts.All(p => p.Latest?.RequestedEffort == changes.Single(a => a.Id == p.AgentId).Effort),
            "planner, dependency, review, revision and synthesis use each member's chosen effort");
        var part = loaded.Parts[0];
        var latest = part.Latest!;
        Check(MemberIdentity.From(part, latest) != MemberIdentity.From(part, latest with { RequestedEffort = "high" }) &&
            new AttemptFilter(Text: "medium").Matches(AttemptEntry.From(loaded).First(row => row.Facts.Id == latest.Id)),
            "profiles split effort levels and activity can find requested levels");

        var delayed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var runner = new Fixture(async (req, ct) =>
        {
            if (req.Original == "block") await delayed.Task.WaitAsync(ct);
            return new Output("ok");
        });
        var held = new SessionQueue(store, runner);
        Session Job(string label, Agent a) => Conductor.Create(label, store.Workspace, Flow.Parallel, 1,
            [new Seat(a.Id)], "", [a], true, HistoryMode.Temporary);
        held.Submit(Job("block", defaults[0]), defaults, policy);
        var waiting = Job("queued", changes[0]);
        held.Submit(waiting, defaults, policy);
        var later = Job("new draft", defaults[0]);
        held.Submit(later, defaults, policy);
        defaults[0].Effort = "high";
        delayed.SetResult();
        await held.Completion.WaitAsync(TimeSpan.FromSeconds(10));
        Check(runner.Calls.Select(t => t.Agent.Effort).SequenceEqual(["", "medium", ""]) && later.Choices == null &&
            waiting.Parts.Single().Latest?.RequestedModel == "planner", "queued selections remain isolated from edits and later drafts");

        var direct = Job("retry", changes[0]);
        int tries = 0;
        var retryRunner = new Fixture((req, _) => ++tries == 1
            ? throw new InvalidOperationException("deliberate stop") : Task.FromResult(new Output("retry ok")));
        var retry = new SessionQueue(store, retryRunner);
        retry.Submit(direct, defaults, policy);
        await retry.Completion;
        retry.Submit(direct, defaults, policy, direct.Parts.Single());
        await retry.Completion;
        Check(direct.Done && retryRunner.Calls.Count == 2 && retryRunner.Calls.All(c => c.Agent.Effort == "medium"),
            "explicit retry keeps the task model even after changing the saved default");

        var sample = ProjectExample("project-models");
        var project = ProjectRun.Create("核对订单", sample.Root, sample.Files, sample.Rules, changes[..2],
            2, 30, false, HistoryMode.Encrypted);
        ProjectRun.Authorize(project, project.Parts, true);
        var wire = ProjectRunner(_ => ProjectPatches());
        var projectQueue = new SessionQueue(store, wire);
        projectQueue.Submit(project, defaults, project.Project!.Budget);
        await projectQueue.Completion.WaitAsync(TimeSpan.FromSeconds(12));
        Check(Store.ReadSession(store.History, project.Id).Done && wire.Calls.Count == 2 && wire.Calls.All(t => changes.Contains(t.Agent)) &&
            wire.Calls.All(t => t.Folder != sample.Root), "project sandbox submissions also keep per-agent model and effort");
        var persisted = Conductor.Create("offline selection", store.Workspace, Flow.Parallel, 1,
            [new Seat(changes[0].Id)], changes[2].Id, changes, true);
        Check(persisted.Choices?.Length == 2 && persisted.Choices.All(c => c.Id != "prices"),
            "the synthesis member is included and unused connection choices stay out of history");
        store.Write(persisted);
        var path = Path.Combine(store.History, persisted.Id + ".json");
        var bytes = File.ReadAllText(path);
        foreach (string malformed in new[]
        {
            bytes.Replace("\"Effort\":\"medium\"", "\"Effort\":\"unknown\""),
            bytes.Replace("\"Id\":\"shipping\"", "\"Id\":\"lead\""),
            bytes.Replace("\"Id\":\"shipping\"", "\"Id\":\"missing\"")
        })
        {
            File.WriteAllText(path, malformed);
            Reject(() => Store.ReadSession(store.History, persisted.Id), "invalid or unrelated task model entry cannot be replayed");
        }
        File.WriteAllText(path, bytes);
    }

    private static async Task TestModelViews()
    {
        var store = new Store(Path.Combine(sandbox, "model-views"));
        var prefs = new Settings { Chinese = true, DefaultHistoryMode = HistoryMode.Encrypted, Agents = CoordinatorTeam(),
            WorkingFolder = ExampleFolder("Orders") };
        var original = prefs.Agents[0];
        original.ModelList = "planner-v2\nplanner-v3";
        original.Model = "planner-v1";
        prefs.Agents[1].Model = "calc-small";
        prefs.Agents[2].Model = "reviewer";
        store.Write(prefs);
        var fake = CoordinatorRunner();
        var queue = new SessionQueue(store, fake);
        var shell = new Workbench(store, prefs, queue);
        var ui = new DesktopView(() => shell);
        TextBox Model() => Walk<TextBox>(shell).Single(t => t.Name == "ModelId");
        ComboBox Level() => Walk<ComboBox>(shell).Single(b => b.Name == "ReasoningEffort");
        TextBox Brief() => Walk<TextBox>(shell).Single(t => AutomationProperties.GetName(t) == "共同任务");
        await ui.Layout();
        Brief().Text = "核对商品小计与运费，按满百免邮规则计算应付金额。";
        await ui.Press("模型与推理 · Orchid Studio");
        Check(Level().SelectedIndex == 0 && Model().Text == "planner-v1" && Level().Items.Count == 5,
            "task model editor shows the saved ID and an explicit default effort");
        var choose = ui.Buttons().Single(b => b.Name == "SelectModel");
        var item = choose.ContextMenu!.Items.OfType<MenuItem>().Single(i => ((TextBlock)i.Header).Text == "planner-v3");
        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Level().SelectedIndex = 2;
        await ui.Shot("model-picker-zh", 1320, 884);
        await ui.Shot("model-picker-small-zh", 880, 570);
        Check(Model().Text == "planner-v3" && Level().Text.Contains("medium"), "local model menu and effort picker independently select a value");
        await ui.Press("仅用于本次");
        Check(original.Model == "planner-v1" && original.Effort == "" && ui.Text("planner-v3") && ui.Text("本次 · 中") &&
            !queue.Busy && fake.Calls.IsEmpty, "updating a draft does not send anything or change persistent defaults");
        await ui.Press("模型与推理 · Birch Lab");
        Model().Text = "small-2"; Level().SelectedIndex = 1;
        await ui.Press("设为成员默认");
        Check(store.ReadSettings().Agents[1] is { Model: "small-2", Effort: "low", ForTask: false },
            "an explicit save sets only this member's persistent default");
        await ui.Press("模型与推理 · Iris Works");
        Level().SelectedIndex = 3;
        await ui.Press("仅用于本次");
        await ui.Press("模型与推理 · Iris Works");
        await ui.Press("恢复默认");
        await ui.Press("模型与推理 · Iris Works");
        Check(Level().SelectedIndex == 0, "reset removes just one override");
        Level().SelectedIndex = 3;
        await ui.Press("仅用于本次");
        await ui.Shot("model-team-zh", 1320, 884);
        await ui.Press("验证成员"); await ui.Press("验证已勾选的 3 位成员");
        Check(ui.Text("推理 中 (medium)") && ui.Text("推理 低 (low)") && ui.Text("推理 高 (high)") && fake.Calls.IsEmpty,
            "preflight shows each selected model and level without a network call");
        await ui.Press("取消");
        await ui.Press("开始协作");
        var automatic = Walk<CheckBox>(shell).Single(b => b.Name == "CoordinatorAutomatic");
        automatic.IsChecked = true;
        automatic.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
        await ui.Press("核对主控与范围");
        Check(ui.Text("请求模型 planner-v3") && ui.Text("推理 中 (medium)") && ui.Text("请求模型 small-2") &&
            ui.Text("推理 低 (low)") && ui.Text("推理 高 (high)") && fake.Calls.IsEmpty, "automatic dispatch shows all three choices before consent");
        await ui.Shot("model-confirm-zh", 1200, 840);
        await ui.Press("授权本次自动执行");
        await queue.Completion.WaitAsync(TimeSpan.FromSeconds(12));
        var seen = store.Load().Single();
        Check(seen.Done && seen.Choices?.Length == 2 && fake.Calls.Count == 6 &&
            seen.Parts.All(p => p.Latest?.RequestedEffort == (p.AgentId == "lead" ? "medium" : p.AgentId == "prices" ? "low" : "high")),
            "WPF confirmation through coordinator execution uses the exact reviewed model settings");
        await ui.Press("协作台");
        await ui.Press("模型与推理 · Orchid Studio");
        Check(Model().Text == "planner-v1" && Level().SelectedIndex == 0,
            "one-task model and level stop applying immediately after confirmed submission");
        await ui.Press("取消");
        shell = new Workbench(store, store.ReadSettings(), new Fixture());
        await ui.Layout();
        await ui.Press("模型与推理 · Orchid Studio");
        Check(Model().Text == "planner-v1" && Level().SelectedIndex == 0, "restart clears draft-only choices");
        await ui.Press("取消");
        await ui.Press("成员与连接"); await ui.Press("编辑");
        Model().Text = "planner-new"; Level().SelectedIndex = 3;
        Walk<Expander>(shell).Single(e => e.IsEnabled && e.Header is TextBlock text && text.Text.StartsWith("常用型号")).IsExpanded = true;
        await ui.Layout();
        Walk<TextBox>(shell).Single(b => b.Name == "SavedModels").Text = "first\nsecond\nfirst";
        await ui.Press("保存连接");
        var saved = store.ReadSettings();
        Check(saved.Agents[0] is { Model: "planner-new", Effort: "high", ModelList: "first\nsecond" } &&
            saved.Agents[1].Effort == "low", "editor saves the default level and deduplicates model IDs without touching a teammate");

        saved.Chinese = false;
        saved.Agents[0] = new Agent { Id = "coder", Kind = Adapter.Codex, Name = "Code fixture", Location = Path.Combine(AppContext.BaseDirectory, "TaskChoir.Tests.exe") };
        shell = new Workbench(store, saved, new Fixture());
        await ui.Layout();
        await ui.Press("Model and effort · Code fixture");
        Check(Model().Text == "" && Level().SelectedIndex == 0 && ui.Text("Choose ID"), "English CLI editor allows both defaults independently");
        Level().SelectedIndex = 2;
        await ui.Shot("model-picker-en", 940, 640);
        await ui.Press("Use for task");
        Zh = true;
    }
}
