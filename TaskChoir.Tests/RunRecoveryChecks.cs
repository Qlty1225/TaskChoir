using System.IO;
using System.Net.Http;
using System.Windows.Automation;
using System.Windows.Controls;
using static TaskChoir.Words;

namespace TaskChoir.Tests;

internal static partial class Checks
{
    private static async Task TestRunRecovery()
    {
        Zh = true;
        var store = new Store(Path.Combine(sandbox, "recovery-summary"));
        var policy = new WaitPolicy(WaitMode.Fixed, TimeSpan.FromSeconds(10));
        var executable = Path.Combine(store.Workspace, "dsh.exe");
        File.WriteAllBytes(executable, []);
        var agent = new Agent { Id = "dsh", Name = "DeepSeek Harness", Kind = Adapter.DeepSeekHarness, Location = executable };
        var author = A("writer") with { Name = "数据整理" };
        var alternate = A("backup") with { Name = "报表助手", Role = "default-role" };
        var reject = new Fixture((request, _) =>
        {
            if (request.Agent.Id == author.Id)
            {
                request.Trace!.Update(f => f with { Submitted = DateTimeOffset.UtcNow, HttpStatus = 200 });
                request.Trace.TextReceived();
                return Task.FromResult(new Output("prior-reply"));
            }
            request.Trace!.Update(f => f with
            {
                ProcessStarted = DateTimeOffset.UtcNow, SessionOpened = DateTimeOffset.UtcNow, Submitted = DateTimeOffset.UtcNow
            });
            return Task.FromException<Output>(new InvalidDataException(
                "ACP 在执行任务时拒绝请求。请核对所选模型对应的账户登录或 API 密钥。private-detail"));
        });
        var queue = new SessionQueue(store, reject);
        var folder = Directory.CreateDirectory(Path.Combine(store.Workspace, "sales")).FullName;
        var run = Conductor.Create("整理本月各门店销量", folder, Flow.Relay, 1,
            [new Seat(author.Id), new Seat(agent.Id, "original-role")], "", [author, agent], true, HistoryMode.Encrypted);
        queue.Submit(run, [author, agent], policy);
        await queue.Completion.WaitAsync(TimeSpan.FromSeconds(12));
        var record = Path.Combine(store.History, run.Id + ".json");
        var original = File.ReadAllBytes(record);
        var viewer = new Fixture();
        var prefs = new Settings { Chinese = true, Agents = [agent, author, alternate, A("unavailable") with { Model = "" },
            new Agent { Kind = Adapter.Actions }] };
        var shell = new Workbench(store, prefs, new SessionQueue(store, viewer));
        var ui = new DesktopView(() => shell);
        Border Card() => Walk<Border>(shell).Single(b => b.Name == "RecoverySummary");
        string Advice() => string.Join(" ", Walk<TextBlock>(Card()).Select(t => t.Text));
        bool Has(string label) => ui.Buttons().Any(b => AutomationProperties.GetName(b) == label);
        TextBox Draft() => Walk<TextBox>(shell).First(b => b.AcceptsReturn && !b.IsReadOnly);
        await ui.Layout();
        const string draft = "下一份任务草稿";
        Draft().Text = draft;
        await ui.Press(run.Title);
        Check(Advice().Contains("在 DeepSeek Harness 核对") && !Advice().Contains("private-detail") && !Advice().Contains(run.Text),
            "ACP recovery offers local sign-in guidance without copying the task or raw diagnostic");
        await ui.Shot("recovery-summary-zh", 1170, 830);
        await ui.Press("查看本次回执");
        Check(Has("关闭"), "the recovery summary opens the original receipt");
        await ui.Press("关闭");
        await ui.Press("核对重试请求");
        Check(Has("确认重试") && viewer.Calls.IsEmpty, "recovery opens send confirmation without repeating the request");
        await ui.Press("取消");
        await ui.Press("定位此步骤");
        await ui.Press("查看成员连接");
        Check(ui.Text(agent.Name) && ui.Text("成员与连接"), "the connection shortcut finds the affected member");
        await ui.Press("协作台");
        Check(Draft().Text == draft && viewer.Calls.IsEmpty && reject.Calls.Count == 2 && original.SequenceEqual(File.ReadAllBytes(record)),
            "review, navigation and cancellation keep the unsent draft and encrypted receipt intact");
        ComboBox Replacement() => Walk<ComboBox>(shell).Single(c => c.Name == "ReplacementAgent");
        await ui.Press(run.Title);
        await ui.Press("换成员重做");
        Check(Replacement().Items.Count == 2 && Replacement().Items.Cast<string>().All(t => !t.Contains(agent.Name)),
            "replacement lists only other connected agents, excluding offline tools and incomplete profiles");
        Replacement().SelectedIndex = 1;
        await ui.Layout();
        var preview = Walk<StackPanel>(shell).Single(p => p.Name == "ReplacementPreview");
        var displayed = string.Join(" ", Walk<TextBlock>(preview).Select(t => t.Text).Concat(Walk<TextBox>(preview).Select(t => t.Text)));
        Check(displayed.Contains(run.Text) && displayed.Contains(folder) && displayed.Contains(alternate.Name) &&
            displayed.Contains("加密保存") && !displayed.Contains("prior-reply") && !displayed.Contains("original-role") &&
            !displayed.Contains("private-detail"), "replacement preview contains only the original brief and the new route");
        await ui.Shot("recovery-reassign-zh", 1150, 800);
        await ui.Press("取消");
        await ui.Press("换成员重做"); await ui.Press("创建单人草稿");
        Check(Has("先保存") && viewer.Calls.IsEmpty, "replacement respects the unsaved draft guard");
        await ui.Press("取消"); await ui.Press("协作台");
        Check(Draft().Text == draft && original.SequenceEqual(File.ReadAllBytes(record)), "cancelling replacement retains the draft and history");
        await ui.Press(run.Title); await ui.Press("换成员重做");
        Replacement().SelectedIndex = 1;
        await ui.Press("创建单人草稿"); await ui.Press("继续");
        var role = Walk<TextBox>(shell).Single(t => AutomationProperties.GetName(t).EndsWith(" 分工"));
        Check(Draft().Text == run.Text && role.Text.Length == 0 && AutomationProperties.GetName(role) == alternate.Name + " 分工" &&
            Walk<TextBlock>(shell).Single(t => AutomationProperties.GetAutomationId(t) == "DraftWorkingFolder").Text == folder &&
            Walk<ComboBox>(shell).Single(c => c.Name == "SessionStorage").SelectedIndex == (int)HistoryMode.Encrypted &&
            Walk<ComboBox>(shell).Single(c => AutomationProperties.GetName(c) == "汇总成员").SelectedIndex == 0 &&
            viewer.Calls.IsEmpty && reject.Calls.Count == 2 && original.SequenceEqual(File.ReadAllBytes(record)),
            "replacement creates one unsent agent with no roles or synthesis, preserving the folder, privacy and original receipts");

        await ui.Press(run.Title); await ui.Press("换模型重做"); await ui.Press("创建单人草稿");
        if (Has("继续")) await ui.Press("继续");
        const string accountId = """["deepseek-account","deepseek-flash"]""";
        const string keyId = """["deepseek-official","deepseek-v4-flash"]""";
        var model = Walk<TextBox>(shell).Single(t => AutomationProperties.GetName(t) == "模型 ID");
        await ui.Press("填入登录账户示例 · Flash / 低");
        Check(model.Text == accountId && Walk<ComboBox>(shell).Any(t => t.Name == "ReasoningEffort" &&
            t.SelectedItem is string label && label.Contains("low")), "DSH example explicitly selects login route and low effort");
        Check(ui.Text("登录账户 · deepseek-account") && Workbench.HarnessSource(keyId).Contains("API 密钥") &&
            Workbench.HarnessSource("[]") == "" && Workbench.HarnessSource("[bad") == "" &&
            Workbench.HarnessSource("""["custom","deepseek-flash"]""") == "", "known DSH IDs identify the source without guessing for other IDs");
        await ui.Shot("recovery-model-zh", 1170, 840);
        await ui.Press("仅用于本次");
        Check(Draft().Text == run.Text && agent.Model == "" && viewer.Calls.IsEmpty &&
            original.SequenceEqual(File.ReadAllBytes(record)) && Walk<TextBox>(shell).Count(t =>
                AutomationProperties.GetName(t).EndsWith(" 分工")) == 1,
            "one-time model correction prepares an unsent single-agent draft without changing defaults or receipts");

        Zh = false;
        var members = new List<Agent> { A("research"), A("review"), A("analysis") };
        var limits = new Fixture((request, _) =>
        {
            if (request.Agent.Id == "analysis")
            {
                request.Trace!.Update(f => f with { Submitted = DateTimeOffset.UtcNow, ResponseAt = DateTimeOffset.UtcNow, HttpStatus = 200 });
                return Task.FromException<Output>(new InvalidDataException("服务未正常完成，已阻止传递截断的答案。"));
            }
            request.Trace!.Update(f => f with { Submitted = DateTimeOffset.UtcNow, HttpStatus = request.Agent.Id == "research" ? 429 : 403 });
            return Task.FromException<Output>(new HttpRequestException("private-detail"));
        });
        queue = new SessionQueue(store, limits);
        shell = new Workbench(store, new Settings { Chinese = false, Agents = members }, queue);
        await ui.Layout();
        Session Temporary() => Conductor.Create("Review the proposed timeline", store.Workspace, Flow.Parallel, 2,
            members.Select(m => new Seat(m.Id)).ToList(), "", members, true, HistoryMode.Temporary);
        async Task Submit(Session job)
        {
            queue.Submit(job, members, policy);
            await queue.Completion.WaitAsync(TimeSpan.FromSeconds(12));
            await ui.Layout(880, 580);
        }
        var temporary = Temporary();
        await Submit(temporary);
        Check(Advice().Contains("HTTP 429") && Advice().Contains("quota") && !Advice().Contains("private-detail"),
            "the first affected member shows quota guidance");
        Walk<ComboBox>(Card()).Single().SelectedIndex = 1;
        await ui.Shot("recovery-summary-en", 880, 580);
        Check(Advice().Contains("HTTP 403") && Advice().Contains("permissions") && Has("Open connections") &&
            !File.Exists(Path.Combine(store.History, temporary.Id + ".json")) && limits.Calls.Count == members.Count,
            "changing steps updates the guidance without sending another call or saving temporary history");
        Walk<ComboBox>(Card()).Single().SelectedIndex = 2;
        await ui.Layout(880, 580);
        Check(Advice().Contains("incomplete reply") && Advice().Contains("output limit") && !Advice().Contains("已阻止传递截断"),
            "truncation guidance is localized even for a prior diagnostic in a different language");
        await ui.Press("Try another agent"); await ui.Press("Create single-agent draft");
        Check(Draft().Text == temporary.Text && Walk<ComboBox>(shell).Single(c => c.Name == "SessionStorage").SelectedIndex ==
            (int)HistoryMode.Temporary && limits.Calls.Count == members.Count && !File.Exists(Path.Combine(store.History, temporary.Id + ".json")),
            "replacement from a temporary session remains temporary without sending or saving");
        var blind = Temporary();
        UserFeedback.Prepare(blind);
        await Submit(blind);
        Check(UserFeedback.BallotFor(blind)?.State == Preference.Pending && !Has("Try another agent") && !Walk<Border>(shell).Any(b => b.Name == "RecoverySummary") &&
            limits.Calls.Count == members.Count * 2, "unrevealed comparisons hide member-specific recovery");
        Zh = true;
    }
}
