using System.Text;

namespace TaskChoir;

// Display only. Treat the common arithmetic notation in business replies as
// text, never as executable TeX. Leave an unfamiliar expression intact.
internal static class ReplyMath
{
    private const int Limit = 2048;

    internal static string Inline(string text)
    {
        int open = text.IndexOf(@"\(", StringComparison.Ordinal);
        if (open < 0) return text;
        var result = new StringBuilder();
        int start = 0;
        while (open >= 0)
        {
            int end = text.IndexOf(@"\)", open + 2, StringComparison.Ordinal);
            if (end < 0) break;
            result.Append(text, start, open - start);
            string? value = end - open <= Limit ? Convert(text[(open + 2)..end]) : null;
            if (value == null) result.Append(text, open, end + 2 - open);
            else result.Append(value);
            start = end + 2;
            open = text.IndexOf(@"\(", start, StringComparison.Ordinal);
        }
        return result.Append(text, start, text.Length - start).ToString();
    }

    internal static IEnumerable<PaperBlock> Display(IEnumerable<PaperBlock> input)
    {
        List<PaperBlock> buffer = [];
        int length = 0;
        string close = "";
        foreach (var block in input)
        {
            string? line = block.Kind == PaperKind.Text ? block.Text.Trim() : null;
            if (buffer.Count > 0)
            {
                if (line == close)
                {
                    string? value = DisplayText(string.Join(" ", buffer.Skip(1).Select(b => b.Text.Trim())));
                    if (value != null)
                        foreach (var row in value.Split('\n')) yield return new(PaperKind.Equation, row);
                    else
                    {
                        foreach (var item in buffer) yield return item;
                        yield return block;
                    }
                    buffer.Clear();
                    continue;
                }
                if (line != null && buffer.Count < 16 && (length += block.Text.Length) <= Limit)
                {
                    buffer.Add(block);
                    continue;
                }
                foreach (var item in buffer) yield return item;
                buffer.Clear();
            }
            if (line is @"\[" or "$$")
            {
                close = line == "$$" ? "$$" : @"\]";
                length = 0;
                buffer.Add(block);
            }
            else if (line is { Length: > 4 and <= Limit } &&
                ((line.StartsWith(@"\[", StringComparison.Ordinal) && line.EndsWith(@"\]", StringComparison.Ordinal)) ||
                 (line.StartsWith("$$", StringComparison.Ordinal) && line.EndsWith("$$", StringComparison.Ordinal))) &&
                DisplayText(line[2..^2]) is { } formula)
                foreach (var row in formula.Split('\n')) yield return new(PaperKind.Equation, row);
            else yield return block;
        }
        foreach (var item in buffer) yield return item;
    }

    private static string? DisplayText(string text)
    {
        const string begin = @"\begin{aligned}", end = @"\end{aligned}";
        text = text.Trim();
        if (!text.StartsWith(begin, StringComparison.Ordinal) || !text.EndsWith(end, StringComparison.Ordinal))
            return Convert(text);
        var rows = text[begin.Length..^end.Length].Split(@"\\", StringSplitOptions.TrimEntries);
        if (rows.Length > 16) return null;
        var parts = rows.Select(row => Convert(row.Replace("&=", "=", StringComparison.Ordinal))).ToArray();
        return parts.Any(p => p == null) ? null : string.Join("\n", parts);
    }

    private static string? Convert(string text)
    {
        if (text.Length is 0 or > Limit) return null;
        var output = new StringBuilder();
        int depth = 0;
        for (int i = 0; i < text.Length; i++)
        {
            char ch = text[i];
            if (ch == '}')
            {
                if (--depth < 0) return null;
                continue;
            }
            if (ch is '{' or '$' or '&' or '^' or '_' or '%') return null;
            if (ch != '\\') { output.Append(ch); continue; }
            if (++i == text.Length) return null;
            if (text[i] == '%') { output.Append('%'); continue; }
            int start = i;
            while (i < text.Length && char.IsAsciiLetter(text[i])) i++;
            string name = text[start..i];
            if (name is "text" or "boxed" or "mathrm")
            {
                if (i == text.Length || text[i] != '{' || ++depth > 8) return null;
                continue;
            }
            string? symbol = name switch
            {
                "times" => "×", "div" => "÷", "cdot" => "·", "pm" => "±",
                "ge" or "geq" => "≥", "le" or "leq" => "≤", "neq" or "ne" => "≠", "approx" => "≈",
                "lceil" => "⌈", "rceil" => "⌉", "lfloor" => "⌊", "rfloor" => "⌋",
                "left" or "right" => "", _ => null
            };
            if (symbol == null) return null;
            output.Append(symbol);
            while (i < text.Length && text[i] == ' ') i++;
            i--;
        }
        return depth == 0 && output.Length > 0 ? output.ToString() : null;
    }
}
