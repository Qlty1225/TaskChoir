using System.IO;
using System.Text;
using System.Text.Json;

namespace TaskChoir.Tests;

internal static partial class Checks
{
    // This test binary doubles as two protocol fixtures. It receives only
    // synthetic prompts from its parent, never a live provider credential.
    private static int FixtureEntry(string[] args)
    {
        Console.InputEncoding = new UTF8Encoding(false);
        if (args[0] == "exec")
        {
            if (!args.Contains("--ephemeral") || !args.Contains("read-only") || args.Last() != "-") return 8;
            string request = Console.In.ReadToEnd();
            if (!request.Contains("synthetic brief", StringComparison.Ordinal)) return 7;
            Thread.Sleep(160);
            var answer = request.Contains("acp-response") ? "both: CLI and ACP" : "cli-response";
            Console.WriteLine(JsonSerializer.Serialize(new { type = "item.completed", item = new { type = "agent_message", text = answer } }));
            Console.WriteLine("""{"type":"turn.completed","usage":{"input_tokens":10,"output_tokens":3}}""");
            return 0;
        }
        if (args is not (["--profile", "acp"] or ["--acp", "--stdio"] or ["--acp"] or ["acp"])) return 5;
        while (Console.ReadLine() is { } line)
        {
            using var doc = JsonDocument.Parse(line);
            var msg = doc.RootElement;
            var id = msg.GetProperty("id").GetInt32();
            switch (msg.Text("method"))
            {
                case "initialize": Console.WriteLine(JsonSerializer.Serialize(new { id, result = new { protocolVersion = 1 } })); break;
                case "session/new": Console.WriteLine(JsonSerializer.Serialize(new { id, result = new { sessionId = "test-session" } })); break;
                case "session/set_model":
                    if (msg.GetProperty("params").Text("modelId") != "fixture-model") return 9;
                    Console.WriteLine(JsonSerializer.Serialize(new { id, result = new { } }));
                    break;
                case "session/prompt":
                    string prompt = msg.GetProperty("params").GetProperty("prompt")[0].Text("text");
                    if (!prompt.Contains("synthetic brief")) return 6;
                    if (prompt.Contains("please-timeout")) Thread.Sleep(20000);
                    Thread.Sleep(160);
                    string text = prompt.Contains("cli-response") ? "acp-response reviewed CLI" : "acp-response";
                    Console.WriteLine(JsonSerializer.Serialize(new { method = "session/update", @params = new { sessionId = "test-session", update = new { sessionUpdate = "agent_message_chunk", content = new { type = "text", text } } } }));
                    Console.WriteLine(JsonSerializer.Serialize(new { id, result = new { stopReason = "end_turn" } }));
                    return 0;
            }
        }
        return 0;
    }
    private static async Task TestProcesses()
    {
        // Use a path with spaces and UTF-8 text in both directions.
        string folder = Directory.CreateDirectory(Path.Combine(sandbox, "测试 folder")).FullName;
        var executable = Path.Combine(AppContext.BaseDirectory, "TaskChoir.Tests.exe");
        var agents = new List<Agent>{
            new(){Id="fixture-cli",Name="CLI fixture",Kind=Adapter.Codex,Location=executable},
            new(){Id="fixture-acp",Name="ACP fixture",Kind=Adapter.DeepSeekHarness,Location=executable}
        };
        var session = Conductor.Create("synthetic brief 任务 42", folder, Flow.Review, 2, [new Seat(agents[0].Id), new Seat(agents[1].Id)], agents[0].Id, agents, true);
        var engine = new Conductor(new AgentRunner(), TimeSpan.FromSeconds(12));
        int max = 0;
        engine.Changed += () => max = Math.Max(max, session.Parts.Count(x => x.Status == Step.Running));
        await engine.Execute(session, agents);
        Check(session.Done && max == 2 && session.Parts.Count == 5 && session.Parts[0].Answer == "cli-response" && session.Parts[1].Answer == "acp-response",
            "two independent OS processes in parallel via CLI and ACP");
        Check(session.Parts[3].Answer.Contains("reviewed CLI") && session.Parts[4].Answer == "both: CLI and ACP", "real pipe handoff, review and synthesis across five calls");
        var timed = Conductor.Create("synthetic brief please-timeout", folder, Flow.Parallel, 1, [new Seat(agents[1].Id)], "", agents, true);
        await new Conductor(new AgentRunner(), TimeSpan.FromMilliseconds(800)).Execute(timed, agents);
        Check(timed.Parts[0].Status == Step.Failed && timed.Parts[0].Millis < 8000, "timeout stops the local ACP child process");
    }
}
