using System.IO;
using System.Windows.Automation;
using System.Windows.Controls;
using static TaskChoir.Words;

namespace TaskChoir.Tests;

internal static partial class Checks
{
    private static async Task TestProfiles()
    {
        Zh = false;
        var root = new Store(Path.Combine(sandbox, "member-profiles"));
        var agents = Voters();
        var fixture = AnswerFixture();
        async Task<Session> Pair(string text, Preference choice, int? pick = null, bool fixedTime = true,
            bool version = true, bool differentBudget = false)
        {
            var session = Conductor.Create(text, sandbox, Flow.Parallel, 2, [new("alpha"), new("beta")],
                "", agents, true, HistoryMode.Encrypted);
            UserFeedback.Prepare(session);
            var policy = new WaitPolicy(fixedTime ? WaitMode.Fixed : WaitMode.Notify, TimeSpan.FromMinutes(2));
            await new Conductor(fixture, policy).Execute(session, agents);
            var trace = session.Parts[1].Calls[0];
            if (!version) trace.Data = trace.Data with { ModelVersion = null };
            if (differentBudget) trace.Data = trace.Data with { Waiting = trace.Data.Waiting! with { AddedMinutes = 15 } };
            if (choice != Preference.Pending)
                UserFeedback.Choose(session, choice, pick is { } n ? session.Parts[n].Id : null);
            return session;
        }
        var sessions = new List<Session>();
        for (int i = 0; i < 12; i++)
        {
            var job = await Pair("Fix duplicate pages " + i, Preference.Chosen, i is 3 or 6 or 10 ? 0 : 1);
            if (i < 5) UserFeedback.Rate(job, job.Parts[0], i == 0 ? Decision.NeedsRevision : i == 1 ? Decision.Rejected : Decision.Adopted);
            if (i < 7) UserFeedback.Rate(job, job.Parts[1], Decision.Adopted);
            root.Write(job);
            sessions.Add(job);
            // Ensure votes precede the next start even on a coarse Windows timer.
            await Task.Delay(20);
        }
        root.Write(await Pair("Fix duplicate pages 3", Preference.Chosen, 1));
        root.Write(await Pair("Fix duplicate pages 20", Preference.Tie));
        root.Write(await Pair("Fix duplicate pages 21", Preference.Neither));
        var catalog = new HistoryCatalog(root);
        var calculate = catalog.Profiles();
        RejectCancelled(calculate);
        var report = await Task.Run(() => calculate(default));
        var orchid = report.Rows.Single(row => row.Key.Member.AgentId == "alpha");
        Check(catalog.UsingIndex && report is { Sessions: 15, Votes: 13, Ties: 1, Neither: 1, Calls: 30, Rated: 12 } &&
            report.Rows.Count == 2 && orchid is { Rateable: 15, Rated: 5, Adopted: 3, Revision: 1, Rejected: 1, Unrated: 10, Preferences: 3, Opportunities: 13 } &&
            orchid.Key.Member is { Observed: "fiction-1-actual", Requested: "fiction-1", Version: "v2" },
            "adoption uses five rated replies, preserves ten missing ratings and excludes ties from preferences");
        var summary = report.Comparisons().Single();
        Check(summary is { Unique: 12, FirstChosen: 3, Repeated: 1, Tested: 4, FixedMatches: 1, PriorMatches: 3 },
            "paired replay drops repeat prompts and scores the same four later choices for both strategies");
        var at = DateTimeOffset.UtcNow;
        var late = Enumerable.Range(0, 10).Select(i => new PreferencePoint("prompt" + i,
            at.AddMinutes(i), at.AddMinutes(i == 0 ? 9 : i + 0.1), false));
        var delayed = PairHistory.Replay(summary.Pair, late.Reverse());
        Check(delayed.Tested == 1 && delayed is { FixedMatches: 0, PriorMatches: 1 },
            "a late vote, including one simultaneous with a start, cannot leak into earlier predictions");
        var firstFew = PairHistory.Replay(summary.Pair, late.Take(6));
        Check(firstFew.Tested == 0 && ProfileRow.Rate(0, 0) == "—", "no denominator yields no rate or premature ranking");

        var excluded = new MemberProfiles();
        excluded.Observe(await Pair("Fix pending", Preference.Pending));
        excluded.Observe(await Pair("Fix reminder", Preference.Chosen, 1, fixedTime: false));
        excluded.Observe(await Pair("Fix missing version", Preference.Chosen, 1, version: false));
        excluded.Observe(await Pair("Fix extended", Preference.Chosen, 1, differentBudget: true));
        Check(excluded.Votes == 3 && excluded.Qualified == 0 && excluded.Rows.Sum(x => x.Unrated) == 6 &&
            excluded.Rows.Count == 3 && excluded.Rows.Count(row => row.Key.Member.Version == null) == 1,
            "pending ballots, missing versions, reminders and extensions never enter the fixed-budget comparison");
        var ignored = SimulatedHistory(root, 8, 8);
        ignored.Storage = HistoryMode.Temporary;
        excluded.Observe(ignored);
        ignored.Storage = HistoryMode.Plain;
        ignored.Parts[0].Challenge = "TC-123456789ABC";
        excluded.Observe(ignored);
        ignored.Parts[0].Challenge = "";
        ignored.Parts[0].Calls.Clear();
        excluded.Observe(ignored);
        ignored.SaveFailed = true;
        excluded.Observe(ignored);
        Check(excluded.Excluded == 4 && excluded.Sessions == 4 && excluded.Calls == 8,
            "temporary, test, legacy without receipts and unsaved sessions are omitted from profiles");
        var failed = Conductor.Create("Fix error", sandbox, Flow.Parallel, 1, [new("alpha")], "", agents, true);
        var step = failed.Parts[0];
        var fault = new Fixture((r, _) =>
        {
            r.Trace!.Update(x => x with { Submitted = DateTimeOffset.UtcNow, ModelSource = ModelEvidence.Selection });
            throw new InvalidOperationException("synthetic");
        });
        await new Conductor(fault, TimeSpan.FromMinutes(2)).Execute(failed, agents);
        await new Conductor(fixture, TimeSpan.FromMinutes(2)).Execute(failed, agents, retry: step);
        UserFeedback.Rate(failed, step, Decision.Adopted);
        var retries = new MemberProfiles();
        retries.Observe(failed);
        Check(retries.Rows.Count == 2 &&
            retries.Rows.Single(r => r.Key.Member.Observed == null) is { Calls: 1, Replies: 0, Initial: 1, Retried: 1, Rated: 0 } &&
            retries.Rows.Single(r => r.Key.Member.Observed != null) is { Calls: 1, Replies: 1, Initial: 0, Retried: 0, Adopted: 1 },
            "the first failed version owns the retry and only the verified final version receives adoption");
        var same = SimulatedHistory(root, 99, 12);
        var call = same.Parts[0].Calls.Single();
        call.Data = call.Data with { Client = "Studio", ClientVersion = "1", ModelVersion = "v1" };
        var versions = new MemberProfiles();
        versions.Observe(same);
        call.Data = call.Data with { ClientVersion = "2" }; versions.Observe(same);
        call.Data = call.Data with { ModelVersion = "v2" }; versions.Observe(same);
        call.Data = call.Data with { ModelSource = ModelEvidence.Session }; versions.Observe(same);
        Check(versions.Rows.Count == 4 && versions.Rows.Count(r => r.Key.Member.Observed == null) == 1,
            "client and model version changes split rows while session configuration remains unconfirmed");

        var before = File.ReadAllBytes(Path.Combine(root.History, sessions[0].Id + ".json"));
        await TestProfileDesktop(root);
        Check(before.SequenceEqual(File.ReadAllBytes(Path.Combine(root.History, sessions[0].Id + ".json"))) &&
            !System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(catalog.IndexPath)).Contains("fiction-1-actual"),
            "viewing a profile changes no original bytes and does not move protected evidence into a plain index");
        UserFeedback.Rate(sessions[0], sessions[0].Parts[0], null);
        UserFeedback.Reveal(sessions[0]);
        root.Write(sessions[0]);
        var changed = catalog.Profiles()(default);
        Check(changed.Rated == 11 && changed.Votes == 12 && changed.Comparisons().Single().Unique == 11,
            "withdrawn feedback disappears on the next scan even without refreshing the derived database");
        var pin = sessions[1];
        pin.SaveFailed = true;
        catalog.Pin(pin);
        var pinned = catalog.Profiles()(default);
        Check(pinned.Sessions == 14 && pinned.Excluded == 1 && pinned.Rated == 9,
            "stale saved data from a live failed save is not counted for an in-memory session");

        static void RejectCancelled(Func<CancellationToken, MemberProfiles> calculate)
        {
            try { calculate(new CancellationToken(true)); }
            catch (OperationCanceledException) { Check(true, "a cancelled profile scan stops before reading history"); return; }
            throw new InvalidOperationException("profile ignored cancellation");
        }
    }

    private static async Task TestProfileDesktop(Store root)
    {
        var runner = new Fixture();
        var settings = new Settings { Chinese = true, Agents = Voters() };
        var shell = new Workbench(root, settings, runner);
        var ui = new DesktopView(() => shell);
        await ui.Layout(); await ui.Press("调用记录"); await ui.Press("能力档案");
        await ui.Until(() => ui.Text("fiction-1-actual")); await ui.Shot("profile-zh", 880, 570);
        await ui.Shot("profile-guide-zh", 1050, 840);
        Check(ui.Text("3/5") && ui.Text("1/5") && ui.Text("fiction-1-actual") && ui.Text("未评价 10") && ui.Text("缺陷修复"),
            "the compact Chinese profile shows denominators, task group and reported version");
        var filter = Walk<TextBox>(shell).Single(t => t.Name == "ProfileFilter");
        filter.Text = "Orchid"; await ui.Layout(880, 570);
        Check(ui.Text("Orchid Studio") && !ui.Text("Birch Lab"), "the profile search selects only the intended member");
        filter.Text = "";
        await ui.Press("固定分配对照"); await ui.Shot("profile-paired-zh", 880, 570);
        Check(ui.Text("固定首位命中 1/4") && ui.Text("历史多数命中 3/4") && ui.Text("重复指令排除 1"),
            "paired history shows both fixed and historical counts on exactly the same predictions");
        await ui.Press("统计口径"); await ui.Layout(880, 570);
        Check(ui.Text("不同") || ui.Text("以实际评价数"), "metric explanations are available in the current language");
        await ui.Press("关闭"); await ui.Press("返回调用记录");
        settings.Chinese = false;
        shell = new Workbench(root, settings, runner);
        await ui.Layout(); await ui.Press("Call log"); await ui.Press("Member profiles");
        await ui.Until(() => ui.Text("fiction-2-actual")); await ui.Shot("profile-en", 880, 570);
        var picker = Walk<ComboBox>(shell).Single(b => b.Name == "ProfilePhase");
        picker.SelectedIndex = 2;
        await ui.Layout(880, 570);
        Check(ui.Text("No matching member"), "the step filter excludes first-stage replies from review statistics");
        await ui.Press("Fixed baseline"); await ui.Shot("profile-paired-en", 880, 570);
        Check(ui.Text("first member matched 1/4") && !ui.Text("No matching member") && runner.Calls.IsEmpty,
            "English comparison uses first-stage pairs independently of the step filter with zero transport calls");
    }
}
