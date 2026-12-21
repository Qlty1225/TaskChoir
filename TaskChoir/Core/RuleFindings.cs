using System.Text.Json;
using static TaskChoir.Words;

namespace TaskChoir;

internal sealed record RuleFinding(string RuleId, string Signature, string Binding, Finding Verdict, DateTimeOffset Checked);

internal static class RuleFindings
{
    internal static string Caption(this RuleTest value) => value switch
    {
        RuleTest.Require => T("必须包含原文", "Require exact text"),
        RuleTest.Avoid => T("不得出现原文", "Avoid exact text"),
        _ => T("人工核对", "Manual review")
    };

    internal static string Caption(this Finding value) => value switch
    {
        Finding.Passed => T("符合要求", "Passed"),
        Finding.Recurred => T("同类问题复发", "Recurred"),
        _ => T("不适用", "Not applicable")
    };

    internal static bool MatchesReceipt(CorrectionRule rule, Session run, Part part, string topic, string receipt) =>
        !run.Temporary && !run.SaveFailed && run.Created >= rule.Created && part.Phase == rule.Stage &&
        part.Latest is { } call && call.Started >= rule.Created && rule.InScope(run.Folder, topic) &&
        rule.Origin != receipt;

    internal static bool Eligible(CorrectionRule rule, Session run, Part part, string topic) =>
        UserFeedback.Rateable(run, part) && MatchesReceipt(rule, run, part, topic, UserFeedback.Receipt(part));

    private static string Bind(Session run, Part part, string signature, Finding verdict, DateTimeOffset at) =>
        CallFacts.Digest(JsonSerializer.Serialize(new { run.Id, run.Text, Part = UserFeedback.Receipt(part),
            signature, verdict, at }, Store.Compact));

    private static RuleFinding[]? Parse(Part part)
    {
        if (part.RuleChecks == null) return [];
        try
        {
            var entries = part.RuleChecks.Value.Deserialize<RuleFinding[]>(Store.Compact);
            return entries != null && entries.All(s => s != null && Guid.TryParseExact(s.RuleId, "N", out _) &&
                Enum.IsDefined(s.Verdict) && s.Checked != default) &&
                entries.Select(s => s.RuleId).Distinct().Count() == entries.Length ? entries : null;
        }
        catch (JsonException) { return null; }
    }

    internal static Finding? Validated(CorrectionRule rule, Session run, Part part, string topic)
    {
        if (part.RuleChecks == null || !Eligible(rule, run, part, topic)) return null;
        var item = Parse(part)?.FirstOrDefault(s => s.RuleId == rule.Id);
        if (item == null || item.Signature != rule.Signature || item.Checked < rule.Created ||
            item.Binding != Bind(run, part, item.Signature, item.Verdict, item.Checked)) return null;
        return item.Verdict;
    }

    internal static void Record(CorrectionRule rule, Session run, Part part, Finding? value)
    {
        if (!rule.Enabled || !Eligible(rule, run, part, CorrectionRule.TopicFor(run.Text)) ||
            value is { } mark && !Enum.IsDefined(mark) || Parse(part) is not { } entries)
            throw new InvalidOperationException(T("规则或答复已改变。请重新核对。", "The rule or reply changed. Review it again."));
        var items = entries.Where(item => item.RuleId != rule.Id).ToList();
        if (value is { } selected)
        {
            var now = DateTimeOffset.UtcNow;
            var signature = rule.Signature;
            items.Add(new(rule.Id, signature, Bind(run, part, signature, selected, now), selected, now));
        }
        part.RuleChecks = items.Count == 0 ? null : JsonSerializer.SerializeToElement(items, Store.Compact);
    }
}

internal sealed class Recurrence
{
    internal int Passed, Recurred, NotApplicable, Unchecked, Skipped;
    internal int Scanned, Flagged, ReviewedFlags, ConfirmedFlags;
    internal int Reviewed => Passed + Recurred;
    internal string Rate => ProfileRow.Rate(Recurred, Reviewed);
}

internal sealed partial class HistoryCatalog
{
    internal Func<CancellationToken, Recurrence> RuleHistory(CorrectionRule rule)
    {
        var order = SnapshotOrder();
        var live = pinned.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return token =>
        {
            token.ThrowIfCancellationRequested();
            var total = new Recurrence();
            foreach (var key in order(token))
            {
                token.ThrowIfCancellationRequested();
                if (key.Created < rule.Created.UtcTicks) break;
                string id = key.Id;
                if (live.Contains(id)) continue;
                Session run;
                try { run = Store.ReadSession(folder, id); }
                catch (Exception e) when (Store.UnreadableRecord(e)) { total.Skipped++; continue; }
                if (run.Probe || run.Offline || run.Temporary) continue;
                var topic = CorrectionRule.TopicFor(run.Text);
                if (!rule.InScope(run.Folder, topic)) continue;
                string lead = rule.Recall is { Check: true } ? RuleRecall.Lead(run.Text) : "";
                foreach (var part in run.Parts)
                {
                    if (!RuleFindings.Eligible(rule, run, part, topic)) continue;
                    var human = RuleFindings.Validated(rule, run, part, topic);
                    if (RuleRecall.CheckEligible(rule, run, part, lead) is { } flagged)
                    {
                        total.Scanned++;
                        if (flagged)
                        {
                            total.Flagged++;
                            if (human != null) total.ReviewedFlags++;
                            if (human == Finding.Recurred) total.ConfirmedFlags++;
                        }
                    }
                    switch (human)
                    {
                        case Finding.Passed: total.Passed++; break;
                        case Finding.Recurred: total.Recurred++; break;
                        case Finding.NotApplicable: total.NotApplicable++; break;
                        default: total.Unchecked++; break;
                    }
                }
            }
            return total;
        };
    }
}
