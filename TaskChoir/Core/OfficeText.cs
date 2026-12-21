using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using static TaskChoir.Words;

namespace TaskChoir;

// Extract a text preview, never an Office object. Read only named parts of the
// selected archive. Relationships are used for ordering, never for file or URL I/O.
internal sealed class OfficeText
{
    private const int FileLimit = 8 * 1024 * 1024, PartLimit = 6 * 1024 * 1024;
    private readonly Dictionary<string, ZipArchiveEntry> entries = new(StringComparer.Ordinal);
    private readonly StringBuilder output = new();
    private readonly CancellationToken cancel;
    private int remaining = 16 * 1024 * 1024;
    private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private static readonly XNamespace S = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace P = "http://schemas.openxmlformats.org/presentationml/2006/main";
    private static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace Relations = "http://schemas.openxmlformats.org/package/2006/relationships";

    private sealed class ContentException(string message) : Exception(message);
    private static ContentException Invalid() => new(T("无法提取此 Office 文件。请另存为未加密的标准格式，或粘贴需要的文字。",
        "Cannot extract this Office file. Save an unencrypted standard copy or paste the text you need."));
    private static ContentException TooLarge() => new(T("此文档过大或过于复杂。请另存所需章节、工作表或幻灯片。",
        "This document is too large or complex. Save just the sections, sheets or slides you need."));

    internal static string Extract(Stream stream, string extension, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        try
        {
            if (stream.Length > FileLimit) throw TooLarge();
            using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
            var reader = new OfficeText(zip, cancel);
            switch (extension.ToLowerInvariant())
            {
                case ".docx": reader.Word(); break;
                case ".xlsx": reader.Excel(); break;
                case ".pptx": reader.PowerPoint(); break;
                default: throw Invalid();
            }
            var value = reader.output.ToString().TrimEnd('\r', '\n');
            if (string.IsNullOrWhiteSpace(value))
                throw new ContentException(T("未提取到可用正文。图片或扫描件需要先转成文字。", "No text found. Convert images and scans to text first."));
            return value;
        }
        catch (ContentException ex) { throw new InvalidDataException(ex.Message, ex); }
        catch (Exception ex) when (ex is XmlException or IOException or InvalidDataException or NotSupportedException or ArgumentException or OverflowException)
        {
            throw new InvalidDataException(Invalid().Message, ex);
        }
    }

    private OfficeText(ZipArchive archive, CancellationToken cancel)
    {
        this.cancel = cancel;
        if (archive.Entries.Count > 2048) throw TooLarge();
        foreach (var entry in archive.Entries)
            if (!entries.TryAdd(entry.FullName, entry)) throw Invalid();
    }

    private XElement Part(string path, XName expected)
    {
        cancel.ThrowIfCancellationRequested();
        if (!entries.TryGetValue(path, out var entry)) throw Invalid();
        if (entry.Length > Math.Min(remaining, PartLimit)) throw TooLarge();
        remaining -= (int)entry.Length;
        using var source = entry.Open();
        var bytes = new byte[entry.Length];
        source.ReadExactly(bytes);
        if (source.ReadByte() != -1) throw Invalid();
        using var buffer = new MemoryStream(bytes, writable: false);
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = PartLimit,
            IgnoreComments = true, IgnoreProcessingInstructions = true
        };
        using (var check = XmlReader.Create(buffer, settings))
        {
            int nodes = 0;
            while (check.Read())
            {
                if (check.Depth > 96 || ++nodes > 280000 || check.AttributeCount > 256) throw TooLarge();
                if (nodes % 1024 == 0) cancel.ThrowIfCancellationRequested();
            }
        }
        buffer.Position = 0;
        using var xml = XmlReader.Create(buffer, settings);
        var root = XDocument.Load(xml, LoadOptions.PreserveWhitespace).Root;
        return root?.Name == expected ? root : throw Invalid();
    }

    private void Write(string text)
    {
        if (text.Length > BriefFiles.PreviewLimit - output.Length) throw TooLarge();
        output.Append(text);
    }

    private static bool Enabled(XAttribute? value) => value?.Value is "1" or "true" or "on";
    private static bool HiddenRun(XElement item) => item.Element(W + "rPr")?.Elements()
        .Any(p => (p.Name == W + "vanish" || p.Name == W + "webHidden" || p.Name == W + "specVanish") &&
            (string?)p.Attribute(W + "val") is not ("0" or "false" or "off")) == true;

    private void Word()
    {
        var body = Part("word/document.xml", W + "document").Element(W + "body") ?? throw Invalid();
        // A paragraph contributes only run text. Do not collect field codes,
        // deleted revisions, text boxes, relationship targets or note bodies.
        XElement? lastRow = null, lastCell = null;
        foreach (var paragraph in body.Descendants(W + "p"))
        {
            cancel.ThrowIfCancellationRequested();
            if (paragraph.Ancestors().Any(p => p.Name == W + "txbxContent" || p.Name == W + "del" ||
                p.Name == W + "moveFrom" || p.Name == W + "p" || p.Name == W + "drawing")) continue;
            var row = paragraph.Ancestors(W + "tr").FirstOrDefault();
            var cell = paragraph.Ancestors(W + "tc").FirstOrDefault();
            if (output.Length > 0) Write(row != null && row == lastRow && lastCell != cell ? "\t" : "\r\n");
            lastRow = row; lastCell = cell;
            foreach (var run in paragraph.Descendants(W + "r"))
            {
                if (HiddenRun(run) || run.Ancestors(W + "p").First() != paragraph ||
                    run.Ancestors().Any(p => p.Name == W + "del" || p.Name == W + "moveFrom")) continue;
                foreach (var item in run.Elements())
                {
                    if (item.Name == W + "t") Write(item.Value);
                    else if (item.Name == W + "tab") Write("\t");
                    else if (item.Name == W + "br" || item.Name == W + "cr") Write("\r\n");
                }
            }
        }
    }

    private Func<XElement, string> Sequence(string root, string document, string prefix, string type)
    {
        var rels = Part($"{root}/_rels/{document}.xml.rels", Relations + "Relationships")
            .Elements(Relations + "Relationship").ToDictionary(e => (string?)e.Attribute("Id") ?? throw Invalid());
        var used = new HashSet<string>(StringComparer.Ordinal);
        return item =>
        {
            if (!rels.TryGetValue((string?)item.Attribute(R + "id") ?? "", out var link) ||
                (string?)link.Attribute("TargetMode") is not (null or "Internal") ||
                (string?)link.Attribute("Type") != R.NamespaceName + "/" + type) throw Invalid();
            var path = (string?)link.Attribute("Target") ?? "";
            if (path.StartsWith('/')) path = path[1..];
            else path = root + "/" + path;
            var start = root + "/" + prefix;
            if (!path.StartsWith(start, StringComparison.Ordinal) || !path.EndsWith(".xml", StringComparison.Ordinal) ||
                path.Length <= start.Length + 4 || !path[start.Length..^4].All(char.IsAsciiDigit) || !used.Add(path))
                throw Invalid();
            return path;
        };
    }

    private void PowerPoint()
    {
        var slides = Part("ppt/presentation.xml", P + "presentation").Element(P + "sldIdLst") ?? throw Invalid();
        var resolve = Sequence("ppt", "presentation", "slides/slide", "slide");
        int index = 0;
        foreach (var id in slides.Elements(P + "sldId"))
        {
            index++;
            var slide = Part(resolve(id), P + "sld");
            if ((string?)slide.Attribute("show") is "0" or "false" or "off") continue;
            var hidden = slide.Descendants(P + "cNvPr").Where(e => Enabled(e.Attribute("hidden")))
                .Select(e => e.Parent?.Parent).ToHashSet();
            bool added = false;
            foreach (var paragraph in slide.Descendants(A + "p"))
            {
                if (paragraph.Ancestors().Any(hidden.Contains)) continue;
                var value = string.Concat(paragraph.Elements().Select(e => e.Name == A + "br" ? "\n" :
                    e.Name == A + "r" || e.Name == A + "fld" ? e.Element(A + "t")?.Value : null));
                if (string.IsNullOrWhiteSpace(value)) continue;
                if (!added) Write(T($"[第 {index} 页]\r\n", $"[Slide {index}]\r\n"));
                added = true;
                Write(value); Write("\r\n");
            }
        }
    }

    private static string CellText(XElement node) =>
        string.Concat(node.Elements().Select(x => x.Name == S + "t" ? x.Value :
            x.Name == S + "r" ? x.Element(S + "t")?.Value : null));

    private static int Integer(string? value, int limit)
    {
        if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int index) || index < 1 || index > limit)
            throw Invalid();
        return index;
    }

    private static int Address(string reference, int row)
    {
        int n = 0, col = 0;
        while (n < reference.Length && reference[n] is >= 'A' and <= 'Z')
        {
            col = col * 26 + reference[n++] - 'A' + 1;
            if (col > 16384) throw Invalid();
        }
        if (n == 0 || Integer(reference[n..], 1048576) != row) throw Invalid();
        return col;
    }
    private static string Column(int n)
    {
        if (n is < 1 or > 16384) throw Invalid();
        string letters = "";
        while (n > 0) { n--; letters = (char)('A' + n % 26) + letters; n /= 26; }
        return letters;
    }

    private static string Value(XElement cell, string[] shared)
    {
        var type = (string?)cell.Attribute("t");
        var data = cell.Element(S + "v")?.Value;
        if (type == "inlineStr" && cell.Element(S + "is") is { } node) return CellText(node);
        if (string.IsNullOrEmpty(data)) return cell.Element(S + "f") == null ? "" :
            T("[无缓存值]", "[No cached value]");
        if (type == "s")
            return int.TryParse(data, NumberStyles.None, CultureInfo.InvariantCulture, out int index) &&
                index >= 0 && index < shared.Length ? shared[index] : throw Invalid();
        if (type == "b") return data switch { "1" => "TRUE", "0" => "FALSE", _ => throw Invalid() };
        return data;
    }
    private void Excel()
    {
        var sheets = Part("xl/workbook.xml", S + "workbook").Element(S + "sheets") ?? throw Invalid();
        var resolve = Sequence("xl", "workbook", "worksheets/sheet", "worksheet");
        string[] shared = entries.ContainsKey("xl/sharedStrings.xml") ?
            Part("xl/sharedStrings.xml", S + "sst").Elements(S + "si").Select(CellText).ToArray() : [];
        foreach (var sheet in sheets.Elements(S + "sheet"))
        {
            if ((string?)sheet.Attribute("state") is not (null or "visible")) continue;
            var page = Part(resolve(sheet), S + "worksheet");
            var name = (string?)sheet.Attribute("name") ?? throw Invalid();
            var hidden = new int[16386];
            foreach (var col in page.Elements(S + "cols").Elements(S + "col").Where(c => Enabled(c.Attribute("hidden"))))
            {
                int min = Integer((string?)col.Attribute("min"), 16384), max = Integer((string?)col.Attribute("max"), 16384);
                if (max < min) throw Invalid();
                hidden[min]++; hidden[max + 1]--;
            }
            for (int i = 1; i < hidden.Length; i++) hidden[i] += hidden[i - 1];
            int line = 0;
            bool added = false;
            foreach (var row in page.Elements(S + "sheetData").Elements(S + "row"))
            {
                cancel.ThrowIfCancellationRequested();
                int number = row.Attribute("r") is { } r ? Integer(r.Value, 1048576) : line + 1;
                if (number <= line || number > 1048576) throw Invalid();
                line = number;
                if (Enabled(row.Attribute("hidden"))) continue;
                bool first = true;
                int col = 0;
                foreach (var cell in row.Elements(S + "c"))
                {
                    var reference = (string?)cell.Attribute("r") ?? Column(col + 1) + line.ToString(CultureInfo.InvariantCulture);
                    int index = Address(reference, line);
                    if (index <= col) throw Invalid();
                    col = index;
                    if (hidden[col] > 0) continue;
                    var text = Value(cell, shared);
                    if (text.Length == 0) continue;
                    if (!added) Write(T($"[工作表 · {name}]\r\n", $"[Sheet · {name}]\r\n"));
                    added = true;
                    if (!first) Write("\t  ");
                    first = false;
                    Write(reference); Write("="); Write(text);
                }
                if (!first) Write("\r\n");
            }
        }
    }
}
