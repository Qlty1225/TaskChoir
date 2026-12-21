using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using static TaskChoir.Words;

namespace TaskChoir;

internal enum RuleTest { Review, Require, Avoid }
internal enum Finding { Passed, Recurred, NotApplicable }

internal sealed record CorrectionRule(string Id, string Folder, string? Topic, Phase Stage, string Reason,
    string Requirement, RuleTest Test, string Literal, DateTimeOffset Created, string Origin, bool? Reproduced, bool Enabled)
{
    // Stable task codes. Unknown codes never broaden scope to all tasks.
    private static readonly HashSet<string> codes = AssignmentPlanner.Catalog().Select(s => s.Code).ToHashSet();
    internal static string TopicFor(string text) => AssignmentPlanner.Classify(AssignmentPlanner.Catalog(), text).Code;

    [JsonIgnore] internal string TopicLabel => Topic == null ? T("全部任务类型", "All task types") :
        AssignmentPlanner.Catalog().Single(s => s.Code == Topic).Name;
    // Local presentation preferences are optional. Exclude them from existing
    // finding signatures so editing a cue cannot invalidate a user's verdict.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public RecallPreferences? Recall { get; init; }
    [JsonIgnore] internal string Signature => CallFacts.Digest(JsonSerializer.Serialize(this with { Enabled = true, Recall = null }, Store.Compact));
    [JsonIgnore] internal bool Valid => Guid.TryParseExact(Id, "N", out _) && !string.IsNullOrWhiteSpace(Folder) &&
        Project(Folder) == Folder && (Topic == null || codes.Contains(Topic)) &&
        Enum.IsDefined(Stage) && Enum.IsDefined(Test) && Created != default && Origin is { Length: 64 } && Origin.All(char.IsAsciiHexDigit) &&
        !string.IsNullOrWhiteSpace(Reason) && Reason.Length <= 1000 && (Recall == null || Recall.Valid(Test)) &&
        !string.IsNullOrWhiteSpace(Requirement) && Requirement.Length <= 1000 &&
        (Test == RuleTest.Review ? Literal == "" && Reproduced == null :
            !string.IsNullOrWhiteSpace(Literal) && Literal.Length <= 240 && Reproduced != null);

    internal static string? Project(string folder)
    {
        if (!Path.IsPathFullyQualified(folder)) return null;
        try { return Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)); }
        catch (Exception e) when (e is IOException or ArgumentException or NotSupportedException) { return null; }
    }

    internal bool InScope(string folder, string topic) => (Topic == null || Topic == topic) &&
        string.Equals(Folder, Project(folder), StringComparison.OrdinalIgnoreCase);

    // Use only the user's own correction. Never train on, execute or
    // automatically insert text from a previous answer.
    internal static string Suggest(string correction)
    {
        string value = correction.Trim();
        foreach (string marker in new[] { "→", "->", "应改为", "请改为", "应该", "改为", "instead,", "should " })
        {
            int at = value.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (at < 0) continue;
            var suffix = value[(at + marker.Length)..].Trim(' ', '\t', '\r', '\n', '：', ':');
            if (suffix.Length > 0) return suffix;
        }
        return value;
    }

    internal bool? Repeats(string text) => Test switch
    {
        RuleTest.Require => !text.Contains(Literal, StringComparison.Ordinal),
        RuleTest.Avoid => text.Contains(Literal, StringComparison.Ordinal),
        _ => null
    };

    internal static bool MayCreate(Session run, Part part) =>
        !run.Temporary && !run.SaveFailed && Project(run.Folder) != null && UserFeedback.Rateable(run, part);

    internal static CorrectionRule Propose(Session run, Part part, string correction, string requirement,
        RuleTest test, string literal, bool matchTopic)
    {
        if (!MayCreate(run, part)) throw new InvalidOperationException(T("请先保存并核对原答复。", "Save and verify the original reply first."));
        var rule = new CorrectionRule(Guid.NewGuid().ToString("N"), Project(run.Folder)!,
            matchTopic ? TopicFor(run.Text) : null, part.Phase, correction.Trim(), requirement.Trim(),
            test, test == RuleTest.Review ? "" : literal.Trim(), DateTimeOffset.UtcNow, UserFeedback.Receipt(part), null, true);
        rule = rule with { Reproduced = rule.Repeats(part.Answer) };
        if (!rule.Valid)
            throw new InvalidOperationException(T("请填写纠正说明、验收要求及选定检查所需的短语。",
                "Provide a correction, a requirement and the phrase for the selected check."));
        return rule;
    }

    internal string AppendTo(string brief, string folder)
    {
        if (!Enabled || !InScope(folder, TopicFor(brief)) || string.IsNullOrWhiteSpace(brief))
            throw new InvalidOperationException(T("请先核对项目目录和当前任务类型。", "Check the folder and task type first."));
        string addition = T("验收要求", "Acceptance requirement") + " · " + Stage.Caption() + "\n" + Requirement;
        if (brief.Contains(addition, StringComparison.Ordinal)) return brief;
        var combined = brief.TrimEnd() + "\n\n" + addition;
        if (combined.Length > TextLimits.Brief) throw new InvalidOperationException(T(
            "添加后将超过 64,000 字符，草稿未变。", "The brief would exceed 64,000 characters. Draft unchanged."));
        return combined;
    }
}
