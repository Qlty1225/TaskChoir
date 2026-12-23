using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Xml.Linq;

namespace TaskChoir.Tests;

internal static partial class Checks
{
    private static void TestArtworkStyle()
    {
        const string drawing = """
            <svg viewBox="0 0 1200 400" style="font-family:'Microsoft YaHei', sans-serif; font-size:32px">
              <g style=" FILL : #0f0 ; font-weight: bold; text-anchor:middle; ">
                <rect width="250" height="150"/>
                <rect x="300" width="250" height="150" fill="blue" style="fill:rgb(255, 0, 0)"/>
                <rect x="600" width="250" height="150" style="fill:rgba(0,0,255,0.5)"/>
                <text x="600" y="300">排行榜</text>
              </g>
              <line x1="950" y1="25" x2="950" y2="150"
                style="stroke:red;stroke-width:20px;stroke-linecap:round;stroke-opacity:100%"/>
            </svg>
            """;
        static (byte R, byte G, byte B, byte A) Pixel(BitmapSource image, int x)
        {
            var bytes = new byte[4];
            image.CopyPixels(new Int32Rect(x, 80, 1, 1), bytes, 4, 0);
            return (bytes[2], bytes[1], bytes[0], bytes[3]);
        }

        var art = AgentArtwork.Parse(drawing) ?? throw new Exception("Expected simple SVG presentation styles");
        var bitmap = art.Draw();
        Check(Pixel(bitmap, 50) == (0, 255, 0, 255) && Pixel(bitmap, 350) == (255, 0, 0, 255) &&
            Pixel(bitmap, 950) == (255, 0, 0, 255), "inline style inheritance, precedence and stroke colors match the preview");
        Check(Pixel(bitmap, 650) is (0, 0, >= 127 and <= 129, >= 127 and <= 129),
            "RGBA channels preserve alpha when converted to the preview's premultiplied pixels");
        var path = Path.Combine(sandbox, "styled-artwork.svg");
        art.Save(path, bitmap, true);
        var root = XElement.Load(path);
        var copy = AgentArtwork.Parse(File.ReadAllText(path))?.TryDraw();
        Check(root.DescendantsAndSelf().All(n => n.Attribute("style") == null) &&
            root.Attribute("font-size")?.Value == "32px" && root.Elements(root.Name.Namespace + "g").Single()
                .Attribute("font-weight")?.Value == "bold" && copy != null &&
            Pixel(copy, 350) == Pixel(bitmap, 350) && Pixel(copy, 650) == Pixel(bitmap, 650),
            "standalone SVG saves only normalized attributes and reopens with the same colors");

        static string Wrap(string item) => "<svg viewBox='0 0 100 100'><rect width='20' height='20'/>" + item + "</svg>";
        Check(AgentArtwork.Parse(Wrap("<circle r='15' fill='rgba(80,90,100,35%)' stroke='RGB(0,10,250)'/>")) != null,
            "plain SVG paint attributes also accept bounded RGB and RGBA colors");
        foreach (var invalid in new[]
        {
            "fill:url(#id)", "fill:URL(https://example.invalid/image)", "fill:u&#114;l(#id)",
            "filter:url(#blur)", "stroke:var(--ink)", "font-family:url(file:///font)", "fill:red!important",
            "fill:expression(0)", "onload:bad()", "opacity:160%", "font-size:1em", "font-weight:1000",
            "fill:red;fill:blue", "stroke:rgba(1,2,3,2)", "fill:rgb(1,300,1)", "fill:rgb(1,2,3,0)",
            "stroke-width:calc(1 + 2)", "stroke-linecap:unknown", "opacity:1px", "fill:red;@import test",
            "fill:red;/* comment */stroke:none", "fill:red;--custom:value", "fill:red;broken", new string(' ', 1025)
        })
            Check(AgentArtwork.Parse(Wrap($"<g style='{invalid}'/>")) == null,
                "unsupported inline SVG declaration is rejected even on an unused group");
        foreach (var invalid in new[]
        {
            "<style>rect{fill:red}</style>", "<g fill='url(#old)' style='fill:red'/>",
            "<g style='fill:red' onload='bad()'/>", "<image href='file:///image.png' style='opacity:1'/>"
        })
            Check(AgentArtwork.Parse(Wrap(invalid)) == null, "inline styles cannot hide untrusted elements or attributes");
        Check(AgentArtwork.Parse("<svg viewBox='0 0 100 100'><rect width='20' height='20' style='opacity:0'/></svg>") == null,
            "a fully transparent styled drawing is still missing");
    }
}
