using System.Windows.Media.Imaging;

namespace TaskChoir;

// The document only receives a locally rendered, immutable bitmap. Keep any
// ambiguous or unsupported markup as text, including multi-figure answers.
internal sealed record ReplyFigure(string Before, string After, BitmapSource Image)
{
    internal static ReplyFigure? Read(string text)
    {
        var drawing = AgentArtwork.Inline(text);
        return drawing?.Art.TryDraw() is { IsFrozen: true } image
            ? new(drawing.Before, drawing.After, image) : null;
    }
}
