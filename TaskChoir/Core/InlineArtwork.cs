using System.IO;
using System.Text.RegularExpressions;
using static TaskChoir.Words;

namespace TaskChoir;

// Gateways can put an image in the final assistant text, sometimes alongside
// a native attachment. Remove every copy before the text can enter history.
internal static class InlineArtwork
{
    private const string Png = "data:image/png;base64,", Jpeg = "data:image/jpeg;base64,";
    private const string Payload = @"(?<uri>data:image/(?:png|jpeg);base64,[a-z0-9+/]+={0,2})";
    // Require a complete Markdown image or a URI on its own line. In
    // particular never take a URI out of another URL or follow a link.
    private static readonly Regex Picture = new(
        @"!\[[^\[\]\r\n]*\]\([ \t]*" + Payload + @"[ \t]*\)|^[ \t]*" + Payload + @"[ \t]*\r?$",
        RegexOptions.Multiline | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.NonBacktracking);

    internal static bool ContainsData(string text) =>
        text.Contains("data:image/", StringComparison.OrdinalIgnoreCase) ||
        text.Contains(";base64,", StringComparison.OrdinalIgnoreCase);

    internal static byte[]? Decode(string uri)
    {
        if (uri.StartsWith(Png, StringComparison.OrdinalIgnoreCase)) return NativeImage.Decode("image/png", uri[Png.Length..]);
        if (uri.StartsWith(Jpeg, StringComparison.OrdinalIgnoreCase)) return NativeImage.Decode("image/jpeg", uri[Jpeg.Length..]);
        return null;
    }

    internal static string Extract(string text, ref byte[]? image)
    {
        static InvalidDataException Invalid() => new(T("内嵌图片不完整或格式不支持。请使用 PNG 或 JPEG。",
            "Incomplete or unsupported inline image. Use PNG or JPEG."));
        if (text.Contains("<think", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("<analysis", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("<reasoning", StringComparison.OrdinalIgnoreCase)) throw Invalid();
        var first = image;
        string caption = Picture.Replace(text, match =>
        {
            first ??= Decode(match.Groups["uri"].Value);
            return "";
        });
        // A malformed or unsupported data URI must not become a text reply,
        // a failure message, or material for another member.
        if (first == null || ContainsData(caption)) throw Invalid();
        image = first;
        return caption.Trim();
    }
}
