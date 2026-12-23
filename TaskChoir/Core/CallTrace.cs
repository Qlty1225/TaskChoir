using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TaskChoir;

internal enum ModelEvidence { None, Api, ClientResult, ClientUsage, Session, Selection }
internal enum CallEnd { Running, Completed, Failed, Cancelled, Interrupted }
internal enum CallIssue { Timeout, LocalStop, Restarted, ApiRejected, Network, Start, ClientExit, Session, ModelSwitch, MissingReply, InvalidReply, Other, ExternalCancellation, EffortSelection }

internal static class EvidenceLabel
{
    public static string Caption(this ModelEvidence evidence) => evidence switch
    {
        ModelEvidence.Api => Words.T("接口返回", "API response"),
        ModelEvidence.ClientResult => Words.T("客户端结果", "Client result"),
        ModelEvidence.ClientUsage => Words.T("客户端用量", "Client usage"),
        ModelEvidence.Session => Words.T("会话配置", "Session configuration"),
        ModelEvidence.Selection => Words.T("仅确认切换", "Switch acknowledged"),
        _ => Words.T("未提供", "Unavailable")
    };
}

// Only facts observable at the adapter boundary. Never persist request/response
// bodies, arbitrary headers, launch arguments, environment variables or stderr here.
internal sealed record CallFacts
{
    public string Id { get; init; } = "";
    public int Attempt { get; init; }
    public string? AppVersion { get; init; }
    public Adapter Adapter { get; init; }
    public string? Target { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RouteDigest { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ImageRoute { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ReferenceDigest { get; init; }
    public string? RequestedModel { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RequestedEffort { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SessionEffort { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ReportedEffort { get; init; }
    public bool HasModelRequest { get; init; }
    public DateTimeOffset Started { get; init; }
    public DateTimeOffset? ProcessStarted { get; init; }
    public DateTimeOffset? SessionOpened { get; init; }
    public DateTimeOffset? Submitted { get; init; }
    public DateTimeOffset? ResponseAt { get; init; }
    public DateTimeOffset? FirstTextAt { get; init; }
    public DateTimeOffset? Finished { get; init; }
    public CallEnd End { get; init; }
    public CallIssue? Issue { get; init; }
    public WaitReport? Waiting { get; init; }
    public bool KeepNative { get; init; }
    public bool NativeFound { get; init; }
    public bool? NativePromptMatched { get; init; }
    public bool? NativeAnswerMatched { get; init; }
    public string? Client { get; init; }
    public string? ClientVersion { get; init; }
    public string? ClientVersionField { get; init; }
    public string? ModelProvider { get; init; }
    public string? SessionId { get; init; }
    public string? TurnId { get; init; }
    public int? ProcessId { get; init; }
    public int? ExitCode { get; init; }
    public int? AcpVersion { get; init; }
    public int? HttpStatus { get; init; }
    public string? RequestId { get; init; }
    public string? RequestIdField { get; init; }
    public string? ResponseId { get; init; }
    public string? ReportedModel { get; init; }
    public string? SessionModel { get; init; }
    public string? SessionModelField { get; init; }
    public ModelEvidence ModelSource { get; init; }
    public string? ModelField { get; init; }
    public string? ModelVersion { get; init; }
    public string? VersionField { get; init; }
    public string? Fingerprint { get; init; }
    public int? InputTokens { get; init; }
    public int? OutputTokens { get; init; }
    public int? CachedInputTokens { get; init; }
    public int? ReasoningTokens { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public decimal? ReportedCostUsd { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ProjectMeter? Meter { get; init; }
    public string? PromptDigest { get; init; }
    public string? AnswerDigest { get; init; }
    public bool? ChallengeMatched { get; init; }
    [JsonIgnore] public bool IsApi => Providers.Get(Adapter)?.IsApi == true;
    [JsonIgnore] public bool IsAcp => Providers.Get(Adapter)?.Protocol == Wire.Acp;
    [JsonIgnore] public bool HasReply => End == CallEnd.Completed && Submitted != null && FirstTextAt != null && AnswerDigest != null;
    [JsonIgnore] public bool DifferentModel => !string.IsNullOrEmpty(RequestedModel) && !string.IsNullOrEmpty(ReportedModel) &&
        ModelSource != ModelEvidence.Selection && RequestedModel != ReportedModel;
    [JsonIgnore] public bool DifferentEffort => RequestedEffort != null &&
        (ReportedEffort ?? SessionEffort) is { } observed && observed != RequestedEffort;
    [JsonIgnore] public bool Valid => Guid.TryParseExact(Id, "N", out _) && Attempt > 0 && Started != default &&
        Enum.IsDefined(End) && (Issue == null || Enum.IsDefined(Issue.Value)) &&
        (Waiting == null || Waiting.Valid) &&
        (RequestedEffort == null || ModelOptions.Known(RequestedEffort)) &&
        (SessionEffort == null || ModelOptions.Known(SessionEffort)) &&
        (ReportedEffort == null || ModelOptions.Known(ReportedEffort)) &&
        Enum.IsDefined(ModelSource) && Providers.Get(Adapter) != null;
    internal static string Digest(string answer) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(answer)));
    // Text-only receipts keep their original digest. Bind a native image and
    // its caption to the same receipt without copying pixels into the log.
    internal static string ReplyDigest(Part part) => ReplyDigest(part.Answer, part.ImagePng);
    internal static string ReplyDigest(string answer, byte[]? image) => image == null ? Digest(answer) :
        Digest("png-v1:" + Digest(answer) + ":" + Convert.ToHexStringLower(SHA256.HashData(image)));
}

// Worker threads replace immutable snapshots. The UI, encrypted history writer
// and live timer can read an entire snapshot without locking or playing back logs.
internal sealed class CallTrace
{
    internal CallWatch? Watch { get; set; }
    internal bool EffortDeclined { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AnswerSlice[]? Shared { get; init; }
    internal void Progress(CallSignal signal, string? text = null, bool separate = false) => Watch?.Signal(signal, text, separate);
    private CallFacts snapshot = new();
    public CallFacts Data { get => Volatile.Read(ref snapshot); set => Volatile.Write(ref snapshot, value); }

    // The stdout reader can report a new thread before the stdin writer returns.
    internal void Update(Func<CallFacts, CallFacts> change)
    {
        CallFacts before;
        do { before = Data; }
        while (!ReferenceEquals(Interlocked.CompareExchange(ref snapshot, change(before), before), before));
    }

    // Distinguish paths on the same API host. Only the hash is retained.
    // No authentication headers, query parameters or local command lines.
    internal static string? Route(Agent member) => member.IsApi
        ? CallFacts.Digest(new Uri(member.Host).GetLeftPart(UriPartial.Path)) : null;

    public static CallTrace Begin(Agent agent, int attempt, bool keepNative, string? prompt = null, AnswerSlice[]? shared = null) => new()
    {
        Shared = shared?.ToArray(),
        Data = new CallFacts
        {
            Id = Guid.NewGuid().ToString("N"), Attempt = attempt, Adapter = agent.Kind, AppVersion = App.ProductVersion,
            RequestedModel = Value(agent.Model), HasModelRequest = !string.IsNullOrWhiteSpace(agent.Model),
            RequestedEffort = ModelOptions.Known(agent.Effort) ? agent.Effort : null,
            Target = Value(agent.IsApi ? new Uri(agent.Host).Authority : System.IO.Path.GetFileName(agent.Location)),
            RouteDigest = Route(agent),
            KeepNative = keepNative && agent.Kind is Adapter.Codex or Adapter.Claude,
            Started = DateTimeOffset.UtcNow,
            PromptDigest = prompt == null ? null : CallFacts.Digest(prompt)
        }
    };

    public static string? Value(string? raw, string? secret = null)
    {
        if (string.IsNullOrWhiteSpace(raw) || raw.Length > 224) return null;
        var value = raw.Trim();
        if (value.Contains("://", StringComparison.Ordinal) || value.StartsWith('/') || System.IO.Path.IsPathRooted(value) ||
            !string.IsNullOrEmpty(secret) && value.Contains(secret, StringComparison.Ordinal) ||
            SensitiveText.Detected(value)) return null;
        return value.All(c => char.IsLetterOrDigit(c) || " ._-/+:@()[]".Contains(c)) ? value : null;
    }

    public void Report(string? model, ModelEvidence source, string field)
    {
        if (Value(model) is not { } value) return;
        if (source == ModelEvidence.Session)
        {
            Data = Data with { SessionModel = value, SessionModelField = field };
            if (Data.ModelSource is ModelEvidence.Api or ModelEvidence.ClientResult or ModelEvidence.ClientUsage) return;
        }
        Data = Data with { ReportedModel = value, ModelSource = source, ModelField = field };
    }
    public void Version(JsonElement result, string prefix = "", string? secret = null)
    {
        if (result.ValueKind != JsonValueKind.Object) return;
        foreach (var key in new[] { "model_version", "modelVersion" })
        {
            if (!result.TryGetProperty(key, out var raw)) continue;
            string? version = raw.ValueKind switch
            {
                JsonValueKind.String => Value(raw.GetString(), secret),
                JsonValueKind.Number when raw.TryGetUInt64(out _) => Value(raw.GetRawText(), secret),
                _ => null
            };
            if (version == null) continue;
            Data = Data with { ModelVersion = version, VersionField = prefix + key };
            return;
        }
    }
    public void ReportCost(JsonElement response)
    {
        // Only an explicit total in a named currency is usable. Generic
        // "cost", strings, fractional underflow and duplicate keys are ambiguous.
        if (response.ValueKind != JsonValueKind.Object ||
            !response.TryGetProperty("total_cost_usd", out var total) || total.ValueKind != JsonValueKind.Number ||
            response.EnumerateObject().Count(p => p.NameEquals("total_cost_usd")) != 1 ||
            !total.TryGetDecimal(out var amount) || amount is < 0m or > 1000000000m ||
            decimal.Round(amount, 14) != amount || amount == 0m && total.GetRawText().Split('e', 'E')[0].Any(c => c is >= '1' and <= '9')) return;
        Update(f => f with { ReportedCostUsd = amount });
    }
    public void Usage(JsonElement usage)
    {
        int? Read(JsonElement src, params string[] names)
        {
            foreach (var name in names)
                if (src.ValueKind == JsonValueKind.Object && src.TryGetProperty(name, out var count) &&
                    count.ValueKind == JsonValueKind.Number && count.TryGetInt32(out int n) && n >= 0) return n;
            return null;
        }
        if (usage.ValueKind != JsonValueKind.Object) return;
        if (!usage.TryGetProperty("input_tokens_details", out var input)) usage.TryGetProperty("prompt_tokens_details", out input);
        if (!usage.TryGetProperty("output_tokens_details", out var output)) usage.TryGetProperty("completion_tokens_details", out output);
        Data = Data with
        {
            InputTokens = Read(usage, "input_tokens", "prompt_tokens", "inputTokens") ?? Data.InputTokens,
            OutputTokens = Read(usage, "output_tokens", "completion_tokens", "outputTokens") ?? Data.OutputTokens,
            CachedInputTokens = Read(input, "cached_tokens") ?? Read(usage, "cached_input_tokens", "cachedReadTokens", "cache_read_input_tokens") ?? Data.CachedInputTokens,
            ReasoningTokens = Read(output, "reasoning_tokens") ?? Read(usage, "reasoning_output_tokens", "thoughtTokens") ?? Data.ReasoningTokens
        };
    }
    public void TextReceived()
    {
        if (Data.FirstTextAt == null) Update(f => f with { FirstTextAt = f.FirstTextAt ?? DateTimeOffset.UtcNow });
    }
    private CallIssue? IssueFor(Step status, Exception? failure)
    {
        var f = Data;
        if (status == Step.Done) return null;
        if (status == Step.Cancelled) return CallIssue.LocalStop;
        if (f.Waiting?.Expired == true) return CallIssue.Timeout;
        if (failure is OperationCanceledException) return CallIssue.ExternalCancellation;
        if (f.HttpStatus >= 300) return CallIssue.ApiRejected;
        if (f.IsApi && (failure is System.Net.Http.HttpRequestException || f.Submitted != null && f.ResponseAt == null)) return CallIssue.Network;
        if (f.IsAcp && f.Submitted == null && EffortDeclined) return CallIssue.EffortSelection;
        if (!f.IsApi && f.ProcessStarted == null) return CallIssue.Start;
        if (f.IsAcp && f.DifferentModel && f.Submitted == null) return CallIssue.ModelSwitch;
        if (!f.IsApi && f.ExitCode is not (null or 0)) return CallIssue.ClientExit;
        if (f.IsAcp && f.Submitted == null) return CallIssue.Session;
        if (failure is JsonException or System.IO.InvalidDataException) return CallIssue.InvalidReply;
        if (f.Submitted != null && f.FirstTextAt == null) return CallIssue.MissingReply;
        return CallIssue.Other;
    }
    public void Complete(Step status, string answer, string challenge, Exception? failure = null, byte[]? image = null)
    {
        Data = Data with
        {
            Finished = DateTimeOffset.UtcNow,
            End = status switch { Step.Done => CallEnd.Completed, Step.Cancelled => CallEnd.Cancelled, _ => CallEnd.Failed },
            Issue = IssueFor(status, failure),
            AnswerDigest = status == Step.Done ? CallFacts.ReplyDigest(answer, image) : null,
            ChallengeMatched = status == Step.Done && challenge.Length > 0 ? answer == challenge : null
        };
    }
    internal string Metadata() => JsonSerializer.Serialize(Data, new JsonSerializerOptions(Store.Compact)
    {
        WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    });
}
