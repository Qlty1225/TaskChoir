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
        if (!ValidEndpoint(member.Host))
            throw new InvalidOperationException(T("请使用 HTTPS 接口或本机回环地址。", "Use HTTPS or a loopback URL."));
        using var message = new HttpRequestMessage(HttpMethod.Post, member.Host);
        var secret = Store.Key(member);
        if (secret.Length > 0) message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", secret);
        else if (member.Kind != Adapter.Compatible) throw new InvalidOperationException(T("请设置 API 密钥。", "Set up an API key."));
        message.Content = JsonContent.Create(new
        {
            model = member.Model,
            messages = new[] { new { role = "user", content = request.Prompt } },
            stream = false
        });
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
        var root = doc.RootElement;
        if (!root.TryGetProperty("choices", out var choices) || choices.GetArrayLength() == 0)
            throw new InvalidDataException(T("响应中没有可用的答案。", "No answer returned."));
        var choice = choices[0];
        if (choice.Text("finish_reason") is { Length: > 0 } stop && stop != "stop")
            throw new InvalidDataException(T("服务未正常完成，已阻止传递截断的答案。", "The provider did not finish normally. Incomplete output was not forwarded."));
        var model = root.Text("model");
        root.TryGetProperty("usage", out var usage);
        return new Output(choice.GetProperty("message").Text("content"), model,
            usage.CountOf("prompt_tokens"), usage.CountOf("completion_tokens"));
    }

    internal static string Text(this JsonElement element, string field) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(field, out var s) && s.ValueKind == JsonValueKind.String ? s.GetString() ?? "" : "";
    internal static int CountOf(this JsonElement element, string field) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(field, out var n) &&
        n.ValueKind == JsonValueKind.Number && n.TryGetInt32(out var v) ? v : 0;
}
