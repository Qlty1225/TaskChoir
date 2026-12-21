using System.IO;

namespace TaskChoir;

internal enum PaperKind { Text, Title, Section, Subheading, Quote, Bullet, Code, Rule, Table }
internal sealed record PaperBlock(PaperKind Kind, string Text = "", string[][]? Cells = null)
{
    internal int Length => Cells == null ? Text.Length : Cells.Sum(row => row.Sum(c => c.Length));
}

// The same small, non-executing grammar feeds the visual preview and both
// formatted exports. Unrecognized markup and links stay literal.
internal static class PaperLayout
{
    private const char Tick = (char)96;
    private static bool Fence(string line, out int count)
    {
        count = 0;
        while (count < line.Length && line[count] == Tick) count++;
        return count >= 3 && line.Length - count <= 32 &&
            line[count..].All(c => char.IsAsciiLetterOrDigit(c) || c is ' ' or '-' or '_' or '.' or '+' or '#');
    }

    private static string[]? Cells(string? text)
    {
        if (text == null) return null;
        var row = text.Trim();
        if (row.Length is < 3 or > 4096 || row[0] != '|' || row[^1] != '|' ||
            row.Contains("\\|", StringComparison.Ordinal) || row.Count(c => c == '|') > 9) return null;
        return row[1..^1].Split('|').Select(cell => cell.Trim()).ToArray();
    }

    private static bool Dividers(string[]? row, int width) => row?.Length == width &&
        row.All(cell => cell.Trim(':') is { Length: >= 3 } value && value.All(c => c == '-'));

    internal static IEnumerable<PaperBlock> Read(string text)
    {
        using var source = new StringReader(text);
        string? line = source.ReadLine();
        int ticks = 0;
        while (line != null)
        {
            var value = line;
            line = source.ReadLine();
            if (ticks > 0)
            {
                if (value.Length >= ticks && value.All(c => c == Tick)) ticks = 0;
                else yield return new(PaperKind.Code, value);
            }
            else if (value.Length > 0 && value[0] == Tick && Fence(value, out int length))
                ticks = length;
            else if (value.StartsWith("# ", StringComparison.Ordinal)) yield return new(PaperKind.Title, value[2..]);
            else if (value.StartsWith("## ", StringComparison.Ordinal)) yield return new(PaperKind.Section, value[3..]);
            else if (value.StartsWith("### ", StringComparison.Ordinal)) yield return new(PaperKind.Subheading, value[4..]);
            else if (value.StartsWith("> ", StringComparison.Ordinal)) yield return new(PaperKind.Quote, value[2..]);
            else if (value.StartsWith("- ", StringComparison.Ordinal) || value.StartsWith("* ", StringComparison.Ordinal))
                yield return new(PaperKind.Bullet, "•  " + value[2..]);
            else if (value == "---") yield return new(PaperKind.Rule);
            else if (Cells(value) is { } header && Dividers(Cells(line), header.Length))
            {
                var table = new List<string[]> { header };
                line = source.ReadLine();
                while (table.Count < 512 && Cells(line) is { } row && row.Length == header.Length)
                {
                    table.Add(row);
                    line = source.ReadLine();
                }
                yield return new(PaperKind.Table, Cells: [.. table]);
            }
            else yield return new(PaperKind.Text, value);
        }
    }

    internal static IEnumerable<(string Text, bool Strong, bool Code)> Spans(string text, bool literal = false)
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
