using System.IO;
using System.Text.Json;
using static TaskChoir.Words;

namespace TaskChoir.Tests;

internal static partial class Checks
{
    private const string CollaborationBrief = "synthetic brief TC-PAGE-LAB-1";
    private const string Feedback = "Revise only your patch after independent checks failed";
    private const int DeadlineSeconds = 12, ReworkBudget = 1;
    private sealed class IsolatedRunner(string members) : IRunner
    {
        private readonly AgentRunner runner = new();
        public Task<Output> Run(Request request, CancellationToken stop)
        {
            if (request.Agent.Id is not ("A" or "B") || request.Agent.Location != Path.Combine(AppContext.BaseDirectory, "TaskChoir.Tests.exe"))
                throw new InvalidOperationException("Unexpected participant.");
            return runner.Run(request with { Folder = Path.Combine(members, request.Agent.Id) }, stop);
        }
    }

    // Called only by the child CLI fixture. Each member observes a fresh
    // read-only copy of the original and the same prompt. The second strategy
    // overfits the sample size on its first turn to exercise a genuine failure.
    private static string CandidatePatch(string request)
    {
        var work = new DirectoryInfo(Environment.CurrentDirectory);
        if (work.Name is not ("A" or "B") || work.Parent?.Name != "members" || work.Parent.Parent?.Name != "collaboration" ||
            work.Parent.Parent.Parent?.Name.StartsWith("taskchoir-tests-") != true) throw new InvalidOperationException();
        var contract = new PageContract(20);
        if (work.EnumerateFiles().Single().Name != "Pagination.cs" || File.ReadAllText("Pagination.cs") != contract.Source ||
            !request.Contains(contract.SourceHash) || !request.Contains("\"contributions\":[]") ||
            !request.Contains(contract.SuiteHash)) throw new InvalidDataException();
        return PageTrial.Propose(contract, work.Name, request.Contains(Feedback) && request.Contains("changed-size")
            ? ["changed-size"] : []);
    }

    private sealed record ExperimentAttempt(string Participant, int Round, string Patch, int WorkerPid, long WorkerMs,
        string PromptHash, string AnswerHash, JudgeEvidence Judge);

    private static async Task CheckCollaboration()
    {
        Zh = false;
        var contract = new PageContract(20);
        var root = Directory.CreateDirectory(Path.Combine(sandbox, "collaboration")).FullName;
        var members = Directory.CreateDirectory(Path.Combine(root, "members")).FullName;
        var sample = Path.Combine(root, "Pagination.cs");
        File.WriteAllText(sample, contract.Source);
        // Freeze the source and the acceptance suite before starting workers.
        var frozen = JsonSerializer.Serialize(new { contract.SourceHash, contract.SuiteHash, contract.Cases, DeadlineSeconds, ReworkBudget }, Store.Compact);
        var planFile = Path.Combine(root, "plan.json");
        File.WriteAllText(planFile, frozen);
        var baseline = await CompileAndCheck(contract, PageChange.Original, root);
        Check(baseline.Exit == 10 && baseline.Failures.Contains("second") &&
            baseline.Cases.Single(c => c.Id == "second").Actual.Intersect(Enumerable.Range(1, 20)).Count() == 19,
            "the independent compiled baseline reproduces 19 overlapping IDs before either worker runs");
        var host = Path.Combine(AppContext.BaseDirectory, "TaskChoir.Tests.exe");
        var roster = new[] { "A", "B" }.Select(id => new Agent { Id = id, Name = id, Kind = Adapter.Codex, Location = host }).ToList();
        foreach (var a in roster)
        {
            var dir = Directory.CreateDirectory(Path.Combine(members, a.Id)).FullName;
            File.Copy(sample, Path.Combine(dir, "Pagination.cs"));
        }
        var prompt = $"{CollaborationBrief}\n{PaginationDemo.Brief(false)}\nSource {contract.SourceHash}\nLocked suite {contract.SuiteHash}";
        var evidence = new List<ExperimentAttempt>();
        var runner = new IsolatedRunner(members);
        async Task<Session> Submit(List<Agent> participants, string brief)
        {
            var session = Conductor.Create(brief, root, Flow.Parallel, 2,
                participants.Select(a => new Seat(a.Id, "Return the one-line pagination edit only.")).ToList(),
                "", participants, true, HistoryMode.Temporary);
            await new Conductor(runner, TimeSpan.FromSeconds(DeadlineSeconds)).Execute(session, participants);
            if (!session.Done || session.Parts.Any(p => p.Calls.Count != 1 || p.Latest is not
                { ProcessId: > 0, HasReply: true, ExitCode: 0, KeepNative: false, ReportedModel: null }))
                throw new InvalidDataException("The read-only fixture did not finish. " + string.Join(" ", session.Parts.Select(p => p.Error)));
            return session;
        }
        async Task Evaluate(Session session, int round)
        {
            foreach (var part in session.Parts)
            {
                var trace = part.Latest!;
                var edit = contract.Identify(part.Answer);
                if (edit == PageChange.Original || trace.AnswerDigest != CallFacts.Digest(part.Answer) ||
                    trace.PromptDigest != CallFacts.Digest(Conductor.BuildPrompt(session, part)))
                    throw new InvalidDataException("Source or receipt did not match.");
                var result = await CompileAndCheck(contract, edit, root);
                evidence.Add(new(part.AgentId, round, part.Answer, trace.ProcessId!.Value, part.Millis,
                    trace.PromptDigest!, trace.AnswerDigest, result));
                Console.WriteLine($"Member {part.AgentId}, round {round}, {result.Passed}/{result.Cases.Length} passed, compiler and judge {result.Milliseconds} ms, worker {part.Millis} ms.");
            }
        }
        var first = await Submit(roster, prompt);
        Check(first.Parts.Select(p => p.Latest!.PromptDigest).Distinct().Count() == 1 &&
              first.Parts.Select(p => p.Latest!.ProcessId).Distinct().Count() == 2 && first.Parts.Select(p => p.Answer).Distinct().Count() == 2,
            "two independent processes receive the same read-only prompt and return distinct patches");
        await Evaluate(first, 1);
        var firstWinner = evidence.Single(r => r.Judge.Exit == 0);
        var initial = evidence.Single(r => r.Judge.Exit != 0);
        Check(firstWinner.Participant == "A" && initial.Participant == "B" && initial.Judge.Failures.Contains("changed-size"),
            "a plausible but hard-coded edit fails independent size changes despite its successful transport receipt");
        var rework = await Submit([roster.Single(a => a.Id == initial.Participant)],
            prompt + "\n" + Feedback + "\n" + string.Join(", ", initial.Judge.Failures));
        await Evaluate(rework, 2);
        Check(evidence.Count == 3 && evidence.Last().Judge.Exit == 0 && evidence.Count(r => r.Participant == "A") == 1 &&
            evidence.GroupBy(r => r.Participant).All(group => group.Count() <= 1 + ReworkBudget) &&
            !Conductor.BuildPrompt(rework, rework.Parts.Single()).Contains(firstWinner.Patch),
            "only the failed member reworks once and passes the same checks without observing the other solution");
        Check(File.ReadAllText(planFile) == frozen && File.ReadAllText(sample) == contract.Source &&
              roster.All(a => File.ReadAllText(Path.Combine(members, a.Id, "Pagination.cs")) == contract.Source &&
                  Directory.GetFileSystemEntries(Path.Combine(members, a.Id)).Length == 1),
            "the locked plan and both independent working copies remain unchanged");
        var report = new
        {
            Schema = 1, Exercise = "TC-PAGE-LAB-1", Application = App.ProductVersion,
            Simulated = true, ProviderCalls = 0, ProviderCost = (decimal?)null, DeadlineSeconds, ReworkBudget,
            Permission = "read-only synthetic inputs", contract.Source, contract.SourceHash, contract.SuiteHash,
            JudgeHash = CallFacts.Digest(JudgeProgram), contract.Cases, Baseline = baseline, Attempts = evidence,
            FirstPassWinner = firstWinner.Participant, Retried = initial.Participant
        };
        Console.WriteLine(JsonSerializer.Serialize(report, Store.Compact));
        Console.WriteLine("PASS   offline collaboration checked with separately compiled C# results");
    }
}
