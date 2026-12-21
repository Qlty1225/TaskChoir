using System.Numerics;
using System.Text.Json;
using static TaskChoir.Words;

namespace TaskChoir;

// A call may finish long before its regression runs or a stopped verifier
// is retried. Only the final local observation time is safe for a holdout.
internal sealed record ProjectJudgement(DateTimeOffset At, string Binding)
{
    internal static ProjectJudgement Record(ProjectPlan plan, Part step, DateTimeOffset at) => new(at,
        CallFacts.Digest(JsonSerializer.Serialize(new
        {
            plan.Binding, step.Id, step.Proof, Meter = step.Latest?.Meter?.Binding, Regression = step.Verification?.Binding, at
        }, Store.Compact)));

    internal bool Matches(ProjectPlan plan, Part step) =>
        step.Latest?.Finished is { } completed && completed <= At && this == Record(plan, step, At);
}

// A small audit record for a consciously reduced roster. No historical
// prompts, names of non-recipients, or past answers are sent or copied.
internal sealed record ProjectDecision(int Candidates, string[] SelectedRoutes, string TaskKey, string HistoryKey,
    int Earlier, int TrainingHits, int TrainingFixed, int Later, int Hits, int Fixed)
{
    internal static string Key(Session run) => CallFacts.Digest(JsonSerializer.Serialize(new
    {
        run.Text, run.Chinese, Folder = run.Folder.ToUpperInvariant(),
        Files = ProjectFiles.Key(run.Project!.Files), Checks = ProjectArena.Contract(run.Project)
    }, Store.Compact));

    internal bool Valid(Session run) => Candidates is >= 2 and <= 6 &&
        SelectedRoutes is { Length: >= 1 } && SelectedRoutes.Length < Candidates &&
        SelectedRoutes.SequenceEqual(run.Project!.Team.Select(m => m.Route)) &&
        TaskKey == Key(run) && HistoryKey is { Length: 64 } && HistoryKey.All(char.IsAsciiHexDigit) &&
        Earlier >= ProjectSelection.Minimum && Later >= ProjectSelection.Minimum &&
        TrainingHits <= Earlier && TrainingHits > TrainingFixed && TrainingFixed >= 0 &&
        Hits <= Later && Hits > Later / 2 && Hits > Fixed && Fixed >= 0;

    internal string Summary() => T(
        $"已采用历史建议，从 {Candidates} 人中选 {SelectedRoutes.Length} 人。较早 {Earlier} 项用于选人。后续 {Later} 项中，至少一份首轮通过的任务数为建议组 {Hits}、固定组 {Fixed}。仅为历史回测。",
        $"History suggestion applied. Selected {SelectedRoutes.Length} of {Candidates} members from {Earlier} earlier trials. On {Later} later trials, at least one initial pass in {Hits} for this team and {Fixed} for the fixed team. Historical comparison only.");
}

internal sealed record ProjectPoint(string Prompt, DateTimeOffset Started, DateTimeOffset Checked, int Passed, string Evidence);
internal enum SelectionStatus { Ineligible, Sparse, Uncertain, Changed, NoGain, Available }
internal sealed record TeamReport(SelectionStatus Status, int Needed, int Unique = 0, int Earlier = 0, int Later = 0,
    int TrainingHits = 0, int TrainingFixed = 0, int Hits = 0, int Fixed = 0, int Selected = 0, int Repeated = 0,
    int Overlap = 0, int Skipped = 0, int Unreadable = 0, string HistoryKey = "", MemberIdentity[]? Members = null)
{
    internal bool Includes(int slot) => (Selected & (1 << slot)) != 0;

    internal ProjectDecision Decision(Session proposal)
    {
        var team = proposal.Project!.Team;
        if (Status != SelectionStatus.Available || Members?.Length != team.Length ||
            Members.Where((m, i) => m.AgentId != team[i].Id).Any() || team.Where((_, i) => Includes(i)).Count() != Needed)
            throw ProjectRun.Invalid();
        return new(team.Length, team.Where((_, i) => Includes(i)).Select(m => m.Route).ToArray(),
            ProjectDecision.Key(proposal), HistoryKey, Earlier, TrainingHits, TrainingFixed, Later, Hits, Fixed);
    }
}

// Compare equal-sized subsets against the same predeclared first K seats.
// Only full-roster trials supply counterfactual outcomes. Previously selected
// subsets, subsequent edits, ratings and write-back decisions never train it.
internal sealed class ProjectSelection
{
    internal const int Minimum = 8;
    private readonly Session current;
    private readonly Agent[] pool;
    private readonly int count;
    private readonly string scope;
    private readonly string prompt;
    private readonly List<ProjectPoint> eligible = [];
    private MemberIdentity[]? identity;
    private bool unknown, changed;
    private int skipped;
    internal int Unreadable { get; set; }

    internal ProjectSelection(Session proposal, Agent[] candidates, int wanted)
    {
        current = proposal;
        count = wanted;
        pool = candidates.Select(a => a with { }).ToArray();
        scope = Scope(proposal);
        prompt = CallFacts.Digest(ProjectRun.Prompt(proposal, proposal.Parts[0], null));
    }

    internal bool Supported =>
        count is >= 1 && count < pool.Length && pool.Length is >= 2 and <= 6 && current.Project is { Led: false, Decision: null } &&
        current.Project!.Team.Select(m => m.Route).SequenceEqual(pool.Select(Participant.Fingerprint)) &&
        pool.All(a => a.IsApi && CallTrace.Value(a.Model) != null) &&
        pool.Select(a => a.Provider?.Protocol).Distinct().ToArray() is [Wire.Chat or Wire.Responses or Wire.Messages or Wire.Azure] &&
        pool.Select(a => (CallTrace.Route(a), Requested: CallTrace.Value(a.Model))).Distinct().Count() == pool.Length;

    // Compare the same task family, permissions and acceptance contract.
    // Different briefs and file contents give distinct tasks within a family.
    private static string Scope(Session run) => CallFacts.Digest(JsonSerializer.Serialize(new
    {
        Folder = run.Folder.ToUpperInvariant(), run.Chinese, run.Limit, Topic = CorrectionRule.TopicFor(run.Text),
        Team = run.Project!.Team.Select(m => m.Route),
        Files = run.Project.Files.Select(f => new { f.Path, f.Editable }),
        BudgetAndChecks = ProjectArena.Contract(run.Project)
    }, Store.Compact));

    internal void Observe(Session run)
    {
        if (run.Project is not { Led: false, Decision: null, Revision: null } plan || run.Temporary || run.InQueue || run.Active ||
            run.SaveFailed || run.Created >= current.Created || run.Id == current.Id ||
            plan.Team.Length != pool.Length || !string.Equals(current.Folder, run.Folder, StringComparison.OrdinalIgnoreCase) ||
            Scope(run) != scope) return;
        if (run.Parts.Take(pool.Length).Any(p => p.Latest?.PromptDigest == prompt))
        { skipped++; return; }
        var arena = ProjectArena.Read(run);
        if (!arena.Controlled || arena.Prompt == null) { skipped++; return; }
        var parts = run.Parts.Take(pool.Length).ToArray();
        if (parts.Any(p => p.Judgement?.Matches(plan, p) != true || p.Latest!.Started < run.Created ||
            p.Judgement.At >= current.Created)) { skipped++; return; }
        var members = parts.Select(p => MemberIdentity.From(p, p.Latest!)).ToArray();
        for (int i = 0; i < pool.Length; i++)
        {
            var m = members[i];
            if (m.Source != ModelEvidence.Api || string.IsNullOrWhiteSpace(m.Observed) || string.IsNullOrWhiteSpace(m.Version) ||
                string.IsNullOrWhiteSpace(m.AppVersion) || m.Route == null)
            { unknown = true; skipped++; return; }
            if (m.Adapter != pool[i].Kind || m.Route != CallTrace.Route(pool[i]) ||
                m.Requested != CallTrace.Value(pool[i].Model) || (m.Effort ?? "") != pool[i].Effort ||
                parts[i].Latest!.DifferentEffort || m.AppVersion != App.ProductVersion)
            { skipped++; return; }
        }
        if (members.Select(m => (m.Route, m.Observed, m.Version)).Distinct().Count() != members.Length)
        { unknown = true; skipped++; return; }
        if (identity != null && !identity.SequenceEqual(members)) { changed = true; return; }
        identity ??= members;
        int passed = 0;
        for (int i = 0; i < parts.Length; i++)
            if (ProjectRun.Passed(run, parts[i])) passed |= 1 << i;
        var evidence = CallFacts.Digest(string.Join('\n', parts.Select(p => p.Judgement!.Binding)));
        eligible.Add(new(arena.Prompt, parts.Min(p => p.Latest!.Started), parts.Max(p => p.Judgement!.At), passed, evidence));
    }

    internal TeamReport Finish(CancellationToken token = default)
    {
        if (!Supported) return new(SelectionStatus.Ineligible, count);
        var replay = Replay(eligible, pool.Length, count, token);
        var status = changed ? SelectionStatus.Changed : unknown ? SelectionStatus.Uncertain : replay.Status;
        return replay with { Status = status, Members = identity, Skipped = skipped, Unreadable = Unreadable };
    }

    internal static TeamReport Replay(IEnumerable<ProjectPoint> trials, int slots, int count, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (slots is < 2 or > 6 || count < 1 || count >= slots) return new(SelectionStatus.Ineligible, count);
        int repeated = 0;
        HashSet<string> seen = new(StringComparer.Ordinal);
        var series = new List<ProjectPoint>();
        foreach (var item in trials.OrderBy(t => t.Started).ThenBy(t => t.Checked).ThenBy(t => t.Evidence, StringComparer.Ordinal))
        {
            token.ThrowIfCancellationRequested();
            if (!seen.Add(item.Prompt)) { repeated++; continue; }
            series.Add(item);
        }
        int length = series.Count;
        if (length < 2 * Minimum) return new(SelectionStatus.Sparse, count, length, Repeated: repeated);
        // Use a chronological split. Do not use a verdict that arrived after
        // the first holdout task had started, even if that job began earlier.
        int split = length - length / 2;
        var later = series.Skip(split).ToArray();
        var early = series.Take(split).Where(p => p.Checked < later[0].Started).ToArray();
        int overlap = split - early.Length;
        if (early.Length < Minimum)
            return new(SelectionStatus.Sparse, count, length, early.Length, later.Length, Repeated: repeated, Overlap: overlap);
        int fixedSet = (1 << count) - 1;
        static int Hits(ProjectPoint[] points, int mask) => points.Count(p => (p.Passed & mask) != 0);
        int best = fixedSet, baseline = Hits(early, fixedSet), maximum = baseline;
        for (int mask = fixedSet + 1; mask < (1 << slots); mask++)
        {
            token.ThrowIfCancellationRequested();
            if (BitOperations.PopCount((uint)mask) != count) continue;
            int score = Hits(early, mask);
            if (score > maximum) { best = mask; maximum = score; }
        }
        int fixedHits = Hits(later, fixedSet);
        int hits = Hits(later, best);
        bool gain = best != fixedSet && hits > fixedHits && hits > later.Length / 2;
        string key = CallFacts.Digest(string.Join('\n', early.Concat(later).Select(t => t.Evidence)));
        return new(gain ? SelectionStatus.Available : SelectionStatus.NoGain, count, length,
            early.Length, later.Length, maximum, baseline, hits, fixedHits, best, repeated, overlap, HistoryKey: key);
    }
}

internal sealed partial class HistoryCatalog
{
    internal Func<CancellationToken, TeamReport> RecommendProject(Session proposal, Agent[] team, int size)
    {
        var order = SnapshotOrder();
        var live = pinned.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var candidates = team.Select(a => a with { }).ToArray();
        return token =>
        {
            token.ThrowIfCancellationRequested();
            var selection = new ProjectSelection(proposal, candidates, size);
            if (!selection.Supported) return selection.Finish(token);
            foreach (var key in order(token))
            {
                token.ThrowIfCancellationRequested();
                if (key.Created >= proposal.Created.UtcTicks || live.Contains(key.Id)) continue;
                try { selection.Observe(Store.ReadSession(folder, key.Id)); }
                catch (Exception e) when (Store.UnreadableRecord(e) || e is InvalidOperationException) { selection.Unreadable++; }
            }
            return selection.Finish(token);
        };
    }
}
