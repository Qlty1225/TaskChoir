using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using static TaskChoir.Words;

namespace TaskChoir;

internal static class ProcessAdapter
{
    internal static bool Allowed(Agent a)
    {
        if (a.Provider is not { IsApi: false } provider || !Path.IsPathFullyQualified(a.Location) ||
            a.Location.StartsWith(@"\\", StringComparison.Ordinal)) return false;
        if (Path.GetExtension(a.Location).Equals(".exe", StringComparison.OrdinalIgnoreCase)) return true;
        return provider.HasLauncher && Path.GetFileName(a.Location).Equals(provider.Address + ".cmd", StringComparison.OrdinalIgnoreCase)
            && a.Location.IndexOfAny(['"', '%', '!', '&', '|', '<', '>', '^', '\r', '\n']) == -1;
    }

    internal static ProcessStartInfo LaunchInfo(Request request)
    {
        var a = request.Agent;
        if (!Allowed(a)) throw new InvalidOperationException(T("请指定本机可执行文件。", "Choose a local executable."));
        var encoding = new UTF8Encoding(false);
        ProcessStartInfo info = new(a.Location)
        {
            WorkingDirectory = request.Folder,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = encoding,
            StandardOutputEncoding = encoding,
            StandardErrorEncoding = encoding
        };
        void Add(params string[] args) { foreach (string arg in args) info.ArgumentList.Add(arg); }
        // Only a recognized launcher with catalog-owned arguments may use cmd.
        // Models, tasks and user-specified arguments never enter the shell.
        switch (a.Kind)
        {
            case Adapter.Codex:
                Add("exec", "--ephemeral", "--skip-git-repo-check", "--sandbox", "read-only", "--json", "--color", "never");
                if (a.Model.Length > 0) Add("--model", a.Model);
                Add("-");
                break;
            case Adapter.Claude:
                Add("-p", "--output-format", "json", "--tools", "", "--no-session-persistence");
                if (a.Model.Length > 0) Add("--model", a.Model);
                break;
            case Adapter.Acp:
                foreach (var flag in a.Arguments.Replace("\r", "").Split('\n', StringSplitOptions.RemoveEmptyEntries)) Add(flag);
                break;
            default:
                if (a.Provider is not { HasLauncher: true } provider) throw new InvalidOperationException("Unknown adapter.");
                if (a.Location.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase))
                {
                    info.FileName = Path.Combine(Environment.SystemDirectory, "cmd.exe");
                    info.Arguments = "/d /v:off /s /c \"\"" + a.Location + "\" " + provider.Option + "\"";
                }
                else Add(provider.Option.Split(' ', StringSplitOptions.RemoveEmptyEntries));
                break;
        }
        foreach (var key in new[] { "CODEX_THREAD_ID", "CODEX_INTERNAL_ORIGINATOR_OVERRIDE", "CLAUDECODE" }) info.Environment.Remove(key);
        foreach (var entry in Providers.All.Where(p => p.IsApi && p.Option.Length != 0))
        {
            bool own = (a.Kind, entry.Option) switch
            {
                (Adapter.Codex, "OPENAI_API_KEY") or (Adapter.Claude, "ANTHROPIC_API_KEY") or
                (Adapter.DeepSeekHarness, "DEEPSEEK_API_KEY") or (Adapter.GeminiCli, "GEMINI_API_KEY") or
                (Adapter.KimiCode, "MOONSHOT_API_KEY") or (Adapter.QwenCode, "DASHSCOPE_API_KEY") => true,
                _ => false
            };
            if (!own) info.Environment.Remove(entry.Option);
        }
        return info;
    }

    public static async Task<Output> Run(Request request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using Process process = new() { StartInfo = LaunchInfo(request) };
        if (!process.Start()) throw new InvalidOperationException(T("无法启动成员。", "Could not start member."));
        static void Stop(Process p)
        {
            try { if (!p.HasExited) p.Kill(entireProcessTree: true); }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException) { }
        }
        using var registration = token.Register(() => Stop(process));
        // Drain diagnostics privately. They may contain secrets, tool traces, or login links.
        _ = process.StandardError.BaseStream.CopyToAsync(Stream.Null, token).ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
        try
        {
            if (request.Agent.IsAcp)
            {
                var output = await SpeakAcp(process.StandardOutput, process.StandardInput, request, token);
                process.StandardInput.Close();
                await Task.WhenAny(process.WaitForExitAsync(token), Task.Delay(700, token));
                token.ThrowIfCancellationRequested();
                return output;
            }
            var read = ReadOutput(process.StandardOutput, token);
            await process.StandardInput.WriteLineAsync(request.Prompt.AsMemory(), token);
            process.StandardInput.Close();
            string response = await read;
            await process.WaitForExitAsync(token);
            token.ThrowIfCancellationRequested();
            if (process.ExitCode != 0) throw new InvalidOperationException(T("客户端未正常退出，请检查登录、配置和目录权限。", "CLI failed. Check login, settings and folder access.") + $" ({process.ExitCode})");
            return ParseCli(request.Agent.Kind, response);
        }
        catch (Exception) when (token.IsCancellationRequested) { throw new OperationCanceledException(token); }
        finally { Stop(process); }
    }

    private static async Task<string> ReadOutput(TextReader reader, CancellationToken token)
    {
        StringBuilder data = new();
        var buffer = new char[8192];
        int n;
        while ((n = await reader.ReadAsync(buffer, token)) > 0)
        {
            if (data.Length + n > 12_000_000) throw new InvalidDataException(T("客户端输出过多。", "CLI output limit exceeded."));
            data.Append(buffer, 0, n);
        }
        return data.ToString();
    }

    internal static Output ParseCli(Adapter kind, string raw)
    {
        if (kind == Adapter.Claude)
        {
            using var doc = JsonDocument.Parse(raw);
            var root = doc.RootElement;
            if (root.TryGetProperty("is_error", out var flag) && flag.ValueKind == JsonValueKind.True || root.Text("subtype") is not ("" or "success"))
                throw new InvalidDataException(T("Claude 没有完成任务。", "Claude did not finish."));
            root.TryGetProperty("usage", out var use);
            return new Output(root.Text("result"), root.Text("model"), use.CountOf("input_tokens"), use.CountOf("output_tokens"));
        }
        string answer = "", model = "";
        int input = 0, output = 0;
        bool completed = false;
        foreach (var line in raw.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            using var doc = JsonDocument.Parse(line);
            var node = doc.RootElement;
            if (node.Text("model") is { Length: > 0 } name) model = name;
            switch (node.Text("type"))
            {
                case "turn.failed":
                    throw new InvalidDataException(T("Codex 执行失败，请核查本机 CLI。", "Codex failed. Check the local CLI."));
                case "item.completed":
                    var item = node.GetProperty("item");
                    if (item.Text("type") == "agent_message") answer = item.Text("text");
                    break;
                case "turn.completed":
                    completed = true;
                    if (node.TryGetProperty("usage", out var usage)) { input = usage.CountOf("input_tokens"); output = usage.CountOf("output_tokens"); }
                    break;
            }
        }
        if (!completed || string.IsNullOrWhiteSpace(answer))
            throw new InvalidDataException(T("缺少完整的 Codex 答复。", "Missing completed Codex answer."));
        return new Output(answer, model, input, output);
    }

    internal static async Task<Output> SpeakAcp(TextReader reader, TextWriter writer, Request request, CancellationToken token)
    {
        int expected = 1, total = 0;
        string session = "", model = request.Agent.Model;
        StringBuilder text = new();
        async Task Send(object value)
        {
            await writer.WriteLineAsync(JsonSerializer.Serialize(value, Store.Compact).AsMemory(), token);
            await writer.FlushAsync(token);
        }
        Task Call(int id, string method, object args)
        {
            expected = id;
            return Send(new { jsonrpc = "2.0", id, method, @params = args });
        }
        Task Prompt() => Call(4, "session/prompt", new { sessionId = session, prompt = new[] { new { type = "text", text = request.Prompt } } });
        await Call(1, "initialize", new { protocolVersion = 1, clientCapabilities = new { }, clientInfo = new { name = "TaskChoir", version = App.ProductVersion } });
        while (await reader.ReadLineAsync(token) is { } line)
        {
            token.ThrowIfCancellationRequested();
            if ((total += line.Length) > 12_000_000) throw new InvalidDataException(T("ACP 输出过大。", "ACP output limit exceeded."));
            if (string.IsNullOrWhiteSpace(line)) continue;
            using var doc = JsonDocument.Parse(line);
            var msg = doc.RootElement;
            if (msg.Text("method") is { Length: > 0 } method)
            {
                if (msg.TryGetProperty("id", out var id))
                {
                    if (method == "session/request_permission")
                        await Send(new { jsonrpc = "2.0", id, result = new { outcome = new { outcome = "cancelled" } } });
                    else await Send(new { jsonrpc = "2.0", id, error = new { code = -32601, message = "Unsupported client method" } });
                }
                else if (method == "session/update" && expected == 4 && msg.TryGetProperty("params", out var data) &&
                    data.Text("sessionId") == session && data.TryGetProperty("update", out var update) &&
                    update.Text("sessionUpdate") == "agent_message_chunk" && update.TryGetProperty("content", out var c) && c.Text("type") == "text")
                {
                    text.Append(c.Text("text"));
                    if (text.Length > 60000) throw new InvalidDataException(T("答复过长。", "Answer too long."));
                }
                continue;
            }
            if (msg.CountOf("id") != expected) continue;
            if (msg.TryGetProperty("error", out _) || !msg.TryGetProperty("result", out var result))
                throw new InvalidDataException(T("ACP 拒绝请求，检查客户端登录、模型或版本。", "ACP request rejected. Check login, model or client version."));
            switch (expected)
            {
                case 1:
                    if (result.CountOf("protocolVersion") != 1) throw new InvalidDataException(T("不支持此 ACP 版本。", "Unsupported ACP version."));
                    await Call(2, "session/new", new { cwd = request.Folder, mcpServers = Array.Empty<object>() });
                    break;
                case 2:
                    session = result.Text("sessionId");
                    if (session.Length == 0) throw new InvalidDataException(T("未创建 ACP 会话。", "No ACP session was created."));
                    string current = result.TryGetProperty("models", out var spec) ? spec.Text("currentModelId") : "";
                    if (model.Length > 0 && model != current) await Call(3, "session/set_model", new { sessionId = session, modelId = model });
                    else { model = current; await Prompt(); }
                    break;
                case 3: await Prompt(); break;
                case 4:
                    if (result.Text("stopReason") != "end_turn" || text.Length == 0)
                        throw new InvalidDataException(T("ACP 没有返回完整答复。", "ACP did not return a complete answer."));
                    return new Output(text.ToString(), model);
            }
        }
        throw new InvalidDataException(T("ACP 连接提前结束。", "ACP connection closed early."));
    }
}
