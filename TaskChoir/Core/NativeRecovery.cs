using static TaskChoir.Words;

namespace TaskChoir;

internal sealed record NativeAnswer(string CallId, string PromptDigest, string TurnId, string Text);
internal sealed record AdoptedAnswer(string CallId, string TurnId, string Digest, DateTimeOffset AcceptedAt);

internal static class NativeRecovery
{
    internal static bool Eligible(Session run, Part part) =>
        run.Storage == HistoryMode.Plain && !run.Offline && !run.Probe && !run.Active && run.Parts.Contains(part) &&
        part.Status is Step.Cancelled or Step.Failed && part.Adopted == null &&
        part.Latest is { Adapter: Adapter.Codex, End: CallEnd.Interrupted or CallEnd.Cancelled or CallEnd.Failed,
            KeepNative: true, PromptDigest: not null, Submitted: not null } f &&
        f.Attempt == part.Attempt && Guid.TryParseExact(f.SessionId, "D", out _);

    internal static bool Matches(Session run, Part part, NativeAnswer candidate)
    {
        if (!Eligible(run, part) || part.Latest is not { } f || f.Id != candidate.CallId ||
            f.PromptDigest != candidate.PromptDigest || f.TurnId != null && f.TurnId != candidate.TurnId ||
            string.IsNullOrWhiteSpace(candidate.TurnId) || string.IsNullOrWhiteSpace(candidate.Text) ||
            candidate.Text.Length > TextLimits.Answer) return false;
        try { return CallFacts.Digest(Conductor.BuildPrompt(run, part, part.Calls[^1].Shared)) == f.PromptDigest; }
        catch (InvalidOperationException) { return false; }
    }

    internal static void Accept(Session run, Part part, NativeAnswer answer)
    {
        if (!Matches(run, part, answer))
            throw new InvalidOperationException(T("原任务或尝试不匹配，未采纳答复。", "The task or attempt no longer matches. No answer accepted."));
        // Keep the transport receipt immutable. It still describes what the
        // original process observed before interruption, not the later lookup.
        part.Adopted = new(answer.CallId, answer.TurnId, CallFacts.Digest(answer.Text), DateTimeOffset.UtcNow);
        part.Answer = answer.Text;
        part.Status = Step.Done;
        part.Error = "";
        if (run.Coordinator != null)
        {
            Director.Advance(run);
            return;
        }
        foreach (var p in run.Parts.Where(p => p.Calls.Count == 0 &&
            (p.Status == Step.Skipped || p.Status == Step.Cancelled && p.QueuedAtExit)))
        {
            var sources = Conductor.Sources(run, p);
            if (!sources.Contains(part) || sources.Any(s => s.Status is not (Step.Done or Step.Waiting))) continue;
            p.Status = Step.Waiting;
            p.QueuedAtExit = false;
            p.Error = "";
        }
    }
}
