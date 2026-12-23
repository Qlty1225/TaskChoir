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
        if (request.Frame != null && !ScreenFrame.Supported(request.Agent)) throw ScreenFrame.Unsupported();
        if (request.Agent.Local) return Task.FromResult(Offline.Analyze(request, token));
        return request.Agent.IsApi ? ApiAdapter.Run(request, token) : ProcessAdapter.Run(request, token);
    }
}

internal static class ApiAdapter
{
    internal static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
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
        ModelOptions.Check(member);
        using var message = new HttpRequestMessage(HttpMethod.Post, member.Host);
        var secret = Store.Key(member);
        if (string.IsNullOrWhiteSpace(secret) && !member.KeyOptional)
            throw new InvalidOperationException(T("请设置 API 密钥。", "Set up an API key."));
        var payload = new Dictionary<string, object> { ["model"] = member.Model, ["stream"] = false };
        string input = request.Prompt;
        if (request.Frame is { } frame)
        {
            ct.ThrowIfCancellationRequested();
            if (!ScreenFrame.Supported(member)) throw ScreenFrame.Unsupported();
            var data = Convert.ToBase64String(frame.Encode());
            string url = "data:image/png;base64," + data;
            object[] blocks = provider.Protocol switch
            {
                Wire.Responses => [new { type = "input_text", text = input }, new { type = "input_image", image_url = url }],
                Wire.Messages => [new { type = "text", text = input },
                    new { type = "image", source = new { type = "base64", media_type = "image/png", data } }],
                Wire.Chat or Wire.Azure => [new { type = "text", text = input }, new { type = "image_url", image_url = new { url } }],
                _ => throw ScreenFrame.Unsupported()
            };
            payload[provider.Protocol == Wire.Responses ? "input" : "messages"] = new[] { new { role = "user", content = blocks } };
        }
        else if (provider.Protocol is Wire.Responses or Wire.AgentApi) payload["input"] = input;
        else payload["messages"] = new[] { new { role = "user", content = input } };
        if (provider.Protocol == Wire.Responses) payload["store"] = false;
        if (provider.Protocol == Wire.Messages)
        {
            if (secret.Length > 0) message.Headers.Add("x-api-key", secret);
            message.Headers.Add("anthropic-version", "2023-06-01");
            payload["max_tokens"] = 4096;
        }
        else
        {
            if (provider.Protocol == Wire.Azure) message.Headers.Add("api-key", secret);
            else if (secret.Length > 0) message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", secret);
        }
        if (member.Effort is { Length: > 0 } effort)
        {
            if (provider.Protocol == Wire.Responses) payload["reasoning"] = new { effort };
            else if (provider.Protocol == Wire.Messages) payload["output_config"] = new { effort };
            else payload["reasoning_effort"] = effort;
            if (member.Kind == Adapter.DeepSeek) payload["thinking"] = new { type = "enabled" };
        }
        message.Content = JsonContent.Create(payload);
        ct.ThrowIfCancellationRequested();
        var trace = request.Trace;
        if (trace != null)
        {
            if (member.Kind is Adapter.OpenAi or Adapter.OpenAiResponses)
                message.Headers.Add("X-Client-Request-Id", trace.Data.Id);
            trace.Data = trace.Data with { Submitted = DateTimeOffset.UtcNow };
            trace.Progress(CallSignal.Submitted);
        }
        using var response = await (http ?? Client).SendAsync(message, HttpCompletionOption.ResponseHeadersRead, ct);
        if (trace != null)
        {
            trace.Data = trace.Data with { ResponseAt = DateTimeOffset.UtcNow, HttpStatus = (int)response.StatusCode };
            trace.Progress(CallSignal.Headers);
            foreach (string name in new[] { "x-request-id", "request-id", "x-ms-request-id", "apim-request-id",
                "x-amzn-requestid", "x-goog-request-id", "x-dashscope-request-id", "x-trace-id" })
            {
                if (!response.Headers.TryGetValues(name, out var values) ||
                    CallTrace.Value(values.FirstOrDefault(), secret) is not { } id) continue;
                trace.Data = trace.Data with { RequestId = id, RequestIdField = name };
                break;
            }
        }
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
        // A 4 MB image needs 5,333,336 base64 characters plus the JSON envelope.
        int maxResponseBytes = request.ImageRequested ? 6_000_000 : 4_000_000;
        var block = new byte[16384];
        int n;
        while ((n = await body.ReadAsync(block, ct)) > 0)
        {
            if (buffer.Length + n > maxResponseBytes) throw new InvalidDataException(T("服务返回数据量过大。", "Response exceeds limit."));
            trace?.Progress(CallSignal.Receiving);
            buffer.Write(block, 0, n);
        }
        using var doc = JsonDocument.Parse(buffer.ToArray());
        var root = doc.RootElement;
        if (trace != null && root.ValueKind == JsonValueKind.Object)
        {
            string? Field(string name) => CallTrace.Value(root.Text(name), secret);
            trace.Report(Field("model"), ModelEvidence.Api, "model");
            string echo = provider.Protocol switch
            {
                Wire.Responses => root.TryGetProperty("reasoning", out var r) ? r.Text("effort") : "",
                Wire.Messages => root.TryGetProperty("output_config", out var o) ? o.Text("effort") : "",
                _ => root.Text("reasoning_effort")
            };
            if (ModelOptions.Known(echo)) trace.Data = trace.Data with { ReportedEffort = echo };
            trace.ReportCost(root);
            trace.Version(root, secret: secret);
            trace.Data = trace.Data with
            {
                RequestId = trace.Data.RequestId ?? Field("request_id"),
                RequestIdField = trace.Data.RequestIdField ?? (Field("request_id") == null ? null : "request_id"),
                ResponseId = Field("id") ?? Field("responseId"),
                Fingerprint = Field("system_fingerprint")
            };
            if (root.TryGetProperty("usage", out var usage)) trace.Usage(usage);
        }
        var result = Decode(provider.Protocol, root, request.ImageRequested);
        trace?.Progress(CallSignal.Result);
        trace?.TextReceived();
        return result;
    }

    internal static Output Decode(Wire protocol, JsonElement root) => Decode(protocol, root, false);

    internal static Output Decode(Wire protocol, JsonElement root, bool imageRequested)
    {
        static InvalidDataException Incomplete() => new(T("服务未返回完整答复，已停止转交。", "The service did not return a complete response."));
        if (root.ValueKind != JsonValueKind.Object || root.TryGetProperty("error", out var error) && error.ValueKind != JsonValueKind.Null)
            throw Incomplete();
        var model = root.Text("model");
        root.TryGetProperty("usage", out var usage);
        byte[]? image = null;
        Output Answer(string text, bool chat = false, bool finalAssistant = true)
        {
            if (imageRequested && InlineArtwork.ContainsData(text))
            {
                if (!finalAssistant) throw Incomplete();
                text = InlineArtwork.Extract(text, ref image);
            }
            if (image != null && string.IsNullOrWhiteSpace(text)) text = T("成员已返回图片。", "Image received from agent.");
            if (string.IsNullOrWhiteSpace(text)) throw Incomplete();
            return new Output(text, model, usage.CountOf(chat ? "prompt_tokens" : "input_tokens"),
                usage.CountOf(chat ? "completion_tokens" : "output_tokens")) { ImagePng = image };
        }
        if (protocol == Wire.Messages)
        {
            if (root.Text("stop_reason") is not ("end_turn" or "stop_sequence") ||
                !root.TryGetProperty("content", out var parts) || parts.ValueKind != JsonValueKind.Array) throw Incomplete();
            if (imageRequested && root.Text("role") is not ("" or "assistant")) throw Incomplete();
            var text = new List<string>();
            foreach (var block in parts.EnumerateArray())
            {
                if (imageRequested && block.Text("role") is not ("" or "assistant")) continue;
                if (block.Text("type") == "text") text.Add(block.Text("text"));
                if (!imageRequested || root.Text("role") != "assistant") continue;
                if (block.Text("type") is "refusal" or "tool_use") throw Incomplete();
                if (block.Text("type") == "image" && block.Text("role") is "" or "assistant" &&
                    block.TryGetProperty("source", out var source) && source.Text("type") == "base64")
                    image ??= NativeImage.Decode(source.Text("media_type"), source.Text("data"));
            }
            return Answer(string.Join("\n", text), finalAssistant: root.Text("role") == "assistant");
        }
        if (protocol is Wire.Responses or Wire.AgentApi)
        {
            if (root.Text("status") is not ("" or "completed") ||
                !root.TryGetProperty("output", out var output) || output.ValueKind != JsonValueKind.Array) throw Incomplete();
            var answers = new List<string>();
            foreach (var item in output.EnumerateArray())
            {
                if (imageRequested && item.Text("type") == "image_generation_call" && item.Text("role") is "" or "assistant")
                {
                    if (root.Text("status") != "completed" || item.Text("status") != "completed") throw Incomplete();
                    image ??= item.Text("output_format") switch
                    {
                        "" or "png" => NativeImage.Decode("image/png", item.Text("result")),
                        "jpeg" or "jpg" => NativeImage.Decode("image/jpeg", item.Text("result")),
                        _ => null
                    };
                    continue;
                }
                if (item.Text("type") != "message" || item.Text("role") is not ("" or "assistant")) continue;
                if (item.Text("status") is not ("" or "completed") ||
                    root.Text("status") == "" && item.Text("status") == "" ||
                    !item.TryGetProperty("content", out var blocks) || blocks.ValueKind != JsonValueKind.Array) throw Incomplete();
                foreach (var block in blocks.EnumerateArray())
                {
                    if (imageRequested && block.Text("role") is not ("" or "assistant")) continue;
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
        if (choice.ValueKind != JsonValueKind.Object || !choice.TryGetProperty("message", out var answer)) throw Incomplete();
        if (imageRequested && answer.Text("role") is not ("" or "assistant")) throw Incomplete();
        string body = answer.Text("content").TrimStart();
        bool finalAssistant = choice.Text("finish_reason") == "stop" && answer.Text("role") == "assistant";
        if (imageRequested && finalAssistant)
        {
            if (answer.Text("refusal").Length > 0 ||
                answer.TryGetProperty("tool_calls", out var tools) && tools.ValueKind == JsonValueKind.Array && tools.GetArrayLength() > 0)
                throw Incomplete();
            if (answer.TryGetProperty("images", out var images) && images.ValueKind == JsonValueKind.Array)
                foreach (var block in images.EnumerateArray())
                    if (block.Text("type") is "" or "image_url") image ??= InlineImage(block);
            if (answer.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array)
            {
                var text = new List<string>();
                foreach (var block in content.EnumerateArray())
                {
                    if (block.Text("role") is not ("" or "assistant")) continue;
                    if (block.Text("type") == "refusal") throw Incomplete();
                    if (block.Text("type") == "text") text.Add(block.Text("text"));
                    if (block.Text("type") == "image_url") image ??= InlineImage(block);
                }
                body = string.Join("\n", text).TrimStart();
            }
        }
        if (body.StartsWith("<think>", StringComparison.OrdinalIgnoreCase))
        {
            int end = body.IndexOf("</think>", StringComparison.OrdinalIgnoreCase);
            if (end < 0) throw Incomplete();
            body = body[(end + 8)..].TrimStart();
        }
        return Answer(body, chat: true, finalAssistant: finalAssistant);
    }

    private static byte[]? InlineImage(JsonElement block)
    {
        if (block.ValueKind != JsonValueKind.Object || block.Text("role") is not ("" or "assistant") ||
            !block.TryGetProperty("image_url", out var image)) return null;
        var url = image.ValueKind == JsonValueKind.String ? image.GetString()! : image.Text("url");
        return InlineArtwork.Decode(url);
    }

    internal static string Text(this JsonElement element, string field) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(field, out var s) && s.ValueKind == JsonValueKind.String ? s.GetString() ?? "" : "";
    internal static int CountOf(this JsonElement element, string field) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(field, out var n) &&
        n.ValueKind == JsonValueKind.Number && n.TryGetInt32(out var v) ? v : 0;
}
