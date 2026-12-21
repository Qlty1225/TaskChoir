using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using static TaskChoir.Words;

namespace TaskChoir;

internal enum FileTest { Contains, Absent, Exact, Json, JsonValue }
internal sealed record FileRule(string Path, FileTest Test, string Expected, string Pointer = "")
{
    private static readonly JsonDocumentOptions Strict = new() { AllowDuplicateProperties = false, MaxDepth = 64 };
    internal bool Valid(SourceFile[] files)
    {
        if (!Enum.IsDefined(Test) || !files.Any(f => f.Path == Path) || Expected is not { Length: <= 4000 } ||
            Pointer is not { Length: <= 512 } || Pointer.Contains('\0') || Expected.Contains('\0')) return false;
        if (Test == FileTest.JsonValue)
        {
            if (!Pointer.StartsWith('/') || Pointer.Split('/').Skip(1).Any(key => key.Replace("~0", "").Replace("~1", "").Contains('~')))
                return false;
            try { using var expected = JsonDocument.Parse(Expected, Strict); return true; }
            catch (JsonException) { return false; }
        }
        return Pointer.Length == 0 && Test switch
        {
            FileTest.Json => Expected == "",
            FileTest.Exact => true,
            _ => Expected.Length != 0
        };
    }

    internal bool Evaluate(string text)
    {
        if (Test == FileTest.Exact) return text == Expected;
        if (Test == FileTest.Contains) return text.Contains(Expected, StringComparison.Ordinal);
        if (Test == FileTest.Absent) return !text.Contains(Expected, StringComparison.Ordinal);
        try
        {
            using var document = JsonDocument.Parse(text, Strict);
            if (Test == FileTest.Json) return true;
            if (Test != FileTest.JsonValue) return false;
            var value = document.RootElement;
            foreach (var encoded in Pointer.Split('/').Skip(1))
            {
                string key = encoded.Replace("~1", "/").Replace("~0", "~");
                if (value.ValueKind == JsonValueKind.Object)
                {
                    if (!value.TryGetProperty(key, out var next)) return false;
                    value = next;
                }
                else if (value.ValueKind == JsonValueKind.Array && int.TryParse(key, out int i) &&
                    i >= 0 && i < value.GetArrayLength() && key == i.ToString()) value = value[i];
                else return false;
            }
            using var expected = JsonDocument.Parse(Expected, Strict);
            return JsonElement.DeepEquals(value, expected.RootElement);
        }
        catch (Exception e) when (e is JsonException or ArgumentException or InvalidOperationException) { return false; }
    }
    internal static string Label(FileTest test) => test switch
    {
        FileTest.Contains => T("包含文字", "Contains"),
        FileTest.Absent => T("不含文字", "Excludes"),
        FileTest.Exact => T("全文相同", "Exact text"),
        FileTest.Json => T("有效 JSON", "Valid JSON"),
        _ => T("JSON 值", "JSON value")
    };
    internal string Description() => $"{Path}   ·   {Label(Test)}" + (Pointer.Length == 0 ? "" : $"  {Pointer}") +
        (Test == FileTest.Json ? "" : "  " + (Test == FileTest.JsonValue ? Expected : JsonSerializer.Serialize(Expected, Store.Compact)));
}

internal enum ProjectIssue { None, Format, Scope, Match, Empty, Limit, Rules, Local, Stopped }
internal sealed record ProjectProof(string Receipt, string Snapshot, string Checks, ProjectIssue Issue, int Files, long Millis)
{
    [JsonIgnore] internal bool Passed => Issue == ProjectIssue.None && Checks != null && Checks.All(b => b == '1');
    [JsonIgnore] internal int Score => Checks.Count(b => b == '1');
    internal static string Reason(ProjectIssue issue) => issue switch
    {
        ProjectIssue.None => T("预设检查通过", "Checks passed"),
        ProjectIssue.Format => T("修改格式无效", "Invalid edit format"),
        ProjectIssue.Scope => T("超出可修改范围", "Outside editable scope"),
        ProjectIssue.Match => T("原文没有唯一匹配", "Original text is missing or ambiguous"),
        ProjectIssue.Empty => T("没有实际修改", "No effective change"),
        ProjectIssue.Limit => T("超过文件限制", "File limit exceeded"),
        ProjectIssue.Rules => T("有检查未通过", "Checks failed"),
        ProjectIssue.Stopped => T("本地验收已停止", "Checks stopped"),
        _ => T("本地副本核对失败", "Working copy unavailable or changed")
    };
}
internal sealed record PatchResult(SourceFile[] Files, ProjectIssue Issue);

internal static class ProjectJudge
{
    // Edits are applied to the original in-memory snapshot. The provider
    // never selects a filesystem destination or supplies a test command.
    internal static PatchResult Patch(SourceFile[] originals, string answer)
    {
        static PatchResult Fail(ProjectIssue issue) => new([], issue);
        if (answer.Length > TextLimits.Answer) return Fail(ProjectIssue.Limit);
        try
        {
            string body = answer.Trim();
            if (body.StartsWith("\x60\x60\x60json", StringComparison.OrdinalIgnoreCase) &&
                body.EndsWith("\x60\x60\x60", StringComparison.Ordinal) && body.Length >= 10) body = body[7..^3].Trim();
            using var document = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = 5, AllowDuplicateProperties = false });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().Count() != 1 ||
                !root.TryGetProperty("edits", out var edits) || edits.ValueKind != JsonValueKind.Array ||
                edits.GetArrayLength() is < 1 or > 64) return Fail(ProjectIssue.Format);
            var files = originals.ToArray();
            foreach (var edit in edits.EnumerateArray())
            {
                if (edit.ValueKind != JsonValueKind.Object || edit.EnumerateObject().Count() != 3 ||
                    !edit.TryGetProperty("path", out var path) || !edit.TryGetProperty("old", out var before) ||
                    !edit.TryGetProperty("new", out var after) ||
                    path.ValueKind != JsonValueKind.String || before.ValueKind != JsonValueKind.String || after.ValueKind != JsonValueKind.String)
                    return Fail(ProjectIssue.Format);
                int index = Array.FindIndex(files, f => f.Editable && f.Path == path.GetString());
                if (index < 0) return Fail(ProjectIssue.Scope);
                string text = files[index].Text, old = before.GetString()!, replacement = after.GetString()!;
                int offset = text.IndexOf(old, StringComparison.Ordinal);
                if (offset < 0 || old.Length == 0 && text.Length != 0 || text.LastIndexOf(old, StringComparison.Ordinal) != offset)
                    return Fail(ProjectIssue.Match);
                if (old == replacement) return Fail(ProjectIssue.Empty);
                string next = string.Concat(text.AsSpan(0, offset), replacement, text.AsSpan(offset + old.Length));
                if (next.Length > ProjectFiles.MaxChars || next.Contains('\0') || next.StartsWith('\ufeff')) return Fail(ProjectIssue.Limit);
                files[index] = files[index].WithText(next);
            }
            if (!ProjectFiles.Shape(files)) return Fail(ProjectIssue.Limit);
            return files.SequenceEqual(originals) ? Fail(ProjectIssue.Empty) : new(files, ProjectIssue.None);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or ArgumentException) { return Fail(ProjectIssue.Format); }
    }

    internal static string Results(SourceFile[] files, FileRule[] checks) =>
        new(checks.Select(c => c.Evaluate(files.Single(f => f.Path == c.Path).Text) ? '1' : '0').ToArray());

    internal static ProjectProof Inspect(SourceFile[] originals, FileRule[] tests, string? answer, string receipt,
        bool staged, CancellationToken cancel = default)
    {
        var patch = answer == null ? new PatchResult(originals, ProjectIssue.None) : Patch(originals, answer);
        if (patch.Issue != ProjectIssue.None) return new(receipt, "", "", patch.Issue, 0, 0);
        string key = ProjectFiles.Key(patch.Files);
        int changes = patch.Files.Where((f, i) => f != originals[i]).Count();
        var snapshot = patch.Files;
        cancel.ThrowIfCancellationRequested();
        if (staged)
        {
            // Reopen the bytes in an independent directory, never trust the
            // client's own working directory, statements or tests.
            using var local = new ProjectCopy(snapshot);
            snapshot = snapshot.Select(f => ProjectFiles.Read(local.Folder, f.Path, f.Editable)).ToArray();
            if (!snapshot.SequenceEqual(patch.Files)) throw new InvalidDataException();
        }
        cancel.ThrowIfCancellationRequested();
        string result = Results(snapshot, tests);
        return new(receipt, key, result, result.Contains('0') ? ProjectIssue.Rules : ProjectIssue.None, changes, 0);
    }
}
