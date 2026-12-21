using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;

namespace TaskChoir.Tests;

internal static partial class Checks
{
    private static async Task TestProviders()
    {
        var catalog = Providers.All;
        Check(catalog.Count == 56 && catalog.Select(p => p.Kind).Distinct().Count() == catalog.Count &&
            Enum.GetValues<Adapter>().All(kind => new Agent { Kind = kind }.Local || Providers.Get(kind) != null),
            "every supported adapter has exactly one catalog entry");
        Check(Providers.Search("千问", ProviderGroup.China).Single().Kind == Adapter.Qwen &&
            Providers.Search("claude", ProviderGroup.Global).Single().Kind == Adapter.Anthropic &&
            Providers.Search("copilot").Single().Kind == Adapter.Copilot &&
            Providers.Search("llama", ProviderGroup.Platforms).Any(), "provider search handles names, aliases and groups");

        string token = Guid.NewGuid().ToString("N");
        var protectedToken = Store.Seal(token);
        var requests = new List<Agent>();
        foreach (var provider in catalog.Where(p => p.IsApi))
        {
            string address = provider.Kind switch
            {
                Adapter.Azure => "project-123",
                Adapter.Bedrock => "us-east-1",
                _ when provider.Group == ProviderGroup.Local => provider.Address,
                _ when provider.Group == ProviderGroup.Custom => "https://example.invalid/test",
                _ => ""
            };
            var agent = new Agent { Kind = provider.Kind, Name = provider.Title, Model = "test-model", Location = address, SealedKey = protectedToken };
            requests.Add(agent);
            bool valid = agent.Ready;
            using var client = new HttpClient(new MockHttp(async message =>
            {
                var body = await message.Content!.ReadAsStringAsync();
                using var json = JsonDocument.Parse(body);
                var obj = json.RootElement;
                valid &= message.Method == HttpMethod.Post && message.RequestUri!.AbsoluteUri == agent.Host &&
                    !body.Contains(token) && obj.Text("model") == "test-model" && !obj.GetProperty("stream").GetBoolean();
                valid &= provider.Protocol switch
                {
                    Wire.Messages => message.Headers.GetValues("x-api-key").Single() == token &&
                        message.Headers.Contains("anthropic-version") && obj.GetProperty("max_tokens").GetInt32() > 0 && message.Headers.Authorization == null,
                    Wire.Azure => message.Headers.GetValues("api-key").Single() == token && message.Headers.Authorization == null,
                    _ => message.Headers.Authorization?.Scheme == "Bearer" && message.Headers.Authorization.Parameter == token
                };
                if (provider.Protocol is Wire.Responses or Wire.AgentApi)
                    valid &= obj.Text("input") == "sample request" && !obj.TryGetProperty("messages", out _) &&
                        (provider.Protocol != Wire.Responses || obj.GetProperty("store").ValueKind == JsonValueKind.False);
                else valid &= obj.GetProperty("messages")[0].Text("content") == "sample request";
                string reply = provider.Protocol switch
                {
                    Wire.Messages => """{"content":[{"type":"thinking","thinking":"omitted"},{"type":"text","text":"answer"}],"stop_reason":"end_turn","usage":{"input_tokens":7,"output_tokens":2}}""",
                    Wire.Responses or Wire.AgentApi => """{"status":"completed","output":[{"type":"reasoning"},{"type":"message","role":"assistant","content":[{"type":"output_text","text":"answer"}]}],"usage":{"input_tokens":7,"output_tokens":2}}""",
                    _ => """{"choices":[{"message":{"content":"<think>omit</think>answer","reasoning_content":"omitted"},"finish_reason":"stop"}],"usage":{"prompt_tokens":7,"completion_tokens":2}}"""
                };
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(reply) };
            }));
            var result = await ApiAdapter.Run(new Request(agent, "sample request", "", sandbox, false), default, client);
            Check(valid && result is { Text: "answer", Input: 7, OutputTokens: 2 }, $"local HTTP fixture for {provider.Kind}");
        }
        var store = new Store(Path.Combine(sandbox, "profiles"));
        store.Write(new Settings { Agents = requests });
        var restored = store.ReadSettings().Agents;
        Check(restored.Select(a => (a.Kind, a.Host)).SequenceEqual(requests.Select(a => (a.Kind, a.Host))) &&
            !File.ReadAllText(Path.Combine(store.Root, "settings.json")).Contains(token), "provider IDs, endpoints and encrypted keys survive restart");
        Check(Providers.Get(Adapter.Qwen)!.Resolve("ws-abc") == "https://ws-abc.cn-beijing.maas.aliyuncs.com/compatible-mode/v1/chat/completions" &&
            Providers.Get(Adapter.QwenIntl)!.Resolve("ws-abc").Contains(".ap-southeast-1.") &&
            Providers.Get(Adapter.Azure)!.Resolve("app") == "https://app.openai.azure.com/openai/v1/chat/completions" &&
            Providers.Get(Adapter.Bedrock)!.Resolve("us-east-1") == "https://bedrock-mantle.us-east-1.api.aws/v1/chat/completions",
            "region and workspace profiles resolve to their service domains");
        Check(catalog.Where(p => p.HasResource).All(p => p.Resolve("not.a.resource").Length == 0) &&
            catalog.Where(p => p.Group == ProviderGroup.Local).All(p => !p.Allows("https://example.invalid/v1")) &&
            catalog.Where(p => p.Group is ProviderGroup.Custom or ProviderGroup.Local).All(p => p.Option == ""),
            "local profiles stay on loopback and custom URLs receive no provider environment key");
        static Output Decode(Wire kind, string response)
        {
            using var doc = JsonDocument.Parse(response);
            return ApiAdapter.Decode(kind, doc.RootElement);
        }
        Reject(() => Decode(Wire.Messages, """{"stop_reason":"max_tokens","content":[{"type":"text","text":"incomplete"}]}"""), "truncated Messages response not forwarded");
        Reject(() => Decode(Wire.Responses, """{"status":"incomplete","output":[]}"""), "unfinished Responses output not forwarded");
        Reject(() => Decode(Wire.AgentApi, """{"status":"completed","output":[{"type":"reasoning","content":[]}]}"""), "no provider metadata forwarded as an answer");
        Reject(() => Decode(Wire.Chat, """{"choices":[{"message":{"content":"partial"},"finish_reason":"length"}]}"""), "truncated Chat Completions result not forwarded");

        foreach (var p in catalog.Where(p => p.HasLauncher))
        {
            var launcher = new Agent { Kind = p.Kind, Location = Path.Combine(sandbox, p.Address + ".cmd"), Arguments = "ignored", Model = "fixture-model" };
            var request = new Request(launcher, "synthetic brief", "", sandbox, false);
            var cmd = ProcessAdapter.LaunchInfo(request);
            // With "dotnet TaskChoir.Tests.dll" ProcessPath points at the .NET
            // host, which is not the test binary implementing the ACP protocol.
            var executable = launcher with { Location = Path.Combine(AppContext.BaseDirectory, "TaskChoir.Tests.exe") };
            var process = ProcessAdapter.LaunchInfo(request with { Agent = executable });
            Check(cmd.Arguments.EndsWith(p.Option + "\"") && !cmd.Arguments.Contains("synthetic") && !cmd.Arguments.Contains("ignored") &&
                !ProcessAdapter.Allowed(launcher with { Location = Path.Combine(sandbox, "different.cmd") }) &&
                process.ArgumentList.SequenceEqual(p.Option.Split(' ')), $"fixed launcher for {p.Name}");
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var capture = CallTrace.Begin(executable, 1, false);
            var answer = await ProcessAdapter.Run(request with { Agent = executable, Trace = capture }, timeout.Token);
            Check(answer.Text == "acp-response" && answer.Model == "" && capture.Data.ReportedModel == null &&
                capture.Data.RequestedModel == "fixture-model" && capture.Data.ModelSource == ModelEvidence.Selection &&
                capture.Data.SessionId == "test-session" && capture.Data.ProcessId > 0, $"ACP acknowledgement does not invent model evidence for {p.Name}");
        }
    }
}
