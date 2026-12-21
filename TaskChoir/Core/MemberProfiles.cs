using System.Text.Json.Serialization;
using static TaskChoir.Words;

namespace TaskChoir;

// Track an observed identity separately from what a user requested. In
// particular a switch acknowledgment and a session default are not results.
internal sealed record MemberIdentity(string AgentId, Adapter Adapter, string? Target, string? Requested,
    string? Observed, string? Version, ModelEvidence Source, string? Client, string? ClientVersion, string? AppVersion, string? Route)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Effort { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ObservedEffort { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SessionEffort { get; init; }

    internal static MemberIdentity From(Part part, CallFacts f)
    {
        bool reported = f.ModelSource is ModelEvidence.Api or ModelEvidence.ClientResult or ModelEvidence.ClientUsage &&
            !string.IsNullOrWhiteSpace(f.ReportedModel);
        return new(part.AgentId, f.Adapter, f.Target, f.RequestedModel, reported ? f.ReportedModel : null,
            reported ? f.ModelVersion : null, f.ModelSource, f.Client, f.ClientVersion, f.AppVersion, f.RouteDigest)
            { Effort = f.RequestedEffort, ObservedEffort = f.ReportedEffort, SessionEffort = f.SessionEffort };
    }
}

internal sealed record ProfileKey(int Area, Phase Phase, MemberIdentity Member);

internal sealed class ProfileRow(ProfileKey key, string name)
{
    internal ProfileKey Key { get; } = key;
    internal string Name { get; } = name;
    internal int Calls, Replies, Initial, Retried, Rateable, Adopted, Revision, Rejected, Preferences, Opportunities;
    internal int ProjectSteps, ProjectGraded, ProjectPassed, ProjectReworked, ProjectRestored, ProjectApplied;
    internal int Rated => Adopted + Revision + Rejected;
    internal int Unrated => Rateable - Rated;
    internal static string Rate(int n, int d) => d == 0 ? "—" : $"{n}/{d}  ·  {100d * n / d:0.#}%";
}

internal sealed partial class MemberProfiles
{
    private readonly List<AssignmentPlanner.Scenario> areas = AssignmentPlanner.Catalog();
    private readonly Dictionary<ProfileKey, ProfileRow> rows = [];
    private readonly Dictionary<PairKey, List<PreferencePoint>> trials = [];
    internal IReadOnlyCollection<ProfileRow> Rows => rows.Values;
    internal int Sessions, Excluded, Unreadable, Invalid, Votes, Ties, Neither;
    internal int Calls => rows.Values.Sum(r => r.Calls);
    internal int Rated => rows.Values.Sum(r => r.Rated);
    internal int Qualified => trials.Values.Sum(items => items.Count);
    internal IEnumerable<PairSummary> Comparisons() => trials.Select(pair => PairHistory.Replay(pair.Key, pair.Value));

    internal void Observe(Session run)
    {
        if (run.Temporary || run.Active || run.InQueue || run.SaveFailed || run.Offline || run.Probe ||
            !run.Parts.Any(p => p.Calls.Count > 0))
        { Excluded++; return; }
        Sessions++;
        int area = areas.IndexOf(AssignmentPlanner.Classify(areas, run.Text));
        ProfileRow Row(Part part, CallFacts facts)
        {
            var key = new ProfileKey(area, part.Phase, MemberIdentity.From(part, facts));
            if (!rows.TryGetValue(key, out var row))
                rows.Add(key, row = new(key, Short(part.Name, 80)));
            return row;
        }
        var ballot = UserFeedback.BallotFor(run);
        if (run.Comparison != null && ballot == null) Invalid++;
        foreach (var part in run.Parts)
        {
            if (part.Calls.Count == 0) continue;
            foreach (var call in part.Calls)
            {
                var row = Row(part, call.Data);
                row.Calls++;
                if (call.Data.HasReply) row.Replies++;
            }
            var initial = Row(part, part.Calls[0].Data);
            initial.Initial++;
            if (part.Calls.Count > 1) initial.Retried++;
            if (run.Project is { Led: false } && part.Phase is Phase.Work or Phase.Refinement)
            {
                initial.ProjectSteps++;
                if (part.Calls.Count == 1 && part.Status == Step.Done && !ProjectRun.NeedsCheck(run, part) &&
                    ProjectRun.Audit(run, part) && (part.Proof!.Snapshot.Length == 0 ||
                    run.Project.Verifier == null || part.Verification!.Valid(run.Project.Verifier, part.Proof)))
                {
                    initial.ProjectGraded++;
                    if (ProjectRun.Passed(run, part)) initial.ProjectPassed++;
                    if (run.Parts.Any(p => p.Phase == Phase.Refinement && p.AgentId == part.AgentId &&
                        p.Calls.Count > 0) && part.Phase == Phase.Work) initial.ProjectReworked++;
                    if (run.Change?.PartId == part.Id && ProjectRun.Passed(run, part))
                    {
                        if (run.Change.Stage == ChangeStage.Applied) initial.ProjectApplied++;
                        if (run.Change.Stage == ChangeStage.Restored) initial.ProjectRestored++;
                    }
                }
            }
            // A transport retry may have used a different model. Only assign
            // adoption to the verified final response, never to the first try.
            var final = Row(part, part.Latest!);
            if (UserFeedback.Rateable(run, part))
            {
                final.Rateable++;
                switch (UserFeedback.Rating(run, part)?.Value)
                {
                    case Decision.Adopted: final.Adopted++; break;
                    case Decision.NeedsRevision: final.Revision++; break;
                    case Decision.Rejected: final.Rejected++; break;
                    default: if (part.Evaluation != null) Invalid++; break;
                }
            }
            else if (part.Evaluation != null) Invalid++;
            if (ballot?.State == Preference.Chosen)
            {
                final.Opportunities++;
                if (ballot.Chosen == part.Id) final.Preferences++;
            }
        }
        if (ballot?.State == Preference.Tie) Ties++;
        if (ballot?.State == Preference.Neither) Neither++;
        if (ballot is not { State: Preference.Chosen }) return;
        Votes++;
        if (PairHistory.Qualify(run, ballot, area) is not { } eligible) return;
        if (!trials.TryGetValue(eligible.Key, out var points))
            trials.Add(eligible.Key, points = []);
        points.Add(eligible.Point);
    }
}

internal sealed partial class HistoryCatalog
{
    // Read the source only on demand. No assessments, preference maps or
    // answer bodies are written to a second database. Live jobs are excluded.
    internal Func<CancellationToken, MemberProfiles> Profiles()
    {
        var order = SnapshotOrder();
        var live = pinned.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return token =>
        {
            token.ThrowIfCancellationRequested();
            var report = new MemberProfiles();
            foreach (var key in order(token))
            {
                token.ThrowIfCancellationRequested();
                string id = key.Id;
                if (live.Contains(id)) { report.Excluded++; continue; }
                Session run;
                try { run = Store.ReadSession(folder, id); }
                catch (Exception e) when (Store.UnreadableRecord(e)) { report.Unreadable++; continue; }
                report.Observe(run);
            }
            token.ThrowIfCancellationRequested();
            return report;
        };
    }
}
