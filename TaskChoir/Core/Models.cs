using System.IO;
using System.Text.Json.Serialization;

namespace TaskChoir;

internal enum Adapter { Codex, DeepSeekHarness, Claude, Acp, Gemini, Grok, DeepSeek, OpenAi, Compatible, Actions, Risks, Metrics }
internal enum Flow { Parallel, Review, Relay }
internal enum Phase { Work, Review, Synthesis }
internal enum Step { Queued, Running, Done, Failed, Cancelled, Skipped }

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
    public static string Caption(this Phase p) => p switch
    {
        Phase.Review => T("复核", "Review"),
        Phase.Synthesis => T("汇总", "Synthesis"),
        _ => T("执行", "Work")
    };
    public static string Caption(this Step p) => p switch
    {
        Step.Done => T("已完成", "Done"),
        Step.Queued => T("排队中", "Queued"),
        Step.Running => T("执行中", "Running"),
        Step.Failed => T("失败", "Failed"),
        Step.Cancelled => T("已停止", "Stopped"),
        _ => T("已跳过", "Skipped")
    };
}

internal sealed record Agent
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public Adapter Kind { get; set; }
    public string Model { get; set; } = "";
    public string Location { get; set; } = "";
    public string Arguments { get; set; } = "";
    public string SealedKey { get; set; } = "";
    public string Role { get; set; } = "";
    [JsonIgnore] public bool Local => Kind is Adapter.Actions or Adapter.Risks or Adapter.Metrics;
    [JsonIgnore] public bool IsApi => Kind is Adapter.Gemini or Adapter.Grok or Adapter.DeepSeek or Adapter.OpenAi or Adapter.Compatible;
    [JsonIgnore]
    public string Label => Kind switch
    {
        Adapter.Actions => Words.T("行动项", "Actions"),
        Adapter.Risks => Words.T("风险检查", "Risks"),
        Adapter.Metrics => Words.T("数字核对", "Numbers"),
        _ => Name
    };
    [JsonIgnore]
    public string Transport => Kind switch
    {
        Adapter.Codex or Adapter.Claude => "CLI",
        Adapter.DeepSeekHarness or Adapter.Acp => "ACP",
        _ => Local ? Words.T("本机规则", "Offline") : "API"
    };
    [JsonIgnore]
    public string Setting => Kind switch
    {
        Adapter.OpenAi => "OPENAI_API_KEY",
        Adapter.Grok => "XAI_API_KEY",
        Adapter.Gemini => "GEMINI_API_KEY",
        Adapter.DeepSeek => "DEEPSEEK_API_KEY",
        _ => ""
    };
    [JsonIgnore]
    public string Host => Kind switch
    {
        Adapter.OpenAi => "https://api.openai.com/v1/chat/completions",
        Adapter.Gemini => "https://generativelanguage.googleapis.com/v1beta/openai/chat/completions",
        Adapter.Grok => "https://api.x.ai/v1/chat/completions",
        Adapter.DeepSeek => "https://api.deepseek.com/chat/completions",
        _ => Location
    };
    [JsonIgnore] public bool HasKey => SealedKey.Length > 0 || (Setting.Length > 0 && !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(Setting)));
    [JsonIgnore]
    public bool Ready => Local || (IsApi ?
        ApiAdapter.ValidEndpoint(Host) && !string.IsNullOrWhiteSpace(Model) && (HasKey || Kind == Adapter.Compatible) :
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
internal sealed record Recipe(string Name, Flow Flow, List<Seat> Seats, string Lead = "", int Limit = 3);
internal sealed class Settings
{
    public bool Chinese { get; set; } = Words.Zh;
    public List<Agent> Agents { get; set; } = Agent.Initial();
    public List<Recipe> Teams { get; set; } = [];
    public int TimeoutMinutes { get; set; } = 10;
}

internal sealed class Part
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public required string AgentId { get; init; }
    public required string Name { get; init; }
    public required string Role { get; init; }
    public required Phase Phase { get; init; }
    public string Model { get; set; } = "";
    public string Via { get; set; } = "";
    public Step Status { get; set; } = Step.Queued;
    public string Answer { get; set; } = "";
    public string Error { get; set; } = "";
    public long Millis { get; set; }
    public int Attempt { get; set; } = 1;
    public DateTimeOffset? Began { get; set; }
    public int InputTokens { get; set; }
    public int OutputTokens { get; set; }
    [JsonIgnore] public bool Active => Status is Step.Queued or Step.Running;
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
    public bool Chinese { get; init; }
    public List<Part> Parts { get; init; } = [];
    [JsonIgnore] public string Title => Words.Short(Text);
    [JsonIgnore] public bool Active => Parts.Any(o => o.Active);
    [JsonIgnore] public bool Done => Parts.Count > 0 && Parts.All(o => o.Status == Step.Done);
    [JsonIgnore] public int Count => Parts.Count(o => o.Status == Step.Done);
    [JsonIgnore]
    public string Status => Active ? Step.Running.Caption() : Done ? Step.Done.Caption() :
        Count > 0 ? Words.T("部分完成", "Partial") : Parts.Any(o => o.Status == Step.Failed) ? Step.Failed.Caption() : Step.Cancelled.Caption();
}

internal sealed record Output(string Text, string Model = "", int Input = 0, int OutputTokens = 0);
internal sealed record Request(Agent Agent, string Prompt, string Original, string Folder, bool Chinese);
internal interface IRunner { Task<Output> Run(Request request, CancellationToken token); }
