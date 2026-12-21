using System.IO;
using System.Text;
using System.Text.Json;

namespace TaskChoir;

// Resolve only the exact thread ID obtained from a newly started Codex process.
// No index scans, transcript imports or reads from unrelated conversations.
internal static class CodexRecord
{
    internal static string? Find(CallFacts data, string? home = null)
    {
        if (!data.KeepNative || data.Adapter != Adapter.Codex || !Guid.TryParseExact(data.SessionId, "D", out var id))
            return null;
        home ??= Environment.GetEnvironmentVariable("CODEX_HOME");
        if (string.IsNullOrWhiteSpace(home))
            home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");
        if (!Path.IsPathFullyQualified(home) || home.StartsWith(@"\\", StringComparison.Ordinal)) return null;
        var end = data.Finished ?? DateTimeOffset.UtcNow;
        var dates = new[] { data.Started.LocalDateTime.Date, data.Started.UtcDateTime.Date, end.LocalDateTime.Date, end.UtcDateTime.Date };
        try
        {
            foreach (var date in dates.Distinct())
            {
                var dir = Path.Combine(home, "sessions", date.ToString("yyyy/MM/dd", System.Globalization.CultureInfo.InvariantCulture));
                if (!Directory.Exists(dir)) continue;
                foreach (var path in Directory.EnumerateFiles(dir, $"rollout-*-{id:D}.jsonl", SearchOption.TopDirectoryOnly))
                {
                    var file = new FileInfo(path);
                    if (file.LinkTarget == null && file.Length is > 0 and <= 33554432 &&
                        file.LastWriteTimeUtc >= data.Started.UtcDateTime.AddMinutes(-1)) return path;
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
        return null;
    }

    internal static void Observe(CallTrace trace, string? answer, string? home = null) =>
        ReadFirstTurn(trace, answer, home, null);

    private static void ReadFirstTurn(CallTrace trace, string? answer, string? home, Action<string>? visible,
        Action<string>? complete = null)
    {
        if (Find(trace.Data, home) is not { } path) return;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            bool verified = false, entered = false, prompted = false;
            while (reader.ReadLine() is { } line)
            {
                if (line.Length == 0) continue;
                if (line.Length > 4_000_000) break;
                using var doc = JsonDocument.Parse(line);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("payload", out var payload) || payload.ValueKind != JsonValueKind.Object) continue;
                var kind = root.Text("type");
                if (verified && kind is "turn_context" or "event_msg" && payload.Text("turn_id") is { Length: > 0 } turn)
                {
                    if (CallTrace.Value(turn) is not { } idValue || trace.Data.TurnId is { } previous && previous != idValue) return;
                    trace.Data = trace.Data with { TurnId = idValue };
                }
                switch (kind)
                {
                    case "session_meta":
                        if (verified) return;
                        string id = payload.Text("session_id");
                        if (id.Length == 0) id = payload.Text("id");
                        if (!id.Equals(trace.Data.SessionId, StringComparison.OrdinalIgnoreCase)) return;
                        verified = true;
                        string? version = CallTrace.Value(payload.Text("cli_version"));
                        trace.Data = trace.Data with
                        {
                            NativeFound = true,
                            ClientVersion = version ?? trace.Data.ClientVersion,
                            ClientVersionField = version == null ? trace.Data.ClientVersionField : "session_meta.cli_version",
                            ModelProvider = CallTrace.Value(payload.Text("model_provider"))
                        };
                        break;
                    case "turn_context" when verified:
                        trace.Report(payload.Text("model"), ModelEvidence.Session, "turn_context.model");
                        break;
                    case "event_msg" when verified && payload.Text("type") == "user_message":
                        if (prompted) return;
                        prompted = true;
                        if (trace.Data.PromptDigest is { } digest && payload.Text("message") is { Length: > 0 } input)
                        {
                            // WriteLine adds a single terminator to the adapter prompt.
                            string written = input.EndsWith("\r\n", StringComparison.Ordinal) ? input[..^2] :
                                input.EndsWith('\n') ? input[..^1] : input;
                            trace.Data = trace.Data with { NativePromptMatched = CallFacts.Digest(written) == digest };
                        }
                        break;
                    case "event_msg" when verified && payload.Text("type") == "task_started":
                        if (entered || prompted) return;
                        entered = true;
                        break;
                    case "event_msg" when verified && payload.Text("type") == "turn_aborted":
                        return;
                    case "event_msg" when visible != null && verified && prompted &&
                        trace.Data.NativePromptMatched == true && payload.Text("type") == "agent_message":
                        if (payload.Text("message") is { Length: > 0 } part) visible(part);
                        break;
                    case "event_msg" when verified && payload.Text("type") == "task_complete":
                        if (prompted && trace.Data.NativePromptMatched == true)
                            complete?.Invoke(payload.Text("last_agent_message"));
                        var expected = !string.IsNullOrEmpty(answer) ? CallFacts.Digest(answer.Trim()) : trace.Data.AnswerDigest;
                        if (expected != null && payload.Text("last_agent_message") is { Length: > 0 } message)
                            trace.Data = trace.Data with { NativeAnswerMatched = CallFacts.Digest(message.Trim()) == expected };
                        // A user may later resume this same thread. Never attribute a
                        // later turn's model or answer to our original one-shot call.
                        return;
                }
            }
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException or ArgumentException)
        {
            // Native history is optional. A missing or incomplete local file is not a failed model call.
        }
    }

    // Reading a final event is a separate operation from previewing fragments.
    // A partial or aborted first turn must never satisfy recovery.
    internal static NativeAnswer? ReadCompletion(CallFacts original, string? home = null)
    {
        if (original.Adapter != Adapter.Codex || !original.KeepNative || original.Submitted == null ||
            original.End is CallEnd.Running or CallEnd.Completed || original.PromptDigest == null) return null;
        var current = new CallTrace { Data = new CallFacts
        {
            Adapter = Adapter.Codex, KeepNative = true, SessionId = original.SessionId,
            Started = original.Started, Finished = original.Finished, PromptDigest = original.PromptDigest
        } };
        string? final = null;
        ReadFirstTurn(current, null, home, null, message => final = message);
        if (string.IsNullOrWhiteSpace(final) || final.Length > TextLimits.Answer || current.Data.TurnId is not { } turn ||
            original.TurnId != null && original.TurnId != turn) return null;
        return new(original.Id, original.PromptDigest, turn, final.Trim());
    }

    // Only used after an explicit click. Return visible assistant messages for
    // the exact prompt, never reasoning, tool calls, or a later resumed turn.
    internal static IncompleteReply? ReadFragment(CallFacts original, string? home = null)
    {
        if (original.End is CallEnd.Running or CallEnd.Completed || !original.KeepNative ||
            original.PromptDigest == null || original.Adapter != Adapter.Codex) return null;
        var current = new CallTrace { Data = new CallFacts
        {
            Adapter = original.Adapter, KeepNative = true, SessionId = original.SessionId,
            Started = original.Started, Finished = original.Finished, PromptDigest = original.PromptDigest
        } };
        var text = new StringBuilder();
        bool shortened = false;
        ReadFirstTurn(current, null, home, message =>
        {
            if (text.Length > 0) text.AppendLine().AppendLine();
            text.Append(message);
            if (text.Length <= TextLimits.Fragment) return;
            int offset = text.Length - TextLimits.Fragment;
            if (char.IsLowSurrogate(text[offset])) offset++;
            text.Remove(0, offset);
            shortened = true;
        });
        var f = current.Data;
        if (!f.NativeFound || f.NativePromptMatched != true || text.Length == 0 ||
            original.TurnId != null && f.TurnId != original.TurnId) return null;
        return new(original.Id, text.ToString(), shortened);
    }

    internal static CallFacts Recheck(CallFacts original, string? home = null)
    {
        var current = new CallTrace
        {
            Data = new CallFacts
            {
                Adapter = original.Adapter, KeepNative = original.KeepNative,
                SessionId = original.SessionId, Started = original.Started, Finished = original.Finished,
                PromptDigest = original.PromptDigest, AnswerDigest = original.AnswerDigest
            }
        };
        Observe(current, null, home);
        return current.Data;
    }
}
