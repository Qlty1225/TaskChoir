using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using static TaskChoir.Words;

namespace TaskChoir.Tests;

internal static partial class Checks
{
    private static async Task TestProjectSelection(bool emitReport = false)
    {
        Zh = true;
        static int Mask(int i) => (i % 8) switch { 0 => 3, < 5 => 2, _ => 4 };
        var start = new DateTimeOffset(2026, 1, 1, 1, 0, 0, TimeSpan.Zero);
        var data = Enumerable.Range(0, 16).Select(i => new ProjectPoint("brief-" + i, start.AddMinutes(i),
            start.AddMinutes(i).AddSeconds(12), Mask(i), "evidence-" + i)).ToArray();
        TeamReport Replay(IEnumerable<ProjectPoint> input, int count = 2) => ProjectSelection.Replay(input, 3, count);
        var expected = Replay(data);
        Check(expected is { Status: SelectionStatus.Available, Selected: 6, TrainingFixed: 5, TrainingHits: 8, Earlier: 8, Later: 8, Fixed: 5, Hits: 8 },
            "two complementary members cover 8/8 later tasks versus the same-sized fixed roster's 5/8");
        Check(Replay(data.Reverse()) == expected && Replay(data, 1) is { Selected: 2, Fixed: 1, Hits: 5, Status: SelectionStatus.Available },
            "the chronological split is independent of disk enumeration and uses the preselected team size");
        Check(Replay(data.Take(15)).Status == SelectionStatus.Sparse && Replay(data, 3).Status == SelectionStatus.Ineligible,
            "too few independent examples and an unreduced roster cannot create an advantage");
        Check(Replay(data.Concat(data)) is { Unique: 16, Repeated: 16, Selected: 6 }, "duplicates do not move the chronological split");
        var boundary = data.Select((p, i) => i == 6 ? p with { Checked = data[8].Started } : p);
        Check(Replay(boundary) is { Status: SelectionStatus.Sparse, Earlier: 7, Overlap: 1 },
            "an earlier job decided at the first holdout start cannot leak into training");
        var reversed = Replay(data.Select((p, i) => i < 8 ? p : p with { Passed = 1 }));
        Check(reversed is { Status: SelectionStatus.NoGain, Selected: 6, Hits: 0, Fixed: 8 },
            "later reversal blocks advice without optimizing the team on validation outcomes");
        Check(Replay(data.Select(p => p with { Passed = 7 })) is { Selected: 3, Status: SelectionStatus.NoGain },
            "the fixed team wins an exact training tie");
        Check(Replay(data.Select((p, i) => i < 8 ? p : p with { Passed = i < 12 ? 4 : 0 })) is
            { Status: SelectionStatus.NoGain, Hits: 4, Fixed: 0 }, "a validation advantage without a majority is withheld");
        for (int seats = 2; seats <= 6; seats++)
        {
            int population = seats;
            bool sound = true;
            for (int k = 1; k < population; k++)
            {
                var all = Enumerable.Range(0, 32).Select(i => data[i % 16] with
                {
                    Prompt = "run-" + i, Started = start.AddMinutes(i), Checked = start.AddMinutes(i).AddSeconds(5),
                    Passed = 1 << (population - 1 - i % k)
                }).ToArray();
                var test = ProjectSelection.Replay(all, population, k);
                sound &= test.Status == SelectionStatus.Available && test.Hits == 16 && test.TrainingHits == 16 &&
                    Enumerable.Range(0, population).All(index => test.Includes(index) == (index >= population - k));
            }
            Check(sound, $"all subset sizes across a {population}-person pool recover complementary coverage");
        }
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        try { ProjectSelection.Replay(data, 3, 1, cancel.Token); throw new Exception("uncancelled replay"); }
        catch (OperationCanceledException) { Check(true, "history replay respects cancellation"); }

        var store = new Store(Path.Combine(sandbox, "team-advice"));
        var (folder, sample, _) = ProjectExample(store.Workspace);
        SourceFile[] files = [sample[0], sample[2]];
        void SetAmount(int subtotal)
        {
            var total = (subtotal + 6).ToString();
            File.WriteAllText(Path.Combine(folder, "data/order.json"), Invoice.Replace("126", total), new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(folder, "page.txt"), PageText.Replace("126", total), new UTF8Encoding(true));
            files = [ProjectFiles.Read(folder, "data/order.json", true), ProjectFiles.Read(folder, "page.txt", true)];
        }
        FileRule[] rules = [new("page.txt", FileTest.Absent, "含运费")];
        Agent[] members = [A("a") with { Name = "Birch Lab", Model = "amber-8" }, A("b") with { Name = "Iris Works", Model = "violet-2" },
            A("c") with { Name = "Cedar Studio", Model = "green-10" }];
        const string brief = "修复订单运费并更新页面";
        Session Make(string title, Agent[]? team = null, int seconds = 600, bool repair = false, FileRule[]? checks = null) =>
            ProjectRun.Create(title, folder, files, checks ?? rules, team ?? members, 3, seconds, repair, HistoryMode.Encrypted);
        async Task Execute(Session item, int mask, string? version = "v-1", bool indistinct = false)
        {
            var runner = ProjectRunner(r =>
            {
                int slot = Array.FindIndex(members, a => a.Id == r.Agent.Id);
                r.Trace!.Update(f => f with { ModelVersion = version, ReportedModel = indistinct ? "one-model" : r.Agent.Model });
                if (mask < 0) return "invalid submission";
                int total = int.Parse(item.Project!.Files[1].Text.Split(' ')[1]);
                return ProjectPatches((mask & (1 << slot)) != 0).Replace("126", total.ToString()).Replace("120", (total - 6).ToString());
            });
            var queue = new SessionQueue(store, runner);
            ProjectRun.Authorize(item, item.Parts, true);
            queue.Submit(item, members, item.Project!.Budget);
            await queue.Completion.WaitAsync(TimeSpan.FromSeconds(10));
        }
        var series = new List<Session>();
        for (int i = 0; i < 16; i++)
        {
            SetAmount(140 + 10 * i);
            var item = Make(brief + " " + i);
            await Execute(item, Mask(i));
            series.Add(item);
        }
        Check(series.All(item => item.Parts.All(p => p.Judgement?.Matches(item.Project!, p) == true)) &&
            series.SelectMany(s => s.Parts).Count() == 48, "48 independent calls preserve local completion timestamps and check evidence");
        Check(series.Select(s => ProjectFiles.Key(s.Project!.Files)).Distinct().Count() == 16,
            "each historical project uses different order and page bytes under the same acceptance contract");
        SetAmount(170);
        var duplicate = Make(brief + " 3");
        await Execute(duplicate, 1);
        SetAmount(120);
        var repeated = Make(brief);
        await Execute(repeated, 7);
        var trial = Make(brief);
        var archive = new HistoryCatalog(store);
        TeamReport Read(Session session, int k = 2, Agent[]? team = null) => archive.RecommendProject(session, team ?? members, k)(default);
        var replay = await Task.Run(() => Read(trial));
        Check(replay is { Unique: 16, Repeated: 1, Skipped: 1, Earlier: 8, Later: 8, Hits: 8, Fixed: 5, Selected: 6,
            Status: SelectionStatus.Available, Unreadable: 0 } && replay.HistoryKey.Length == 64,
            "encrypted on-disk replay excludes the exact current question, counts duplicate prompts once and reproduces the held-out result");
        Check(Read(trial, 1) is { Selected: 2, Earlier: 8, Later: 8, Status: SelectionStatus.Available } &&
            Read(Make(brief, seconds: 300)).Unique == 0 && Read(Make(brief, repair: true)).Unique == 0 &&
            Read(Make(brief, checks: [new("page.txt", FileTest.Contains, "总价")])).Unique == 0 &&
            Read(Make("润色页面文案")).Unique == 0,
            "the current project, budget, repair policy, precise test contract and task type stay separate");
        Agent[] moved = [members[0], members[1], members[2] with { Location = "http://127.0.0.1:1/replaced" }];
        Check(Read(Make(brief, moved), team: moved).Unique == 0 &&
            Read(Make(brief, members.Reverse().ToArray()), team: members.Reverse().ToArray()).Unique == 0,
            "endpoint and baseline roster drift cannot silently pool earlier trials");
        var same = members.Select(a => a with { Model = "one" }).ToArray();
        Check(Read(Make(brief, same), team: same).Status == SelectionStatus.Ineligible,
            "aliases with identical requested model and endpoint cannot be distinct candidates");
        var decision = replay.Decision(trial);
        if (emitReport)
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                Schema = 1, Exercise = "TC-TEAM-COVERAGE-1", Application = App.ProductVersion, Simulated = true, ProviderCalls = 0,
                replay.Earlier, replay.Later, replay.TrainingFixed, replay.TrainingHits, replay.Fixed, replay.Hits, replay.HistoryKey,
                Chosen = members.Where((_, i) => replay.Includes(i)).Select(a => a.Id).ToArray(),
                Trials = series.Select(s => new
                {
                    s.Text, Snapshot = ProjectFiles.Key(s.Project!.Files),
                    Prompt = Conductor.BuildPrompt(s, s.Parts[0]), s.Project.Rules,
                    Items = s.Parts.Select(p => new
                    {
                        p.AgentId, p.Answer, p.Latest!.Id, p.Latest.PromptDigest, p.Latest.AnswerDigest, p.Latest.ModelVersion,
                        p.Latest.ReportedModel, Started = p.Latest.Started.UtcTicks, Judged = p.Judgement!.At.UtcTicks,
                        p.Judgement.Binding, p.Proof!.Checks, p.Proof.Snapshot
                    })
                })
            }, Store.Compact));
        var chosen = members.Skip(1).ToArray();
        var reduced = ProjectRun.Create(brief, folder, files, rules, chosen, 3, 600, false, HistoryMode.Encrypted, decision: decision);
        Check(reduced.Limit == 2 && ProjectRun.Valid(reduced) && !Conductor.BuildPrompt(reduced, reduced.Parts[0]).Contains(decision.HistoryKey) &&
            !Conductor.BuildPrompt(reduced, reduced.Parts[0]).Contains(members[0].Name), "an explicit reduced team preserves scope and shares no excluded names or history");
        Reject(() => ProjectRun.Create(brief, folder, files, rules, members.Take(2).ToArray(), 2, 600, false, HistoryMode.Encrypted, decision: decision),
            "a history suggestion cannot be reassigned to different recipients");
        Reject(() => ProjectRun.Create(brief + " changed", folder, files, rules, chosen, 2, 600, false, HistoryMode.Encrypted, decision: decision),
            "the decision cannot transfer to a different brief");
        Reject(() => ProjectRun.Create(brief, folder, files, rules, chosen, 2, 600, false, HistoryMode.Encrypted,
            decision: decision with { Hits = 3 }), "unsupported historical claims invalidate the selection");
        var altered = Store.ReadSession(store.History, series[0].Id);
        altered.Parts[0].Judgement = altered.Parts[0].Judgement! with { At = start };
        TeamReport With(Session extra)
        {
            var sample = new ProjectSelection(Make(brief), members, 2);
            foreach (var s in series) sample.Observe(s);
            sample.Observe(extra);
            return sample.Finish();
        }
        Check(With(altered) is { Skipped: 1, Unique: 16 }, "a modified evaluation time cannot participate in selection");
        altered.Parts[0].Judgement = null;
        Check(With(altered).Skipped == 1, "legacy results without an acceptance timestamp remain viewable but cannot train the historical split");
        Check(Read(series[9]).Unique == 9, "later evidence cannot influence an earlier task");
        try { archive.RecommendProject(trial, members, 2)(cancel.Token); throw new Exception("uncancelled scan"); }
        catch (OperationCanceledException) { Check(true, "cancelled archive reads stop before decoding sessions"); }

        await TestSelectionView(store, members, brief);
        var allRejected = Make(brief + " rejected");
        await Execute(allRejected, -1);
        Check(ProjectArena.Read(allRejected) is { Controlled: true, Ordered: false } &&
            With(allRejected) is { Unique: 17, Later: 8, Hits: 7 },
            "even an all-rejected trial is a genuine zero-coverage observation, with no fabricated file scores");
        var unknown = Make(brief + " unknown");
        await Execute(unknown, 7, null);
        Check(With(unknown).Status == SelectionStatus.Uncertain, "missing reported versions hold back suggestions despite enough prior data");
        var merged = Make(brief + " merged");
        await Execute(merged, 7, indistinct: true);
        Check(With(merged).Status == SelectionStatus.Uncertain, "distinct request names resolving to one reported identity cannot establish three independent models");
        var shifted = Make(brief + " changed");
        await Execute(shifted, 7, "v-2");
        Check(With(shifted).Status == SelectionStatus.Changed, "a reported version change is never merged into the same cohort");
        var repairTrial = Make(brief + " repair", repair: true);
        await Execute(repairTrial, 1);
        var profiles = new MemberProfiles();
        profiles.Observe(repairTrial);
        var rows = profiles.Rows.Where(r => r.Key.Phase == Phase.Work).ToArray();
        Check(rows.Sum(r => r.ProjectGraded) == 3 && rows.Sum(r => r.ProjectPassed) == 1 && rows.Sum(r => r.ProjectReworked) == 2 &&
            profiles.Rows.Where(r => r.Key.Phase == Phase.Refinement).Sum(r => r.ProjectGraded) == 2 &&
            profiles.Rows.Sum(r => r.Retried) == 0, "project acceptance, actual rework, and transport retries have independent denominators");
        var winner = repairTrial.Parts[0];
        var preview = ProjectWrite.Preview(store, repairTrial, winner, false);
        ProjectWrite.Commit(store, repairTrial, preview);
        profiles = new MemberProfiles();
        profiles.Observe(repairTrial);
        Check(profiles.Rows.Sum(r => r.ProjectApplied) == 1 && profiles.Rows.Sum(r => r.Adopted) == 0, "an applied project change is separate from a human adoption rating");
        ProjectWrite.Commit(store, repairTrial, ProjectWrite.Preview(store, repairTrial, winner, true));
        profiles = new MemberProfiles();
        profiles.Observe(repairTrial);
        Check(profiles.Rows.Sum(r => r.ProjectRestored) == 1 && profiles.Rows.Sum(r => r.ProjectApplied) == 0, "undo is not reported as a currently applied change");
        ProjectFiles.Verify(folder, files);
        Zh = true;
    }

    private static async Task TestSelectionView(Store store, Agent[] members, string title)
    {
        var runner = ProjectRunner(_ => ProjectPatches());
        var settings = new Settings { Agents = members.ToList(), Chinese = true };
        var shell = new Workbench(store, settings, runner);
        var ui = new DesktopView(() => shell);
        bool Has(string name) => ui.Buttons().Any(b => AutomationProperties.GetName(b) == name);
        TControl Field<TControl>(string name) where TControl : FrameworkElement => Walk<TControl>(shell).Single(c => c.Name == name);
        await ui.Layout();
        Walk<TextBox>(shell).First(f => f.AcceptsReturn && !f.IsReadOnly).Text = title;
        await ui.Press("项目验收"); await ui.Press("按路径添加");
        Field<TextBox>("ProjectPaths").Text = "page.txt\r\ndata/order.json";
        Field<CheckBox>("AllowEdits").IsChecked = true;
        await ui.Press("读取所选文件"); await ui.Press("设置验收条件");
        Field<ComboBox>("ProjectTarget").SelectedIndex = 1;
        Field<ComboBox>("ProjectCondition").SelectedIndex = (int)FileTest.Absent;
        Field<TextBox>("ProjectExpected").Text = "含运费";
        await ui.Press("添加条件");
        async Task Advise(bool shot = false)
        {
            await ui.Press("按历史选队");
            Field<ComboBox>("ProjectTeamSize").SelectedIndex = 1;
            await ui.Press("回测同人数方案");
            await ui.Until(() => Has("本次采用历史组") || ui.Text("保留原名单"));
            if (shot) await ui.Shot("team-choice-zh", 990, 760);
            Check(Has("本次采用历史组") && ui.Text("8/8") && ui.Text("5/8") && runner.Calls.IsEmpty,
                "desktop replay compares equal-sized teams before any new calls");
            await ui.Press("本次采用历史组");
        }
        await Advise(true);
        Check(Has("撤销选队") && ui.Text("最多 2 次调用") && ui.Text("Iris Works、Cedar Studio"), "applying a team affects only this project and its call cap");
        await ui.Press("撤销选队");
        Check(!Has("撤销选队") && ui.Text("最多 3 次调用"), "undo restores the original team before any submission");
        await Advise();
        var limit = Field<ComboBox>("ProjectBudget");
        int index = limit.SelectedIndex;
        limit.SelectedIndex = 0;
        Check(!Has("撤销选队") && ui.Text("恢复原名单"), "changing the time limit invalidates an applied suggestion");
        limit.SelectedIndex = index;
        await Advise();
        await ui.Press("核对发送范围");
        Check(ui.Text("已采用历史建议") && Has("发送并验收") && runner.Calls.IsEmpty, "sending still requires review after historical selection");
        await ui.Press("发送并验收");
        await ui.Until(() => Has("竞技场对比"));
        var chosen = store.Load().Single(r => r.Project?.Decision != null);
        Check(runner.Calls.Count == 2 && runner.Calls.Select(r => r.Agent.Id).Order().SequenceEqual(["b", "c"]) &&
            chosen.Done && chosen.Project!.Decision is { Hits: 8, Fixed: 5, Earlier: 8, Later: 8 } &&
            Store.Report(chosen).Contains("后续 8 项") && runner.Calls.All(c => !c.Prompt.Contains("Birch Lab")),
            "exactly two confirmed recipients run, with the decision retained in encrypted history and the report");
        await ui.Press("调用记录"); await ui.Press("能力档案");
        await ui.Until(() => ui.Text("项目首轮通过"));
        Check(ui.Text("实际返工") && ui.Text("已写回"), "member cards expose local project quality separately from receipt success");
        await ui.Shot("team-profile-zh", 1100, 820);
        settings.Chinese = false;
        shell = new Workbench(store, settings, runner);
        await ui.Layout();
        await ui.Press("Call log"); await ui.Press("Member profiles");
        await ui.Until(() => ui.Text("Project first passes"));
        Check(ui.Text("Ungraded") && runner.Calls.Count == 2, "the compact English profile reads previous decisions without re-executing");
        await ui.Shot("team-profile-en", 880, 570);
        Zh = true;
    }
}
