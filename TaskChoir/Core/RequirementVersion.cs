using System.IO;
using System.Text.Json;
using static TaskChoir.Words;

namespace TaskChoir;

internal enum ChangeCause { Reuse, Brief, Role, Requested, Dependency }

internal sealed record StepEdit(string Role, bool Rerun = false, RuleTest Test = RuleTest.Review, string Literal = "");
internal sealed record OriginalOutput(string SessionId, string PartId, string CallId, string Receipt);
internal sealed record VersionStep(string ParentPart, string Part, string OldRole, string OldAnswer, OriginalOutput Origin,
    int[] Used, ChangeCause Cause, RuleTest Test, string Literal)
{
    // Only compare answer text. Never submit this local assertion as an instruction.
    internal bool? Check(Part part) => part.Status != Step.Done || Test == RuleTest.Review ? null :
        part.Answer.Contains(Literal, StringComparison.Ordinal) == (Test == RuleTest.Require);
}
internal sealed record VersionPlan(int Format, int Number, string ParentId, string ParentDigest, string OldBrief,
    VersionStep[] Steps, string Binding)
{
    [System.Text.Json.Serialization.JsonIgnore]
    internal int Reused => Steps.Count(s => s.Cause == ChangeCause.Reuse);
}

// Each version is an ordinary, independent session. Part positions form a
// topological order. New part IDs prevent receipt/selection collisions. Only
// the result text and a reference to its origin travel across a reuse edge.
internal static partial class RequirementVersion
{
    internal static int Number(Session run) => run.Revision is { ValueKind: JsonValueKind.Object } item &&
        item.TryGetProperty(nameof(VersionPlan.Number), out var n) && n.ValueKind == JsonValueKind.Number &&
        n.TryGetInt32(out int number) && number is > 1 and < int.MaxValue ? number : 1;

    internal static bool Candidate(Session run) => run.Done && !run.InQueue && !run.SaveFailed && !run.Temporary &&
        !run.Offline && !run.Probe && run.Acceptance == null && run.Coordinator == null && run.Project == null && run.Repair == null &&
        (run.Comparison == null || UserFeedback.BallotFor(run) is { State: not Preference.Pending }) &&
        run.Parts.All(p => p.Adopted == null && (p.Latest?.HasReply == true || run.Revision != null && p.Calls.Count == 0));

    private static bool Shape(Session run)
    {
        var parts = run.Parts;
        var work = parts.TakeWhile(p => p.Phase == Phase.Work).ToArray();
        int count = work.Length;
        if (count is < 1 or > 6 || run.Flow != Flow.Parallel && count < 2 ||
            run.Limit < 1 || run.Limit > count || run.Flow == Flow.Relay && run.Limit != 1 ||
            work.Select(p => p.AgentId).Distinct().Count() != count ||
            !Guid.TryParseExact(run.Id, "N", out _) || run.Created == default ||
            run.Text.Length is < 1 or > TextLimits.Brief || string.IsNullOrWhiteSpace(run.Text) ||
            !Enum.IsDefined(run.Flow) || run.Storage is not (HistoryMode.Encrypted or HistoryMode.Plain) ||
            parts.Any(p => !Guid.TryParseExact(p.Id, "N", out _) || p.Role.Length > 2000) ||
            parts.Select(p => p.Id).Distinct().Count() != parts.Count)
            return false;
        if (run.Flow == Flow.Review)
        {
            foreach (var p in work)
                if (count == parts.Count || parts[count].Phase != Phase.Review || parts[count++].AgentId != p.AgentId)
                    return false;
        }
        return count == parts.Count || count + 1 == parts.Count && parts[count].Phase == Phase.Synthesis;
    }

    private static string Hash<TItem>(TItem value) => CallFacts.Digest(JsonSerializer.Serialize(value, Store.Compact));
    private static bool Digest(string? value) => value is { Length: 64 } && value.All(char.IsAsciiHexDigit);
    private static InvalidOperationException Invalid() => new(T(
        "版本、依赖或原始回执无法核对，请重新打开原任务。未提交新调用。",
        "The version, dependencies or original receipts could not be verified. Reopen the source. No new calls were submitted."));

    // Status, ratings and later calls may change independently of the frozen plan.
    private static string Bind(Session run, VersionPlan plan) => Hash(new
    {
        run.Id, run.Created, run.Text, run.Folder, run.Flow, run.Chinese, run.Limit, run.Storage, run.ConfirmHandoffs,
        Assignment = run.Parts.Select(p => new { p.Id, p.AgentId, p.Name, p.Role, p.Phase }),
        Plan = plan with { Binding = "" }
    });

    private static ChangeCause Cause(bool brief, bool role, bool requested, int[] used, VersionStep[] prior) =>
        brief ? ChangeCause.Brief : role ? ChangeCause.Role : requested ? ChangeCause.Requested :
        used.Any(j => prior[j].Cause != ChangeCause.Reuse) ? ChangeCause.Dependency : ChangeCause.Reuse;

    private static bool ValidCheck(RuleTest test, string? literal) => Enum.IsDefined(test) && (test == RuleTest.Review
        ? literal == "" : !string.IsNullOrWhiteSpace(literal) && literal.Length <= 240);

    internal static VersionPlan? Read(Session run)
    {
        if (run.Revision is not { ValueKind: JsonValueKind.Object } saved || run.Comparison != null ||
            !run.ConfirmHandoffs || run.Offline || run.Probe || run.Acceptance != null || !Shape(run)) return null;
        VersionPlan? plan;
        try { plan = saved.Deserialize<VersionPlan>(Store.Compact); }
        catch (JsonException) { return null; }
        if (plan is not { Format: 1, Number: > 1 and < int.MaxValue, Steps: { } steps } ||
            steps.Length != run.Parts.Count || !Guid.TryParseExact(plan.ParentId, "N", out _) ||
            plan.ParentId == run.Id || !Digest(plan.ParentDigest) || !Digest(plan.OldBrief) ||
            Bind(run, plan) != plan.Binding) return null;
        var seen = new HashSet<string>();
        bool changed = plan.OldBrief != CallFacts.Digest(run.Text);
        for (int i = 0; i < steps.Length; i++)
        {
            var p = run.Parts[i];
            var s = steps[i];
            if (s is not { Used: { } used, Origin: { } origin } || !Guid.TryParseExact(s.ParentPart, "N", out _) ||
                !seen.Add(s.ParentPart) || s.Part != p.Id || !Digest(s.OldRole) || !Digest(s.OldAnswer) ||
                !Guid.TryParseExact(origin.SessionId, "N", out _) || !Guid.TryParseExact(origin.PartId, "N", out _) ||
                !Guid.TryParseExact(origin.CallId, "N", out _) || !Digest(origin.Receipt) ||
                !ValidCheck(s.Test, s.Literal) || used.Length > i || used.Distinct().Count() != used.Length ||
                used.Any(j => j < 0 || j >= i || !Conductor.Sources(run, p).Contains(run.Parts[j])) ||
                s.Cause != Cause(changed, s.OldRole != CallFacts.Digest(p.Role), s.Cause == ChangeCause.Requested, used, steps))
                return null;
            if (s.Cause == ChangeCause.Reuse && (p.Status != Step.Done || string.IsNullOrWhiteSpace(p.Answer) ||
                p.Answer.Length > TextLimits.Answer || p.Calls.Count != 0 || p.Adopted != null || p.Checkpoint != null ||
                p.Unfinished != null || p.Evaluation != null || p.RuleChecks != null || p.Began != null ||
                p.InputTokens != 0 || p.OutputTokens != 0 || p.Millis != 0 || p.Model != "" ||
                p.Error != "" || s.OldAnswer != CallFacts.ReplyDigest(p))) return null;
        }
        return steps.All(s => s.Cause == ChangeCause.Reuse) ? null : plan;
    }

    // A checked excerpt is a narrower dependency than the whole structural
    // phase. An unchecked or changed excerpt fails reconstruction.
    private static int[] SourcesUsed(Session run, int i, VersionPlan? plan)
    {
        if (plan?.Steps[i] is { Cause: ChangeCause.Reuse } copied) return copied.Used;
        var p = run.Parts[i];
        var shared = p.Calls.LastOrDefault()?.Shared;
        return AnswerSlice.ResolveAll(Conductor.Sources(run, p), shared).Select(x => run.Parts.IndexOf(x.Part)).ToArray();
    }

    internal static bool Evidence(Session run, Part p)
    {
        if (p.Adopted != null || p.Status != Step.Done || p.Answer.Length > TextLimits.Answer ||
            string.IsNullOrWhiteSpace(p.Answer) || p.Latest is not { HasReply: true, Valid: true } call ||
            call.AnswerDigest != CallFacts.ReplyDigest(p) || !Digest(call.PromptDigest)) return false;
        try { return call.PromptDigest == CallFacts.Digest(Conductor.BuildPrompt(run, p, p.Calls[^1].Shared)); }
        catch (InvalidOperationException) { return false; }
    }

    private static VersionPlan? VerifySource(Session run)
    {
        if (!Candidate(run) || !Shape(run)) throw Invalid();
        var plan = run.Revision == null ? null : Read(run) ?? throw Invalid();
        for (int i = 0; i < run.Parts.Count; i++)
            if (plan?.Steps[i].Cause != ChangeCause.Reuse && !Evidence(run, run.Parts[i])) throw Invalid();
        return plan;
    }

    private static OriginalOutput Origin(Session run, int i, VersionPlan? plan)
    {
        if (plan?.Steps[i] is { Cause: ChangeCause.Reuse } prior) return prior.Origin;
        var p = run.Parts[i];
        return new(run.Id, p.Id, p.Latest!.Id, UserFeedback.Receipt(p));
    }

    private static string Fingerprint(Session run, VersionPlan? plan) => Hash(new
    {
        run.Id, run.Created, run.Text, run.Folder, run.Flow, run.Chinese, run.Limit, run.Storage,
        Version = plan?.Binding,
        Parts = run.Parts.Select((p, i) => new { p.Id, p.AgentId, p.Name, p.Role, p.Phase,
            Answer = CallFacts.ReplyDigest(p), Source = Origin(run, i, plan), Inputs = SourcesUsed(run, i, plan) })
    });

    internal static StepEdit[] Edits(Session parent)
    {
        var plan = VerifySource(parent);
        return parent.Parts.Select((p, i) => new StepEdit(p.Role, false, plan?.Steps[i].Test ?? RuleTest.Review,
            plan?.Steps[i].Literal ?? "")).ToArray();
    }

    internal static Session Fork(Session parent, string brief, IReadOnlyList<StepEdit> edits, IReadOnlyList<Agent> agents)
    {
        var previous = VerifySource(parent);
        // WPF may normalize multiline controls when focus changes. Preserve
        // the original prompt bytes when only the line endings differ.
        static string Edited(string before, string after) =>
            before.ReplaceLineEndings("\n") == after.Trim().ReplaceLineEndings("\n") ? before : after.Trim();
        brief = Edited(parent.Text, brief);
        if (brief.Length is < 1 or > TextLimits.Brief || edits.Count != parent.Parts.Count ||
            edits.Any(e => e.Role.Length > 2000 || !ValidCheck(e.Test, e.Literal)))
            throw new InvalidOperationException(T("请检查任务、各步分工与可选核对短语。", "Check the brief, assignments and optional phrases."));
        var run = new Session
        {
            Text = brief, Folder = parent.Folder, Flow = parent.Flow, Limit = parent.Limit, Storage = parent.Storage,
            ImageRequested = brief == parent.Text ? parent.ImageRequested : AgentArtwork.Requested(brief),
            Chinese = parent.Chinese, ConfirmHandoffs = true, Choices = parent.Choices?.ToArray()
        };
        var steps = new VersionStep[edits.Count];
        for (int i = 0; i < edits.Count; i++)
        {
            var old = parent.Parts[i];
            var edit = edits[i];
            var role = Edited(old.Role, edit.Role);
            int[] used = SourcesUsed(parent, i, previous);
            var cause = Cause(brief != parent.Text, role != old.Role, edit.Rerun, used, steps);
            bool reuse = cause == ChangeCause.Reuse;
            var member = reuse ? null : Recipient(parent, old, agents);
            var part = new Part
            {
                AgentId = old.AgentId, Name = member?.Label ?? old.Name, Via = member?.Transport ?? old.Via,
                ImagePng = reuse ? old.ImagePng?.ToArray() : null,
                Role = role, Phase = old.Phase, Status = reuse ? Step.Done : Step.Queued, Answer = reuse ? old.Answer : ""
            };
            run.Parts.Add(part);
            steps[i] = new(old.Id, part.Id, CallFacts.Digest(old.Role), CallFacts.ReplyDigest(old), Origin(parent, i, previous),
                used, cause, edit.Test, edit.Literal);
        }
        if (steps.All(s => s.Cause == ChangeCause.Reuse))
            throw new InvalidOperationException(T("请修改共同任务、分工或勾选需要重新执行的步骤。", "Change the brief or role, or select a step to rerun."));
        var version = new VersionPlan(1, Number(parent) + 1, parent.Id, Fingerprint(parent, previous),
            CallFacts.Digest(parent.Text), steps, "");
        run.Revision = JsonSerializer.SerializeToElement(version with { Binding = Bind(run, version) }, Store.Compact);
        return run;
    }

    private static Agent Recipient(Session run, Part part, IReadOnlyList<Agent> agents)
    {
        var member = agents.FirstOrDefault(a => a.Id == part.AgentId);
        if (member == null || member.Local || !member.Ready)
            throw new InvalidOperationException(T($"请先检查「{part.Name}」的连接。", $"Check the connection for {part.Name}."));
        if (!member.IsApi && (!Path.IsPathFullyQualified(run.Folder) || !Directory.Exists(run.Folder)))
            throw new InvalidOperationException(T("原工作目录不可用，请先恢复该目录。", "The original working folder is unavailable."));
        return member;
    }
}
