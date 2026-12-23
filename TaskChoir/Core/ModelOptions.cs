using static TaskChoir.Words;

namespace TaskChoir;

// Levels describe parameters the adapter can send. Access and model-specific
// restrictions still belong to the chosen provider. "" omits the parameter.
internal static class ModelOptions
{
    private static readonly string[] Basic = ["low", "medium", "high"];
    private static readonly string[] Extended = [.. Basic, "xhigh"];
    private static readonly string[] Claude = [.. Extended, "max"];
    private static readonly string[] Codex = [.. Claude, "ultra"];
    private static readonly string[] Acp = [.. Codex, "minimal", "off", "none"];
    private static readonly string[] Three = ["low", "high", "max"];

    internal static IReadOnlyList<string> Levels(Adapter kind, string model) => kind switch
    {
        Adapter.Codex => Codex,
        Adapter.Claude or Adapter.Anthropic or Adapter.CustomMessages => Claude,
        Adapter.DeepSeek => Three,
        Adapter.Kimi or Adapter.KimiIntl => model.StartsWith("kimi-k3", StringComparison.OrdinalIgnoreCase) ? Three : [],
        Adapter.OpenAi or Adapter.OpenAiResponses or Adapter.Grok or Adapter.Compatible or Adapter.CustomResponses => Extended,
        Adapter.Azure or Adapter.Gemini => Basic,
        _ when Providers.Get(kind)?.Protocol == Wire.Acp => Acp,
        _ when Providers.Get(kind)?.Group == ProviderGroup.Local => Basic,
        _ => []
    };

    // The ACP wire vocabulary is wider than any one client's menu. Preserve
    // it in Valid() so old receipts remain readable. A live listing for the
    // exact model overrides the local suggestions when editing a draft.
    private static readonly string[] HarnessLevels = ["off", "low", "high", "max"];
    internal static IReadOnlyList<string> Choices(Adapter kind, string id, ListedModel? entry = null) =>
        entry?.Id == id && entry.Levels != null ? entry.Levels :
        kind == Adapter.DeepSeekHarness ? HarnessLevels : Levels(kind, id);

    internal static bool Known(string? value) => value != null && Acp.Contains(value);

    internal static bool Supports(Adapter kind, string model, string? level) =>
        level == "" || Known(level) && Levels(kind, model).Contains(level!);

    internal static bool Valid(Adapter kind, string? model, string? level) =>
        Providers.Get(kind) is { } provider && model is { Length: <= 160 } &&
        (model.Length == 0 ? !provider.IsApi :
            model.Trim() == model && !model.Any(char.IsControl) && !SensitiveText.Detected(model) &&
            !model.Contains("://", StringComparison.Ordinal) && (provider.Protocol != Wire.Cli || !model.StartsWith('-'))) &&
        Supports(kind, model, level);

    internal static void Check(Agent a)
    {
        if (!Valid(a.Kind, a.Model, a.Effort))
            throw new InvalidOperationException(T("请检查模型 ID 与推理强度。请勿在模型 ID 中填写密钥或网址。",
                "Check the model ID and reasoning effort. Keep URLs and keys out of the model ID."));
    }

    internal static string Label(string value) => value switch
    {
        "" => T("跟随默认", "Use default"),
        "low" => T("低", "Low"),
        "medium" => T("中", "Medium"),
        "high" => T("高", "High"),
        "xhigh" => T("特高", "Extra high"),
        "max" => T("最高", "Max"),
        "ultra" => T("超高", "Ultra"),
        "minimal" => T("极低", "Minimal"),
        "off" => T("关闭", "Off"),
        "none" => T("无", "None"),
        _ => value
    };
}

// A per-task choice must never copy an endpoint, program, credential, or
// permission into history. A retry resolves it against the current connection.
internal sealed record ModelChoice(string Id, Adapter Kind, string Model, string Effort)
{
    internal static ModelChoice From(Agent a) => new(a.Id, a.Kind, a.Model, a.Effort);

    internal static ModelChoice[]? Capture(IEnumerable<Agent> participants)
    {
        var chosen = participants.Where(a => a.ForTask).Select(From).ToArray();
        return chosen.Length == 0 ? null : chosen;
    }

    internal static bool Valid(Session run)
    {
        if (run.Choices is not { } choices) return true;
        if (run.Offline || choices.Length is < 1 or > 7) return false;
        var ids = run.Coordinator?.Team?.Select(m => m?.Id) ?? run.Project?.Team?.Select(m => m?.Id) ??
            run.Parts.Select(p => p.AgentId);
        var seen = new HashSet<string>();
        return choices.All(c => c != null && !string.IsNullOrWhiteSpace(c.Id) && seen.Add(c.Id) && ids.Contains(c.Id) &&
            ModelOptions.Valid(c.Kind, c.Model, c.Effort));
    }

    internal Agent Apply(Agent a)
    {
        if (a.Id != Id || a.Kind != Kind || !ModelOptions.Valid(Kind, Model, Effort))
            throw new InvalidOperationException(T("成员连接或任务模型已变化，请重新选择模型和推理强度。",
                "The connection or task model changed. Choose the model and effort again."));
        return a with { Model = Model, Effort = Effort, ForTask = true };
    }
}

internal static class TaskModels
{
    internal static Agent ModelFor(this Session run, Agent member) =>
        run.Choices?.SingleOrDefault(c => c.Id == member.Id)?.Apply(member) ?? member;

    internal static IReadOnlyList<Agent> ResolveModels(this Session run, IReadOnlyList<Agent> members)
    {
        if (!ModelChoice.Valid(run))
            throw new InvalidOperationException(T("无法核对任务模型，请重新检查成员。", "Invalid model selection. Check the recipients."));
        return run.Choices == null ? members : members.Select(run.ModelFor).ToArray();
    }
}
