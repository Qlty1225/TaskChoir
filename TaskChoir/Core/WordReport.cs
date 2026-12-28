using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Xml;

namespace TaskChoir;

internal static class WordReport
{
    private const string W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private static readonly UTF8Encoding Utf8 = new(false, true);

    // Plain OOXML only. No template, fields, URLs, executables or external parts.
    internal static void Write(Stream stream, string source)
    {
        var figure = ReplyFigure.Read(source);
        static bool HasWideTable(string text) => text.Contains('|') && PaperLayout.Read(text).Any(b => b.Wide);
        bool landscape = figure == null ? HasWideTable(source) : HasWideTable(figure.Before) || HasWideTable(figure.After);
        int pageWidth = landscape ? 14310 : 9380;
        using var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true);
        void FilePart(string part, string value)
        {
            using var writer = new StreamWriter(zip.CreateEntry(part).Open(), Utf8);
            writer.Write(value);
        }
        string imageType = "", imageRelation = "";
        if (figure != null)
        {
            imageType = """<Default Extension="png" ContentType="image/png"/>""";
            imageRelation = """<Relationship Id="rId2" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/image" Target="media/figure.png"/>""";
            using var image = zip.CreateEntry("word/media/figure.png", CompressionLevel.NoCompression).Open();
            image.Write(NativeImage.Encode(figure.Image));
        }
        FilePart("[Content_Types].xml", $"""
            <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
              <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
              <Default Extension="xml" ContentType="application/xml"/>{imageType}
              <Override PartName="/word/document.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml"/>
              <Override PartName="/word/styles.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.styles+xml"/>
            </Types>
            """);
        FilePart("_rels/.rels", """
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
              <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="word/document.xml"/>
            </Relationships>
            """);
        FilePart("word/_rels/document.xml.rels", $"""
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
              <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles" Target="styles.xml"/>{imageRelation}
            </Relationships>
            """);
        FilePart("word/styles.xml", $"""
            <w:styles xmlns:w="{W}">
              <w:style w:type="paragraph" w:default="1" w:styleId="Normal">
                <w:name w:val="Normal"/><w:qFormat/>
                <w:pPr><w:spacing w:after="95" w:line="325" w:lineRule="auto"/></w:pPr>
                <w:rPr><w:rFonts w:ascii="Calibri" w:hAnsi="Calibri" w:eastAsia="Microsoft YaHei"/><w:color w:val="20263E"/><w:sz w:val="22"/></w:rPr>
              </w:style>
              <w:style w:type="paragraph" w:styleId="Heading1">
                <w:name w:val="heading 1"/><w:basedOn w:val="Normal"/><w:next w:val="Normal"/><w:qFormat/>
                <w:pPr><w:keepNext/><w:spacing w:before="300" w:after="180"/><w:outlineLvl w:val="0"/></w:pPr>
                <w:rPr><w:b/><w:sz w:val="38"/></w:rPr>
              </w:style>
              <w:style w:type="paragraph" w:styleId="Heading2">
                <w:name w:val="heading 2"/><w:basedOn w:val="Normal"/><w:next w:val="Normal"/><w:qFormat/>
                <w:pPr><w:keepNext/><w:spacing w:before="260" w:after="140"/><w:outlineLvl w:val="1"/></w:pPr>
                <w:rPr><w:b/><w:color w:val="4639AB"/><w:sz w:val="30"/></w:rPr>
              </w:style>
              <w:style w:type="paragraph" w:styleId="Heading3">
                <w:name w:val="heading 3"/><w:basedOn w:val="Normal"/><w:next w:val="Normal"/><w:qFormat/>
                <w:pPr><w:keepNext/><w:spacing w:before="200" w:after="120"/><w:outlineLvl w:val="2"/></w:pPr>
                <w:rPr><w:b/><w:sz w:val="25"/></w:rPr>
              </w:style>
            </w:styles>
            """);
        using var entry = zip.CreateEntry("word/document.xml").Open();
        using var doc = XmlWriter.Create(entry, new XmlWriterSettings { Encoding = Utf8 });
        void Start(string name) => doc.WriteStartElement("w", name, W);
        void End() => doc.WriteEndElement();
        void Tag(string name, params (string Name, string Value)[] attributes)
        {
            Start(name);
            foreach (var (key, value) in attributes) doc.WriteAttributeString("w", key, W, value);
            End();
        }
        void Paragraph(PaperKind kind, string value, bool head = false, bool cell = false, string? align = null)
        {
            Start("p");
            Start("pPr");
            if (kind is PaperKind.Title or PaperKind.Section or PaperKind.Subheading)
                Tag("pStyle", ("val", kind == PaperKind.Title ? "Heading1" : kind == PaperKind.Section ? "Heading2" : "Heading3"));
            if (kind == PaperKind.Rule)
            {
                Start("pBdr"); Tag("bottom", ("val", "single"), ("sz", "8"), ("color", "D9DEEB")); End();
            }
            if (kind is PaperKind.Code or PaperKind.Quote or PaperKind.Equation)
                Tag("shd", ("val", "clear"), ("fill", kind == PaperKind.Code ? "F2F4F9" : "F6F5FF"));
            if (kind == PaperKind.Code || cell)
                Tag("spacing", ("before", "0"), ("after", cell ? "50" : "0"), ("line", "286"), ("lineRule", "auto"));
            if (kind is PaperKind.Quote or PaperKind.Code or PaperKind.Equation) Tag("ind", ("left", "170"), ("right", "170"));
            if (kind == PaperKind.Bullet) Tag("ind", ("left", "320"), ("hanging", "320"));
            if (align is "right" or "center") Tag("jc", ("val", align));
            End();
            foreach (var span in PaperLayout.Spans(value, kind == PaperKind.Code))
            {
                Start("r");
                Start("rPr");
                if (span.Code) Tag("rFonts", ("ascii", "Consolas"), ("hAnsi", "Consolas"));
                if (head || span.Strong) Tag("b");
                if (head || kind == PaperKind.Quote) Tag("color", ("val", "352D80"));
                if (span.Code) Tag("sz", ("val", "20"));
                End();
                var parts = span.Text.Split('\t');
                for (int i = 0; i < parts.Length; i++)
                {
                    if (i > 0) Tag("tab");
                    Start("t");
                    doc.WriteAttributeString("xml", "space", null, "preserve");
                    doc.WriteString(parts[i]);
                    End();
                }
                End();
            }
            End();
        }
        void Table(string[][] rows, string[]? align)
        {
            string width = (pageWidth / rows[0].Length).ToString(CultureInfo.InvariantCulture);
            Start("tbl");
            Start("tblPr");
            Tag("tblW", ("w", pageWidth.ToString(CultureInfo.InvariantCulture)), ("type", "dxa"));
            Start("tblBorders");
            foreach (var edge in new[] { "top", "left", "bottom", "right", "insideH", "insideV" })
                Tag(edge, ("val", "single"), ("sz", "5"), ("color", "DCE0EC"));
            End();
            Start("tblCellMar");
            foreach (var edge in new[] { "top", "left", "bottom", "right" })
                Tag(edge, ("w", "95"), ("type", "dxa"));
            End();
            End();
            Start("tblGrid");
            foreach (var _ in rows[0]) Tag("gridCol", ("w", width));
            End();
            for (int r = 0; r < rows.Length; r++)
            {
                Start("tr");
                if (r == 0) { Start("trPr"); Tag("tblHeader"); End(); }
                for (int c = 0; c < rows[r].Length; c++)
                {
                    Start("tc"); Start("tcPr"); Tag("tcW", ("w", width), ("type", "dxa"));
                    if (r % 2 == 0) Tag("shd", ("val", "clear"), ("fill", r == 0 ? "ECE9FF" : "F8F9FC"));
                    End();
                    Paragraph(PaperKind.Text, rows[r][c], r == 0, true, align?[c]);
                    End();
                }
                End();
            }
            End();
        }
        void Content(string text)
        {
            foreach (var block in PaperLayout.Read(text))
                if (block.Cells != null) Table(block.Cells, block.Align);
                else Paragraph(block.Kind, block.Text);
        }
        doc.WriteStartDocument();
        Start("document");
        Start("body");
        if (figure == null) Content(source);
        else
        {
            Content(figure.Before);
            Drawing(doc, figure.Image.PixelWidth, figure.Image.PixelHeight, pageWidth, landscape ? 8750 : 13400);
            Content(figure.After);
        }
        Start("sectPr");
        if (landscape) Tag("pgSz", ("w", "16838"), ("h", "11906"), ("orient", "landscape"));
        else Tag("pgSz", ("w", "11906"), ("h", "16838"));
        Tag("pgMar", ("top", "1260"), ("right", "1260"), ("bottom", "1260"), ("left", "1260"),
            ("header", "680"), ("footer", "680"), ("gutter", "0"));
        End();
        End();
        End();
        doc.WriteEndDocument();
    }

    private static void Drawing(XmlWriter doc, int width, int height, int pageWidth, int pageHeight)
    {
        // 635 EMU per twip. Fit the A4 text area, allowing space for the inline paragraph.
        double scale = Math.Min(9525d, Math.Min(pageWidth * 635d / width, pageHeight * 635d / height));
        int cx = (int)Math.Round(width * scale), cy = (int)Math.Round(height * scale);
        // Fixed DrawingML. Only the locally rendered bitmap's integer extents vary.
        doc.WriteRaw(FormattableString.Invariant($"""
            <w:p>
              <w:pPr><w:spacing w:before="0" w:after="95" w:line="240" w:lineRule="auto"/><w:jc w:val="center"/></w:pPr>
              <w:r><w:drawing>
                <wp:inline xmlns:wp="http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing"
                    xmlns:a="http://schemas.openxmlformats.org/drawingml/2006/main"
                    xmlns:pic="http://schemas.openxmlformats.org/drawingml/2006/picture"
                    xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships">
                  <wp:extent cx="{cx}" cy="{cy}"/>
                  <wp:docPr id="1" name="TaskChoir figure"/>
                  <wp:cNvGraphicFramePr><a:graphicFrameLocks noChangeAspect="1"/></wp:cNvGraphicFramePr>
                  <a:graphic><a:graphicData uri="http://schemas.openxmlformats.org/drawingml/2006/picture">
                    <pic:pic>
                      <pic:nvPicPr><pic:cNvPr id="1" name="figure.png"/><pic:cNvPicPr/></pic:nvPicPr>
                      <pic:blipFill><a:blip r:embed="rId2"/><a:stretch><a:fillRect/></a:stretch></pic:blipFill>
                      <pic:spPr>
                        <a:xfrm><a:off x="0" y="0"/><a:ext cx="{cx}" cy="{cy}"/></a:xfrm>
                        <a:prstGeom prst="rect"><a:avLst/></a:prstGeom>
                      </pic:spPr>
                    </pic:pic>
                  </a:graphicData></a:graphic>
                </wp:inline>
              </w:drawing></w:r>
            </w:p>
            """));
    }
}
