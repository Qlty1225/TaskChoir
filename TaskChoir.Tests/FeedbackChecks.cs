using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows.Automation;
using System.Windows.Controls;
using static TaskChoir.Words;

namespace TaskChoir.Tests;

internal static partial class Checks
{
    private static List<Agent> Voters() => [
        A("alpha") with { Name = "Orchid Studio", Model = "fiction-1" },
        A("beta") with { Name = "Birch Lab", Model = "fiction-2" }
    ];
    private static Fixture AnswerFixture() => new((req, _) =>
    {
        req.Trace!.Update(f => f with { Submitted = DateTimeOffset.UtcNow, HttpStatus = 200,
            ReportedModel = req.Agent.Model + "-actual", ModelVersion = "v2",
            ModelField = "model", ModelSource = ModelEvidence.Api, VersionField = "model_version" });
        req.Trace.TextReceived();
        return Task.FromResult(new Output(req.Agent.Id == "alpha"
            ? "先复现跨页重复，再验证首尾页。用连续页码分别核对每个编号。"
            : "对每种页长生成一组测试数据，核对顺序、空页和最后一页的元素个数。"));
    });

    private static async Task TestUserFeedback()
    {
        Zh = false;
        var store = new Store(Path.Combine(sandbox, "local preference"));
        var agents = Voters();
        Session New(Flow flow = Flow.Parallel, string role = "", string lead = "") =>
            Conductor.Create("Fix duplicate pages", sandbox, flow, 2, [new("alpha"), new("beta", role)],
                lead, agents, true, HistoryMode.Encrypted);
        foreach (var other in new[] { New(Flow.Relay), New(Flow.Review), New(role: "different"), New(lead: "alpha"),
                     Conductor.ConnectionCheck(agents, sandbox, HistoryMode.Plain, 2) })
            Reject(() => UserFeedback.Prepare(other), "blind review rejects a probe, different roles or non-independent steps");
        var run = New();
        var f = AnswerFixture();
        UserFeedback.Prepare(run);
        var plan = UserFeedback.BallotFor(run)!;
        Check(plan.Order.Order().SequenceEqual(run.Parts.Select(p => p.Id).Order()) && plan.Baseline == run.Parts[0].Id &&
            !UserFeedback.CanVote(run), "a pre-submission random order covers each member and freezes the first-seat baseline");
        Reject(() => UserFeedback.Prepare(run), "repeated setup cannot reshuffle an existing ballot");
        await new Conductor(f, TimeSpan.FromMinutes(2)).Execute(run, agents);
        Check(run.Done && UserFeedback.CanVote(run) && f.Calls.Count == 2 &&
            f.Calls.Select(c => c.Prompt).Distinct().Count() == 1 && f.Calls.All(c => !c.Prompt.Contains("Orchid Studio")),
            "eligible responses have one matching prompt digest and a single complete receipt each");
        Reject(() => UserFeedback.Rate(run, run.Parts[0], Decision.Adopted), "author-specific ratings are unavailable while blinded");
        Reject(() => Store.Report(run), "a report cannot bypass pending blind review");
        Reject(() => UserFeedback.Choose(run, Preference.Chosen, "foreign"), "a vote cannot reference another session");
        store.Write(run);
        string file = Path.Combine(store.History, run.Id + ".json");
        var pending = Store.ReadSession(store.History, run.Id);
        Check(UserFeedback.BallotFor(pending)!.Order.SequenceEqual(plan.Order) &&
              !File.ReadAllText(file).Contains("Orchid Studio"), "encrypted reopen preserves exactly the original random order");
        var part = pending.Parts[0];
        UserFeedback.Choose(pending, Preference.Chosen, part.Id);
        Reject(() => UserFeedback.Choose(pending, Preference.Tie), "a revealed comparison cannot be voted on twice");
        Check(UserFeedback.Rating(pending, part) == null && !UserFeedback.CanVote(pending),
            "a preference is independent of whether the user actually adopted an answer");
        UserFeedback.Rate(pending, part, Decision.NeedsRevision);
        UserFeedback.Rate(pending, pending.Parts[1], Decision.Adopted);
        store.Write(pending);
        var saved = Store.ReadSession(store.History, run.Id);
        var report = Store.Report(saved);
        Check(UserFeedback.BallotFor(saved)?.Chosen == part.Id &&
            UserFeedback.Rating(saved, saved.Parts[0])?.Value == Decision.NeedsRevision &&
            UserFeedback.Rating(saved, saved.Parts[1])?.Value == Decision.Adopted &&
            report.Contains("User assessment Needs revision") && report.Contains("Blind preference") &&
            !Store.Report(saved, new HashSet<string> { part.Id }).Contains("User assessment"),
            "only the full report includes validated feedback and the selected-answer report stays text-only");
        var first = saved.Parts[0];
        var answer = first.Answer;
        first.Answer += "changed";
        Check(UserFeedback.BallotFor(saved) == null && UserFeedback.Rating(saved, first) == null,
            "an edited original invalidates the preference and that reply's rating");
        first.Answer = answer;
        var facts = first.Latest!;
        first.Calls[0].Data = facts with { ModelVersion = "tampered" };
        Check(UserFeedback.BallotFor(saved) == null && UserFeedback.Rating(saved, first) == null,
            "a change to model provenance cannot transfer a vote to a different version");
        first.Calls[0].Data = facts;
        UserFeedback.Rate(saved, first, null);
        UserFeedback.Reveal(saved);
        Check(UserFeedback.Rating(saved, first) == null && UserFeedback.BallotFor(saved)?.State == Preference.Revealed &&
            !UserFeedback.CanVote(saved) && UserFeedback.Rating(saved, saved.Parts[1])?.Value == Decision.Adopted && f.Calls.Count == 2,
            "clearing the chosen rating and vote preserves other assessments and does not trigger new requests");
        saved.Comparison = JsonSerializer.SerializeToElement(new { Order = "broken" });
        first.Evaluation = JsonSerializer.SerializeToElement(new { Value = "unknown" });
        store.Write(saved);
        saved = Store.ReadSession(store.History, saved.Id);
        Check(saved.Done && UserFeedback.BallotFor(saved) == null && UserFeedback.Rating(saved, saved.Parts[0]) == null,
            "malformed optional notes cannot hide valid session data or contribute a rating");
        var failed = New();
        UserFeedback.Prepare(failed);
        var mismatch = new Fixture((req, _) => req.Agent.Id == "alpha" ? throw new InvalidOperationException("failure") :
            Task.FromResult(new Output("missing trace")));
        await new Conductor(mismatch, TimeSpan.FromSeconds(10)).Execute(failed, agents);
        Check(!UserFeedback.CanVote(failed), "a failure or unverified response cannot win an incomplete comparison");
        UserFeedback.Reveal(failed);
        Check(UserFeedback.BallotFor(failed)?.State == Preference.Revealed, "a failed comparison can still be unmasked for normal recovery");
        var api = New();
        UserFeedback.Prepare(api);
        var sent = new System.Collections.Concurrent.ConcurrentBag<string>();
        using var http = new HttpClient(new MockHttp(async message =>
        {
            using var request = JsonDocument.Parse(await message.Content!.ReadAsStringAsync());
            string model = request.RootElement.GetProperty("model").GetString()!;
            sent.Add(request.RootElement.GetProperty("messages")[0].GetProperty("content").GetString()!);
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(new
                {
                    model = model + "-observed", model_version = "v3",
                    choices = new[] { new { finish_reason = "stop", message = new { content = "Synthetic " + model } } }
                }))
            };
        }));
        var client = new Fixture((request, token) => ApiAdapter.Run(request, token, http));
        await new Conductor(client, TimeSpan.FromSeconds(30)).Execute(api, agents);
        UserFeedback.Choose(api, Preference.Chosen, api.Parts[1].Id);
        var profiles = new MemberProfiles();
        profiles.Observe(api);
        Check(sent.Count == 2 && sent.Distinct().Count() == 1 && profiles.Qualified == 1 &&
            profiles.Rows.All(row => row.Key.Member.Version == "v3" && row.Key.Member.Observed!.EndsWith("-observed")),
            "two mock HTTP payloads use real adapter serialization and model evidence in the same eligible comparison");
        await TestBlindDesktop();
    }

    private static async Task TestBlindDesktop()
    {
        var local = new Store(Path.Combine(sandbox, "blind-desktop"));
        var settings = new Settings { Chinese = true, Agents = Voters(), DefaultHistoryMode = HistoryMode.Encrypted };
        var fixture = AnswerFixture();
        var shell = new Workbench(local, settings, fixture);
        var ui = new DesktopView(() => shell);
        const string title = "检查分页结果，给出一条回归测试思路。";
        bool Authors() => ui.Text("Orchid Studio") || ui.Text("Birch Lab") || ui.Text("fiction-");
        bool Button(string name) => ui.Buttons().Any(b => AutomationProperties.GetName(b) == name);
        CheckBox Blind() => Walk<CheckBox>(shell).Single(c => c.Name == "BlindReview");
        await ui.Layout(880, 570);
        await ui.Press("手动分工");
        Walk<TextBox>(shell).First(c => c.AcceptsReturn && !c.IsReadOnly).Text = title;
        await ui.Press("开始协作");
        Check(Blind().IsChecked == false && fixture.Calls.IsEmpty, "blind review is opt-in before any submission");
        Blind().IsChecked = true;
        await ui.Press("取消"); await ui.Press("开始协作");
        Check(Blind().IsChecked == false && fixture.Calls.IsEmpty, "cancelling review sends nothing and resets the opt-in");
        Blind().IsChecked = true;
        await ui.Press("确认发送");
        await ui.Until(() => Button("偏好 A"));
        await ui.Shot("blind-zh", 880, 570);
        Check(!Authors() && !Button("导出") && Button("偏好 B") && Button("不分高下") && Button("均不合适") &&
            ui.Text("先复现") && ui.Text("每种页长") && fixture.Calls.Count == 2,
            "minimum Chinese results show the two complete replies without author, model or export shortcuts");
        var source = local.Load().Single();
        var order = UserFeedback.BallotFor(source)!.Order;
        await ui.Press("偏好 A"); await ui.Press("取消");
        Check(!Authors() && UserFeedback.CanVote(local.Load().Single()), "cancelled voting does not unmask or store a preference");
        settings.Chinese = false;
        shell = new Workbench(local, settings, fixture);
        await ui.Layout(); await ui.Press("Call log"); await ui.Press("Call details · Orchid Studio");
        await ui.Shot("blind-en", 880, 570);
        Check(!Authors() && ui.Text("Blind review") && Button("Prefer A"), "opening a receipt from history cannot join identities to blinded replies");
        await ui.Press("Prefer A"); await ui.Press("Confirm and reveal");
        Check(Authors() && Button("Remove preference") && UserFeedback.BallotFor(local.Load().Single())?.Chosen == order[0],
            "voting after reload identifies the very same candidate shown as A");
        await ui.Press("Rate reply"); await ui.Press("Adopted");
        var after = local.Load().Single();
        Check(UserFeedback.Rating(after, after.Parts[0])?.Value == Decision.Adopted &&
            UserFeedback.Rating(after, after.Parts[1]) == null && Button("Rate reply"), "manual adoption affects only the selected answer");
        await ui.Press("Rate reply"); await ui.Press("Clear assessment");
        await ui.Press("Remove preference"); await ui.Press("Remove vote");
        var cleared = local.Load().Single();
        Check(cleared.Parts[0].Evaluation == null && UserFeedback.BallotFor(cleared)?.State == Preference.Revealed &&
            !Button("Prefer A") && fixture.Calls.Count == 2, "the desktop can undo both records without reopening voting or rerunning calls");
        var other = local.Load().Single();
        UserFeedback.Rate(other, other.Parts[0], Decision.Rejected);
        local.Write(other);
        await ui.Press("Rate reply"); await ui.Press("Needs revision");
        var checkedAgain = local.Load().Single();
        Check(ui.Text("record changed") && UserFeedback.Rating(checkedAgain, checkedAgain.Parts[0])?.Value == Decision.Rejected,
            "a stale window cannot overwrite someone else's newer assessment");
    }
}
