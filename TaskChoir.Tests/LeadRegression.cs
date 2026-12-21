using System.IO;
using System.Text.Json;

namespace TaskChoir.Tests;

internal static partial class Checks
{
    private const string BundleBrief = "synthetic brief for coordinated delivery code and terms";
    private const string OldTerms = "Flat delivery fee 6";
    private const string Offer = "Free delivery from 100";
    private static string BundlePatch(string prompt, string[] args)
    {
        if (File.ReadAllText("Calculation.cs") != OriginalCode || File.ReadAllText("terms.txt") != OldTerms ||
            Directory.GetFiles(".").Length != 2 || !prompt.Contains(OriginalCode) || !prompt.Contains(OldTerms) ||
            prompt.Contains("CASE ") || prompt.Contains("APPCONTAINER") || prompt.Contains("Verify.exe"))
            throw new InvalidDataException();
        bool lead = args.Contains("bundle-lead");
        if (lead && prompt.Contains("\"jobs\""))
            return """{"jobs":[{"slot":1,"files":["Calculation.cs"],"task":"Fix price"},{"slot":2,"files":["terms.txt"],"task":"Update offer"}]}""";
        bool repair = prompt.Contains("\"issue\":\"Regression\"");
        if (lead && !repair && (!prompt.Contains("\"contributions\"") || !prompt.Contains(Offer))) throw new InvalidDataException();
        var edits = new List<object>();
        if (lead || args.Contains("bundle-code"))
            edits.Add(new { path = "Calculation.cs", old = "amount + 6", @new = repair ? RepairedCode : RepairedCode.Replace(">=", ">") });
        if (lead || args.Contains("bundle-text"))
            edits.Add(new { path = "terms.txt", old = OldTerms, @new = Offer });
        return JsonSerializer.Serialize(new { edits }, Store.Compact);
    }

    private static async Task TestLedRegression(string program)
    {
        var store = new Store(Path.Combine(sandbox, "led-compiler"));
        SourceFile[] files = [new SourceFile("Calculation.cs", "", false, true, "").WithText(OriginalCode),
            new SourceFile("terms.txt", "", false, true, "").WithText(OldTerms)];
        using var project = new ProjectCopy(files);
        var agents = new[] { "bundle-code", "bundle-text", "bundle-lead" }.Select(id =>
            new Agent { Id = id, Name = id, Kind = Adapter.Codex, Location = Path.Combine(AppContext.BaseDirectory, "TaskChoir.Tests.exe"), Model = id }).ToArray();
        var spec = VerifierSpec.Create(project.Folder, program, ["bundle"], 15);
        var run = ProjectRun.Create(BundleBrief, project.Folder, files, [new("Calculation.cs", FileTest.Contains, "100"),
            new("terms.txt", FileTest.Exact, Offer)], agents, 2, 20, true, HistoryMode.Encrypted, spec,
            lead: "bundle-lead", automatic: true);
        ProjectRun.Authorize(run, run.Parts, true);
        var queue = new SessionQueue(store, new AgentRunner());
        queue.Submit(run, agents, run.Project!.Budget);
        await queue.Completion.WaitAsync(TimeSpan.FromSeconds(100));
        run = Store.ReadSession(store.History, run.Id);
        Check(run.Done && run.Parts.Count == 5 && run.Parts.All(p => p.Latest is { ProcessId: > 0, HasReply: true, KeepNative: false }
            && RequirementVersion.Evidence(run, p)) && run.Parts.Take(3).All(p => p.Verification == null) &&
            run.Parts.Skip(1).Take(2).All(p => p.Proof?.Checks == "1" && !ProjectRun.Passed(run, p)),
            "scoped CLI participants pass their own local checks and never run the combined verifier");
        var initial = run.Parts[3];
        var final = run.Parts[4];
        Check(initial.Proof?.Checks == "11" && initial.Verification?.State == VerificationState.Failed &&
            initial.Verification.Log.Contains("OFFER Free delivery from 100 TOTAL 106") && final.Verification?.State == VerificationState.Passed &&
            final.Verification.Log.Contains("OFFER Free delivery from 100 TOTAL 100") &&
            final.Phase == Phase.Refinement && ProjectRun.Passed(run, final),
            "a real cross-file test rejects the price/terms mismatch and rechecks only the repaired integration");
        var runs = new[] { run.Baseline!, initial.Verification!, final.Verification! };
        Check(runs.All(v => v.Log.Contains("APPCONTAINER") && v.Contract == spec.Binding() && v.Log.Split("CASE ").Length == 8) &&
            runs.Select(v => v.Process).Distinct().Count() == 3 && !Store.Report(run).Contains("OFFER Free delivery") &&
            !ProjectRun.Summary(run).Contains("3/2"), "one baseline plus two restricted integrations run 24 checks and keep output local");
        Reject(() => ProjectWrite.Preview(store, run, initial, false), "a cross-file regression failure overrides passing static tests");
        var reviewed = ProjectWrite.Preview(store, run, final, false);
        ProjectWrite.Commit(store, run, reviewed);
        Check(File.ReadAllText(Path.Combine(project.Folder, "terms.txt")) == Offer &&
            File.ReadAllText(Path.Combine(project.Folder, "Calculation.cs")).Contains(RepairedCode),
            "the observed working integration writes both files only after explicit preview");
        ProjectWrite.Commit(store, run, ProjectWrite.Preview(store, run, final, true));
        ProjectFiles.Verify(project.Folder, files);
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            LedSchema = 1, Simulated = true, ProviderCalls = 0, Application = typeof(ProjectRun).Assembly.GetName().Version!.ToString(3),
            Tool = spec.Digest, Contract = spec.Binding(), OriginalCode, OldTerms, Cap = run.Project!.Cap,
            Steps = run.Parts.Select(p => new
            {
                Agent = p.AgentId, Phase = p.Phase.ToString(), p.Role, Worker = p.Latest!.ProcessId,
                Budget = p.Latest.Waiting?.IntervalMs, Prompt = Conductor.BuildPrompt(run, p), p.Latest.PromptDigest,
                Reply = p.Answer, p.Latest.AnswerDigest, Checks = p.Proof?.Checks, Snapshot = p.Proof?.Snapshot
            }),
            Runs = runs.Select(v => new { v.Process, v.Contract, v.Snapshot, v.Log, v.Code, v.OutputHash })
        }, Store.Compact));
    }
}
