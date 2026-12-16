using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using static TaskChoir.Words;

namespace TaskChoir;

internal sealed class AgentRunner : IRunner
{
    public Task<Output> Run(Request request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (request.Agent.Local) return Task.FromResult(Offline.Analyze(request, token));
        return request.Agent.IsApi ? ApiAdapter.Run(request, token) : ProcessAdapter.Run(request, token);
    }
}

internal static class ApiAdapter
{
    private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
    {
        Timeout = Timeout.InfiniteTimeSpan
    };
    public static bool ValidEndpoint(string endpoint) =>
        Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) && uri.UserInfo.Length == 0 &&
        uri.Fragment.Length == 0 && uri.Query.Length == 0 &&
        (uri.Scheme == Uri.UriSchemeHttps || (uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback));

    internal static async Task<Output> Run(Request request, CancellationToken ct, HttpClient? http = null)
    {
        var member = request.Agent;
        var provider = member.Provider;
        if (provider == null || !provider.Allows(member.Host) || string.IsNullOrWhiteSpace(member.Model))
            throw new InvalidOperationException(T("请检查接口地址和模型 ID。", "Check endpoint and model ID."));
        using var message = new HttpRequestMessage(HttpMethod.Post, member.Host);
        var secret = Store.Key(member);
        if (string.IsNullOrWhiteSpace(secret) && !member.KeyOptional)
            throw new InvalidOperationException(T("请设置 API 密钥。", "Set up an API key."));
        string model = member.Model;
        string input = request.Prompt;
        var messages = new[] { new { role = "user", content = input } };
        if (provider.Protocol == Wire.Messages)
        {
            if (secret.Length > 0) message.Headers.Add("x-api-key", secret);
            message.Headers.Add("anthropic-version", "2023-06-01");
            message.Content = JsonContent.Create(new { model, messages, max_tokens = 4096, stream = false });
        }
        else
        {
            if (provider.Protocol == Wire.Azure) message.Headers.Add("api-key", secret);
            else if (secret.Length > 0) message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", secret);
            message.Content = provider.Protocol switch
            {
                Wire.Responses => JsonContent.Create(new { model, input, store = false, stream = false }),
                Wire.AgentApi => JsonContent.Create(new { model, input, stream = false }),
                _ => JsonContent.Create(new { model, messages, stream = false })
            };
        }
        using var response = await (http ?? Client).SendAsync(message, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode)
        {
            string cause = response.StatusCode switch
            {
                HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => T("检查密钥和模型访问权限。", "Check API key and model access."),
                HttpStatusCode.TooManyRequests => T("达到请求上限，请稍后手动重试。", "Rate limited. Retry later."),
                HttpStatusCode.NotFound => T("检查接口地址和模型名称。", "Check the URL and model ID."),
                _ => T("服务未接受本次请求。", "Provider rejected this request.")
            };
            throw new InvalidOperationException($"HTTP {(int)response.StatusCode} · " + cause);
        }
        using var body = await response.Content.ReadAsStreamAsync(ct);
        using var buffer = new MemoryStream();
        var block = new byte[16384];
        int n;
        while ((n = await body.ReadAsync(block, ct)) > 0)
        {
            if (buffer.Length + n > 4_000_000) throw new InvalidDataException(T("服务返回数据量过大。", "Response exceeds limit."));
            buffer.Write(block, 0, n);
        }
        using var doc = JsonDocument.Parse(buffer.ToArray());
        return Decode(provider.Protocol, doc.RootElement);
    }

    internal static Output Decode(Wire protocol, JsonElement root)
    {
        static InvalidDataException Incomplete() => new(T("服务未返回完整的文本答复，已停止转交。", "The service did not return a complete text response."));
        if (root.ValueKind != JsonValueKind.Object || root.TryGetProperty("error", out var error) && error.ValueKind != JsonValueKind.Null)
            throw Incomplete();
        var model = root.Text("model");
        root.TryGetProperty("usage", out var usage);
        Output Answer(string text, bool chat = false)
        {
            if (string.IsNullOrWhiteSpace(text)) throw Incomplete();
            return new Output(text, model, usage.CountOf(chat ? "prompt_tokens" : "input_tokens"),
                usage.CountOf(chat ? "completion_tokens" : "output_tokens"));
        }
        if (protocol == Wire.Messages)
        {
            if (root.Text("stop_reason") is not ("end_turn" or "stop_sequence") ||
                !root.TryGetProperty("content", out var parts) || parts.ValueKind != JsonValueKind.Array) throw Incomplete();
            var text = parts.EnumerateArray().Where(x => x.Text("type") == "text").Select(x => x.Text("text"));
            return Answer(string.Join("\n", text));
        }
        if (protocol is Wire.Responses or Wire.AgentApi)
        {
            if (root.Text("status") is not ("" or "completed") ||
                !root.TryGetProperty("output", out var output) || output.ValueKind != JsonValueKind.Array) throw Incomplete();
            var answers = new List<string>();
            foreach (var item in output.EnumerateArray())
            {
                if (item.Text("type") != "message" || item.Text("role") is not ("" or "assistant")) continue;
                if (item.Text("status") is not ("" or "completed") ||
                    root.Text("status") == "" && item.Text("status") == "" ||
                    !item.TryGetProperty("content", out var blocks) || blocks.ValueKind != JsonValueKind.Array) throw Incomplete();
                foreach (var block in blocks.EnumerateArray())
                {
                    if (block.Text("type") == "refusal") throw Incomplete();
                    if (block.Text("type") == "output_text") answers.Add(block.Text("text"));
                }
            }
            return Answer(string.Join("\n", answers));
        }
        if (!root.TryGetProperty("choices", out var choices) || choices.ValueKind != JsonValueKind.Array || choices.GetArrayLength() == 0)
            throw new InvalidDataException(T("响应中没有可用的答案。", "No answer returned."));
        var choice = choices[0];
        if (choice.Text("finish_reason") is { Length: > 0 } stop && stop != "stop")
            throw new InvalidDataException(T("服务未正常完成，已阻止传递截断的答案。", "The provider did not finish normally. Incomplete output was not forwarded."));
        if (!choice.TryGetProperty("message", out var answer)) throw Incomplete();
        string body = answer.Text("content").TrimStart();
        if (body.StartsWith("<think>", StringComparison.OrdinalIgnoreCase))
        {
            int end = body.IndexOf("</think>", StringComparison.OrdinalIgnoreCase);
            if (end < 0) throw Incomplete();
            body = body[(end + 8)..].TrimStart();
        }
        return Answer(body, chat: true);
    }

    internal static string Text(this JsonElement element, string field) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(field, out var s) && s.ValueKind == JsonValueKind.String ? s.GetString() ?? "" : "";
    internal static int CountOf(this JsonElement element, string field) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(field, out var n) &&
        n.ValueKind == JsonValueKind.Number && n.TryGetInt32(out var v) ? v : 0;
}
