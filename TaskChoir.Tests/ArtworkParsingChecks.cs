using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml.Linq;

namespace TaskChoir.Tests;

internal static partial class Checks
{
    private static void TestArtworkParsing()
    {
        const string drawing = """
            <svg viewBox="0 0 1200 600">
              <title>排行 &amp; 数据</title>
              <rect width="100%" height="100%" fill="#ffffff"/>
              <g transform="translate(200, 100)" fill="#ff0000ff">
                <g transform="translate(100)"><rect width="80" height="80" rx="6"/></g>
              </g>
              <g fill="#0000ff">
                <circle cx="450" cy="140" r="25"/>
                <ellipse cx="550" cy="140" rx="35" ry="15"/>
                <polygon points="610,170 650,110 690,170"/>
                <path d="M720 110 H780 V170 H720 Z"/>
                <text x="60" y="300" font-size="32">示例</text>
              </g>
              <g fill="none" stroke="#0000ff" stroke-width="12" stroke-linecap="round">
                <line x1="820" x2="880" y1="140" y2="140"/>
                <polyline points="920,140 980,140 980,170" stroke-linejoin="round"/>
              </g>
            </svg>
            """;
        var art = AgentArtwork.Parse("以下是 <svg> 图。\n```svg\n" + drawing + "\n```")
            ?? throw new Exception("Failed to extract inline SVG after a literal tag in the introduction");
        var bitmap = art.Draw();
        Check(bitmap.IsFrozen && bitmap.PixelWidth == 1200 && bitmap.PixelHeight == 600,
            "render SVG at the viewBox aspect ratio");
        static (byte R, byte G, byte B, byte A) Pixel(BitmapSource image, int x, int y)
        {
            if (image.Format != PixelFormats.Pbgra32)
                image = new FormatConvertedBitmap(image, PixelFormats.Pbgra32, null, 0);
            var bytes = new byte[4];
            image.CopyPixels(new Int32Rect(x, y, 1, 1), bytes, 4, 0);
            return (bytes[2], bytes[1], bytes[0], bytes[3]);
        }
        Check(Pixel(bitmap, 330, 130) == (255, 0, 0, 255) && Pixel(bitmap, 30, 30) == (255, 255, 255, 255),
            "nested translations, inherited RGBA fill and percentage background render at expected positions");
        Check(new[] { 450, 550, 650, 750, 850, 950 }.All(x => Pixel(bitmap, x, 140) == (0, 0, 255, 255)),
            "circle, ellipse, polygon, path, line and polyline render after translated group");

        static string Wrap(string body) => "<svg width='100px' height='100px'>" + body + "</svg>";
        const string square = "<rect width='20' height='20'/>";
        Check(AgentArtwork.Parse(Wrap("<g transform='translate(-150 0)'><rect x='160' width='40' height='20'/></g>")) != null,
            "translation into the canvas makes an otherwise clipped shape visible");
        foreach (string blank in new[] { "", "<title>Title</title><desc>Note</desc>", "<text> </text>",
            "<rect height='10'/>", "<circle r='0'/>", "<line x2='30'/>", "<path d='M2 2 L40 40'/>",
            "<g transform='translate(100)'>" + square + "</g>", "<g opacity='0%'>" + square + "</g>",
            "<g fill-opacity='0'>" + square + "</g>", "<circle r='8' fill='#ff000000'/>",
            "<line x2='10' stroke='red' stroke-opacity='0'/>" })
            Check(AgentArtwork.Parse(Wrap(blank)) == null, "no artwork for invisible content " + blank);

        foreach (string invalid in new[] { "<?instruction test?>", "<g xmlns='urn:foreign'/>", "<use href='#id'/>",
            "<g style='fill:var(--red)'/>", "<g onload='bad()'/>", "<rect fill='URL(#red)'/>", "<g><script/></g>",
            "<rect width='1' height='-1'/>", "<circle r='1e100'/>", "<polygon points='0,0 1,1 2'/>",
            "<g transform='translate(1 2 3)'/>", "<path d='M0 0 L'/>", "<g opacity='110%'/>" })
            Check(AgentArtwork.Parse(Wrap(square + invalid) + drawing) == null,
                "reject entire unsafe or malformed drawing without skipping to a later SVG " + invalid);
        Check(AgentArtwork.Parse("<svg viewBox='0 0 10'>" + square + "</svg>") == null &&
            AgentArtwork.Parse("<svg viewBox='0 0 2000 10'>" + square + "</svg>") == null &&
            AgentArtwork.Parse("<svg width='0' height='10'>" + square + "</svg>") == null,
            "reject incomplete, extreme and zero-sized canvases");
        Check(AgentArtwork.Parse(new string(' ', TextLimits.Answer) + drawing) == null &&
            AgentArtwork.Parse(Wrap(string.Concat(Enumerable.Repeat(square, 601)))) == null &&
            AgentArtwork.Parse(Wrap(string.Concat(Enumerable.Repeat("<g>", 14)) + square +
                string.Concat(Enumerable.Repeat("</g>", 14)))) == null,
            "bound reply length, shape count and XML nesting");

        string svg = Path.Combine(sandbox, "artwork-parsing.svg"), png = Path.ChangeExtension(svg, ".png");
        art.Save(svg, bitmap, true);
        var root = XElement.Load(svg);
        XNamespace ns = "http://www.w3.org/2000/svg";
        Check(root.DescendantsAndSelf().All(n => n.Name.Namespace == ns) &&
            root.Element(ns + "title")?.Value == "排行 & 数据" && AgentArtwork.Parse(File.ReadAllText(svg)) != null,
            "standalone export supplies missing SVG namespace and preserves Unicode and escaped text");
        art.Save(png, bitmap, false);
        Reject(() => art.Save(png, bitmap, true), "prevent SVG export over a PNG");
        Reject(() => art.Save(svg, bitmap, false), "prevent PNG export over an SVG");
        using var input = File.OpenRead(png);
        var frame = new PngBitmapDecoder(input, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
        Check(frame.PixelWidth == bitmap.PixelWidth && frame.PixelHeight == bitmap.PixelHeight &&
            Pixel(frame, 330, 130) == Pixel(bitmap, 330, 130) && XElement.Load(svg).Name == ns + "svg",
            "saved PNG retains the preview and rejected writes leave both files intact");
    }
}
