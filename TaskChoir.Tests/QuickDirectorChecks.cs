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
    private static async Task TestQuickDirector()
    {
        Zh = true;
        var members = CoordinatorTeam();
        members[1].Model = "examples/price-v2";
        members[1].Effort = "low";
        members[2].Model = "delivery-alpha";
        members[2].Effort = "high";
        var seats = members.Select(m => new Seat(m.Id)).ToArray();
        var local = new Store(Path.Combine(sandbox, "direct-confirm"));
        var settings = new Settings { Agents = members, Chinese = true, DefaultHistoryMode = HistoryMode.Encrypted };
        var roster = members.ToArray();
        roster[1] = roster[1] with { Model = "price-local", Effort = "medium", ForTask = true };
        Session Make(bool share) => Director.Create("核算", local.Workspace, 3, seats, "lead", roster,
            HistoryMode.Encrypted, 1, false, share);
        var privatePlan = Make(false);
        var basic = Director.Prompt(privatePlan, privatePlan.Parts[0], null);
        Check(Director.Valid(privatePlan) && !JsonSerializer.Serialize(privatePlan.Coordinator, Store.Compact).Contains("Candidate") &&
            !basic.Contains("configuration") && !basic.Contains("price-local") && !basic.Contains("delivery-alpha"),
            "existing plans keep the old member binding and exclude configuration from the coordinator prompt");
        var shared = Make(true);
        var prompt = Director.Prompt(shared, shared.Parts[0], null);
        Check(Director.Valid(shared) && shared.Coordinator!.Team[0].Candidate == null && prompt.Contains("price-local") &&
            prompt.Contains("medium") && !prompt.Contains("examples/price-v2") && !prompt.Contains("127.0.0.1") &&
            !prompt.Contains("物流审核") && !prompt.Contains(local.Workspace),
            "opt-in shares the effective model and channel without an endpoint, paths, fixed roles or lead details");
        var changed = shared.Coordinator!.Team[1];
        shared.Coordinator.Team[1] = changed with { Candidate = null };
        Check(!Director.Valid(shared), "removing model hints from a bound plan invalidates that plan");
        Reject(() => CandidateInfo.From(members[1] with { Model = ExampleFolder("profile") }),
            "local path identifiers are ineligible for candidate model sharing");

        var runner = CoordinatorRunner();
        var shell = new Workbench(local, settings, runner);
        var ui = new DesktopView(() => shell);
        bool Has(string s) => ui.Buttons().Any(b => AutomationProperties.GetName(b) == s);
        TextBox Brief() => Walk<TextBox>(shell).Single(t => AutomationProperties.GetName(t) is "共同任务" or "Shared brief");
        CheckBox Hint() => Walk<CheckBox>(shell).Single(b => b.Name == "ShareCandidateModels");
        async Task Toggle()
        {
            var box = Hint();
            box.IsChecked = !box.IsChecked;
            box.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
            await ui.Layout();
        }
        bool DelegateKey() => shell.HandleShortcut(Key.Enter, ModifierKeys.Control | ModifierKeys.Shift);
        await ui.Layout();
        await ui.Press("交给主控");
        Check(!Has("授权本次自动执行") && runner.Calls.IsEmpty, "an empty goal cannot proceed to delegation");
        Brief().Text = "核对订单是否满百免邮，给出最后实付金额和依据。";
        await ui.Shot("delegate-zh");
        Check(DelegateKey(), "Ctrl+Shift+Enter opens a direct review for a multi-agent coordinator draft");
        await ui.Layout();
        Check(!DelegateKey() && !Has("核对主控与范围") && Has("授权本次自动执行") && ui.Text("最多 6 次调用") &&
            Hint().IsChecked == false && runner.Calls.IsEmpty && !local.Load().Any(),
            "single review displays the hard limit, starts with private model hints and rejects repeated shortcuts");
        await Toggle();
        await ui.Shot("delegate-scope-zh", 1060, 850);
        await ui.Shot("delegate-small-zh", 880, 570);
        Check(Hint().IsChecked == true && ui.Text("Iris Works   ·   API   ·   delivery-alpha") && runner.Calls.IsEmpty,
            "candidate configuration is visible before any call");
        await ui.Press("调整范围");
        Check(Walk<CheckBox>(shell).Single(b => b.Name == "CoordinatorAutomatic").IsChecked == true &&
            Walk<ComboBox>(shell).Single(b => b.Name == "CoordinatorBudget").SelectedIndex == 1,
            "adjusting scope preserves the displayed team options");
        await ui.Press("取消");
        await ui.Press("交给主控");
        Check(!Hint().IsChecked.GetValueOrDefault() && runner.Calls.IsEmpty, "a fresh review does not inherit permission to share models");
        await Toggle();
        await ui.Press("授权本次自动执行");
        await ui.Until(() => ui.Text("已收到汇总") || runner.Calls.Count == 6 && local.Load().Any(s => s.Done));
        var finished = local.Load().Single();
        Check(finished.Done && Director.Valid(finished) && runner.Calls.Count == 6 && finished.Coordinator!.Team[2].Candidate?.Effort == "high" &&
            runner.Calls.First().Prompt.Contains("delivery-alpha") && runner.Calls.Skip(1).All(c => !c.Prompt.Contains("delivery-alpha")) &&
            finished.Parts[2].Role == "依据小计核算配送金额" && finished.Parts[2].Dispatch!.Inputs.SequenceEqual([1]),
            "the consented lead plan creates a real dependency, revision and synthesis while model hints remain planning-only");

        settings.PauseByDefault = true;
        settings.Chinese = false;
        runner = CoordinatorRunner();
        shell = new Workbench(local, settings, runner);
        await ui.Layout();
        Brief().Text = "Check the order and shipping total.";
        await ui.Press("Plan first");
        await ui.Shot("delegate-en", 880, 570);
        Check(Has("Send plan request") && !Has("Authorize this run"), "default holds limit the shortcut to one planning call");
        await ui.Press("Send plan request");
        await ui.Until(() => Has("Assign manually"));
        Check(runner.Calls.Count == 1 && Has("Assign manually"), "planning-only approval never releases workers");
        settings.Chinese = Zh = true;
        settings.PauseByDefault = false;
        shell = new Workbench(local, settings, runner);
        await ui.Layout();
        await ui.Press("手动分工");
        Check(!DelegateKey() && !Has("交给主控"), "manual workflows cannot be switched into automatic planning by a shortcut");
        await ui.Press("主控协作");
        Brief().Text = "核对订单";
        await ui.Press("交给主控");
        members[2].Model = "changed";
        await ui.Press("授权本次自动执行");
        Check(runner.Calls.Count == 1 && Has("授权本次自动执行") && ui.Text("连接已更改"),
            "a candidate change blocks a stale authorization before dispatch");
        members[2].Model = "delivery-alpha";
        await ui.Press("取消");
        await TestDeskDelegation(settings);
        await TestAutomaticDispatch();
    }

    private static async Task TestDeskDelegation(Settings settings)
    {
        var store = new Store(Path.Combine(sandbox, "quick-from-desk"));
        var runner = CoordinatorRunner();
        DeskWindow? window = null;
        var shell = new Workbench(store, settings, runner)
        {
            ScreenCapture = new ArtificialCapture(), DictationFactory = () => new SpeechFixture(),
            BindDeskHotkey = (_, _) => null, PresentDesk = w => window = w
        };
        var ui = new DesktopView(() => shell);
        await ui.Layout();
        async Task Move(string text)
        {
            await ui.Press("桌面助手");
            var panel = window!.Guide;
            await DeskLayout(panel);
            Walk<TextBox>(panel).Single(t => t.Name == "DeskQuestion").Text = text;
            Check(panel.Shortcut(Key.Enter, ModifierKeys.Control | ModifierKeys.Shift), "desk delegation uses an explicit keyboard shortcut");
            await ui.Layout();
        }
        try
        {
            await Move("用两句话说明免邮条件");
            Check(ui.Text("确认主控协作") && ui.Text("用两句话说明免邮条件") && runner.Calls.IsEmpty,
                "moving a spoken goal from the assistant still requires full team confirmation");
            await ui.Press("取消");
            await Move("也说明例外情况");
            Check(!ui.Text("确认主控协作") && ui.Text("用两句话说明免邮条件\r\n\r\n也说明例外情况") &&
                runner.Calls.IsEmpty && !store.Load().Any(), "another desk goal appends to an occupied draft for editing without combining two grants");
        }
        finally { shell.CloseDesk(); }
    }
}
