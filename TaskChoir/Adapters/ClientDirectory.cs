using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;

namespace TaskChoir;

internal static partial class ModelDirectory
{
    private static async Task<List<ListedModel>> ReadClient(Agent member, string folder, CancellationToken token)
    {
        var client = member with { Model = "", Effort = "" };
        var info = ProcessAdapter.LaunchInfo(new Request(client, "", "", folder, Words.Zh));
        if (member.Kind == Adapter.Codex)
        {
            info.ArgumentList.Clear();
            info.ArgumentList.Add("app-server");
        }
        else if (!member.IsAcp) throw Unavailable();
        token.ThrowIfCancellationRequested();
        using Process process = new() { StartInfo = info };
        if (!process.Start()) throw Unavailable();
        using var registration = token.Register(() => ProcessAdapter.Stop(process));
        _ = process.StandardError.BaseStream.CopyToAsync(Stream.Null, token)
            .ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
        try
        {
            var models = await QueryClient(member, folder, process.StandardOutput, process.StandardInput, token).ConfigureAwait(false);
            process.StandardInput.Close();
            await Task.WhenAny(process.WaitForExitAsync(token), Task.Delay(700, token)).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (process.HasExited && process.ExitCode != 0) throw Unavailable();
            return models;
        }
        finally { ProcessAdapter.Stop(process); }
    }

    // Bound both individual lines and the whole lookup, even without an LF.
    private sealed class DirectoryRpc(TextReader output, TextWriter input, bool acp, CancellationToken token)
    {
        private readonly char[] buffer = new char[4096];
        private int offset, length, total, id;

        private async Task<string> Line()
        {
            StringBuilder line = new();
            while (true)
            {
                token.ThrowIfCancellationRequested();
                if (offset == length)
                {
                    offset = 0;
                    length = await output.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false);
                    if (length == 0 || (total += length) > MaxBytes) throw Unavailable();
                }
                int next = Array.IndexOf(buffer, '\n', offset, length - offset);
                int end = next == -1 ? length : next;
                line.Append(buffer, offset, end - offset);
                offset = end;
                if (next != -1) { offset++; return line.ToString(); }
            }
        }

        internal async Task Send(object message)
        {
            var line = JsonSerializer.Serialize(message, Store.Compact);
            await input.WriteLineAsync(line.AsMemory(), token).ConfigureAwait(false);
            await input.FlushAsync(token).ConfigureAwait(false);
        }

        internal async Task<JsonElement> Ask(string method, object args)
        {
            id++;
            if (acp) await Send(new { jsonrpc = "2.0", id, method, @params = args }).ConfigureAwait(false);
            else await Send(new { id, method, @params = args }).ConfigureAwait(false);
            while (true)
            {
                var line = await Line().ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(line)) continue;
                using var json = JsonDocument.Parse(line);
                var msg = json.RootElement;
                if (msg.ValueKind != JsonValueKind.Object) throw Unavailable();
                if (msg.Text("method") is { Length: > 0 } incoming)
                {
                    if (msg.TryGetProperty("id", out var request))
                    {
                        if (request.ValueKind is not (JsonValueKind.Number or JsonValueKind.String) ||
                            request.GetRawText().Length > 256) throw Unavailable();
                        if (acp && incoming == "session/request_permission")
                            await Send(new { jsonrpc = "2.0", id = request, result = new { outcome = new { outcome = "cancelled" } } }).ConfigureAwait(false);
                        else throw Unavailable();
                    }
                    continue;
                }
                if (msg.CountOf("id") != id) continue;
                if (msg.TryGetProperty("error", out _) || !msg.TryGetProperty("result", out var result) ||
                    result.ValueKind != JsonValueKind.Object && !(method == "session/close" && result.ValueKind == JsonValueKind.Null))
                    throw Unavailable();
                return result.Clone();
            }
        }
    }

    internal static async Task<List<ListedModel>> QueryClient(Agent member, string folder, TextReader output,
        TextWriter input, CancellationToken token)
    {
        var rpc = new DirectoryRpc(output, input, member.IsAcp, token);
        var clientInfo = new { name = "TaskChoir", version = App.ProductVersion };
        if (member.Kind == Adapter.Codex)
        {
            await rpc.Ask("initialize", new { clientInfo }).ConfigureAwait(false);
            await rpc.Send(new { method = "initialized", @params = new { } }).ConfigureAwait(false);
            var rows = new List<ListedModel>();
            var cursors = new HashSet<string>();
            string? cursor = null;
            do
            {
                var page = await rpc.Ask("model/list", new { limit = 100, includeHidden = false, cursor }).ConfigureAwait(false);
                if (!page.TryGetProperty("data", out var items) || items.ValueKind != JsonValueKind.Array) throw Unavailable();
                foreach (var item in items.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object || item.TryGetProperty("hidden", out var h) && h.ValueKind == JsonValueKind.True)
                        continue;
                    var id = Clean(item.Text("model")) ?? Clean(item.Text("id"));
                    if (id == null || !ModelOptions.Valid(member.Kind, id, "")) continue;
                    var levels = item.TryGetProperty("supportedReasoningEfforts", out var list) && list.ValueKind == JsonValueKind.Array
                        ? list.EnumerateArray().Select(x => x.Text("reasoningEffort")).Where(value =>
                            value.Length > 0 && ModelOptions.Supports(member.Kind, id, value)).Distinct().ToArray() : null;
                    var defaultLevel = item.Text("defaultReasoningEffort");
                    rows.Add(new(id, Clean(item.Text("displayName")) ?? id, levels,
                        ModelOptions.Known(defaultLevel) ? defaultLevel : null,
                        item.TryGetProperty("isDefault", out var current) && current.ValueKind == JsonValueKind.True));
                    if (rows.Count == MaxModels) return rows;
                }
                cursor = page.Text("nextCursor");
                if (cursor.Length > 2048 || cursor != "" && !cursors.Add(cursor)) throw Unavailable();
            } while (cursor != "" && cursors.Count < 24);
            return rows;
        }
        if (!member.IsAcp) throw Unavailable();
        var hello = await rpc.Ask("initialize", new { protocolVersion = 1, clientCapabilities = new { }, clientInfo }).ConfigureAwait(false);
        if (hello.CountOf("protocolVersion") != 1) throw Unavailable();
        var initial = await rpc.Ask("session/new", new { cwd = folder, mcpServers = Array.Empty<object>() }).ConfigureAwait(false);
        string sessionId = initial.Text("sessionId");
        if (sessionId.Length is 0 or > 1024) throw Unavailable();
        var options = initial.TryGetProperty("configOptions", out var config) ? AcpOption.Read(config, "model") : null;
        var offered = options?.Values.ToList() ?? [];
        if (offered.Count == 0 && initial.TryGetProperty("models", out var legacy) && legacy.ValueKind == JsonValueKind.Object &&
            legacy.TryGetProperty("availableModels", out var listModels) && listModels.ValueKind == JsonValueKind.Array)
            offered.AddRange(listModels.EnumerateArray().Take(MaxModels).Select(m => (m.Text("modelId"), m.Text("name"))));
        var (_, selected) = AcpOption.Model(initial);
        if (selected != "" && !offered.Any(x => x.Value == selected)) offered.Add((selected, selected));

        // A user may ask to inspect one model's levels. Switch only inside
        // this newly opened session, and only to an advertised exact value.
        if (options != null && member.Model != "" && member.Model != selected &&
            options.Values.Any(x => x.Value == member.Model) && ModelOptions.Valid(member.Kind, member.Model, ""))
        {
            var changed = await rpc.Ask("session/set_config_option", new { sessionId, configId = options.Id, value = member.Model }).ConfigureAwait(false);
            if (AcpOption.Model(changed).Current != member.Model || !changed.TryGetProperty("configOptions", out config))
                throw Unavailable();
            selected = member.Model;
        }
        var effort = AcpOption.Read(config, "thought_level");
        string[] supported = effort?.Values.Select(x => x.Value).Where(ModelOptions.Known).Distinct().ToArray() ?? [];
        var result = new List<ListedModel>();
        foreach (var choice in offered)
        {
            if (Clean(choice.Value) is not { } id || id != choice.Value) continue;
            bool focus = selected == id;
            result.Add(new(id, Clean(choice.Name) ?? id, focus ? supported : null,
                focus && ModelOptions.Known(effort?.Current) ? effort!.Current : null, focus));
        }
        if (hello.TryGetProperty("agentCapabilities", out var cap) && cap.ValueKind == JsonValueKind.Object &&
            cap.TryGetProperty("sessionCapabilities", out var sessions) && sessions.ValueKind == JsonValueKind.Object &&
            sessions.TryGetProperty("close", out var close) && close.ValueKind is JsonValueKind.Object or JsonValueKind.True)
            await rpc.Ask("session/close", new { sessionId }).ConfigureAwait(false);
        return result;
    }
}
