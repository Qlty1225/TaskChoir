using System.IO;
using System.Text.Json.Serialization;

namespace TaskChoir;

internal enum Flow { Parallel, Review, Relay }
internal enum HistoryMode { Plain, Encrypted, Temporary }
internal enum Phase { Work, Review, Synthesis, Planning, Refinement }
internal enum Step { Queued, Running, Done, Failed, Cancelled, Skipped, Waiting }

internal static class Words
{
    public static bool Zh { get; set; } = System.Globalization.CultureInfo.CurrentUICulture.Name.StartsWith("zh");
    public static string T(string chinese, string english) => Zh ? chinese : english;
    public static string Short(string value, int max = 64)
    {
        var first = value.Trim().Split('\n', 2)[0].Trim();
        return first.Length <= max ? first : first[..(char.IsHighSurrogate(first[max - 1]) ? max - 1 : max)] + "…";
    }
    public static string Caption(this Flow f) => f switch
    {
        Flow.Review => T("交叉复核", "Peer review"),
        Flow.Relay => T("顺序接力", "Relay"),
        _ => T("并行分工", "Parallel")
    };
    public static string Caption(this HistoryMode mode) => mode switch
    {
        HistoryMode.Encrypted => T("加密保存", "Encrypted"),
        HistoryMode.Temporary => T("临时会话", "Temporary"),
        _ => T("明文保存", "Plain text")
    };
    public static string Caption(this Phase p) => p switch
    {
        Phase.Review => T("复核", "Review"),
        Phase.Synthesis => T("汇总", "Synthesis"),
        Phase.Planning => T("主控规划", "Planning"),
        Phase.Refinement => T("定向返工", "Revision"),
        _ => T("执行", "Work")
    };
    public static string Caption(this Step p) => p switch
    {
        Step.Done => T("已完成", "Done"),
        Step.Queued => T("排队中", "Queued"),
        Step.Running => T("执行中", "Running"),
        Step.Failed => T("失败", "Failed"),
        Step.Cancelled => T("已停止", "Stopped"),
        Step.Waiting => T("待转交", "On hold"),
        _ => T("已跳过", "Skipped")
    };
}

internal sealed record Agent
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public Adapter Kind { get; set; }
    public string Model { get; set; } = "";
    public string Effort { get; set; } = "";
    public string ModelList { get; set; } = "";
    [JsonIgnore] internal bool ForTask { get; init; }
    public string Location { get; set; } = "";
    public string Arguments { get; set; } = "";
    public string SealedKey { get; set; } = "";
    public string Role { get; set; } = "";
    [JsonIgnore] public bool Local => Kind is Adapter.Actions or Adapter.Risks or Adapter.Metrics;
    [JsonIgnore] public Provider? Provider => Providers.Get(Kind);
    [JsonIgnore] public bool IsApi => Provider?.IsApi == true;
    [JsonIgnore] public bool IsAcp => Provider?.Protocol == Wire.Acp;
    [JsonIgnore]
    public string Label => Kind switch
    {
        Adapter.Actions => Words.T("行动项", "Actions"),
        Adapter.Risks => Words.T("风险检查", "Risks"),
        Adapter.Metrics => Words.T("数字核对", "Numbers"),
        _ => Name
    };
    [JsonIgnore] public string Transport => Local ? Words.T("本机规则", "Offline") : IsAcp ? "ACP" : IsApi ? "API" : "CLI";
    [JsonIgnore] public string Setting => IsApi ? Provider!.Option : "";
    [JsonIgnore] public string Host => Provider?.Resolve(Location) ?? Location;
    [JsonIgnore] public bool KeyOptional => Provider?.CustomUrl == true;
    [JsonIgnore] public bool HasKey => SealedKey.Length > 0 || (Setting.Length > 0 && !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(Setting)));
    [JsonIgnore]
    public bool Ready => Local || ModelOptions.Valid(Kind, Model, Effort) && (IsApi ?
        Provider!.Allows(Host) && !string.IsNullOrWhiteSpace(Model) && (HasKey || KeyOptional) :
        Path.IsPathFullyQualified(Location) && File.Exists(Location) && ProcessAdapter.Allowed(this));
    public static string Locate(string file)
    {
        foreach (string path in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
        {
            string dir = path.Trim().Trim('"');
            if (!Path.IsPathFullyQualified(dir) || dir.StartsWith(@"\\")) continue;
            string candidate = Path.Combine(dir, file);
            if (File.Exists(candidate)) return candidate;
        }
        return "";
    }
    public static List<Agent> Initial() => [
        new() { Id = "codex", Name = "Codex", Kind = Adapter.Codex, Location = Locate("codex.exe") },
        new() { Id = "dsh", Name = "DeepSeek Harness", Kind = Adapter.DeepSeekHarness },
        new() { Id = "claude", Name = "Claude Code", Kind = Adapter.Claude, Location = Locate("claude.exe") },
        new() { Id = "gemini", Name = "Gemini", Kind = Adapter.Gemini },
        new() { Id = "grok", Name = "Grok", Kind = Adapter.Grok },
        new() { Id = "actions", Name = "Actions", Kind = Adapter.Actions },
        new() { Id = "risks", Name = "Risks", Kind = Adapter.Risks },
        new() { Id = "metrics", Name = "Numbers", Kind = Adapter.Metrics }
    ];
}

internal sealed record Seat(string AgentId, string Instruction = "");
internal sealed record Recipe(string Name, Flow Flow, List<Seat> Seats, string Lead = "", int Limit = 3)
{
    public string Controller { get; init; } = "";
    public ModelChoice[]? Models { get; init; }
    public bool ConfirmHandoffs { get; init; }
    [JsonIgnore] internal bool Managed => !string.IsNullOrEmpty(Controller);
}
internal sealed class Settings
{
    public bool Chinese { get; set; } = Words.Zh;
    public string WorkingFolder { get; set; } = "";
    public string HistoryFolder { get; set; } = "";
    public HistoryMode DefaultHistoryMode { get; set; }
    public List<Agent> Agents { get; set; } = Agent.Initial();
    public HashSet<string> Starred { get; set; } = [];
    public List<Recipe> Teams { get; set; } = [];
    public int TimeoutMinutes { get; set; } = 10;
    public WaitMode WaitMode { get; set; } = WaitMode.Notify;
    public bool HideRecentTitles { get; set; }
    public bool PauseByDefault { get; set; }
    public bool DisableNativeDefault { get; set; }
    public int ReadingSize { get; set; } = 15;
}

internal sealed class Part
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public required string AgentId { get; init; }
    public required string Name { get; init; }
    public required string Role { get; init; }
    public required Phase Phase { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dispatch? Dispatch { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ProjectProof? Proof { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Verification? Verification { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ProjectJudgement? Judgement { get; set; }
    [JsonIgnore] internal bool Checking { get; set; }
    public string Model { get; set; } = "";
    public string Via { get; set; } = "";
    public string Challenge { get; set; } = "";
    public List<CallTrace> Calls { get; init; } = [];
    [JsonIgnore] public CallFacts? Latest => Calls.LastOrDefault()?.Data;
    public Step Status { get; set; } = Step.Queued;
    public string Answer { get; set; } = "";
    internal const int ImageBudget = 6_000_000; // Across the session, before base64 and history encryption.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public byte[]? ImagePng { get; set; }
    public IncompleteReply? Unfinished { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CallCheckpoint? Checkpoint { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AdoptedAnswer? Adopted { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public System.Text.Json.JsonElement? Evaluation { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public System.Text.Json.JsonElement? RuleChecks { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool QueuedAtExit { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool SubmissionUncertain { get; set; }
    public string Error { get; set; } = "";
    public long Millis { get; set; }
    public int Attempt { get; set; } = 1;
    public DateTimeOffset? Began { get; set; }
    public int InputTokens { get; set; }
    public int OutputTokens { get; set; }
    [JsonIgnore] public bool Active => Checking || Status is Step.Queued or Step.Running;
    [JsonIgnore]
    public string Duration => (Status == Step.Running && Began.HasValue ?
        (DateTimeOffset.UtcNow - Began.Value).TotalSeconds : Millis / 1000d).ToString("0.0") + " s";
}

internal sealed class Session
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public DateTimeOffset Created { get; init; } = DateTimeOffset.Now;
    public required string Text { get; init; }
    public string Folder { get; init; } = "";
    public required Flow Flow { get; init; }
    public required int Limit { get; init; }
    public bool Offline { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ImageRequested { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ImageRepair? Repair { get; init; }
    public bool Chinese { get; init; }
    public bool ConfirmHandoffs { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ModelChoice[]? Choices { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Coordination? Coordinator { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ProjectPlan? Project { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ProjectRouting? Routing { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ProjectChange? Change { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Verification? Baseline { get; set; }
    [JsonIgnore] internal ProjectApproval? ProjectGrant { get; set; }
    // Permission to continue is scoped to the initial submission, never
    // accepted from a history record or carried across a retry.
    [JsonIgnore] internal bool AutoDispatch { get; set; }
    public bool KeepClientHistory { get; set; }
    [JsonIgnore] public WaitPolicy? Waiting { get; set; }
    [JsonIgnore] public bool InQueue { get; internal set; }
    // Only the queue that checkpoints every start may assert that queued
    // steps without receipts were never dispatched. Older records omit it.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool CheckpointBeforeSend { get; set; }
    [JsonIgnore] public bool SaveFailed { get; internal set; }
    [JsonIgnore] public bool RecordTooLarge { get; internal set; }
    [JsonIgnore] public bool Probe => Parts.Any(p => p?.Challenge is { Length: > 0 });
    [JsonIgnore] public int Matched => Parts.Count(p => p.Latest is { HasReply: true, ChallengeMatched: true });
    // On reload the file envelope determines the mode. Never trust a flag in the brief.
    [JsonIgnore] public HistoryMode Storage { get; internal set; }
    [JsonIgnore] public bool Temporary => Storage == HistoryMode.Temporary;
    public List<Part> Parts { get; init; } = [];
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public System.Text.Json.JsonElement? Acceptance { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public System.Text.Json.JsonElement? Comparison { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public System.Text.Json.JsonElement? Revision { get; set; }
    [JsonIgnore] public string Title => Repair is { Editing: true } && Parts.Count == 1
        ? (Chinese ? "改图 · " : "Edit image · ") + Words.Short(Parts[0].Role)
        : Repair != null ? (Chinese ? "补图 · " : "Image retry · ") + Words.Short(Text) :
        Project?.Revision is { } pv ? $"v{pv.Number} · " + Words.Short(Text) :
        RequirementVersion.Number(this) is > 1 and var number
        ? $"v{number} · " + Words.Short(Text) : Words.Short(Text);
    [JsonIgnore] public bool Active => Parts.Any(o => o.Active);
    [JsonIgnore] public bool Done => Parts.Count > 0 && Parts.All(o => o.Status == Step.Done) &&
        (Coordinator == null || Parts[^1].Phase == Phase.Synthesis) &&
        (Project == null || Parts.All(p => !ProjectRun.NeedsCheck(this, p)) && Parts.Any(p => ProjectRun.Passed(this, p)));
    [JsonIgnore] public string Workflow => Project?.Led == true ? Words.T("主控文件协作", "Led project") :
        Project != null ? Words.T("项目验收", "Project check") :
        Coordinator == null ? Flow.Caption() : Words.T("主控协作", "Coordinator");
    [JsonIgnore] public int Count => Parts.Count(o => o.Status == Step.Done);
    [JsonIgnore]
    public string Status => SessionStatus.From(this).Caption;
}

internal sealed record Output(string Text, string Model = "", int Input = 0, int OutputTokens = 0)
{
    [JsonIgnore] public byte[]? ImagePng { get; init; }
}
internal sealed record Request(Agent Agent, string Prompt, string Original, string Folder, bool Chinese,
    CallTrace? Trace = null, [property: JsonIgnore] ScreenFrame? Frame = null)
{
    public bool ImageRequested { get; init; }
}
internal interface IRunner { Task<Output> Run(Request request, CancellationToken token); }
