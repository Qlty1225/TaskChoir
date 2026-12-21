using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using static TaskChoir.Words;

namespace TaskChoir.Tests;

internal static partial class Checks
{
    private static string SessionOptions(int id, string model, string effort) =>
        JsonSerializer.Serialize(new
        {
            id, result = new
            {
                sessionId = "effort-session",
                configOptions = new object[]
                {
                    new { id = "custom-model", category = "model", type = "select", currentValue = model },
                    new { id = "compute", category = "thought_level", type = "select", currentValue = effort,
                        options = new[] { new { group = "normal", name = "Levels", options = new[] {
                            new { value = "low", name = "Budget" }, new { value = "high", name = "Detailed" } } } } }
                }
            }
        });

    private static async Task TestModelChoices()
    {
        Zh = true;
        var unchanged = JsonSerializer.Deserialize<Agent>("""{"Kind":"Codex","Model":""}""", Store.Compact)!;
        Check(unchanged is { Effort: "", ForTask: false, ModelList: "" } &&
            !JsonSerializer.Serialize(new CallFacts(), Store.Compact).Contains("Effort"),
            "older settings keep client defaults and absent effort fields do not change old receipt bytes");
        Check(ModelOptions.Levels(Adapter.DeepSeek, "deepseek-flash").SequenceEqual(["low", "high", "max"]) &&
            ModelOptions.Supports(Adapter.KimiIntl, "kimi-k3.1-pro", "high") &&
            !ModelOptions.Supports(Adapter.Kimi, "kimi-k2.6", "high") &&
            !ModelOptions.Supports(Adapter.DeepSeek, "deepseek-flash", "medium") &&
            !ModelOptions.Supports(Adapter.Perplexity, "unknown", "high"),
            "unavailable effort levels are never approximated or enabled on unsupported protocols");
        foreach (var kind in new[] { Adapter.Codex, Adapter.Claude, Adapter.DeepSeekHarness, Adapter.OpenAi, Adapter.Gemini })
            Check(new[] { "", "low", "medium", "high" }.All(v => ModelOptions.Supports(kind, "sample", v)),
                $"{kind} offers default, low, medium and high requests");
        Check(!ModelOptions.Valid(Adapter.Codex, "--help", "") &&
            !ModelOptions.Valid(Adapter.Acp, "id\nextra", "") && !ModelOptions.Valid(Adapter.Compatible, "", "") &&
            !ModelOptions.Valid(Adapter.Codex, "sk-" + new string('z', 26), "") &&
            !ModelOptions.Valid(Adapter.Codex, "id", "high\" --flag") &&
            ModelOptions.Valid(Adapter.Compatible, "org/family-7:latest", "medium"),
            "model IDs accept scoped and tagged names and reject options, line breaks, credential patterns and malformed effort");

        await TestApiEffort();
        await TestClientEffort();
        await TestEffortRouting();
        await TestModelViews();
    }

    private static async Task TestApiEffort()
    {
        var fakeKey = Store.Seal(Guid.NewGuid().ToString("N"));
        foreach (var provider in Providers.All.Where(p => p.IsApi))
        {
            string model = provider.Kind is Adapter.Kimi or Adapter.KimiIntl ? "kimi-k3.1-pro" : "model-42";
            string address = provider.Kind switch
            {
                Adapter.Bedrock => "us-test-1",
                _ when provider.HasResource => "demo-project",
                _ when provider.Group == ProviderGroup.Custom => "https://example.invalid/mock",
                _ => provider.Address
            };
            var example = new Agent { Id = "fixture", Kind = provider.Kind, Model = model, Location = address, SealedKey = fakeKey };
            var choices = ModelOptions.Levels(provider.Kind, model);
            int sent = 0;
            foreach (string level in choices.Prepend(""))
            {
                var agent = example with { Effort = level };
                var trace = CallTrace.Begin(agent, 1, false);
                var req = new Request(agent, "isolated payload", "", sandbox, true, trace);
                using var client = new HttpClient(new MockHttp(async msg =>
                {
                    sent++;
                    using var body = JsonDocument.Parse(await msg.Content!.ReadAsStringAsync());
                    var root = body.RootElement;
                    string key = provider.Protocol switch
                    {
                        Wire.Messages => "output_config", Wire.Responses => "reasoning", _ => "reasoning_effort"
                    };
                    bool has = root.TryGetProperty(key, out var value);
                    string received = key == "reasoning_effort" ? root.Text(key) : value.Text("effort");
                    if (root.Text("model") != model || has != (level.Length != 0) || received != level ||
                        new[] { "reasoning_effort", "reasoning", "output_config", "effort" }
                            .Any(field => field != key && root.TryGetProperty(field, out _)) ||
                        root.TryGetProperty("thinking", out var thinking) != (agent.Kind == Adapter.DeepSeek && level != "") ||
                        thinking.ValueKind != JsonValueKind.Undefined && thinking.Text("type") != "enabled")
                        throw new Exception($"Invalid {provider.Kind} payload for '{level}'");
                    string reply = provider.Protocol switch
                    {
                        Wire.Messages => """{"stop_reason":"end_turn","content":[{"type":"text","text":"ok"}]}""",
                        Wire.Responses or Wire.AgentApi => """{"status":"completed","output":[{"type":"message","content":[{"type":"output_text","text":"ok"}]}]}""",
                        _ => """{"choices":[{"message":{"content":"ok"},"finish_reason":"stop"}]}"""
                    };
                    // Some services report a different value. The receipt must distinguish it.
                    if (level == "low") reply = "{\"" + key + "\":" +
                        (key == "reasoning_effort" ? "\"high\"" : "{\"effort\":\"high\"}") + "," + reply[1..];
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(reply) };
                }));
                var answer = await ApiAdapter.Run(req, default, client);
                if (trace.Data.RequestedEffort != (level == "" ? null : level) ||
                    trace.Data.ReportedEffort != (level == "low" ? "high" : null) || trace.Data.DifferentEffort != (level == "low") ||
                    trace.Data.SessionEffort != null ||
                    answer.Text != "ok" || trace.Data.ReportedModel != null) throw new Exception("Invalid effort evidence");
            }
            Check(sent == choices.Count + 1, $"{provider.Name} · default omits effort, {choices.Count} explicit levels checked on the wire");
        }
        bool contacted = false;
        using var deny = new HttpClient(new MockHttp(_ => { contacted = true; throw new Exception("unexpected transport"); }));
        var blocked = A("bad") with { Kind = Adapter.DeepSeek, Effort = "medium", SealedKey = fakeKey };
        try { await ApiAdapter.Run(new Request(blocked, "private", "", sandbox, true), default, deny); }
        catch (InvalidOperationException) { }
        Check(!contacted && !blocked.Ready, "invalid stored choice cannot fall through to an unconfigured API request");
    }

    private static async Task TestClientEffort()
    {
        var store = new Store(Path.Combine(sandbox, "model-process"));
        string host = Path.Combine(AppContext.BaseDirectory, "TaskChoir.Tests.exe");
        Agent[] originals = [
            new() { Id = "coder", Name = "Coder", Kind = Adapter.Codex, Location = host },
            new() { Id = "sonnet", Name = "Claude", Kind = Adapter.Claude, Location = host },
            new() { Id = "acp", Name = "ACP", Kind = Adapter.Acp, Location = host, Arguments = "--acp-effort" }
        ];
        var chosen = new Agent[]
        {
            originals[0] with { Model = "fixture-coder", Effort = "medium", ForTask = true },
            originals[1] with { Model = "fixture-sonnet", Effort = "low", ForTask = true },
            originals[2] with { Model = "fixture-acp", Effort = "high", ForTask = true }
        };
        Check(originals.Take(2).All(a => !ProcessAdapter.LaunchInfo(new Request(a, "x", "", sandbox, true))
            .ArgumentList.Any(s => s.Contains("effort") || s == "--model")), "CLI defaults add no model or effort flags");
        var policy = new WaitPolicy(WaitMode.Fixed, TimeSpan.FromSeconds(20));
        var queue = new SessionQueue(store, new AgentRunner());
        var r = Conductor.Create("synthetic brief effort-echo", store.Workspace, Flow.Parallel, 3,
            chosen.Select(a => new Seat(a.Id)).ToList(), "", chosen, true, HistoryMode.Encrypted);
        queue.Submit(r, originals, policy);
        await queue.Completion.WaitAsync(TimeSpan.FromSeconds(30));
        var opened = Store.ReadSession(store.History, r.Id);
        if (!opened.Done) throw new Exception(string.Join(" / ", opened.Parts.Select(p => p.Error + " " + p.Latest?.ExitCode)));
        Check(opened.Choices?.Length == 3 && opened.Parts.Select(p => p.Answer).SequenceEqual(
            ["fixture-coder medium", "fixture-sonnet low", "fixture-acp high"]) &&
            opened.Parts.All(p => p.Latest is { ReportedEffort: null, ExitCode: 0, HasReply: true } &&
                p.Latest.RequestedEffort == opened.ModelFor(originals.Single(a => a.Id == p.AgentId)).Effort),
            "three real Windows fixture processes saw the selected model and effort, including quoted Codex config and Claude flags");
        Check(opened.Parts[2].Latest is { SessionEffort: "high", SessionModel: "fixture-acp", ModelSource: ModelEvidence.Session } &&
            opened.Parts[1].Latest is { ReportedModel: "resolved-sonnet", RequestedModel: "fixture-sonnet", DifferentModel: true } &&
            originals.All(a => a.Effort == "" && a.Model == "") && Store.Report(opened).Contains("请求推理强度 medium"),
            "encrypted reopening and export separate client answers, requested effort, ACP session level and observed ID");
        Check(!JsonSerializer.Serialize(opened.Choices).Contains("Location") && !JsonSerializer.Serialize(opened.Choices).Contains("Arguments"),
            "task overrides persist no paths, credentials, or launch arguments");
        Reject(() => opened.ModelFor(originals[0] with { Kind = Adapter.Claude }), "a choice cannot migrate to another adapter");
        var probe = Conductor.ConnectionCheck(chosen, store.Workspace, HistoryMode.Temporary, 2);
        Check(probe.Choices?.Length == 3 && probe.ResolveModels(originals).SequenceEqual(chosen),
            "workspace test calls honor the inspected overrides without editing defaults");

        string prefix = "{\"id\":1,\"result\":{\"protocolVersion\":1}}\n";
        string initial = SessionOptions(2, "fixture-acp", "low");
        string end = """
            {"method":"session/update","params":{"sessionId":"effort-session","update":{"sessionUpdate":"agent_message_chunk","content":{"type":"text","text":"ok"}}}}
            {"id":4,"result":{"stopReason":"end_turn"}}
            """;
        async Task Refuse(string messages, string reason)
        {
            var trace = CallTrace.Begin(chosen[2], 1, false);
            using var sent = new StringWriter();
            try
            {
                await ProcessAdapter.SpeakAcp(new StringReader(prefix + messages + "\n" + end), sent,
                    new Request(chosen[2], "must-stay-local", "", sandbox, false, trace), default);
                throw new Exception("ACP unexpectedly accepted " + reason);
            }
            catch (InvalidDataException)
            {
                Check(!sent.ToString().Contains("session/prompt") && !sent.ToString().Contains("must-stay-local") &&
                    trace.Data.Submitted == null, "ACP withheld the brief on " + reason);
            }
        }
        await Refuse(initial.Replace("thought_level", "speed"), "a speed option instead of thought_level");
        await Refuse(initial.Replace("\"value\":\"high\"", "\"value\":\"custom\",\"label\":\"high\""), "a label without matching value");
        await Refuse(initial + "\n" + SessionOptions(5, "fixture-acp", "low"), "a refused effort change");
        await Refuse(initial + "\n" + SessionOptions(5, "unexpected", "high"), "a model change during effort selection");
        await Refuse(initial + "\n" + SessionOptions(5, "https://example.invalid/model", "high"), "a malformed model ID during effort selection");
        await Refuse(initial + "\n" + """{"id":5,"result":{}}""", "an unconfirmed effort");
        await Refuse(initial + "\n" + """{"id":5,"error":{"code":-32602}}""", "a rejected effort");
        await Refuse(initial + "\n" + SessionOptions(5, "fixture-acp", "high").Replace("compute", "other"), "a different selector ID");
        using var messages = new StringWriter();
        var already = CallTrace.Begin(chosen[2], 1, false);
        await ProcessAdapter.SpeakAcp(new StringReader(prefix + SessionOptions(2, "fixture-acp", "high") + "\n" + end),
            messages, new Request(chosen[2], "sample", "", sandbox, false, already), default);
        Check(!messages.ToString().Contains("set_config_option") && already.Data is { SessionEffort: "high", Submitted: not null },
            "matching ACP defaults need no extra configuration call");
        using var typed = new StringWriter();
        var named = SessionOptions(2, "fixture-acp", "high").Replace("compute", "reasoning_effort")
            .Replace("\"category\":\"thought_level\",", "");
        await ProcessAdapter.SpeakAcp(new StringReader(prefix + named + "\n" + end), typed,
            new Request(chosen[2], "sample", "", sandbox, false), default);
        Check(typed.ToString().Contains("session/prompt"), "ACP can explicitly name reasoning_effort when the optional category is absent");
    }
}
