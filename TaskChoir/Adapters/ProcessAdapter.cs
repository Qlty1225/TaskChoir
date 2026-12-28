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

    internal static ProcessStartInfo LaunchInfo(Request request, string? image = null)
    {
        var a = request.Agent;
        if (request.Frame != null && (!ScreenFrame.Supported(a) || request.Trace?.Data.KeepNative == true) ||
            (image != null) != (a.Kind == Adapter.Codex && request.Frame != null))
            throw ScreenFrame.Unsupported();
        ModelOptions.Check(a);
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
        bool persist = request.Trace?.Data.KeepNative == true;
        // Only a recognized launcher with catalog-owned arguments may use cmd.
        // Models, tasks and user-specified arguments never enter the shell.
        switch (a.Kind)
        {
            case Adapter.Codex:
                Add("exec");
                if (!persist) Add("--ephemeral");
                if (image != null) Add("--image", image);
                Add("--skip-git-repo-check", "--sandbox", "read-only", "--json", "--color", "never");
                if (a.Model.Length > 0) Add("--model", a.Model);
                if (a.Effort.Length > 0) Add("-c", $"model_reasoning_effort=\"{a.Effort}\"");
                Add("-");
                break;
            case Adapter.Claude:
                Add("-p", "--output-format", "json", "--tools", "");
                if (!persist) Add("--no-session-persistence");
                if (a.Model.Length > 0) Add("--model", a.Model);
                if (a.Effort.Length > 0) Add("--effort", a.Effort);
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

    // Codex CLI expects a real file. The OS deletes it when the last handle
    // closes, including process termination. Never put it in the working folder.
    internal static FileStream OpenImage(ScreenFrame frame)
    {
        string temp = Path.GetFullPath(Path.GetTempPath());
        if (temp.StartsWith(@"\\") || temp.Contains(',') || new DriveInfo(temp).DriveType == DriveType.Network)
            throw new InvalidOperationException(T("Codex 图片需要本地临时目录，路径不能含逗号。",
                "Codex needs a local temporary directory without commas for images."));
        var data = frame.Encode();
        var file = new FileStream(Path.Combine(temp, $"TaskChoir-{Guid.NewGuid():N}.png"),
            FileMode.CreateNew, FileAccess.Write, FileShare.Read | FileShare.Delete, 65536, FileOptions.DeleteOnClose);
        try { file.Write(data); file.Flush(); return file; }
        catch { file.Dispose(); throw; }
    }

    public static async Task<Output> Run(Request request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var image = request.Agent.Kind == Adapter.Codex && request.Frame != null ? OpenImage(request.Frame) : null;
        using Process process = new() { StartInfo = LaunchInfo(request, image?.Name) };
        token.ThrowIfCancellationRequested();
        if (!process.Start()) throw new InvalidOperationException(T("无法启动成员。", "Could not start member."));
        var trace = request.Trace;
        if (trace != null)
        {
            trace.Data = trace.Data with { ProcessId = process.Id, ProcessStarted = DateTimeOffset.UtcNow };
            trace.Progress(CallSignal.Process);
            try
            {
                string? version = CallTrace.Value(FileVersionInfo.GetVersionInfo(request.Agent.Location).FileVersion);
                if (version is not (null or "0.0.0.0"))
                    trace.Data = trace.Data with { ClientVersion = version, ClientVersionField = "FileVersion" };
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { }
        }
        using var registration = token.Register(() => Stop(process));
        // Drain diagnostics privately. They may contain secrets, tool traces, or login links.
        _ = process.StandardError.BaseStream.CopyToAsync(Stream.Null, token).ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
        Output? decoded = null;
        try
        {
            if (request.Agent.IsAcp)
            {
                var output = await SpeakAcp(process.StandardOutput, process.StandardInput, request, token);
                await FinishClient(process, token, completedTurn: true);
                return output;
            }
            var read = ReadOutput(process.StandardOutput, token, trace);
            await process.StandardInput.WriteLineAsync(request.Prompt.AsMemory(), token);
            process.StandardInput.Close();
            trace?.Update(f => f with { Submitted = DateTimeOffset.UtcNow });
            trace?.Progress(CallSignal.Submitted);
            string response = await read;
            await process.WaitForExitAsync(token);
            token.ThrowIfCancellationRequested();
            if (process.ExitCode != 0) throw new InvalidOperationException(T("客户端未正常退出，请检查登录、配置和目录权限。", "CLI failed. Check login, settings and folder access.") + $" ({process.ExitCode})");
            decoded = ParseCli(request.Agent.Kind, response, trace);
            return decoded;
        }
        catch (Exception) when (token.IsCancellationRequested) { throw new OperationCanceledException(token); }
        finally
        {
            if (trace != null && process.HasExited) trace.Update(f => f with { ExitCode = process.ExitCode });
            Stop(process);
            if (trace is { Data.KeepNative: true, Data.Adapter: Adapter.Codex }) CodexRecord.Observe(trace, decoded?.Text);
        }
    }

    private static async Task<string> ReadOutput(TextReader reader, CancellationToken token, CallTrace? trace)
    {
        var codex = trace?.Data.Adapter == Adapter.Codex ? trace : null;
        StringBuilder data = new();
        var buffer = new char[8192];
        int n, nextLine = 0;
        while ((n = await reader.ReadAsync(buffer, token)) > 0)
        {
            if (data.Length + n > 12_000_000) throw new InvalidDataException(T("客户端输出过多。", "CLI output limit exceeded."));
            data.Append(buffer, 0, n);
            if (codex == null) trace?.Progress(CallSignal.Receiving);
            if (codex != null)
            {
                for (int i = data.Length - n; i < data.Length; i++)
                {
                    if (buffer[i - (data.Length - n)] != '\n') continue;
                    var line = data.ToString(nextLine, i - nextLine);
                    nextLine = i + 1;
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    try
                    {
                        using var frame = JsonDocument.Parse(line);
                        var node = frame.RootElement;
                        CodexThread(node, codex);
                        switch (node.Text("type"))
                        {
                            case "item.completed" when node.TryGetProperty("item", out var item) &&
                                item.Text("type") == "agent_message" && item.Text("text") is { Length: > 0 } msg:
                                codex.TextReceived();
                                codex.Progress(CallSignal.Text, msg, separate: true);
                                break;
                            case "item.started" or "item.updated" or "item.completed" or "turn.started":
                                // Count activity without retaining commands, tool output or reasoning.
                                codex.Progress(CallSignal.ClientActivity);
                                break;
                            case "turn.completed" or "turn.failed":
                                codex.Update(f => f with { ResponseAt = DateTimeOffset.UtcNow });
                                codex.Progress(CallSignal.Result);
                                break;
                        }
                    }
                    catch (JsonException) { }
                }
            }
        }
        return data.ToString();
    }

    private static void CodexThread(JsonElement node, CallTrace? trace)
    {
        if (trace == null || node.Text("type") != "thread.started" || trace.Data.SessionId != null) return;
        if (CallTrace.Value(node.Text("thread_id")) is { } id)
        {
            trace.Update(f => f with { SessionId = id, SessionOpened = DateTimeOffset.UtcNow });
            trace.Progress(CallSignal.Session);
        }
    }

    internal static Output ParseCli(Adapter kind, string raw, CallTrace? trace = null)
    {
        if (kind == Adapter.Claude)
        {
            using var doc = JsonDocument.Parse(raw);
            var root = doc.RootElement;
            if (trace != null)
            {
                var id = CallTrace.Value(root.Text("session_id"));
                trace.Data = trace.Data with
                {
                    ResponseAt = DateTimeOffset.UtcNow, SessionId = id,
                    SessionOpened = id == null ? null : DateTimeOffset.UtcNow,
                    ResponseId = CallTrace.Value(root.Text("uuid"))
                };
                trace.Report(root.Text("model"), ModelEvidence.ClientResult, "result.model");
                trace.ReportCost(root);
                trace.Version(root, "result.");
                if (trace.Data.ReportedModel == null && root.TryGetProperty("modelUsage", out var models) && models.ValueKind == JsonValueKind.Object)
                {
                    var reported = models.EnumerateObject().Where(m => m.Value.ValueKind == JsonValueKind.Object)
                        .Select(m => CallTrace.Value(m.Name)).OfType<string>().Distinct().Take(8).ToArray();
                    if (reported.Length > 0) trace.Report(string.Join(" + ", reported), ModelEvidence.ClientUsage, "modelUsage");
                }
            }
            if (root.TryGetProperty("is_error", out var flag) && flag.ValueKind == JsonValueKind.True || root.Text("subtype") is not ("" or "success"))
                throw new InvalidDataException(T("Claude 没有完成任务。", "Claude did not finish."));
            root.TryGetProperty("usage", out var use);
            trace?.Usage(use);
            if (root.Text("result").Length > 0) trace?.TextReceived();
            trace?.Progress(CallSignal.Result);
            return new Output(root.Text("result"), trace?.Data.ReportedModel ?? root.Text("model"), use.CountOf("input_tokens"), use.CountOf("output_tokens"));
        }
        string answer = "", model = "";
        int input = 0, output = 0;
        bool completed = false;
        foreach (var line in raw.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            using var doc = JsonDocument.Parse(line);
            var node = doc.RootElement;
            CodexThread(node, trace);
            if (node.Text("type") is "thread.started" or "turn.started" or "turn.completed" && node.Text("model") is { Length: > 0 } name)
            {
                model = name;
                trace?.Report(name, ModelEvidence.ClientResult, node.Text("type") + ".model");
            }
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
                    trace?.Version(node, "turn.completed.");
                    if (trace != null)
                        trace.Data = trace.Data with { ResponseAt = trace.Data.ResponseAt ?? DateTimeOffset.UtcNow, TurnId = CallTrace.Value(node.Text("turn_id")) };
                    if (node.TryGetProperty("usage", out var usage))
                    {
                        trace?.Usage(usage);
                        input = usage.CountOf("input_tokens"); output = usage.CountOf("output_tokens");
                    }
                    break;
            }
        }
        if (!completed || string.IsNullOrWhiteSpace(answer))
            throw new InvalidDataException(T("缺少完整的 Codex 答复。", "Missing completed Codex answer."));
        trace?.TextReceived();
        return new Output(answer, model, input, output);
    }

    // The protocol result is final. A client can still flush notifications or
    // diagnostics before exiting. Keep that pipe flowing, without adding bytes
    // to the answer or retaining them in the receipt. The caller stops any
    // lingering process after recording only an exit code it actually observed.
    internal static async Task FinishClient(Process process, CancellationToken token, bool completedTurn = false)
    {
        process.StandardInput.Close();
        token.ThrowIfCancellationRequested();
        if (process.HasExited) return;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        // Under load several workers may be tearing down together. Give an
        // acknowledged turn a bounded grace period. A user stop or the call's
        // own deadline always takes precedence, including while pipes drain.
        deadline.CancelAfter(TimeSpan.FromSeconds(completedTurn ? 8 : 2.5));
        _ = process.StandardOutput.BaseStream.CopyToAsync(Stream.Null, deadline.Token)
            .ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
        try { await process.WaitForExitAsync(deadline.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (!token.IsCancellationRequested && deadline.IsCancellationRequested) { }
        finally { deadline.Cancel(); }
        token.ThrowIfCancellationRequested();
    }

    internal static void Stop(Process p)
    {
        try { if (!p.HasExited) p.Kill(entireProcessTree: true); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException) { }
    }

    private static bool AcpImage(JsonElement result)
    {
        return result.ValueKind == JsonValueKind.Object &&
            result.TryGetProperty("agentCapabilities", out var caps) && caps.ValueKind == JsonValueKind.Object &&
            caps.TryGetProperty("promptCapabilities", out var prompt) && prompt.ValueKind == JsonValueKind.Object &&
            prompt.TryGetProperty("image", out var value) && value.ValueKind == JsonValueKind.True;
    }

    internal static async Task<Output> SpeakAcp(TextReader reader, TextWriter writer, Request request, CancellationToken token)
    {
        ModelOptions.Check(request.Agent);
        int expected = 1, total = 0;
        string session = "", requested = request.Agent.Model, reported = "", switchedBy = "";
        string wanted = request.Agent.Effort, setting = "";
        AcpOption? level = null;
        var trace = request.Trace;
        void Configuration(JsonElement value)
        {
            if (value.ValueKind == JsonValueKind.Object && value.TryGetProperty("configOptions", out var options))
            {
                level = AcpOption.Read(options, "thought_level");
                if (trace != null) trace.Data = trace.Data with
                {
                    SessionEffort = ModelOptions.Known(level?.Current) ? level!.Current : null
                };
            }
            var (id, current) = AcpOption.Model(value);
            if (CallTrace.Value(current) is not { } safe)
            {
                if (expected != 4 && current.Length > 0 && requested.Length > 0 && requested != current)
                    throw new InvalidDataException(T("无法核对客户端的模型选择，未发送任务。", "Cannot verify the model choice. No brief sent."));
                return;
            }
            reported = safe;
            trace?.Report(safe, ModelEvidence.Session, id.Length > 0 ? "configOptions.currentValue" : "models.currentModelId");
        }
        StringBuilder text = new();
        byte[]? imagePng = null;
        bool sawImage = false;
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
        async Task Prompt()
        {
            if (requested.Length > 0 && reported.Length > 0 && requested != reported)
                throw new InvalidDataException(T("客户端选中的模型与指定值不同，未发送任务。", "The client selected another model. The brief was not sent."));
            if (wanted.Length > 0)
            {
                if (level == null || !level.Values.Any(v => v.Value == wanted) ||
                    expected == 5 && (level.Id != setting || level.Current != wanted))
                {
                    if (trace != null) trace.EffortDeclined = true;
                    var choices = level?.Values.Select(v => v.Value).Where(ModelOptions.Known).Distinct().ToArray() ?? [];
                    string offered = choices.Length == 0 ? "" : T($"客户端列出 {string.Join(" / ", choices)}。",
                        $"Offered levels include {string.Join(" / ", choices)}. ");
                    throw new InvalidDataException(T($"ACP 未提供或未确认推理强度 {wanted}，未发送任务。{offered}请换档或选择跟随默认。",
                        $"ACP did not offer or confirm {wanted} effort. No brief sent. {offered}Choose another level or use the default."));
                }
                if (level.Current != wanted)
                {
                    setting = level.Id;
                    level = null; // Acknowledge with fresh options from this session only.
                    await Call(5, "session/set_config_option", new { sessionId = session, configId = setting, value = wanted });
                    return;
                }
            }
            object brief = new { type = "text", text = request.Prompt };
            object[] prompt = request.Frame is { } frame ?
                [brief, new { type = "image", mimeType = "image/png", data = Convert.ToBase64String(frame.Encode()) }] : [brief];
            token.ThrowIfCancellationRequested();
            await Call(4, "session/prompt", new { sessionId = session, prompt });
            if (trace != null) trace.Data = trace.Data with { Submitted = DateTimeOffset.UtcNow };
            trace?.Progress(CallSignal.Submitted);
        }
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
                else if (method == "session/update" && expected is 3 or 4 or 5 && msg.TryGetProperty("params", out var data) &&
                    data.Text("sessionId") == session && data.TryGetProperty("update", out var update))
                {
                    if (update.Text("sessionUpdate") == "config_option_update") Configuration(update);
                    if (expected == 4 && update.Text("sessionUpdate") is "tool_call" or "tool_call_update" or "plan" or "agent_thought_chunk")
                        trace?.Progress(CallSignal.ClientActivity);
                    if (expected == 4 && update.Text("sessionUpdate") == "agent_message_chunk" &&
                        update.TryGetProperty("content", out var c))
                    {
                        if (request.ImageRequested && imagePng == null && c.Text("type") == "image")
                        {
                            sawImage = true;
                            trace?.Progress(CallSignal.ClientActivity);
                            imagePng = NativeImage.Decode(c.Text("mimeType"), c.Text("data"));
                            token.ThrowIfCancellationRequested();
                        }
                        if (c.Text("type") != "text") continue;
                        var chunk = c.Text("text");
                        // Even the data URI prefix can span chunks. Keep image requests
                        // out of previews/checkpoints until the final turn is validated.
                        if (request.ImageRequested)
                        {
                            if (chunk.Length > 6_000_000 - text.Length)
                                throw new InvalidDataException(T("ACP 图片答复过大。", "ACP image reply exceeds limit."));
                            text.Append(chunk);
                            if (chunk.Length > 0) trace?.Progress(CallSignal.ClientActivity);
                            continue;
                        }
                        text.Append(chunk);
                        TextLimits.CheckAnswer(text.Length);
                        if (chunk.Length > 0)
                        {
                            trace?.TextReceived();
                            trace?.Progress(CallSignal.Text, chunk);
                        }
                    }
                }
                continue;
            }
            if (msg.CountOf("id") != expected) continue;
            if (msg.TryGetProperty("error", out var error) || !msg.TryGetProperty("result", out var result))
            {
                // Only show known classifications. Raw errors may echo a prompt or a credential.
                string stage = expected switch
                {
                    1 => T("初始化", "initialization"), 2 => T("创建会话", "session creation"),
                    3 => T("切换模型", "model selection"), 5 => T("设置推理强度", "effort selection"),
                    _ => T("执行任务", "task execution")
                };
                string detail = error.ValueKind == JsonValueKind.Object ? error.Text("message") : "";
                bool authentication = detail.Contains("authentication", StringComparison.OrdinalIgnoreCase) ||
                    detail.Contains("invalid api key", StringComparison.OrdinalIgnoreCase) ||
                    detail.Contains("unauthorized", StringComparison.OrdinalIgnoreCase);
                if (trace != null && expected == 5 && !authentication) trace.EffortDeclined = true;
                string help = authentication
                    ? T("请核对所选模型对应的账户登录或 API 密钥。", "Check the account or API key for the selected model.")
                    : expected is 3 or 5 ? T("请重新读取型号与支持的档位。", "Refresh the model list and supported levels.")
                    : T("请检查客户端的错误记录和当前模型配置。", "Check the client log and current model configuration.");
                throw new InvalidDataException(T($"ACP 在{stage}时拒绝请求。", $"ACP rejected {stage}. ") + help);
            }
            switch (expected)
            {
                case 1:
                    if (result.CountOf("protocolVersion") != 1) throw new InvalidDataException(T("不支持此 ACP 版本。", "Unsupported ACP version."));
                    if (request.Frame != null && !AcpImage(result)) throw ScreenFrame.Unsupported();
                    if (trace != null)
                    {
                        result.TryGetProperty("agentInfo", out var info);
                        string? version = CallTrace.Value(info.Text("version"));
                        trace.Data = trace.Data with
                        {
                            AcpVersion = 1, Client = CallTrace.Value(info.Text("name")),
                            ClientVersion = version ?? trace.Data.ClientVersion,
                            ClientVersionField = version == null ? trace.Data.ClientVersionField : "agentInfo.version"
                        };
                    }
                    await Call(2, "session/new", new { cwd = request.Folder, mcpServers = Array.Empty<object>() });
                    break;
                case 2:
                    session = result.Text("sessionId");
                    if (session.Length == 0) throw new InvalidDataException(T("未创建 ACP 会话。", "No ACP session was created."));
                    if (trace != null) trace.Data = trace.Data with { SessionId = CallTrace.Value(session), SessionOpened = DateTimeOffset.UtcNow };
                    trace?.Progress(CallSignal.Session);
                    var (configId, current) = AcpOption.Model(result);
                    if (requested.Length > 0 && requested != current)
                    {
                        switchedBy = configId.Length > 0 ? "session/set_config_option" : "session/set_model";
                        if (configId.Length > 0)
                            await Call(3, switchedBy, new { sessionId = session, configId, value = requested });
                        else await Call(3, switchedBy, new { sessionId = session, modelId = requested });
                    }
                    else { Configuration(result); await Prompt(); }
                    break;
                case 3:
                    Configuration(result);
                    if (trace != null && reported.Length == 0)
                        trace.Data = trace.Data with { ModelSource = ModelEvidence.Selection, ModelField = switchedBy };
                    await Prompt();
                    break;
                case 5:
                    Configuration(result);
                    await Prompt();
                    break;
                case 4:
                    if (trace != null)
                    {
                        trace.Data = trace.Data with { ResponseAt = DateTimeOffset.UtcNow };
                        trace.Progress(CallSignal.Result);
                        if (result.TryGetProperty("usage", out var use)) trace.Usage(use);
                        trace.Report(result.Text("model"), ModelEvidence.ClientResult, "session/prompt.model");
                        trace.Version(result, "session/prompt.");
                    }
                    if (result.Text("stopReason") != "end_turn")
                        throw new InvalidDataException(T("ACP 没有返回完整答复。", "ACP did not return a complete answer."));
                    string answer = text.ToString();
                    if (request.ImageRequested)
                    {
                        if (InlineArtwork.ContainsData(answer)) answer = InlineArtwork.Extract(answer, ref imagePng);
                        TextLimits.CheckAnswer(answer.Length);
                        token.ThrowIfCancellationRequested();
                    }
                    if (string.IsNullOrWhiteSpace(answer))
                    {
                        if (imagePng == null && sawImage)
                            throw new InvalidDataException(T("ACP 返回的图片无效或过大，请提供 4 MB 以内的 PNG 或 JPEG。",
                                "Invalid or oversized ACP image. Use PNG or JPEG up to 4 MB."));
                        if (imagePng == null)
                            throw new InvalidDataException(T("ACP 没有返回完整答复。", "ACP did not return a complete answer."));
                        answer = request.Chinese ? "成员已返回图片。" : "Image received from agent.";
                    }
                    if (request.ImageRequested) trace?.TextReceived();
                    return new Output(answer, trace?.Data.ReportedModel ?? reported, trace?.Data.InputTokens ?? 0, trace?.Data.OutputTokens ?? 0)
                        { ImagePng = imagePng };
            }
        }
        throw new InvalidDataException(T("ACP 连接提前结束。", "ACP connection closed early."));
    }
}
