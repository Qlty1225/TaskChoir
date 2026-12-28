using System.IO;
using System.IO.Compression;
using System.Windows.Documents;
using System.Xml.Linq;

namespace TaskChoir.Tests;

internal static partial class Checks
{
    private static void TestPaperGrammar()
    {
        TestWideReport();
        TestCalculationLayout();
        Check(ReplyPresentation.BodyLength("# 采购\n|项|金额|\n|---|---|\n|**红茶**|12|\n e\u0301 😀") == 11 &&
            ReplyPresentation.BodyLength("~~~\n**x**\n~~~") == 5 &&
            ReplyPresentation.BodyLength(" \t\n") == 0,
            "body length counts graphemes, each cell once and literal code, without markup or spaces");
        Check(ReplyPresentation.BodyLength(new string('x', TextLimits.Page)) == TextLimits.Page &&
            ReplyPresentation.BodyLength(new string('y', TextLimits.Page + 1)) == null &&
            ReplyPresentation.BodyLength("<svg>markup</svg>") == null,
            "no partial count or image parsing for lengthy or illustrated replies");
        const string brief = """
            # 销量复盘
            #### 下一步
            1. 核对门店数字
            12) 复查异常
            13、生成周报
              + 附上来源
            店名 | 状态 | 订单 | 去年
            :--- | :---: | ---: | ---
            湖畔 \| 西店 | ~OK~ | **1,280** | 903
            青禾 | **完成** | 987 | 790
            """;
        Check(PaperLayout.Read("一、核心结论\n十二、下一步\n一、二、三，是数词。").Select(b => b.Kind)
            .SequenceEqual([PaperKind.Section, PaperKind.Section, PaperKind.Text]), "short Chinese sections keep their numbers without styling narrative");
        var blocks = PaperLayout.Read(brief).ToArray();
        Check(blocks.Length == 7 && blocks[0].Kind == PaperKind.Title &&
            blocks[1] is { Kind: PaperKind.Subheading, Text: "下一步" } &&
            blocks.Skip(2).Take(4).All(b => b.Kind == PaperKind.Bullet) &&
            blocks[2].Text == "1. 核对门店数字" && blocks[3].Text == "12) 复查异常" &&
            blocks[4].Text == "13、生成周报" && blocks[5].Text == "  •  附上来源",
            "headings and ordered lists keep the supplied numbering and indentation");
        var table = blocks[^1];
        Check(table.Kind == PaperKind.Table && table.Cells is { Length: 3 } rows &&
            rows[1][0] == "湖畔 | 西店" && rows[1][2] == "**1,280**" &&
            table.Align is ["left", "center", "right", "right"],
            "optional pipe borders, escaped pipes and explicit or automatic numeric column alignment");
        Check(PaperLayout.Read("| 数字 | 原文 |\n| :--- | --- |\n| 98 | |").Single().Align is ["left", ""],
            "explicit left alignment wins over a numeric value and an empty cell stays empty");
        var tick = (char)96;
        Check(PaperLayout.Read($"A | B\n---|---\n1 | {tick}x|y{tick}").Single().Cells![1][1] == $"{tick}x|y{tick}",
            "a separator in inline code stays in the same table cell");
        foreach (string value in new[]
        {
            "3.14", "1.0.2 is stable", "9)unspaced", "######## heading", "a | b", "a | b\n---|:--",
            "a | b\n---|---|---", "a|b|c|d|e|f|g|h|i|j|k|l|m|n|o|p|q\n" + string.Join('|', Enumerable.Repeat("---", 17)),
            "x" + new string('x', 4096) + " | y\n--- | ---", "a \\| b\n--- | ---", "a\n\n\nb"
        })
        {
            var plain = PaperLayout.Read(value).ToArray();
            Check(plain.All(b => b.Kind == PaperKind.Text) && string.Join("\n", plain.Select(b => b.Text)) == value,
                "ambiguous or over-limit markup and blank lines retain the original text");
        }
        string large = "a | b\n--- | ---\n" + string.Join('\n', Enumerable.Range(1, 514).Select(i => $"a | {i}"));
        var bounded = PaperLayout.Read(large).ToList();
        Check(bounded[0].Cells?.Length == 512 && bounded[^1] is { Kind: PaperKind.Text, Text: "a | 514" },
            "large tables keep the row limit and retain overflow text");

        string fence = new(tick, 3);
        string code = $"~~~cs\n  ## literal\n\n{fence}\n**unchanged**\n~~~~ \n{fence}\n<script>\n{fence}\n###### End";
        var sections = PaperLayout.Read(code).ToArray();
        Check(sections.Length == 6 && sections[0].StartsCode && !sections[1].StartsCode && sections[4].StartsCode &&
            sections.Take(5).All(b => b.Kind == PaperKind.Code) && sections[0].Text == "  ## literal" &&
            sections[1].Text == "" && sections[2].Text == fence && sections[3].Text == "**unchanged**" &&
            sections[^1] is { Kind: PaperKind.Subheading, Text: "End" },
            "tilde and backtick fences are distinct and preserve literal code and blank lines");

        string sample = brief + "\n" + code;
        string html = Path.Combine(sandbox, "layout-rules.html"), docx = Path.ChangeExtension(html, ".docx");
        ReportFile.Save(html, ReportFormat.Html, sample);
        var page = File.ReadAllText(html);
        Check(page.Contains("<h3>下一步</h3>") && page.Contains("12) 复查异常") &&
            page.Contains("<td class=\"right\"><strong>1,280</strong></td>") &&
            page.Contains("<td class=\"center\">~OK~</td>") &&
            page.Split("<pre>").Length == 3 && page.Contains("**unchanged**") && page.Contains("&lt;script&gt;") &&
            !page.Contains("<script>"), "HTML exports aligned cells, consecutive code blocks and inert text");
        ReportFile.Save(docx, ReportFormat.Word, sample);
        using var archive = ZipFile.OpenRead(docx);
        using var stream = archive.GetEntry("word/document.xml")!.Open();
        var word = XDocument.Load(stream);
        XNamespace w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
        Check(word.Descendants(w + "jc").Count(x => (string?)x.Attribute(w + "val") == "right") == 6 &&
            word.Descendants(w + "jc").Count(x => (string?)x.Attribute(w + "val") == "center") == 3 &&
            word.Descendants(w + "t").Any(x => x.Value == "湖畔 | 西店") &&
            word.Descendants(w + "t").Any(x => x.Value == "<script>") &&
            !word.Descendants(w + "hyperlink").Any(), "Word keeps alignment and escaped table text without activating markup");
        TestPaperFigures();
    }

    private static void TestCalculationLayout()
    {
        const string example = """
            余量 \(x\)，车辆 **\(\left\lceil255\div80\right\rceil=4\)**。
            | 数据 | 取整 |
            | --- | --- |
            | 合格 | \(\lfloor230\times90\%\rfloor=207\) |
            \[
            \begin{aligned}
            全店利润
            &=2,450-30.50-(980+x)-96-90\\
            &=1,253.50-x
            \end{aligned}
            \]
            \[
            \boxed{x\leq353.50\text{ 元}}
            \]
            复算 \(796\le800\)。
            """;
        string plain = ReplyPresentation.Plain(example);
        Check(plain.Contains("余量 x，车辆 ⌈255÷80⌉=4。") && plain.Contains("合格\t⌊230×90%⌋=207") &&
            plain.Contains("全店利润") && plain.Contains("=2,450-30.50-(980+x)-96-90") && plain.Contains("=1,253.50-x") &&
            plain.Contains("x≤353.50 元") && plain.Contains("796≤800") && !plain.Contains('\\'),
            "readable formulas preserve numbers, rounding direction, inequality and currency in copied text");
        var view = ReplyDocument.Create(example, 15, 410);
        view.SelectAll();
        Check(view.Selection.Text.Contains("x≤353.50 元") && view.Selection.Text.Contains("⌈255÷80⌉") &&
            !view.Selection.Text.Contains(@"\begin"), "WPF formats common inline and display math without running TeX");
        const string unsupported = "货币 $50 与 $100，" + @"\(\unknown{foo}\)" + "\n\\[\n\\frac{1}{0}\n\\]";
        string tick = ((char)96).ToString();
        const string raw = @"\(a\geq b\)";
        Check(ReplyPresentation.Plain(unsupported).ReplaceLineEndings("\n") == unsupported &&
            ReplyPresentation.Plain(tick + raw + tick) == raw &&
            ReplyPresentation.Plain("~~~tex\n" + raw + "\n~~~") == raw &&
            ReplyPresentation.Plain("未闭合 \\[\n1+2\n后文").EndsWith("后文"),
            "unknown formulas, code snippets, currency and incomplete delimiters remain literal");
        string html = Path.Combine(sandbox, "math.html"), word = Path.Combine(sandbox, "math.docx");
        ReportFile.Save(html, ReportFormat.Html, example);
        ReportFile.Save(word, ReportFormat.Word, example);
        string page = File.ReadAllText(html);
        using var zip = ZipFile.OpenRead(word);
        using var doc = zip.GetEntry("word/document.xml")!.Open();
        string body = XDocument.Load(doc).Root!.Value;
        Check(new[] { System.Net.WebUtility.HtmlDecode(page), body }.All(s => s.Contains("x≤353.50 元") && s.Contains("⌊230×90%⌋") &&
                !s.Contains(@"\div") && !s.Contains(@"\begin{aligned}")),
            "standalone HTML and Word use the same legible financial formulas");
    }

    private static void TestWideReport()
    {
        const string report = """
            |订单|渠道|实收|退款|净收|费用|成本|配送|贡献|
            |---|---|---:|---:|---:|---:|---:|---:|---:|
            |A1|柜台|980|80|900|9.00|500|25|366.00|
            |B2|网店|400|400|0|0.00|0|19|−19.00|
            """;
        Check(PaperLayout.Read(report).ToArray() is [{ Cells: { Length: 3 } rows }] &&
            rows.All(r => r.Length == 9) && rows[2][8] == "−19.00" &&
            ReplyPresentation.Plain(report).Split(Environment.NewLine)[1] == "A1\t柜台\t980\t80\t900\t9.00\t500\t25\t366.00",
            "nine-column order reports retain their last column, signs and tab-separated rows");
        string Read(TableCell c) => new TextRange(c.ContentStart, c.ContentEnd).Text.Trim();
        var tables = ReplyDocument.Create(report, 15, 410).Document.Blocks.OfType<Table>().ToArray();
        Check(tables.Length == 2 && tables.All(t => Read(t.RowGroups[0].Rows[2].Cells[0]) == "B2") &&
            tables.SelectMany(t => t.RowGroups[0].Rows[1].Cells.Cast<TableCell>().Skip(1).Select(Read))
                .SequenceEqual(["柜台","980","80","900","9.00","500","25","366.00"]) &&
            Read(tables[1].RowGroups[0].Rows[2].Cells.Cast<TableCell>().Last()) == "−19.00",
            "a narrow reply view repeats the row key across bands and does not lose monetary cells");
        var html = Path.Combine(sandbox, "wide.html");
        ReportFile.Save(html, ReportFormat.Html, report);
        string page = File.ReadAllText(html);
        Check(page.Contains("<table>") && page.Split("<th scope=").Length == 10 &&
            page.Contains("<td class=\"right\">−19.00</td>") && page.Contains("overflow-x:auto"),
            "the standalone report keeps all nine columns in one scrollable table");
        using var buffer = new MemoryStream();
        WordReport.Write(buffer, report);
        buffer.Position = 0;
        using var document = new ZipArchive(buffer, ZipArchiveMode.Read);
        using var stream = document.GetEntry("word/document.xml")!.Open();
        var body = XDocument.Load(stream);
        XNamespace w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
        Check(body.Descendants(w + "pgSz").Single().Attribute(w + "orient")?.Value == "landscape" &&
            body.Descendants(w + "tbl").Count() == 1 && body.Descendants(w + "tc").Count() == 27 &&
            body.Descendants(w + "t").Last().Value == "−19.00",
            "Word uses landscape paper for a wide order sheet without splitting records");
    }

    private static void TestPaperFigures()
    {
        const string svg = """<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 1200 600"><rect width="720" height="80" fill="#6252d9"/></svg>""";
        const string mixed = "# 促销榜\n店名 | 销售额\n--- | ---\n桥西 | 720\n~~~svg\n" + svg +
            "\n~~~\n## 复核\n**通过**\n<img src=\"https://invalid.example/\" />";
        string html = Path.Combine(sandbox, "illustrated.html"), docx = Path.ChangeExtension(html, ".docx");
        ReportFile.Save(html, ReportFormat.Html, mixed);
        var page = File.ReadAllText(html);
        const string prefix = "src=\"data:image/png;base64,";
        int offset = page.IndexOf(prefix, StringComparison.Ordinal);
        Check(page.Contains("default-src 'none'") && page.Contains(";img-src data:\"") &&
            page.Contains("<table>") && page.IndexOf("</table>", StringComparison.Ordinal) < offset &&
            offset > 0 && offset < page.IndexOf("<h2>复核</h2>", StringComparison.Ordinal) &&
            page.Split("<img ").Length == 2 && page.Contains("&lt;img ") && !page.Contains("<svg") &&
            !page.Contains("&lt;svg") && !page.Contains("~~~"), "HTML puts one local image after the table and before the review");
        offset += prefix.Length;
        var data = Convert.FromBase64String(page[offset..page.IndexOf('"', offset)]);
        Check(NativeImage.Open(data) is { PixelWidth: 1200, PixelHeight: 600 }, "HTML embeds a decodable static PNG");

        ReportFile.Save(docx, ReportFormat.Word, mixed);
        XNamespace w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
        XNamespace wp = "http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing";
        XNamespace a = "http://schemas.openxmlformats.org/drawingml/2006/main";
        XNamespace r = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        using (var zip = ZipFile.OpenRead(docx))
        {
            XDocument Read(string part)
            {
                using var file = zip.GetEntry(part)!.Open();
                return XDocument.Load(file);
            }
            var body = Read("word/document.xml").Root!.Element(w + "body")!;
            var picture = body.Elements(w + "p").Single(p => p.Descendants(w + "drawing").Any());
            var bounds = picture.Descendants(wp + "extent").Single();
            int width = (int)bounds.Attribute("cx")!, height = (int)bounds.Attribute("cy")!;
            Check(picture.ElementsBeforeSelf(w + "tbl").Single().Value.Contains("桥西") &&
                picture.ElementsAfterSelf(w + "p").First().Value == "复核" &&
                !body.Value.Contains("<svg") && !body.Value.Contains("~~~") && body.Value.Contains("<img ") &&
                width == height * 2 && width > 0 && width <= 9380 * 635 && height <= 13400 * 635,
                "Word preserves the figure's position and aspect ratio within the printed page");
            var link = picture.Descendants(a + "blip").Single().Attribute(r + "embed")!.Value;
            var rels = Read("word/_rels/document.xml.rels").Root!.Elements().ToArray();
            var image = rels.Single(e => (string?)e.Attribute("Id") == link);
            Check(zip.Entries.Count == 6 && rels.Length == 2 && rels.All(e => e.Attribute("TargetMode") == null) &&
                (string?)image.Attribute("Target") == "media/figure.png" && (string?)image.Attribute("Type") == r.NamespaceName + "/image" &&
                Read("[Content_Types].xml").Root!.Elements().Any(e => (string?)e.Attribute("Extension") == "png" &&
                    (string?)e.Attribute("ContentType") == "image/png"), "Word drawing references only a local PNG part");
            using var png = zip.GetEntry("word/media/figure.png")!.Open();
            using var pixels = new MemoryStream();
            png.CopyTo(pixels);
            Check(NativeImage.Open(pixels.ToArray()) is { PixelWidth: 1200, PixelHeight: 600 }, "Word stores a decodable PNG");
        }

        foreach (string raw in new[] { svg + "\n" + svg, svg.Replace("</svg>", "<script>alert(1)</script></svg>") })
        {
            ReportFile.Save(html, ReportFormat.Html, raw);
            var fallback = File.ReadAllText(html);
            Check(!fallback.Contains("img-src") && !fallback.Contains("<img") && !fallback.Contains("<script") &&
                raw.Split('\n').All(line => fallback.Contains(System.Net.WebUtility.HtmlEncode(line))),
                "HTML keeps multiple or unsafe figures as escaped text with no image permission");
            ReportFile.Save(docx, ReportFormat.Word, raw);
            using var archive = ZipFile.OpenRead(docx);
            using var file = archive.GetEntry("word/document.xml")!.Open();
            var word = XDocument.Load(file);
            Check(archive.Entries.Count == 5 && !word.Descendants(w + "drawing").Any() &&
                string.Join('\n', word.Descendants(w + "t").Select(t => t.Value)) == raw,
                "Word keeps every line of multiple or unsafe figures as inert text");
        }
    }
}
