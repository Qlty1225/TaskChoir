using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using static TaskChoir.Words;

namespace TaskChoir.Tests;

internal static partial class Checks
{
    private static async Task TestLongAnswers()
    {
        Zh = false;
        var sample = new string('a', TextLimits.Page - 1) + "🙂" + new string('b', TextLimits.Page - 3) +
            "\r\n" + new string('中', 30_000);
        var pieces = TextLimits.Pages(sample).ToArray();
        Check(string.Concat(pieces.Select(p => sample.Substring(p.Start, p.Length))) == sample &&
            pieces.All(p => p.Length <= TextLimits.Page && TextLimits.Boundary(sample, p.Start)) &&
            pieces[0].Length == TextLimits.Page - 1 && pieces[1].Length == TextLimits.Page - 1,
            "paged text round-trips without splitting a surrogate pair or CRLF");
        var host = Path.Combine(AppContext.BaseDirectory, "TaskChoir.Tests.exe");
        Agent[] clients = [
            new() { Id = "long-cli", Name = "CLI", Kind = Adapter.Codex, Location = host },
            new() { Id = "long-acp", Name = "ACP", Kind = Adapter.Acp, Location = host, Arguments = "--acp" }
        ];
        var native = Conductor.Create("synthetic brief long-answer", sandbox, Flow.Parallel, 2,
            [new("long-cli"), new("long-acp")], "", clients, true, HistoryMode.Temporary);
        await new Conductor(new AgentRunner(), TimeSpan.FromSeconds(15)).Execute(native, clients);
        Check(native.Done && native.Parts.All(p => p.Answer.Length == 73008 && p.Answer.EndsWith(" end") &&
            p.Latest is { HasReply: true } f && f.AnswerDigest == CallFacts.Digest(p.Answer) && p.Unfinished == null),
            "CLI and ACP pipes both preserve 73,008 complete characters and their verified digests");

        var agents = Enumerable.Range(1, 6).Select(i => A("source" + i)).ToList();
        Session Create(int count, string final, Flow mode = Flow.Parallel) =>
            Conductor.Create("Check full-length handoffs", sandbox, mode, count, agents.Take(count).Select(a => new Seat(a.Id)).ToList(),
                final, agents, true, HistoryMode.Encrypted);
        var huge = Create(1, "");
        var oversized = new Fixture((_, _) => Task.FromResult(new Output(new string('x', TextLimits.Answer + 1))));
        await new Conductor(oversized, TimeSpan.FromSeconds(10)).Execute(huge, agents);
        Check(huge.Parts[0] is { Status: Step.Failed, Answer.Length: 0, Latest.AnswerDigest: null } &&
            huge.Parts[0].Error.Contains("180,000"), "an oversized result stays failed without publishing a truncated answer");

        static async Task Denied(Task task, string message)
        {
            try { await task; }
            catch (InvalidOperationException) { Check(true, message); return; }
            throw new Exception("unexpected approval");
        }
        var aggregate = Create(5, "source1");
        var fixture = new Fixture((req, _) => Task.FromResult(new Output(req.Prompt.Contains("contributions\":[]")
            ? new string('z', 50_000) : "combined")));
        var engine = new Conductor(fixture, TimeSpan.FromSeconds(10));
        await engine.Execute(aggregate, agents);
        var final = aggregate.Parts[^1];
        var all = aggregate.Parts.Take(5).Select(p => AnswerSlice.From(p, 0, p.Answer.Length)).ToArray();
        Check(final.Status == Step.Waiting && fixture.Calls.Count == 5 &&
            Conductor.BuildPrompt(aggregate, final, all).Length > TextLimits.AutoPrompt,
            "five individually small answers trigger a hold when the actual combined prompt exceeds 240,000");
        await Denied(engine.Execute(aggregate, agents, approved: [final]), "a long handoff needs an explicit scope before approval");
        Check(final.Status == Step.Waiting && final.Calls.Count == 0, "a rejected scope keeps all steps and receipts unchanged");
        await engine.Execute(aggregate, agents, approved: [final], selection: all);
        Check(aggregate.Done && final.Answer == "combined" && final.Calls.Single().Shared!.Length == 5 &&
            fixture.Calls.Count == 6 && fixture.Calls.Last().Prompt.Length > TextLimits.AutoPrompt,
            "only a reviewed scope may exceed the old automatic prompt limit");

        var many = Create(6, "source1");
        int counter = 0;
        var limit = new Fixture((req, _) =>
        {
            if (Interlocked.Increment(ref counter) <= 6)
                return Task.FromResult(new Output(req.Agent.Id + new string('汉', TextLimits.Answer - req.Agent.Id.Length)));
            if (counter == 7) throw new InvalidDataException("synthetic rejection");
            return Task.FromResult(new Output("ok"));
        });
        var coordinator = new Conductor(limit, TimeSpan.FromSeconds(10));
        await coordinator.Execute(many, agents);
        var target = many.Parts[^1];
        var full = many.Parts.Take(6).Select(p => AnswerSlice.From(p, 0, p.Answer.Length)).ToArray();
        await Denied(coordinator.Execute(many, agents, approved: [target], selection: full),
            "a prompt above one million characters is refused before a transport call");
        var selected = AnswerSlice.From(many.Parts[1], 0, 25);
        await Denied(coordinator.Execute(many, agents, approved: [target], selection: [selected, selected]),
            "duplicate source ranges fail closed");
        await Denied(coordinator.Execute(many, agents, approved: [target], selection: [selected with { Digest = "different" }]),
            "even a valid range must match the full source digest");
        await Denied(coordinator.Execute(many, agents, approved: [target], selection: [selected with { Start = int.MaxValue }]),
            "out-of-range offsets cannot reach any client");
        Check(target.Status == Step.Waiting && limit.Calls.Count == 6 && target.Calls.Count == 0 &&
            many.Parts.Take(6).All(p => p.Answer.Length == TextLimits.Answer), "maximum-length answers stay whole while final synthesis is on hold");
        await coordinator.Execute(many, agents, approved: [target], selection: [selected]);
        Check(target.Status == Step.Failed && target.Calls.Count == 1 && limit.Calls.Last().Prompt.Contains("source2") &&
            !limit.Calls.Last().Prompt.Contains("source3"), "only the chosen material is included even when the recipient fails");
        await coordinator.Execute(many, agents, retry: target);
        Check(many.Done && limit.Calls.Count == 8 && limit.Calls.TakeLast(2).Select(c => c.Prompt).Distinct().Count() == 1 &&
            target.Calls.All(c => c.Shared!.Single() == selected), "a retry without a new selection reuses the original range without widening it");
        var store = new Store(Path.Combine(sandbox, "big-reply"));
        store.Write(many);
        var read = new HistoryCatalog(store).Open(many.Id);
        var trace = read.Parts[^1].Calls[0];
        Check(CallFacts.Digest(Conductor.BuildPrompt(read, read.Parts[^1], trace.Shared)) == trace.Data.PromptDigest &&
            read.Parts[1].Answer.Length == TextLimits.Answer, "encrypted reload reconstructs the exact earlier attempt from offsets and original text");
        read.Parts[1].Answer += "changed";
        Reject(() => Conductor.BuildPrompt(read, read.Parts[^1], trace.Shared), "a changed source cannot reconstruct an earlier handoff as valid");
        await TestLongDesktop(agents, Create(2, "", Flow.Relay));

        var large = Create(6, "source1", Flow.Review);
        foreach (var part in large.Parts) { part.Status = Step.Done; part.Answer = new string('答', TextLimits.Answer); }
        store.Write(large);
        string path = Path.Combine(store.History, large.Id + ".json");
        var archive = new HistoryCatalog(store);
        Check(new FileInfo(path).Length > 8 * 1024 * 1024 && new FileInfo(path).Length < TextLimits.RecordBytes &&
            archive.UsingIndex && archive.Count == 2 && archive.Open(large.Id).Parts.All(p => p.Answer.Length == TextLimits.Answer),
            "a 13-part encrypted multilingual record larger than 8 MiB is paged, opened and recovered intact");
        var tooLarge = Create(1, "");
        tooLarge.Storage = HistoryMode.Plain;
        var one = tooLarge.Parts.Single();
        one.Status = Step.Done;
        one.Answer = "previous";
        store.Write(tooLarge);
        var original = Path.Combine(store.History, tooLarge.Id + ".json");
        var before = File.ReadAllBytes(original);
        var queue = new SessionQueue(store, fixture);
        // Escaped control characters expand sixfold in the serialized envelope.
        one.Answer = new string('\u001E', TextLimits.RecordBytes / 6 + 1);
        Check(!queue.Save(tooLarge) && tooLarge.SaveFailed && tooLarge.RecordTooLarge &&
            File.ReadAllBytes(original).SequenceEqual(before) &&
            !Directory.EnumerateFiles(store.History, "*.tmp").Any() &&
            Store.ReadSession(store.History, tooLarge.Id).Parts.Single().Answer == "previous",
            "oversized JSON reports the size limit without replacing the last readable record or leaving a temp file");
        one.Answer = "smaller";
        Check(queue.Save(tooLarge) && !tooLarge.SaveFailed && !tooLarge.RecordTooLarge &&
            Store.ReadSession(store.History, tooLarge.Id).Parts.Single().Answer == "smaller",
            "a later valid save clears both unsaved and size warnings");
    }
}
