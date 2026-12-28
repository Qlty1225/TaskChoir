using System.IO;
using System.Text.Json;
using System.Windows.Controls;

namespace TaskChoir.Tests;

internal static partial class Checks
{
    private static async Task TestNativeRecovery()
    {
        var home = Path.Combine(sandbox, "completion-home");
        var root = new Store(Path.Combine(sandbox, "completion-store"));
        var before = Environment.GetEnvironmentVariable("CODEX_HOME");
        try
        {
            Environment.SetEnvironmentVariable("CODEX_HOME", home);
            var cli = new Agent { Name = "CLI", Kind = Adapter.Codex, Location = Path.Combine(AppContext.BaseDirectory, "TaskChoir.Tests.exe") };
            var review = A("review");
            var agents = new List<Agent> { cli, review };
            var job = Conductor.Create("核对中断任务", root.Workspace, Flow.Relay, 1,
                [new(cli.Id), new(review.Id)], "", agents, true);
            var source = job.Parts[0];
            string prompt = Conductor.BuildPrompt(job, source);
            var trace = CallTrace.Begin(cli, 1, true, prompt);
            var id = Guid.NewGuid().ToString("D");
            trace.Data = trace.Data with { SessionId = id, Submitted = trace.Data.Started, TurnId = "original" };
            source.Calls.Add(trace);
            source.Status = Step.Running;
            // Keep a legacy control next to the current queue checkpoint.
            // The old process may have dispatched work after its last save.
            root.Write(job);
            var legacy = root.Load().Single();
            job.CheckpointBeforeSend = true;
            root.Write(job);
            var file = Path.Combine(root.History, job.Id + ".json");
            var initialBytes = File.ReadAllBytes(file);
            var loaded = root.Load().Single();
            var part = loaded.Parts[0];
            var f = part.Latest!;
            var folder = Directory.CreateDirectory(Path.Combine(home, "sessions", f.Started.LocalDateTime
                .ToString("yyyy/MM/dd", System.Globalization.CultureInfo.InvariantCulture)));
            string path = Path.Combine(folder.FullName, "rollout-final-" + id + ".jsonl");
            string Event(object payload) => JsonSerializer.Serialize(new { type = "event_msg", payload });
            string Completion(string answer, string turn = "original") => Event(new { type = "task_complete", turn_id = turn, last_agent_message = answer });
            void Write(params string[] ending) => File.WriteAllLines(path, [
                JsonSerializer.Serialize(new { type = "session_meta", payload = new { id } }),
                Event(new { type = "task_started", turn_id = "original" }),
                Event(new { type = "user_message", message = prompt + "\r\n" }),
                Event(new { type = "agent_message", message = "partial only" }),
                .. ending
            ]);
            Write();
            Check(NativeRecovery.Eligible(loaded, part) && CodexRecord.ReadCompletion(f) == null &&
                CodexRecord.ReadFragment(f)?.Text == "partial only", "a visible fragment is never sufficient for completion recovery");
            Write(Event(new { type = "turn_aborted" }), Completion("after abort"));
            Check(CodexRecord.ReadCompletion(f) == null, "an aborted turn cannot take an answer from a subsequent event");
            Write(Completion("different turn", "later"));
            Check(CodexRecord.ReadCompletion(f) == null, "a conflicting completion turn ID blocks adoption");
            Write(Completion(new string('x', 60_001)));
            Check(CodexRecord.ReadCompletion(f)?.Text.Length == 60_001, "a completed native reply can be longer than a live preview");
            Write(Completion(new string('x', TextLimits.Answer + 1)));
            Check(CodexRecord.ReadCompletion(f) == null, "oversized native text stays outside the final answer");
            Write(Completion("accepted final"), Completion("later final", "later"));
            var result = CodexRecord.ReadCompletion(f)!;
            Check(result.Text == "accepted final" && NativeRecovery.Matches(loaded, part, result) &&
                CodexRecord.ReadCompletion(f with { PromptDigest = CallFacts.Digest("other") }) == null &&
                CodexRecord.ReadCompletion(f with { KeepNative = false }) == null &&
                CodexRecord.ReadCompletion(f with { TurnId = "another" }) == null &&
                CodexRecord.ReadCompletion(f with { Submitted = null }) == null &&
                CodexRecord.ReadCompletion(f with { End = CallEnd.Completed }) == null,
                "completion must match the original first turn, digest, retention and submission evidence");
            Reject(() => NativeRecovery.Accept(loaded, part, result with { CallId = "old-attempt" }), "a stale completion cannot be accepted over another attempt");
            NativeRecovery.Accept(legacy, legacy.Parts[0], result);
            Check(legacy.Parts[0].Adopted?.TurnId == "original" &&
                legacy.Parts[1] is { Status: Step.Cancelled, SubmissionUncertain: true, QueuedAtExit: false } &&
                Conductor.ReadyHandoffs(legacy).Count == 0,
                "adoption does not offer an unverified legacy request as an unsent handoff");
            loaded.Storage = HistoryMode.Encrypted;
            Check(!NativeRecovery.Eligible(loaded, part), "an encrypted history never authorizes native answer adoption");
            var fixture = new Fixture();
            var settings = new Settings { Chinese = true, Agents = agents };
            var shell = new Workbench(root, settings, fixture);
            var ui = new DesktopView(() => shell);
            await ui.Layout();
            await ui.Press("核对中断任务");
            await ui.Press("核对原生最终答复");
            await ui.Until(() => ui.Text("采纳此答复"));
            Check(Walk<TextBox>(shell).Single(t => t.Name == "RecoveredAnswer") is { IsReadOnly: true, Text: "accepted final" } &&
                fixture.Calls.IsEmpty, "the desktop previews the matched final answer without an outbound call");
            await ui.Press("取消");
            Check(File.ReadAllBytes(file).SequenceEqual(initialBytes) && fixture.Calls.IsEmpty, "cancelling reconciliation preserves the original bytes");
            await ui.Press("核对原生最终答复");
            await ui.Until(() => ui.Text("采纳此答复"));
            await ui.Press("采纳此答复");
            var accepted = root.Load().Single();
            Check(accepted.Parts[0] is { Answer: "accepted final", Status: Step.Done, Adopted.TurnId: "original", Latest.HasReply: false } &&
                accepted.Parts[0].Latest == f && accepted.Parts[1].Status == Step.Waiting && fixture.Calls.IsEmpty &&
                ui.Text("手动采纳的 Codex 原生答复") && Store.Report(accepted).Contains("手动采纳"),
                "accepting a completion keeps the interrupted receipt immutable and holds the unsent dependent");
            Reject(() => NativeRecovery.Accept(accepted, accepted.Parts[0], result), "an adopted answer cannot be committed twice");
            await ui.Press("调用详情");
            Check(ui.Text("采纳答复 SHA-256") && ui.Text("中断前的观察"), "the receipt distinguishes accepted content from the transport record");
            await ui.Press("关闭");
            await ui.Press("检查并转交");
            Check(fixture.Calls.IsEmpty, "checking a recovered handoff sends no data");
            await ui.Press("确认转交");
            await ui.Until(() => ui.Text("2 / 2"));
            Check(root.Load().Single().Done && fixture.Calls.Count == 1 && fixture.Calls.Single().Agent.Id == review.Id &&
                fixture.Calls.Single().Prompt.Contains("accepted final") && !fixture.Calls.Single().Prompt.Contains("partial only"),
                "only the approved next member receives the final answer, without replaying the interrupted call");
        }
        finally { Environment.SetEnvironmentVariable("CODEX_HOME", before); }
    }
}
