using System.Windows.Media.Imaging;

namespace TaskChoir;

// The document only receives a locally rendered, immutable bitmap. Keep any
// ambiguous or unsupported markup as text, including multi-figure answers.
internal sealed record ReplyFigure(string Before, string After, BitmapSource Image)
{
    internal static ReplyFigure? Read(string text)
    {
        int start = text.IndexOf("<svg", StringComparison.OrdinalIgnoreCase);
        if (start < 0 || text.IndexOf("<svg", start + 4, StringComparison.OrdinalIgnoreCase) >= 0) return null;
        int end = text.IndexOf("</svg>", start, StringComparison.Ordinal);
        if (end < 0 || end + 6 - start > TextLimits.Answer) return null;
        end += 6;
        string before = text[..start].TrimEnd(), after = text[end..].TrimStart();
        int line = Math.Max(before.LastIndexOf('\n'), before.LastIndexOf('\r')) + 1;
        string opening = before[line..].Trim().ToLowerInvariant();
        if (opening.Length >= 3 && (opening[0] is '~' or (char)96))
        {
            var marker = new string(opening[0], 3);
            if (opening.StartsWith(marker, StringComparison.Ordinal) && opening[3..].Trim() is "" or "svg" or "xml" or "html" &&
                after.StartsWith(marker, StringComparison.Ordinal) && (after.Length == 3 || char.IsWhiteSpace(after[3])))
            {
                before = before[..line].TrimEnd();
                after = after[3..].TrimStart();
            }
        }
        // Full audit reports wrap the brief and each reply in a literal
        // fence. These sections must retain all original markup.
        if (PaperLayout.InCode(before)) return null;
        return AgentArtwork.Parse(text[start..end])?.TryDraw() is { IsFrozen: true } image
            ? new(before, after, image) : null;
    }
}
