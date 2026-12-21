using System.IO;
using System.Windows.Automation;
using System.Windows.Controls;
using static TaskChoir.Words;

namespace TaskChoir.Tests;

internal static partial class Checks
{
    private static async Task TestHistoryAdvice()
    {
        Zh = true;
        var store = new Store(Path.Combine(sandbox, "paired-advice"));
        var agents = Voters();
        var runner = AnswerFixture();
        var settings = new Settings
        {
            Agents = agents, Chinese = true, DefaultHistoryMode = HistoryMode.Encrypted,
            TimeoutMinutes = 2, WaitMode = WaitMode.Fixed
        };
        var fixedLimit = WaitPolicy.From(settings);
        const string text = "修复分页错误，给出回归测试。";
        Session New(string brief, string role = "", string? folder = null) => Conductor.Create(brief, folder ?? store.Workspace,
            Flow.Parallel, 2, [new("alpha", role), new("beta", role)], "", agents, true, HistoryMode.Encrypted);
        var early = New(text);
        var data = new List<Session>();
        async Task<Session> Observe(int i)
        {
            var job = New("修复分页重复错误 " + i);
            UserFeedback.Prepare(job);
            await new Conductor(runner, fixedLimit).Execute(job, agents);
            if (i == 99)
            {
                var trace = job.Parts[1].Calls.Single();
                trace.Data = trace.Data with { ModelVersion = "new-version" };
            }
            UserFeedback.Choose(job, Preference.Chosen, job.Parts[i is 9 or 10 ? 0 : 1].Id);
            return job;
        }
        for (int i = 0; i < 16; i++)
        {
            var job = await Observe(i);
            store.Write(job);
            data.Add(job);
            await Task.Delay(20);
        }
        var local = new HistoryCatalog(store);
        var profile = local.Profiles()(default);
        var task = New(text);
        var advice = profile.Advise(task, agents, fixedLimit);
        Check(advice is { Reason: AdviceReason.Available, RecommendedId: "beta",
                Sample: { Unique: 16, Tested: 8, FixedMatches: 2, PriorMatches: 6 } } && task.Comparison == null &&
            task.Parts.Count == 2 && runner.Calls.Count == 32, "paired history makes an optional suggestion only after eight matched later outcomes");
        Check(profile.Advise(early, agents, fixedLimit).Reason == AdviceReason.TooFew &&
            profile.Advise(New(data[0].Text), agents, fixedLimit).Reason == AdviceReason.TooFew,
            "future votes and the current exact prompt cannot supply the missing comparison");
        Check(profile.Advise(New(text, "Different"), agents, fixedLimit).Reason == AdviceReason.MissingHistory &&
            profile.Advise(New(text, folder: sandbox), agents, fixedLimit).Reason == AdviceReason.MissingHistory &&
            profile.Advise(New("写作和文稿审校"), agents, fixedLimit).Reason == AdviceReason.MissingHistory &&
            profile.Advise(task, agents, fixedLimit with { Interval = TimeSpan.FromMinutes(3) }).Reason == AdviceReason.MissingHistory,
            "different roles, projects, task types and deadlines do not share an advice pool");
        Zh = false;
        Check(profile.Advise(New(text), agents, fixedLimit).Reason == AdviceReason.MissingHistory,
            "different prompt languages cannot share advice");
        Zh = true;
        var moved = agents[1] with { Location = "http://127.0.0.1:1/another/v1/chat/completions" };
        Check(profile.Advise(task, [agents[0], moved], fixedLimit).Reason == AdviceReason.MissingHistory &&
            profile.Advise(task, [agents[0], agents[1] with { Model = "other" }], fixedLimit).Reason == AdviceReason.MissingHistory &&
            profile.Advise(task, agents, fixedLimit with { Mode = WaitMode.Notify }).Reason == AdviceReason.Ineligible,
            "a path change on the same host, another alias or a non-fixed policy blocks the suggestion");
        Check(data[0].Parts[1].Latest is { RouteDigest.Length: 64 } &&
            !data[0].Parts[1].Calls[0].Metadata().Contains("/chat/completions"),
            "connection matching keeps a route digest without writing raw endpoint paths to receipts");
        Check(AssignmentAdvice.Decide(advice.Sample! with { PriorMatches = 2 }).RecommendedId == null &&
            AssignmentAdvice.Decide(advice.Sample! with { FirstChosen = 8 }).RecommendedId == null &&
            AssignmentAdvice.Decide(advice.Sample! with { FixedMatches = 6 }).RecommendedId == null,
            "a tie, weak majority or lack of baseline improvement never recommends reducing the team");
        profile.Observe(await Observe(99));
        Check(profile.Advise(New(text), agents, fixedLimit).Reason == AdviceReason.IdentityChanged,
            "another reported model version for the same route suppresses the recommendation");
        var oldSession = await Observe(100);
        UserFeedback.Reveal(oldSession);
        var legacy = oldSession.Parts[0];
        legacy.Calls[0].Data = legacy.Latest! with { RouteDigest = null };
        UserFeedback.Rate(oldSession, legacy, Decision.Adopted);
        var oldStore = new Store(Path.Combine(sandbox, "legacy-feedback"));
        oldStore.Write(oldSession);
        var old = oldStore.Load().Single();
        Check(UserFeedback.Rating(old, old.Parts[0])?.Value == Decision.Adopted &&
            !old.Parts[0].Calls[0].Metadata().Contains("RouteDigest"),
            "earlier feedback without a route digest still validates without inventing matching evidence");

        var uiRunner = AnswerFixture();
        var shell = new Workbench(store, settings, uiRunner);
        var ui = new DesktopView(() => shell);
        bool Has(string name) => ui.Buttons().Any(b => AutomationProperties.GetName(b) == name);
        TextBox Brief() => Walk<TextBox>(shell).First(c => c.AcceptsReturn && !c.IsReadOnly);
        TextBox Role(string name) => Walk<TextBox>(shell).Single(c => AutomationProperties.GetName(c) == name + " 分工");
        async Task Apply()
        {
            await ui.Press("历史建议");
            await ui.Until(() => Has("改为单人草稿"));
            await ui.Press("改为单人草稿");
            await ui.Layout(880, 570);
        }
        await ui.Layout(); Brief().Text = text;
        await ui.Press("手动分工");
        await ui.Press("历史建议"); await ui.Press("取消");
        Check(Has("历史建议") && Brief().Text == text && uiRunner.Calls.IsEmpty,
            "cancelling a background history scan leaves both members and the entire brief unchanged");
        await ui.Press("历史建议");
        await ui.Until(() => Has("改为单人草稿"));
        await ui.Shot("advice-zh", 880, 570);
        Check(ui.Text("固定首位命中 2") && ui.Text("历史多数命中 6") && ui.Text("Birch Lab") && uiRunner.Calls.IsEmpty,
            "Chinese advice discloses the evidence and budget before any draft change");
        await ui.Press("改为单人草稿");
        Check(Has("恢复双人") && Brief().Text == text && Role("Birch Lab").Text == "" && uiRunner.Calls.IsEmpty,
            "accepting advice only changes draft membership");
        Brief().Text = text + " 修改后";
        Role("Birch Lab").Text = "保留我的编辑";
        await ui.Press("恢复双人");
        Check(Brief().Text == text + " 修改后" && Role("Birch Lab").Text == "保留我的编辑" && Role("Orchid Studio").Text == "",
            "undo restores the original order and preserves later brief and role edits");
        await ui.Press("历史建议");
        Check(ui.Text("未读取历史") && !Has("改为单人草稿"),
            "unequal manual assignments cannot be silently overridden");
        await ui.Press("关闭");
        Role("Birch Lab").Text = "";
        await Apply();
        await ui.Press("开始协作");
        Check(ui.Text("共 1 步") && uiRunner.Calls.IsEmpty, "single-member advice still requires normal cost and recipient confirmation");
        await ui.Press("取消");
        Check(Has("恢复双人") && uiRunner.Calls.IsEmpty, "cancelling send keeps a reversible draft and never executes it");
        await ui.Press("开始协作"); await ui.Press("确认发送");
        await ui.Until(() => ui.Text("每种页长生成"));
        await ui.Press("协作台");
        Check(uiRunner.Calls.Count == 1 && uiRunner.Calls.Single().Agent.Id == "beta" &&
            Has("历史建议") && !Has("恢复双人") && Brief().Text == "" && store.Load().Count == 17,
            "one simulated request goes to the confirmed member and the next draft restores both");
        settings.Chinese = false;
        shell = new Workbench(store, settings, uiRunner);
        await ui.Layout(); Brief().Text = text;
        await ui.Press("Manual roles"); await ui.Press("History advice");
        await ui.Until(() => ui.Text("No matching comparisons"));
        await ui.Shot("advice-empty-en", 880, 570);
        Check(!Has("Use one for this draft") && ui.Text("No matching comparisons") && uiRunner.Calls.Count == 1,
            "empty English history makes no recommendation and runs no extra call");
    }
}
