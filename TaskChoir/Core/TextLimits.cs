using static TaskChoir.Words;

namespace TaskChoir;

internal static class TextLimits
{
    internal const int Brief = 64_000, Fragment = 60_000;
    internal const int AutoAnswer = 60_000, AutoPrompt = 240_000;
    internal const int Answer = 180_000, Prompt = 1_000_000;
    internal const int RecordBytes = 24 * 1024 * 1024;
    internal const int Page = 12_000;

    internal static bool Boundary(string value, int at) => at >= 0 && at <= value.Length &&
        (at == 0 || at == value.Length || !(char.IsHighSurrogate(value[at - 1]) && char.IsLowSurrogate(value[at])) &&
            !(value[at - 1] == '\r' && value[at] == '\n'));

    internal static IEnumerable<(int Start, int Length)> Pages(string text)
    {
        for (int pos = 0; pos < text.Length;)
        {
            int end = Math.Min(pos + Page, text.Length);
            if (!Boundary(text, end)) end--;
            yield return (pos, end - pos);
            pos = end;
        }
    }

    internal static void CheckAnswer(int length)
    {
        if (length > Answer)
            throw new System.IO.InvalidDataException(T("完整答复超过 180,000 字符，未转交。请缩小任务范围。",
                "The reply exceeds 180,000 characters. Nothing was forwarded. Narrow the task."));
    }
}

// Store offsets and a source digest on the exact attempt. Never duplicate
// private text in the call log or infer the range from the current editor.
internal sealed record AnswerSlice(string PartId, int Start, int Length, string Digest)
{
    internal static AnswerSlice From(Part part, int start, int length) =>
        new(part.Id, start, length, CallFacts.Digest(part.Answer));

    internal string Resolve(Part source)
    {
        if (source.Id != PartId || source.Status != Step.Done || Length < 1 || Start < 0 ||
            Start > source.Answer.Length - Length || !TextLimits.Boundary(source.Answer, Start) ||
            !TextLimits.Boundary(source.Answer, Start + Length) || CallFacts.Digest(source.Answer) != Digest)
            throw new InvalidOperationException(T("选取的答复已变化，请重新核对。", "A selected answer has changed. Review it again."));
        return source.Answer.Substring(Start, Length);
    }

    internal static List<(Part Part, string Text)> ResolveAll(IReadOnlyList<Part> sources, IReadOnlyList<AnswerSlice>? selection)
    {
        if (selection == null) return sources.Select(p => (p, p.Answer)).ToList();
        if (selection.Count == 0 || selection.Count > sources.Count || selection.Any(s => s == null) ||
            selection.Select(s => s.PartId).Distinct().Count() != selection.Count)
            throw new InvalidOperationException(T("请重新选择转交范围。", "Select the handoff scope again."));
        var result = new List<(Part, string)>();
        foreach (var source in sources)
            if (selection.FirstOrDefault(s => s.PartId == source.Id) is { } s) result.Add((source, s.Resolve(source)));
        if (result.Count != selection.Count) throw new InvalidOperationException(T("所选答复不属于本轮。", "An answer is outside this handoff."));
        return result;
    }
}
