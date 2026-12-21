using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using static TaskChoir.Words;

namespace TaskChoir;

// A directory read is a separate, explicit user action. It accepts no prompt,
// attached text, history, role or callback for making a model request.
internal sealed record ListedModel(string Id, string Title, string[]? Levels = null, string? DefaultLevel = null,
    bool Preferred = false);

internal static partial class ModelDirectory
{
    private const int MaxBytes = 4 * 1024 * 1024;
    private const int MaxModels = 2048;

    internal static bool Supported(Adapter kind) => kind is Adapter.Codex or Adapter.OpenAi or Adapter.OpenAiResponses or
        Adapter.Anthropic or Adapter.Gemini or Adapter.DeepSeek or Adapter.Kimi or Adapter.KimiIntl or Adapter.Grok ||
        Providers.Get(kind) is { Protocol: Wire.Acp } or { Group: ProviderGroup.Local or ProviderGroup.Custom };

    // Only query an explicitly reviewed sibling of the configured inference
    // route. Never infer a new host from an ID, response body or redirect.
    internal static string Endpoint(Agent member)
    {
        if (!Supported(member.Kind)) throw Unavailable();
        if (!member.IsApi)
        {
            if (!ProcessAdapter.Allowed(member) || !File.Exists(member.Location))
                throw new InvalidOperationException(T("请先选择本机客户端程序。", "Choose the local executable first."));
            return member.Location;
        }
        if (!member.Provider!.Allows(member.Host)) throw Unavailable();
        string suffix = member.Provider.Protocol switch
        {
            Wire.Responses => "/responses", Wire.Messages => "/messages", _ => "/chat/completions"
        };
        var uri = new Uri(member.Host);
        string path = uri.AbsolutePath.TrimEnd('/');
        if (!path.EndsWith(suffix, StringComparison.Ordinal) ||
            member.Provider.CustomUrl && !path.EndsWith("/v1" + suffix, StringComparison.Ordinal))
            throw new InvalidOperationException(T("无法由该接口确认型号列表地址。可手动填写模型 ID。",
                "Cannot determine a model list URL for this endpoint. Enter an ID manually."));
        var address = uri.GetLeftPart(UriPartial.Authority) + path[..^suffix.Length] + "/models";
        if (!member.Provider.Allows(address) || new Uri(address).Authority != uri.Authority) throw Unavailable();
        return address;
    }

    private static InvalidDataException Unavailable() => new(T(
        "没有读到可识别的型号。请核对连接、登录状态和客户端版本，或手动填写模型 ID。",
        "No usable model list. Check the connection, sign-in and client version, or enter a model ID."));

    private static string? Clean(string? value, string? secret = null) =>
        value is { Length: > 0 and <= 160 } && value == value.Trim() && !value.Any(char.IsControl) &&
        value.All(c => char.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.Format) &&
        !SensitiveText.Detected(value) && !value.Contains("://", StringComparison.Ordinal) &&
        (string.IsNullOrEmpty(secret) || !value.Contains(secret, StringComparison.Ordinal)) ? value : null;

    internal static async Task<ListedModel[]> Read(Agent member, string folder, CancellationToken token,
        HttpClient? http = null)
    {
        token.ThrowIfCancellationRequested();
        string endpoint = Endpoint(member);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(20));
        try
        {
            var entries = member.IsApi
                ? await ReadApi(member, endpoint, http ?? ApiAdapter.Client, limit.Token).ConfigureAwait(false)
                : await ReadClient(member, Store.RequireFolder(folder), limit.Token).ConfigureAwait(false);
            var usable = entries.Where(e => ModelOptions.Valid(member.Kind, e.Id, "")).DistinctBy(e => e.Id)
                .OrderByDescending(e => e.Preferred).ThenBy(e => e.Title, StringComparer.OrdinalIgnoreCase).Take(MaxModels).ToArray();
            if (usable.Length == 0) throw Unavailable();
            return usable;
        }
        catch (Exception) when (token.IsCancellationRequested) { throw new OperationCanceledException(token); }
        catch (Exception) when (limit.IsCancellationRequested)
        {
            throw new InvalidOperationException(T("读取型号超时，已停止。可手动输入模型 ID。",
                "Reading models timed out. Enter an ID manually or try again."));
        }
    }

    private static async Task<List<ListedModel>> ReadApi(Agent member, string endpoint, HttpClient client, CancellationToken ct)
    {
        var secret = Store.Key(member);
        if (string.IsNullOrWhiteSpace(secret) && !member.KeyOptional)
            throw new InvalidOperationException(T("请先填写 API key。", "Set the API key first."));
        using var message = new HttpRequestMessage(HttpMethod.Get, endpoint);
        if (member.Provider!.Protocol == Wire.Messages)
        {
            if (secret.Length > 0) message.Headers.Add("x-api-key", secret);
            message.Headers.Add("anthropic-version", "2023-06-01");
        }
        else if (secret.Length > 0) message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", secret);
        using var response = await client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"HTTP {(int)response.StatusCode} · " +
                T("未取得型号，请核对地址和密钥权限。", "Could not read models. Check the endpoint and key permissions."));
        if (response.Content.Headers.ContentLength > MaxBytes) throw Unavailable();
        await response.Content.LoadIntoBufferAsync(MaxBytes, ct).ConfigureAwait(false);
        using var json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false));
        var body = json.RootElement;
        if (body.ValueKind != JsonValueKind.Object || body.TryGetProperty("error", out _) ||
            !body.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array) throw Unavailable();
        List<ListedModel> entries = [];
        foreach (var item in data.EnumerateArray())
        {
            if (Clean(item.Text("id"), secret) is not { } id) continue;
            entries.Add(new(id, Clean(item.Text("display_name"), secret) ?? id));
            if (entries.Count >= MaxModels) break;
        }
        return entries;
    }
}
