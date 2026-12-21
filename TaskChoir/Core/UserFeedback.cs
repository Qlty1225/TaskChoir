using System.Security.Cryptography;
using System.Text.Json;
using static TaskChoir.Words;

namespace TaskChoir;

internal enum Decision { Adopted, NeedsRevision, Rejected }
internal sealed record UserDecision(string Binding, Decision Value, DateTimeOffset At);

internal enum Preference { Pending, Chosen, Tie, Neither, Revealed }
internal sealed record Ballot(int Version, string[] Order, string Baseline, string Prompt, string Plan,
    Preference State = Preference.Pending, string? Chosen = null, DateTimeOffset? At = null, string? Evidence = null);

// Optional user notes are independent of call success and objective acceptance
// tests. A malformed or stale note never hides the underlying receipt or reply.
internal static class UserFeedback
{
    internal static string Caption(this Decision value) => value switch
    {
        Decision.Adopted => T("采纳", "Adopted"),
        Decision.NeedsRevision => T("需修改", "Needs revision"),
        _ => T("未采纳", "Rejected")
    };

    internal static string Caption(this Preference value) => value switch
    {
        Preference.Chosen => T("已选出偏好", "Preference recorded"),
        Preference.Tie => T("不分高下", "Tie"),
        Preference.Neither => T("均不合适", "None suitable"),
        Preference.Revealed => T("已揭晓，未计票", "Revealed without a vote"),
        _ => T("尚未盲选", "Awaiting blind review")
    };

    private static TData? Read<TData>(JsonElement? saved) where TData : class
    {
        if (saved is not { ValueKind: JsonValueKind.Object } item) return null;
        try { return item.Deserialize<TData>(Store.Compact); }
        catch (JsonException) { return null; }
    }

    private static string Hash<TData>(TData data) => CallFacts.Digest(JsonSerializer.Serialize(data, Store.Compact));

    private static bool CurrentAnswer(Session run, Part part) => !run.Offline && !run.Probe &&
        run.Parts.Contains(part) && part.Status == Step.Done && part.Adopted == null &&
        part.Latest is { HasReply: true, Valid: true } call && !string.IsNullOrWhiteSpace(part.Answer) &&
        call.AnswerDigest == CallFacts.Digest(part.Answer);

    internal static string Receipt(Part part)
    {
        var f = part.Latest!;
        var original = Hash(new { part.Id, part.AgentId, part.Phase, part.Role, Call = f.Id, f.Started, f.Finished,
            f.Adapter, f.Target, f.Client, f.ClientVersion, f.RequestedModel, f.ReportedModel, f.ModelSource,
            f.ModelVersion, f.Waiting, f.AnswerDigest, f.PromptDigest });
        var route = f.RouteDigest == null ? original : Hash(new { original, f.RouteDigest });
        return f.RequestedEffort == null && f.SessionEffort == null && f.ReportedEffort == null ? route :
            Hash(new { route, f.RequestedEffort, f.SessionEffort, f.ReportedEffort });
    }

    private static string Binding(Session run, Part part, Decision value, DateTimeOffset at) =>
        Hash(new { run.Id, run.Text, Call = Receipt(part), value, at });

    internal static bool Rateable(Session run, Part part) =>
        !run.Active && !run.InQueue && CurrentAnswer(run, part) && BallotFor(run)?.State != Preference.Pending;

    internal static UserDecision? Rating(Session run, Part part)
    {
        if (Read<UserDecision>(part.Evaluation) is not { } rating || rating.At == default ||
            !Enum.IsDefined(rating.Value) || !CurrentAnswer(run, part) ||
            Binding(run, part, rating.Value, rating.At) != rating.Binding) return null;
        return rating;
    }

    internal static void Rate(Session run, Part part, Decision? value)
    {
        if (!Rateable(run, part) || value is { } chosen && !Enum.IsDefined(chosen))
            throw new InvalidOperationException(T("当前答复与回执不符或尚未揭晓。", "This reply is not verified or has not been revealed."));
        var at = DateTimeOffset.UtcNow;
        part.Evaluation = value is { } v
            ? JsonSerializer.SerializeToElement(new UserDecision(Binding(run, part, v, at), v, at), Store.Compact)
            : null;
    }

    private static bool SameAssignment(Session run) =>
        !run.Offline && !run.Probe && run.Revision == null && run.Coordinator == null && run.Project == null && run.Flow == Flow.Parallel && run.Parts.Count is >= 2 and <= 6 &&
        run.Parts.All(p => p.Phase == Phase.Work && p.Role == run.Parts[0].Role) &&
        run.Parts.Select(p => p.AgentId).Distinct().Count() == run.Parts.Count &&
        run.Parts.Select(p => p.Id).Distinct().Count() == run.Parts.Count;

    internal static bool CanPrepare(Session run) => run.Comparison == null && !run.InQueue &&
        SameAssignment(run) && run.Parts.All(p => p.Status == Step.Queued && p.Calls.Count == 0 && p.Evaluation == null);

    private static string Plan(Session run, string[] order, string prompt) =>
        Hash(new { run.Id, run.Created, run.Folder, prompt, order, Participants = run.Parts.Select(p => new { p.Id, p.AgentId }) });

    internal static void Prepare(Session run)
    {
        if (!CanPrepare(run))
            throw new InvalidOperationException(T("请用相同分工、新的并行任务进行盲选。", "Use a new parallel session with identical roles for blind review."));
        string[] order = run.Parts.Select(p => p.Id).ToArray();
        RandomNumberGenerator.Shuffle(order.AsSpan());
        string prompt = CallFacts.Digest(Conductor.BuildPrompt(run, run.Parts[0]));
        var item = new Ballot(1, order, run.Parts[0].Id, prompt, Plan(run, order, prompt));
        run.Comparison = JsonSerializer.SerializeToElement(item, Store.Compact);
    }

    private static bool Complete(Session run, Ballot ballot) =>
        !run.Active && !run.InQueue && run.Done && run.Parts.All(p => p.Calls.Count == 1 &&
            p.Latest is { Attempt: 1 } f && f.PromptDigest == ballot.Prompt && CurrentAnswer(run, p)) &&
        run.Parts.Select(p => p.Latest!.Id).Distinct().Count() == run.Parts.Count;

    private static string Evidence(Session run, Ballot item) =>
        Hash(new { item.Plan, item.State, item.Chosen, item.At, Results = run.Parts.Select(Receipt) });

    internal static Ballot? BallotFor(Session run)
    {
        if (Read<Ballot>(run.Comparison) is not { Version: 1, Order: not null } item ||
            !SameAssignment(run) || !Enum.IsDefined(item.State) || item.Baseline != run.Parts[0].Id ||
            item.Order.Length != run.Parts.Count || !run.Parts.Select(p => p.Id).ToHashSet().SetEquals(item.Order) ||
            item.Prompt != CallFacts.Digest(Conductor.ComposePrompt(run, run.Parts[0], null)) ||
            item.Plan != Plan(run, item.Order, item.Prompt)) return null;
        if (item.State is Preference.Pending or Preference.Revealed)
            return item.Chosen == null && item.Evidence == null && item.At == null ? item : null;
        if (item.At == null || item.At == default(DateTimeOffset) ||
            (item.State == Preference.Chosen ? item.Chosen == null || !item.Order.Contains(item.Chosen) : item.Chosen != null) ||
            !Complete(run, item) || item.Evidence != Evidence(run, item)) return null;
        return item;
    }

    internal static bool CanVote(Session run) => BallotFor(run) is { State: Preference.Pending } ballot &&
        Complete(run, ballot) && run.Parts.All(p => p.Evaluation == null);

    internal static void Choose(Session run, Preference state, string? chosen = null)
    {
        if (BallotFor(run) is not { State: Preference.Pending } item || !CanVote(run) ||
            state is not (Preference.Chosen or Preference.Tie or Preference.Neither) ||
            (state == Preference.Chosen ? chosen == null || !item.Order.Contains(chosen) : chosen != null))
            throw new InvalidOperationException(T("本轮不符合盲选条件。", "These results are not eligible for blind review."));
        item = item with { State = state, Chosen = chosen, At = DateTimeOffset.UtcNow };
        run.Comparison = JsonSerializer.SerializeToElement(item with { Evidence = Evidence(run, item) }, Store.Compact);
    }

    internal static void Reveal(Session run)
    {
        if (BallotFor(run) is not { } item) throw new InvalidOperationException(T("盲选记录无法核验。", "Invalid blind review."));
        run.Comparison = JsonSerializer.SerializeToElement(item with
            { State = Preference.Revealed, Chosen = null, At = null, Evidence = null }, Store.Compact);
    }

    internal static string Summary(Session run, Ballot ballot)
    {
        if (ballot is not { State: Preference.Chosen, Chosen: { } id }) return ballot.State.Caption();
        var part = run.Parts.Single(p => p.Id == id);
        char letter = (char)('A' + Array.IndexOf(ballot.Order, id));
        return T($"盲选偏好 {letter} · {part.Name}", $"Blind preference {letter} · {part.Name}");
    }
}
