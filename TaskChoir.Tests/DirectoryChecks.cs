using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Windows.Automation;
using System.Windows.Controls;
using static TaskChoir.Words;

namespace TaskChoir.Tests;

internal static partial class Checks
{
    private static int DirectoryFixture(string mode)
    {
        bool ready = false, second = false, complete = false;
        while (Console.ReadLine() is { } line)
        {
            if (line.Contains("private-brief") || line.Contains("private-role") || line.Contains("private-model-list")) return 39;
            using var json = JsonDocument.Parse(line);
            var command = json.RootElement;
            var method = command.Text("method");
            int id = command.CountOf("id");
            void Reply(object result) => Console.WriteLine(JsonSerializer.Serialize(new { id, result }));
            var p = command.GetProperty("params");
            switch (method)
            {
                case "initialize":
                    if (mode == "--directory-wait") { Thread.Sleep(25000); return 40; }
                    if (mode == "app-server") Reply(new { userAgent = "test" });
                    else Reply(new { protocolVersion = 1, agentCapabilities = new { sessionCapabilities = new { close = new { } } } });
                    break;
                case "initialized" when mode == "app-server": ready = true; break;
                case "model/list" when mode == "app-server" && ready:
                    if (p.GetProperty("includeHidden").GetBoolean()) return 42;
                    if (!second)
                    {
                        Reply(new
                        {
                            data = new object[]
                            {
                                new { id = "alias", model = "coder-2", displayName = "Coder Pro", isDefault = true, defaultReasoningEffort = "medium",
                                    supportedReasoningEfforts = new[] { new { reasoningEffort = "medium" }, new { reasoningEffort = "high" }, new { reasoningEffort = "unrecognized" } } },
                                new { id = "invisible", model = "hidden", hidden = true }
                            },
                            nextCursor = "model-page-2"
                        });
                        second = true;
                    }
                    else
                    {
                        if (p.Text("cursor") != "model-page-2") return 43;
                        Reply(new
                        {
                            data = new object[] { new { id = "coder-2" }, new { id = "coder-1", displayName = "Coder Lite",
                                supportedReasoningEfforts = new[] { new { reasoningEffort = "low" } } }, new { id = "--help" } }
                        });
                        complete = true;
                    }
                    break;
                case "session/new" when mode == "--directory":
                    if (p.Text("cwd") != Environment.CurrentDirectory || p.GetProperty("mcpServers").GetArrayLength() != 0) return 44;
                    Reply(DirectoryOptions("service/small"));
                    ready = true;
                    break;
                case "session/set_config_option" when ready && mode == "--directory":
                    if (p.Text("configId") != "select-route" || p.Text("value") != "service/larger" ||
                        p.Text("sessionId") != "empty-session") return 45;
                    Reply(DirectoryOptions("service/larger"));
                    break;
                case "session/close" when ready && mode == "--directory":
                    if (p.Text("sessionId") != "empty-session") return 46;
                    Console.WriteLine(JsonSerializer.Serialize(new { id, result = (object?)null }));
                    complete = true;
                    break;
                default: return 47;
            }
        }
        return complete ? 0 : 48;
    }

    private static object DirectoryOptions(string model)
    {
        string[] levels = model == "service/small" ? ["off", "low"] : ["medium", "high", "max"];
        return new
        {
            sessionId = "empty-session",
            configOptions = new object[]
            {
                new { category = "model", type = "select", id = "select-route", currentValue = model,
                    options = new[] { new { group = "service", name = "Service", options = new[] {
                        new { value = "service/small", name = "Small" }, new { value = "service/larger", name = "Larger" } } } } },
                new { category = "thought_level", type = "select", id = "reasoning_effort", currentValue = levels[0],
                    options = levels.Select(v => new { value = v, name = v }) }
            }
        };
    }

    private static async Task TestModelDirectory()
    {
        Zh = true;
        var local = new Store(Path.Combine(sandbox, "directory-fixtures"));
        string folder = Directory.CreateDirectory(Path.Combine(local.Root, "项目 空间")).FullName;
        string host = Path.Combine(AppContext.BaseDirectory, "TaskChoir.Tests.exe");
        var codex = new Agent { Id = "c", Kind = Adapter.Codex, Name = "Codex fixture", Location = host,
            Model = "manual", Role = "private-role", ModelList = "private-model-list" };
        var acp = codex with { Id = "d", Kind = Adapter.Acp, Name = "ACP fixture", Arguments = "--directory", Model = "" };
        var codexModels = await ModelDirectory.Read(codex, folder, default);
        Check(codexModels.Length == 2 && codexModels[0] is { Id: "coder-2", Title: "Coder Pro", DefaultLevel: "medium", Preferred: true } &&
            codexModels[0].Levels!.SequenceEqual(["medium", "high"]) && codexModels[1] is { Id: "coder-1", Levels: ["low"] },
            "Codex test process supports paged model/list without opening a task or exposing hidden items");
        var acpModels = await ModelDirectory.Read(acp, folder, default);
        Check(acpModels is [{ Id: "service/small", Levels: ["off", "low"] }, { Id: "service/larger", Levels: null }],
            "ACP query matches process cwd, reads grouped options and closes only its empty session");
        var changed = await ModelDirectory.Read(acp with { Model = "service/larger" }, folder, default);
        Check(changed is [{ Id: "service/larger", Levels: ["medium", "high", "max"] }, { Id: "service/small", Levels: null }],
            "rechecking an advertised ACP ID gets only the selected model's effort levels");
        var absent = await ModelDirectory.Read(acp with { Model = "private-invalid" }, folder, default);
        Check(absent.First().Id == "service/small", "an unadvertised model cannot initiate a configuration change");
        using var cancelled = new CancellationTokenSource(TimeSpan.FromMilliseconds(750));
        var start = System.Diagnostics.Stopwatch.StartNew();
        bool stopped = false;
        try { await ModelDirectory.Read(acp with { Arguments = "--directory-wait" }, folder, cancelled.Token); }
        catch (OperationCanceledException) { stopped = true; }
        Check(stopped && start.Elapsed < TimeSpan.FromSeconds(7), "cancelling discovery terminates a stalled fixture promptly");
        string legacy = """
            {"id":1,"result":{"protocolVersion":1}}
            {"id":9,"method":"session/request_permission","params":{}}
            {"id":2,"result":{"sessionId":"id","models":{"currentModelId":"abc","availableModels":[{"modelId":"abc","name":"Legacy"},{"modelId":"xyz","name":"Alternate"}]}}}
            """;
        using var sent = new StringWriter();
        var old = await ModelDirectory.QueryClient(acp, folder, new StringReader(legacy + "\n"), sent, default);
        Check(old.Select(x => x.Id).SequenceEqual(["abc", "xyz"]) && sent.ToString().Contains("cancelled") &&
            !sent.ToString().Contains("session/prompt"), "legacy ACP model lists work and permission requests are denied");
        async Task RejectStream(string input, string reason)
        {
            try { await ModelDirectory.QueryClient(codex, folder, new StringReader(input), new StringWriter(), default); }
            catch (InvalidDataException) { Check(true, reason); return; }
            throw new Exception(reason);
        }
        await RejectStream("{\"id\":1,\"result\":{}}\n" +
            "{\"id\":2,\"result\":{\"data\":[],\"nextCursor\":\"again\"}}\n{\"id\":3,\"result\":{\"data\":[],\"nextCursor\":\"again\"}}\n",
            "a repeated model-list cursor cannot loop");
        await RejectStream(new string(' ', 4 * 1024 * 1024 + 30), "a client emitting an oversized unterminated line is stopped");
        await RejectStream("{\"id\":1,\"method\":\"fs/readFile\",\"params\":{}}\n", "client directory reads decline unrelated RPC requests");
        await TestApiDirectory();
        await TestDirectoryView(local, codex, acp, folder);
        await TestAddProgram();
    }

    private static async Task TestDirectoryLimit()
    {
        var client = new Agent { Kind = Adapter.Acp, Name = "Stalled test", Arguments = "--directory-wait",
            Location = Path.Combine(AppContext.BaseDirectory, "TaskChoir.Tests.exe") };
        var watch = System.Diagnostics.Stopwatch.StartNew();
        try { await ModelDirectory.Read(client, sandbox, default); }
        catch (InvalidOperationException e) when (e.Message.Contains("超时") || e.Message.Contains("timed out"))
        {
            Check(watch.Elapsed.TotalSeconds is >= 19 and < 25, "20-second real-time model directory deadline kills a stalled process");
            return;
        }
        throw new Exception("missing timeout");
    }

    private static async Task TestApiDirectory()
    {
        string key = Guid.NewGuid().ToString("N");
        string sealedKey = Store.Seal(key);
        Dictionary<Adapter, string> routes = new()
        {
            [Adapter.OpenAi] = "https://api.openai.com/v1/models", [Adapter.OpenAiResponses] = "https://api.openai.com/v1/models",
            [Adapter.Grok] = "https://api.x.ai/v1/models", [Adapter.Gemini] = "https://generativelanguage.googleapis.com/v1beta/openai/models",
            [Adapter.Anthropic] = "https://api.anthropic.com/v1/models", [Adapter.DeepSeek] = "https://api.deepseek.com/models",
            [Adapter.Kimi] = "https://api.moonshot.cn/v1/models", [Adapter.KimiIntl] = "https://api.moonshot.ai/v1/models",
            [Adapter.Ollama] = "http://127.0.0.1:11434/v1/models", [Adapter.LmStudio] = "http://127.0.0.1:1234/v1/models",
            [Adapter.LlamaCpp] = "http://127.0.0.1:8080/v1/models", [Adapter.Vllm] = "http://127.0.0.1:8000/v1/models",
            [Adapter.Compatible] = "https://example.invalid/course/v1/models", [Adapter.CustomMessages] = "https://example.invalid/course/v1/models",
            [Adapter.CustomResponses] = "https://example.invalid/course/v1/models"
        };
        string[] endpoints = ["chat/completions", "responses", "messages"];
        foreach (var pair in routes)
        {
            var provider = Providers.Get(pair.Key)!;
            string path = provider.Group == ProviderGroup.Custom ? "https://example.invalid/course/v1/" +
                endpoints[provider.Protocol == Wire.Chat ? 0 : provider.Protocol == Wire.Responses ? 1 : 2] : provider.Address;
            var a = new Agent { Kind = pair.Key, Location = path, SealedKey = sealedKey, Role = "private-role", Model = "" };
            int count = 0;
            using var http = new HttpClient(new MockHttp(request =>
            {
                count++;
                if (request.Method != HttpMethod.Get || request.RequestUri?.AbsoluteUri != pair.Value || request.Content != null ||
                    (provider.Protocol == Wire.Messages ? request.Headers.GetValues("x-api-key").Single() != key ||
                    request.Headers.Authorization != null : request.Headers.Authorization?.Parameter != key))
                    throw new Exception("unexpected model-list request");
                var body = JsonSerializer.Serialize(new { data = new object[]
                {
                    new { id = "family/id", display_name = "Visible choice" }, new { id = "family/id" }, new { id = "a" + key },
                    new { id = "sk-" + new string('q', 30) }, new { id = "https://example.invalid" }, new { id = "multi\nline" }
                } });
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
            }));
            var result = await ModelDirectory.Read(a, "", default, http);
            Check(count == 1 && result is [{ Id: "family/id", Title: "Visible choice", Levels: null }],
                $"{pair.Key} directory uses the reviewed GET route with no prompt and filters secrets and duplicate IDs");
        }
        Reject(() => ModelDirectory.Endpoint(A("invalid") with { Location = "https://example.invalid/secret" }),
            "a nonstandard endpoint is never guessed from an arbitrary path");
        Reject(() => ModelDirectory.Endpoint(A("loop") with { Kind = Adapter.Vllm, Location = "https://example.invalid/v1/chat/completions" }),
            "loopback model lists refuse external hosts");
        Reject(() => ModelDirectory.Endpoint(A("unknown") with { Kind = Adapter.Perplexity }),
            "adapters without a reviewed catalog keep manual entry only");
        int requests = 0;
        using var redirect = new HttpClient(new MockHttp(_ =>
        {
            requests++;
            var result = new HttpResponseMessage(HttpStatusCode.Redirect);
            result.Headers.Location = new Uri("https://untrusted.invalid/");
            return Task.FromResult(result);
        }));
        try { await ModelDirectory.Read(A("test"), "", default, redirect); }
        catch (InvalidOperationException ex) when (ex.Message.Contains("302")) { }
        Check(requests == 1, "redirects do not trigger secondary credentialed requests");
    }
}
