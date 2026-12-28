using System.IO;

namespace TaskChoir;

internal enum PaperKind { Text, Title, Section, Subheading, Quote, Bullet, Code, Rule, Table, Equation }
internal sealed record PaperBlock(PaperKind Kind, string Text = "", string[][]? Cells = null)
{
    internal int Length => Cells == null ? Text.Length : Cells.Sum(row => row.Sum(c => c.Length));
    internal string[]? Align { get; init; }
    internal bool StartsCode { get; init; }
    internal bool Wide => Cells is { Length: > 0 } rows && rows[0].Length > 8;
}

// The same small, non-executing grammar feeds the visual preview and both
// formatted exports. Unrecognized markup and links stay literal.
internal static class PaperLayout
{
    private const char Tick = (char)96;
    private const int MaxColumns = 16;
    private static bool Fence(string line, out int count)
    {
        count = 0;
        if (line.Length < 3 || line[0] is not (Tick or '~')) return false;
        while (count < line.Length && line[count] == line[0]) count++;
        return count >= 3 && line.Length - count <= 32 &&
            line[count..].All(c => char.IsAsciiLetterOrDigit(c) || c is ' ' or '-' or '_' or '.' or '+' or '#');
    }

    private static string[]? Cells(string? text)
    {
        if (text == null || !text.Contains('|')) return null;
        var row = text.Trim();
        if (row.Length is < 3 or > 4096) return null;
        // Optional outer bars. Only unescaped separators outside inline code
        // begin a new column. A plain line can never extend a one-column table.
        int start = row[0] == '|' ? 1 : 0;
        var cells = new List<string>();
        string Cell(int end) => row[start..end].Trim().Replace("\\|", "|", StringComparison.Ordinal);
        for (int i = start; i < row.Length; i++)
        {
            if (row[i] == '\\') { i++; continue; }
            if (row[i] == Tick)
            {
                i = row.IndexOf(Tick, i + 1);
                if (i < 0) return null;
                continue;
            }
            if (row[i] != '|') continue;
            cells.Add(Cell(i));
            if (cells.Count > MaxColumns) return null;
            start = i + 1;
        }
        if (start < row.Length) cells.Add(Cell(row.Length));
        if (cells.Count > MaxColumns || cells.Count < 2 && !(row[0] == '|' && start == row.Length)) return null;
        return [.. cells];
    }

    private static string[]? Dividers(string[]? row, int width)
    {
        if (row == null || row.Length != width) return null;
        var align = new string[width];
        for (int i = 0; i < width; i++)
        {
            var cell = row[i];
            bool left = cell.StartsWith(':'), right = cell.EndsWith(':');
            var marks = cell.AsSpan();
            if (left) marks = marks[1..];
            if (right && !marks.IsEmpty) marks = marks[..^1];
            if (marks.Length < 3 || marks.ContainsAnyExcept('-')) return null;
            align[i] = left ? right ? "center" : "left" : right ? "right" : "";
        }
        return align;
    }

    private static bool Numeric(string cell)
    {
        var value = cell.AsSpan().Trim('*').Trim(Tick).Trim();
        if (value.IsEmpty || !value.ContainsAnyInRange('0', '9')) return false;
        if (value[0] is '¥' or '￥' or '$' or '€' or '£') value = value[1..];
        if (value.Length > 0 && value[^1] is '%' or '％' or '元' or '件' or '单' or '人' or '次') value = value[..^1];
        return value.IndexOfAnyExcept("0123456789., +-−") < 0;
    }

    private static bool Numbered(ReadOnlySpan<char> text)
    {
        int n = 0;
        while (n < text.Length && n < 9 && char.IsAsciiDigit(text[n])) n++;
        return n > 0 && n + 1 < text.Length && (text[n] == '、' ||
            text[n] is '.' or ')' && text[n + 1] is ' ' or '\t');
    }

    private static bool SectionTitle(string text)
    {
        int index = text.IndexOf('、');
        return index is >= 1 and <= 3 && text.Length > index + 1 && text.Length <= 36 &&
            text.AsSpan(0, index).IndexOfAnyExcept("一二三四五六七八九十百") == -1 &&
            text.IndexOfAny(['，', '。', '：', '？', '！', '；']) == -1;
    }

    private static int HeadingLevel(string line)
    {
        int level = 0;
        while (level < line.Length && level < 6 && line[level] == '#') level++;
        return level > 0 && level < line.Length && line[level] is ' ' or '\t' ? level : 0;
    }

    private static string Content(string line)
    {
        string trimmed = line.TrimStart(' ');
        return line.Length - trimmed.Length <= 3 ? trimmed : line;
    }

    private static bool Closing(string line, char marker, int ticks)
    {
        var close = line.TrimEnd(' ', '\t');
        return close.Length >= ticks && close.All(c => c == marker);
    }

    // A split may be inside a fence, the opening line or the closing
    // marker itself. Inspect whole source lines once, using the same grammar
    // as Blocks, and keep both sides of such a split literal.
    internal static bool[] LiteralPages(string text, (int Start, int Length)[] pages)
    {
        var literal = new bool[pages.Length];
        if (pages.Length < 2 || !text.Contains("```") && !text.Contains("~~~")) return literal;
        int ticks = 0, next = 1;
        char marker = default;
        for (int at = 0; at < text.Length && next < pages.Length;)
        {
            int length = text.AsSpan(at).IndexOfAny('\r', '\n');
            int end = length < 0 ? text.Length : at + length;
            string line = Content(text[at..end]);
            bool inside = ticks > 0;
            if (inside)
            {
                if (Closing(line, marker, ticks)) ticks = 0;
            }
            else if (Fence(line, out int count)) { ticks = count; marker = line[0]; }
            if (end < text.Length && text[end++] == '\r' && end < text.Length && text[end] == '\n') end++;
            while (next < pages.Length && pages[next].Start <= end)
            {
                if (ticks > 0 || inside && pages[next].Start < end)
                    literal[next - 1] = literal[next] = true;
                next++;
            }
            at = end;
        }
        return literal;
    }

    internal static bool InCode(string text)
    {
        using var reader = new StringReader(text);
        int ticks = 0;
        char marker = default;
        while (reader.ReadLine() is string line)
        {
            string content = Content(line);
            if (ticks > 0)
            {
                if (Closing(content, marker, ticks)) ticks = 0;
            }
            else if (Fence(content, out int length)) { ticks = length; marker = content[0]; }
        }
        return ticks > 0;
    }

    internal static IEnumerable<PaperBlock> Read(string text) =>
        text.Contains(@"\[", StringComparison.Ordinal) || text.Contains("$$", StringComparison.Ordinal)
            ? ReplyMath.Display(Blocks(text)) : Blocks(text);

    private static IEnumerable<PaperBlock> Blocks(string text)
    {
        using var source = new StringReader(text);
        string? line = source.ReadLine();
        int ticks = 0;
        char marker = default;
        bool firstCodeLine = false;
        while (line != null)
        {
            var value = line;
            line = source.ReadLine();
            string content = Content(value);
            if (ticks > 0)
            {
                if (Closing(content, marker, ticks)) ticks = 0;
                else
                {
                    yield return new(PaperKind.Code, value) { StartsCode = firstCodeLine };
                    firstCodeLine = false;
                }
            }
            else if (Fence(content, out int length))
            {
                ticks = length;
                marker = content[0];
                firstCodeLine = true;
            }
            else if (HeadingLevel(content) is > 0 and var level)
                yield return new(level == 1 ? PaperKind.Title : level == 2 ? PaperKind.Section : PaperKind.Subheading,
                    content[(level + 1)..]);
            else if (SectionTitle(content)) yield return new(PaperKind.Section, content);
            else if (content.StartsWith("> ", StringComparison.Ordinal)) yield return new(PaperKind.Quote, content[2..]);
            else if (content.Length >= 2 && content[0] is '-' or '*' or '+' && content[1] == ' ')
                yield return new(PaperKind.Bullet, value[..(value.Length - content.Length)] + "•  " + content[2..]);
            else if (Numbered(content)) yield return new(PaperKind.Bullet, value);
            else if (content is "---" or "***" or "___") yield return new(PaperKind.Rule);
            else if (Cells(value) is { } header && Dividers(Cells(line), header.Length) is { } align)
            {
                var table = new List<string[]> { header };
                line = source.ReadLine();
                while (table.Count < 512 && Cells(line) is { } row && row.Length == header.Length)
                {
                    table.Add(row);
                    line = source.ReadLine();
                }
                for (int i = 0; i < align.Length; i++)
                    if (align[i].Length == 0 && table.Count > 1 && table.Skip(1).All(r => Numeric(r[i])))
                        align[i] = "right";
                yield return new(PaperKind.Table, Cells: [.. table]) { Align = align };
            }
            else yield return new(PaperKind.Text, value);
        }
    }

    internal static IEnumerable<(string Text, bool Strong, bool Code)> Spans(string text, bool literal = false)
    {
        foreach (var span in Markup(text, literal))
            yield return span.Code ? span : (ReplyMath.Inline(span.Text), span.Strong, false);
    }

    private static IEnumerable<(string Text, bool Strong, bool Code)> Markup(string text, bool literal)
    {
        if (literal || text.Length > 8192 || !text.Contains(Tick) && !text.Contains("**", StringComparison.Ordinal))
        {
            yield return (text, false, literal);
            yield break;
        }
        int from = 0;
        bool seekCode = true, seekBold = true;
        for (int i = 0; i < text.Length; i++)
        {
            bool code = text[i] == Tick;
            if (code ? !seekCode : !seekBold || text[i] != '*' || i + 1 == text.Length || text[i + 1] != '*') continue;
            int size = code ? 1 : 2;
            int end = code ? text.IndexOf(Tick, i + size) : text.IndexOf("**", i + size, StringComparison.Ordinal);
            if (end < 0)
            {
                if (code) seekCode = false;
                else seekBold = false;
                continue;
            }
            if (end == i + size) { i += size; continue; }
            if (i != from) yield return (text[from..i], false, false);
            yield return (text[(i + size)..end], !code, code);
            from = end + size;
            i = from - 1;
        }
        if (from < text.Length) yield return (text[from..], false, false);
    }
}
