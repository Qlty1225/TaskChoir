using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml;
using System.Xml.Linq;

namespace TaskChoir;

// The agent owns the whole drawing. Never navigate to URLs, open a path
// mentioned by a reply, run markup, or load a font supplied by a model.
internal sealed class AgentArtwork
{
    private readonly List<Action<DrawingContext>> operations = [];
    private readonly double x, y, width, height;
    private readonly string source;
    private int shapes;

    internal static bool Requested(string text)
    {
        // Attachment text isn't a request to draw a new picture.
        int attachment = text.IndexOf("\r\n\r\n[", StringComparison.Ordinal);
        if (attachment >= 0) text = text[..attachment];
        bool Has(params string[] words) => words.Any(w => text.Contains(w, StringComparison.OrdinalIgnoreCase));
        if (Has("不要生成一张图", "不用生成图", "不要制作图", "只需文字", "只返回文字",
            "不要绘制", "不要做图", "不要做成图", "不需要画", "不用出图", "no image", "do not generate an image",
            "只要文字", "只给文字", "仅文字", "不要图", "不要画", "无需画", "不用画", "不出图", "无需出图",
            "不要出图", "不要生成图", "不需要图", "无需生成图", "不需要生成图", "只要代码", "text only",
            "do not draw", "don't draw", "without images")) return false;
        if (Has("做成图", "图片排行", "排行榜图", "排行榜的图", "做个图", "做张图", "做一张图", "画一张",
            "画一幅", "画个", "画张", "画出", "画图", "绘图", "出图", "生成图片", "生成一张图", "绘制图",
            "可视化图", "draw a ", "draw an ", "generate an image", "create an image", "make an image")) return true;
        bool visual = Has("图", "海报", "插画", "svg", "infographic", "poster", "chart", "diagram", "illustration");
        if (!visual || Has("图书", "意图", "企图", "视图", "图像识别", "截图里", "图中的", "如图", "图中代码")) return false;
        return Has("生成", "制作", "设计", "创作", "给我", "帮我画", "绘制", "交付", "输出", "做个", "做一",
            "做成", "做张", "create ", "make ", "generate ", "draw ", "design ", "render ") ||
            Has("排行", "排名", "榜单", "条形图", "柱状图", "折线图", "饼图", "信息图", "流程图", "架构图",
                "bar chart", "pie chart", "ranking chart", "infographic") && !Has("解释", "分析这", "解读", "修改代码", "explain ");
    }

    internal static bool ExpectsImage(Session run, Part part) =>
        run.ImageRequested && !run.Probe && !run.Offline && run.Project == null &&
        (part.Phase == Phase.Synthesis || run.Coordinator == null && part.Phase == Phase.Work &&
         !run.Parts.Any(p => p.Phase == Phase.Synthesis) &&
         (run.Flow != Flow.Relay || part == run.Parts.LastOrDefault(p => p.Phase == Phase.Work)));

    internal static (int Ready, int Expected) CountImages(Session run)
    {
        var expected = run.Parts.Where(p => ExpectsImage(run, p)).ToArray();
        return (expected.Count(p => p.Status == Step.Done && (p.ImagePng != null || Parse(p.Answer) != null)), expected.Length);
    }

    internal static string Instruction(Session run, Part part)
    {
        if (!run.ImageRequested) return "";
        bool lead = run.Coordinator != null;
        if (part.Phase == Phase.Planning || lead && part.Phase == Phase.Review)
            return run.Chinese ? "\n最终交付是由你在汇总时直接创作的 SVG 图片。安排成员准备素材、核对数据与来源。此步仅返回约定的 JSON。" :
                "\nYou will draw the final SVG during synthesis. Assign and check the evidence and content. Keep this step strictly JSON.";
        if (!ExpectsImage(run, part))
            return part.Phase is Phase.Work or Phase.Refinement ?
                (run.Chinese ? "\n你只需按分工提供可核实的内容和依据，最终作图交给后续成员。" :
                    "\nProvide the requested evidence and content. A later step will draw the image.") : "";
        return DrawingInstruction(run.Chinese);
    }

    internal static string DrawingInstruction(bool chinese)
    {
        return chinese ?
            "\n图片交付要求：请直接设计并绘制完整成图。若能随答复直接返回内嵌 PNG 或 JPEG，可以直接交图。否则在答复中给出一个内联 SVG，不要只给方案、代码教程、链接或文件路径。使用 <svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 1200 900\">，高度可调整。只用 rect、circle、ellipse、line、path、text 和 g，坐标用数字，颜色用 #RRGGBB，字号用 font-size，文字用独立 text，手动换行。不要用 style、transform、脚本、引用、外链、渐变或图片。注意留白、对比、文字不重叠。数据图注明口径和依据，预测标明估计，不编造事实。无法可靠作图时说明缺口。" :
            "\nDesign and draw the finished image yourself. If your reply supports an embedded PNG or JPEG, return it directly. Otherwise include one inline SVG. A plan, path, link or tutorial is insufficient. Use <svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 1200 900\"> with adjustable height. Only rect, circle, ellipse, line, path, text and g. Numeric coordinates, #RRGGBB colors, font-size and separate text elements for lines. No styles, transforms, scripts, references, gradients or images. Avoid overlap. Label estimates, methods and sources. Explain missing evidence instead of inventing facts.";
    }

    // For display and narration, keep the notes outside a supported drawing.
    // The task still owns the complete original text for export and audit.
    internal static string Caption(string reply)
    {
        if (InlineArtwork.ContainsData(reply)) return "";
        int start = reply.IndexOf("<svg", StringComparison.OrdinalIgnoreCase);
        if (start < 0) return reply.Trim();
        int end = reply.IndexOf("</svg>", start, StringComparison.OrdinalIgnoreCase);
        if (end < 0) return "";
        var before = reply[..start].TrimEnd();
        var after = reply[(end + 6)..].TrimStart();
        if (after.Contains("<svg", StringComparison.OrdinalIgnoreCase)) return "";
        foreach (var fence in new[] { "```svg", "```xml", "```html", "```" })
        {
            if (!before.EndsWith(fence, StringComparison.OrdinalIgnoreCase)) continue;
            before = before[..^fence.Length].TrimEnd();
            if (after.StartsWith("```", StringComparison.Ordinal)) after = after[3..].TrimStart();
            break;
        }
        return (before + "\n" + after).Trim();
    }

    internal static AgentArtwork? Parse(string reply)
    {
        if (string.IsNullOrEmpty(reply) || reply.Length > TextLimits.Answer) return null;
        int start = reply.IndexOf("<svg", StringComparison.Ordinal);
        if (start < 0) return null;
        // An introduction can mention the literal tag, e.g. "以下是 <svg> 图".
        // Only skip bare tokens followed by prose. Never retry after parsing
        // an attributed root, child markup or an invalid/unsafe document.
        for (int i = 0; i < 3 && reply.AsSpan(start).StartsWith("<svg>"); i++)
        {
            int next = reply.IndexOf('<', start + 5);
            if (next <= start + 5 || !reply.AsSpan(next).StartsWith("<svg") ||
                reply.AsSpan(start + 5, next - start - 5).Trim().IsEmpty) break;
            start = next;
        }
        int end = reply.IndexOf("</svg>", start, StringComparison.Ordinal);
        if (end < 0) return null;
        try
        {
            string markup = reply[start..(end + 6)];
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null,
                MaxCharactersInDocument = TextLimits.Answer, IgnoreComments = true };
            using var reader = XmlReader.Create(new StringReader(markup), settings);
            int nodes = 0;
            while (reader.Read())
                if (reader.Depth > 12 || ++nodes > 3500 || reader.AttributeCount > 40 ||
                    reader.NodeType == XmlNodeType.ProcessingInstruction)
                    return null;
            using var checkedReader = XmlReader.Create(new StringReader(markup), settings);
            var root = XElement.Load(checkedReader);
            const string svg = "http://www.w3.org/2000/svg";
            if (root.Name.LocalName != "svg" || root.Name.NamespaceName is not ("" or svg) ||
                root.Descendants().Any(n => n.Name.Namespace != root.Name.Namespace)) return null;
            // Inline HTML SVG often omits xmlns. Standalone SVG files need it.
            foreach (var node in root.DescendantsAndSelf())
            {
                if (node.Name.Namespace == XNamespace.None) node.Name = XName.Get(node.Name.LocalName, svg);
                if (node.Attribute("style") is { } style) FlattenStyle(node, style);
                foreach (var paint in node.Attributes().Where(a => a.Name.LocalName is "fill" or "stroke"))
                    if (paint.Value.Contains('(')) paint.Value = StyleValue(paint.Name.LocalName, paint.Value.Trim());
            }
            var image = new AgentArtwork(root);
            return image.visible ? image : null;
        }
        catch (Exception e) when (e is XmlException or FormatException or InvalidDataException or ArgumentException
            or OverflowException or InvalidOperationException or NotSupportedException) { return null; }
    }

    private bool visible;

    // Normalize the small subset used by the renderer before the preview and
    // standalone export diverge. Never retain CSS, evaluate expressions or
    // allow a declaration to mask a disallowed presentation attribute.
    private static void FlattenStyle(XElement node, XAttribute style)
    {
        if (style.Value.Length > 1024) throw new InvalidDataException();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (string declaration in style.Value.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            int split = declaration.IndexOf(':');
            if (split <= 0) throw new InvalidDataException();
            string name = declaration[..split].Trim().ToLowerInvariant();
            if (!seen.Add(name)) throw new InvalidDataException();
            string value = StyleValue(name, declaration[(split + 1)..].Trim());
            if (node.Attribute(name) is { } existing) StyleValue(name, existing.Value.Trim());
            node.SetAttributeValue(name, value);
        }
        style.Remove();
        if (node.Attributes().Count() > 40) throw new InvalidDataException();
    }

    private static string StyleValue(string name, string value)
    {
        if (value.Length is 0 or > 160) throw new InvalidDataException();
        if (name == "font-family" && value.All(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or ',' or '\'' or '"'))
            return value;
        value = value.ToLowerInvariant();
        if (name is "fill" or "stroke")
        {
            bool alpha = value.StartsWith("rgba(", StringComparison.Ordinal);
            if (alpha || value.StartsWith("rgb(", StringComparison.Ordinal))
            {
                if (!value.EndsWith(')')) throw new InvalidDataException();
                string[] channels = value[(alpha ? 5 : 4)..^1].Split(',', StringSplitOptions.TrimEntries);
                if (channels.Length != (alpha ? 4 : 3)) throw new InvalidDataException();
                byte Channel(int index) => byte.Parse(channels[index], NumberStyles.None, CultureInfo.InvariantCulture);
                string rgb = $"#{Channel(0):X2}{Channel(1):X2}{Channel(2):X2}";
                if (!alpha) return rgb;
                if (channels[3].Contains("px", StringComparison.Ordinal)) throw new InvalidDataException();
                return rgb + ((byte)Math.Round(255 * Opacity(channels[3]))).ToString("X2", CultureInfo.InvariantCulture);
            }
            _ = Ink(value, 1);
            return value;
        }
        bool valid = name switch
        {
            "font-size" => Number(value) is >= 1 and <= 512,
            "stroke-width" => Number(value) is >= 0 and <= 256,
            "font-weight" => value is "normal" or "bold" or "100" or "200" or "300" or "400" or "500" or "600" or "700" or "800" or "900",
            "text-anchor" => value is "start" or "middle" or "end",
            "stroke-linecap" => value is "butt" or "round" or "square",
            "stroke-linejoin" => value is "miter" or "round" or "bevel",
            "opacity" or "fill-opacity" or "stroke-opacity" =>
                !value.Contains("px", StringComparison.Ordinal) && Opacity(value) is >= 0 and <= 1,
            _ => false
        };
        return valid ? value : throw new InvalidDataException();
    }

    private static double Number(string value)
    {
        value = value.Trim();
        if (value.EndsWith("px", StringComparison.Ordinal)) value = value[..^2];
        if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ||
            !double.IsFinite(n) || Math.Abs(n) > 20000) throw new InvalidDataException();
        return n;
    }
    private static double Opacity(string value)
    {
        var alpha = value.EndsWith('%') ? Number(value[..^1]) / 100 : Number(value);
        return alpha is >= 0 and <= 1 ? alpha : throw new InvalidDataException();
    }

    private static SolidColorBrush? Ink(string value, double opacity)
    {
        value = value.Trim();
        if (value == "none") return null;
        if (value.Length is 0 or > 24 || !value.All(c => char.IsAsciiLetterOrDigit(c) || c == '#')) throw new InvalidDataException();
        // CSS places alpha after RGB. WPF expects alpha first.
        if (value[0] == '#' && value.Length is 5 or 9)
        {
            int rgbEnd = value.Length == 5 ? 4 : 7;
            value = "#" + value[rgbEnd..] + value[1..rgbEnd];
        }
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(value)) { Opacity = opacity };
        brush.Freeze();
        return brush;
    }

    private AgentArtwork(XElement root)
    {
        var box = ((string?)root.Attribute("viewBox"))?.Split([' ', ',', '\t', '\r', '\n'], 5, StringSplitOptions.RemoveEmptyEntries);
        if (box is { Length: 4 })
            (x, y, width, height) = (Number(box[0]), Number(box[1]), Number(box[2]), Number(box[3]));
        else if (box == null)
            (width,height) = (Number((string?)root.Attribute("width") ?? ""), Number((string?)root.Attribute("height") ?? ""));
        else throw new InvalidDataException();
        if (width < 1 || height < 1 || width / height is < 0.12 or > 8) throw new InvalidDataException();
        source = root.ToString(SaveOptions.DisableFormatting);
        RenderElement(root, true, default, 1);
    }

    private static Vector Translation(string value)
    {
        value = value.Trim();
        if (value.Length > 100 || !value.StartsWith("translate(", StringComparison.Ordinal) || !value.EndsWith(')'))
            throw new InvalidDataException();
        var values = value[10..^1].Split([' ', ',', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        if (values.Length is < 1 or > 2) throw new InvalidDataException();
        return new Vector(Number(values[0]), values.Length == 1 ? 0 : Number(values[1]));
    }

    private static StreamGeometry Polygon(string points, bool closed)
    {
        if (points.Length > 4096) throw new InvalidDataException();
        var values = points.Split([' ', ',', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        if ((values.Length & 1) != 0 || values.Length < (closed ? 6 : 4) || values.Length > 512)
            throw new InvalidDataException();
        Point At(int i) => new(Number(values[i]), Number(values[i + 1]));
        var path = new StreamGeometry { FillRule = FillRule.Nonzero };
        using var context = path.Open();
        context.BeginFigure(At(0), true, closed);
        for (int i = 2; i < values.Length; i += 2) context.LineTo(At(i), true, false);
        return path;
    }

    private void RenderElement(XElement node, bool root, Vector offset, double inheritedAlpha)
    {
        string tag = node.Name.LocalName;
        if (node.Attributes().Any(a => a.IsNamespaceDeclaration ? a.Value != "http://www.w3.org/2000/svg" :
            a.Name.NamespaceName != "" || a.Name.LocalName is not ("viewBox" or "width" or "height" or "x" or "y" or
            "x1" or "x2" or "y1" or "y2" or "cx" or "cy" or "r" or "rx" or "ry" or "d" or "fill" or "stroke" or
            "stroke-width" or "font-family" or "font-size" or "font-weight" or "text-anchor" or "opacity" or "id" or
            "fill-opacity" or "stroke-opacity" or "stroke-linecap" or "stroke-linejoin" or "points" or "transform" or
            "role" or "aria-label" or "version") || a.Value.Contains("url(", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException();
        if (node.HasElements && tag is not ("svg" or "g")) throw new InvalidDataException();
        string Attr(string name, string fallback) => node.AncestorsAndSelf().Attributes(name).FirstOrDefault()?.Value ?? fallback;
        double N(string name, double fallback = 0)
        {
            if (node.Attribute(name) is not { } a) return fallback;
            if (!a.Value.EndsWith('%')) return Number(a.Value);
            double span = name switch
            {
                "x" or "x1" or "x2" or "cx" or "width" or "rx" => width,
                "y" or "y1" or "y2" or "cy" or "height" or "ry" => height,
                _ => throw new InvalidDataException()
            };
            double value = span * Number(a.Value[..^1]) / 100;
            return Math.Abs(value) <= 20000 ? value : throw new InvalidDataException();
        }
        bool translated = node.Attribute("transform") != null;
        if (translated)
        {
            var by = Translation(node.Attribute("transform")!.Value);
            offset += by;
            operations.Add(dc => dc.PushTransform(new TranslateTransform(by.X, by.Y)));
        }
        double alpha = Opacity((string?)node.Attribute("opacity") ?? "1");
        double effectiveAlpha = alpha * inheritedAlpha;
        if (alpha < 1) operations.Add(dc => dc.PushOpacity(alpha));
        if (root || tag == "g")
        {
            foreach (var child in node.Elements()) RenderElement(child, false, offset, effectiveAlpha);
        }
        else if (tag is not ("title" or "desc"))
        {
            if (++shapes > 600) throw new InvalidDataException();
            var fill = Ink(Attr("fill", "black"), Opacity(Attr("fill-opacity", "1")));
            var stroke = Ink(Attr("stroke", "none"), Opacity(Attr("stroke-opacity", "1")));
            var pen = stroke == null ? null : new Pen(stroke, Number(Attr("stroke-width", "1")));
            if (pen != null)
            {
                if (pen.Thickness is < 0 or > 256) throw new InvalidDataException();
                pen.StartLineCap = pen.EndLineCap = Attr("stroke-linecap", "butt") switch
                {
                    "round" => PenLineCap.Round, "square" => PenLineCap.Square, "butt" => PenLineCap.Flat,
                    _ => throw new InvalidDataException()
                };
                pen.LineJoin = Attr("stroke-linejoin", "miter") switch
                {
                    "round" => PenLineJoin.Round, "bevel" => PenLineJoin.Bevel, "miter" => PenLineJoin.Miter,
                    _ => throw new InvalidDataException()
                };
                pen.Freeze();
            }
            bool Paints(SolidColorBrush? color) => color != null && color.Color.A * color.Opacity * effectiveAlpha >= 0.5;
            bool solid = Paints(fill);
            bool outline = pen is { Thickness: > 0 } && Paints(stroke);
            // History indexing may run on a worker thread. Check geometry
            // without allocating bitmaps or touching the visual tree.
            void Mark(Rect bounds, bool area, bool canStroke = true)
            {
                if (visible || !((solid && area) || (outline && canStroke))) return;
                bounds.Offset(offset);
                if (outline && canStroke) bounds.Inflate(pen!.Thickness / 2, pen.Thickness / 2);
                bounds.Intersect(new Rect(x, y, width, height));
                visible = !bounds.IsEmpty && bounds.Width > 0 && bounds.Height > 0;
            }
            var point = new Point(N("x"), N("y"));
            switch (tag)
            {
                case "rect":
                    var rect = new Rect(point, new Size(N("width"), N("height")));
                    double rx = N("rx", N("ry")), ry = N("ry", rx);
                    if (rx < 0 || ry < 0) throw new InvalidDataException();
                    if (rect.Width == 0 || rect.Height == 0) break;
                    Mark(rect, true);
                    operations.Add(dc => dc.DrawRoundedRectangle(fill, pen, rect, rx, ry));
                    break;
                case "ellipse": case "circle":
                    var center = new Point(N("cx"), N("cy"));
                    double a = tag == "circle" ? N("r") : N("rx"), b = tag == "circle" ? a : N("ry");
                    if (a < 0 || b < 0) throw new InvalidDataException();
                    if (a == 0 || b == 0) break;
                    Mark(new Rect(center.X - a, center.Y - b, a * 2, b * 2), true);
                    operations.Add(dc => dc.DrawEllipse(fill, pen, center, a, b));
                    break;
                case "line":
                    var from = new Point(N("x1"), N("y1"));
                    var to = new Point(N("x2"), N("y2"));
                    if (from != to) Mark(new Rect(from, to), false);
                    operations.Add(dc => dc.DrawLine(pen, from, to));
                    break;
                case "path": case "polygon": case "polyline":
                    Geometry shape;
                    if (tag == "path")
                    {
                        if (node.Attribute("d")?.Value is not { Length: > 0 and <= 4096 } path ||
                            path.Any(c => !"MLHVCSQTAZmlhvcsqtaz0123456789eE.,-+ \r\n\t".Contains(c))) throw new InvalidDataException();
                        shape = Geometry.Parse("F1 " + path);
                    }
                    else shape = Polygon((string?)node.Attribute("points") ?? "", tag == "polygon");
                    var bounds = shape.Bounds;
                    if (bounds.IsEmpty || !(Math.Abs(bounds.X) <= 40000 && Math.Abs(bounds.Y) <= 40000 &&
                        bounds.Width <= 40000 && bounds.Height <= 40000)) throw new InvalidDataException();
                    if (!visible && (bounds.Width > 0 || bounds.Height > 0))
                        Mark(bounds, solid && bounds.Width > 0 && bounds.Height > 0 && shape.GetArea() > 0);
                    shape.Freeze();
                    operations.Add(dc => dc.DrawGeometry(fill, pen, shape));
                    break;
                case "text":
                    string content = node.Value.Trim();
                    if (content.Length > 512) throw new InvalidDataException();
                    if (content.Length == 0 || fill == null) break;
                    var size = Number(Attr("font-size", "16"));
                    if (size is < 1 or > 512) throw new InvalidDataException();
                    bool bold = Attr("font-weight", "400") is "bold" or "600" or "700" or "800" or "900";
                    string anchor = Attr("text-anchor", "start");
                    double estimate = size * content.Length;
                    double left = point.X - (anchor == "middle" ? estimate / 2 : anchor == "end" ? estimate : 0);
                    Mark(new Rect(left, point.Y - size, estimate, size * 1.3), true, false);
                    operations.Add(dc =>
                    {
                        var ft = new FormattedText(content, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                            new Typeface(new FontFamily("Segoe UI, Microsoft YaHei UI"), FontStyles.Normal,
                            bold ? FontWeights.Bold : FontWeights.Normal, FontStretches.Normal), size, fill, 1);
                        double shift = anchor == "middle" ? ft.Width / 2 : anchor == "end" ? ft.Width : 0;
                        dc.DrawText(ft, new Point(point.X - shift, point.Y - ft.Baseline));
                    });
                    break;
                default: throw new InvalidDataException();
            }
        }
        if (alpha < 1) operations.Add(dc => dc.Pop());
        if (translated) operations.Add(dc => dc.Pop());
    }

    internal static BitmapSource? Preview(Part part)
    {
        if (part.ImagePng != null && NativeImage.Open(part.ImagePng) is { } png) return png;
        return Parse(part.Answer)?.TryDraw();
    }

    internal BitmapSource? TryDraw()
    {
        try { return Draw(); }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or FormatException
            or NotSupportedException or OverflowException or System.Runtime.InteropServices.COMException) { return null; }
    }

    internal BitmapSource Draw()
    {
        double scale = Math.Min(2400 / Math.Max(width, height), Math.Max(1, 1200 / width));
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.PushTransform(new MatrixTransform(scale, 0, 0, scale, -x * scale, -y * scale));
            foreach (var draw in operations) draw(dc);
            dc.Pop();
        }
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(width * scale), (int)Math.Ceiling(height * scale), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }

    internal void Save(string file, BitmapSource preview, bool svg)
    {
        if (svg) ReportFile.SaveBinary(file, ".svg", stream => stream.Write(Encoding.UTF8.GetBytes(source)));
        else NativeImage.Save(file, preview);
    }
}
