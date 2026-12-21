namespace TaskChoir;

// A paired, descriptive comparison of preferences. No automatic routing
// decisions or claims of correctness, savings or provider superiority.
internal sealed record PairKey(int Area, MemberIdentity First, MemberIdentity Second, long BudgetMs, string Context);
internal sealed record PreferencePoint(string Prompt, DateTimeOffset Started, DateTimeOffset Judged, bool ChoseFirst);
internal sealed record PairSummary(PairKey Pair, int Unique, int Repeated, int FirstChosen, int Tested,
    int FixedMatches, int PriorMatches);

internal static class PairHistory
{
    internal const int MinimumPrior = 8;

    internal static string Context(Session run) => CallFacts.Digest(System.Text.Json.JsonSerializer.Serialize(
        new { Project = System.IO.Path.TrimEndingDirectorySeparator(run.Folder).ToUpperInvariant(),
            run.Chinese, run.Parts[0].Role }, Store.Compact));

    internal static (PairKey Key, PreferencePoint Point)? Qualify(Session run, Ballot ballot, int area)
    {
        if (run.Parts.Count != 2 || ballot.State != Preference.Chosen || ballot.At is not { } at ||
            run.Parts[0].Id != ballot.Baseline) return null;
        var a = run.Parts[0];
        var b = run.Parts[1];
        if (a.Latest is not { IsApi: true } x || b.Latest is not { IsApi: true } y ||
            x.DifferentEffort || y.DifferentEffort ||
            x.Finished is not { } endA || y.Finished is not { } endB ||
            endA < x.Started || endB < y.Started || at < endA || at < endB ||
            Providers.Get(x.Adapter)?.Protocol != Providers.Get(y.Adapter)?.Protocol ||
            x.Waiting is not { Mode: WaitMode.Fixed, IntervalMs: > 0, AddedMinutes: 0, Unlimited: false, Expired: false } left ||
            y.Waiting is not { Mode: WaitMode.Fixed, AddedMinutes: 0, Unlimited: false, Expired: false } right ||
            left.IntervalMs != right.IntervalMs) return null;
        var first = MemberIdentity.From(a, x);
        var second = MemberIdentity.From(b, y);
        if (string.IsNullOrWhiteSpace(first.Observed) || string.IsNullOrWhiteSpace(first.Version) ||
            string.IsNullOrWhiteSpace(second.Observed) || string.IsNullOrWhiteSpace(second.Version) ||
            first.Source != ModelEvidence.Api || second.Source != ModelEvidence.Api) return null;
        return (new(area, first, second, left.IntervalMs, Context(run)), new(ballot.Prompt,
            x.Started < y.Started ? x.Started : y.Started, at, ballot.Chosen == ballot.Baseline));
    }

    // Only votes actually cast before the next pair began are available to
    // the majority rule. A tie retains the predeclared first member. Exact
    // repeated prompts in the same ordered pair contribute at most once.
    internal static PairSummary Replay(PairKey key, IEnumerable<PreferencePoint> history)
    {
        var pool = new PriorityQueue<bool, DateTimeOffset>();
        HashSet<string> seen = new(StringComparer.Ordinal);
        int prior = 0, priorFirst = 0, first = 0, repeated = 0, tested = 0, baseline = 0, predicted = 0;
        foreach (var point in history.OrderBy(p => p.Started).ThenBy(p => p.Judged))
        {
            if (!seen.Add(point.Prompt)) { repeated++; continue; }
            while (pool.TryPeek(out var likedFirst, out var when) && when < point.Started)
            {
                pool.Dequeue();
                if (likedFirst) priorFirst++;
                prior++;
            }
            if (point.ChoseFirst) first++;
            if (prior >= MinimumPrior)
            {
                tested++;
                if (point.ChoseFirst) baseline++;
                if (point.ChoseFirst == (priorFirst >= prior - priorFirst)) predicted++;
            }
            pool.Enqueue(point.ChoseFirst, point.Judged);
        }
        return new(key, seen.Count, repeated, first, tested, baseline, predicted);
    }
}
