namespace TaskChoir;

internal enum AdviceReason { Ineligible, MissingHistory, IdentityChanged, TooFew, NoAdvantage, Available }

internal sealed record AssignmentAdvice(AdviceReason Reason, int? Area = null, PairSummary? Sample = null,
    string? RecommendedId = null)
{
    internal const int MinimumLater = 8;

    internal static bool Eligible(Session draft, IReadOnlyList<Agent> participants, WaitPolicy policy) =>
        UserFeedback.CanPrepare(draft) && draft.Parts.Count == 2 && participants.Count == 2 &&
        policy.Mode == WaitMode.Fixed && policy.Interval > TimeSpan.Zero &&
        participants.All(a => a.Ready && a.IsApi && CallTrace.Value(a.Model) != null) &&
        participants[0].Provider!.Protocol == participants[1].Provider!.Protocol &&
        draft.Parts.Select(p => p.AgentId).SequenceEqual(participants.Select(a => a.Id));

    internal static AssignmentAdvice Decide(PairSummary sample)
    {
        if (sample.Tested < MinimumLater)
            return new(AdviceReason.TooFew, sample.Pair.Area, sample);
        if (sample.PriorMatches <= sample.FixedMatches || sample.PriorMatches <= sample.Tested / 2 ||
            sample.FirstChosen >= sample.Unique - sample.FirstChosen)
            return new(AdviceReason.NoAdvantage, sample.Pair.Area, sample);
        return new(AdviceReason.Available, sample.Pair.Area, sample, sample.Pair.Second.AgentId);
    }
}

internal sealed partial class MemberProfiles
{
    internal AssignmentAdvice Advise(Session draft, IReadOnlyList<Agent> participants, WaitPolicy policy)
    {
        if (!AssignmentAdvice.Eligible(draft, participants, policy)) return new(AdviceReason.Ineligible);
        int area = areas.IndexOf(AssignmentPlanner.Classify(areas, draft.Text));
        var context = PairHistory.Context(draft);
        var prompt = CallFacts.Digest(Conductor.BuildPrompt(draft, draft.Parts[0]));
        bool SameRoute(MemberIdentity id, Agent agent) =>
            id.AgentId == agent.Id && id.Adapter == agent.Kind && id.Requested == CallTrace.Value(agent.Model) &&
            (id.Effort ?? "") == agent.Effort &&
            id.Route != null && id.Route == CallTrace.Route(agent) && id.AppVersion == App.ProductVersion;
        // Never pool ordered pairs across projects, roles, client versions,
        // endpoint paths or time budgets. The current alias is not evidence
        // that its underlying provider model will remain unchanged.
        var matching = trials.Where(pair => pair.Key.Area == area && pair.Key.Context == context &&
            pair.Key.BudgetMs == (long)policy.Interval.TotalMilliseconds &&
            SameRoute(pair.Key.First, participants[0]) && SameRoute(pair.Key.Second, participants[1])).ToArray();
        if (matching.Length == 0) return new(AdviceReason.MissingHistory, area);
        var key = matching[0].Key;
        if (matching.Length != 1 || rows.Keys.Any(k => k.Area == area && k.Phase == Phase.Work &&
            k.Member.Observed != null && (SameRoute(k.Member, participants[0]) && k.Member != key.First ||
            SameRoute(k.Member, participants[1]) && k.Member != key.Second)))
            return new(AdviceReason.IdentityChanged, area);
        var before = draft.Created;
        // Never use a previous vote on the exact new prompt as a prediction.
        var earlier = matching[0].Value.Where(v => v.Judged < before && v.Prompt != prompt);
        return AssignmentAdvice.Decide(PairHistory.Replay(key, earlier));
    }
}
