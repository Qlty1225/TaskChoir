using System.IO;
using System.IO.Compression;
using System.Text;
using System.Windows.Automation;
using System.Windows.Controls;
using static TaskChoir.Words;

namespace TaskChoir.Tests;

internal static partial class Checks
{
    private static async Task TestOfficePreview()
    {
        Zh = true;
        var root = new Store(Path.Combine(sandbox, "brief-office"));
        string Package(string filename, params (string key, string xml)[] parts)
        {
            var path = Path.Combine(root.Workspace, filename);
            using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
            foreach (var (key, text) in parts)
            {
                using var writer = new StreamWriter(archive.CreateEntry(key).Open(), new UTF8Encoding(false, true));
                writer.Write(text);
            }
            return path;
        }
        const string rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        const string relationships = "http://schemas.openxmlformats.org/package/2006/relationships";
        const string sheet = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        const string main = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
        const string deck = "http://schemas.openxmlformats.org/presentationml/2006/main";
        const string drawing = "http://schemas.openxmlformats.org/drawingml/2006/main";
        const string word = "word/document.xml";
        var doc = Package("交付要求.DOCX", (word, $"""
            <w:document xmlns:w="{main}"><w:body>
              <w:p><w:r><w:t>整理本季度销售变化，</w:t></w:r><w:r><w:t>标出需要核对的数字。</w:t></w:r></w:p>
              <w:p><w:r><w:rPr><w:vanish/></w:rPr><w:t>private-run</w:t></w:r>
                <w:del><w:r><w:t>private-delete</w:t></w:r></w:del>
                <w:r><w:instrText>private-field</w:instrText></w:r><w:r><w:t>请区分退款和折扣。</w:t></w:r>
              </w:p>
              <w:tbl><w:tr>
                <w:tc><w:p><w:r><w:t>统计周期</w:t></w:r></w:p></w:tc>
                <w:tc><w:p><w:r><w:t>一月至三月</w:t></w:r></w:p></w:tc>
              </w:tr></w:tbl>
            </w:body></w:document>
            """), ("word/header1.xml", "private-header"), ("word/comments.xml", "private-comment"));
        var table = $"""
            <workbook xmlns="{sheet}" xmlns:r="{rel}"><sheets>
              <sheet name="季度汇总" sheetId="1" r:id="two"/>
              <sheet name="private-sheet" sheetId="2" state="veryHidden" r:id="one"/>
            </sheets></workbook>
            """;
        var links = $"""
            <Relationships xmlns="{relationships}">
              <Relationship Id="one" Type="{rel}/worksheet" Target="worksheets/sheet1.xml"/>
              <Relationship Id="two" Type="{rel}/worksheet" Target="/xl/worksheets/sheet2.xml"/>
            </Relationships>
            """;
        var values = $"""
            <worksheet xmlns="{sheet}">
              <cols><col min="2" max="2" hidden="1"/></cols>
              <sheetData>
                <row r="1"><c r="A1" t="s"><v>0</v></c><c r="B1" t="s"><v>1</v></c><c r="C1" t="inlineStr"><is><t>订单数量</t></is></c></row>
                <row r="2"><c r="A2" t="inlineStr"><is><t>东区</t></is></c><c r="C2"><v>132</v></c></row>
                <row r="3" hidden="true"><c r="A3" t="inlineStr"><is><t>private-row</t></is></c></row>
                <row r="4"><c r="A4" t="inlineStr"><is><t>西区</t></is></c><c r="C4"><v>116</v></c></row>
                <row r="5"><c r="A5" t="inlineStr"><is><t>合计</t></is></c><c r="C5"><f>SUM(C2:C4)</f><v>248</v></c></row>
              </sheetData>
            </worksheet>
            """;
        var shared = $"""
            <sst xmlns="{sheet}"><si><r><t>地</t></r><r><t>区</t></r><rPh><t>private-phonetics</t></rPh></si><si><t>private-column</t></si></sst>
            """;
        string Spreadsheet(string file, string xml, string connections) => Package(file,
            ("xl/workbook.xml", table), ("xl/_rels/workbook.xml.rels", connections),
            ("xl/worksheets/sheet1.xml", "private-hidden"), ("xl/worksheets/sheet2.xml", xml), ("xl/sharedStrings.xml", shared));
        var excel = Spreadsheet("订单记录.xlsx", values, links);
        string Slide(string text, int show = 1) => $"""
            <p:sld xmlns:p="{deck}" xmlns:a="{drawing}" show="{show}"><p:cSld><p:spTree>
            <p:sp><p:txBody><a:p><a:r><a:t>{text}</a:t></a:r></a:p></p:txBody></p:sp>
            <p:sp><p:nvSpPr><p:cNvPr hidden="1"/></p:nvSpPr><p:txBody><a:p><a:r><a:t>private-shape</a:t></a:r></a:p></p:txBody></p:sp>
            </p:spTree></p:cSld></p:sld>
            """;
        var slides = Package("周会.pptx",
            ("ppt/presentation.xml", $"""
                <p:presentation xmlns:p="{deck}" xmlns:r="{rel}"><p:sldIdLst>
                <p:sldId r:id="two"/><p:sldId r:id="hide"/><p:sldId r:id="one"/></p:sldIdLst></p:presentation>
                """),
            ("ppt/_rels/presentation.xml.rels", $"""
                <Relationships xmlns="{relationships}">
                <Relationship Id="one" Type="{rel}/slide" Target="slides/slide1.xml"/>
                <Relationship Id="two" Type="{rel}/slide" Target="slides/slide2.xml"/>
                <Relationship Id="hide" Type="{rel}/slide" Target="slides/slide3.xml"/>
                </Relationships>
                """),
            ("ppt/slides/slide1.xml", Slide("保留差异说明。")), ("ppt/slides/slide2.xml", Slide("先给结论。")),
            ("ppt/slides/slide3.xml", Slide("private-slide", 0)), ("ppt/notesSlides/notesSlide1.xml", "private-notes"));
        var extracted = BriefFiles.Read("现有任务", [doc, excel, slides]);
        string text = extracted.Addition;
        Check(extracted.WithOffice && extracted.WithSheets && extracted.Names.SequenceEqual(["交付要求.DOCX", "订单记录.xlsx", "周会.pptx"]) &&
            !text.Contains(root.Root) && !text.Contains("private-"), "only requested main document content is added, with names in the chosen order");
        Check(text.Contains("整理本季度销售变化，标出需要核对的数字。") && text.Contains("统计周期\t一月至三月"),
            "Word runs and table cells preserve paragraph and column boundaries");
        Check(text.Contains("A1=地区\t  C1=订单数量") && text.Contains("A2=东区\t  C2=132") && text.Contains("C5=248") &&
            !text.Contains("SUM("), "Excel follows sheet relationships, resolves rich strings and displays cached results without formulas");
        Check(text.Contains("[第 1 页]\r\n先给结论。") && text.Contains("[第 3 页]\r\n保留差异说明。") &&
            text.IndexOf("先给结论", StringComparison.Ordinal) < text.IndexOf("保留差异", StringComparison.Ordinal),
            "PowerPoint respects deck order and real slide numbers, excluding hidden slides, hidden shapes and speaker notes");
        var noCache = Spreadsheet("未计算.xlsx", values.Replace("<v>248</v>", ""), links);
        Check(BriefFiles.Read("", [noCache]).Addition.Contains("C5=[无缓存值]"), "a missing cached value stays explicitly unknown");
        var secret = Spreadsheet("private.xlsx", values.Replace("东区", "api_key").Replace(">132<", ">example-for-tests<"), links);
        Check(BriefFiles.Read("", [secret]).Sensitive, "an adjacent key label and spreadsheet value trigger review");
        var bad = Package("invalid.docx", (word, $"<!DOCTYPE d [<!ENTITY x 'content'>]><w:document xmlns:w=\"{main}\"><w:body><w:p><w:r><w:t>&x;</w:t></w:r></w:p></w:body></w:document>"));
        Reject(() => BriefFiles.Read("", [excel, bad]), "a document type declaration rejects the entire selection");
        Reject(() => BriefFiles.Read("", [Spreadsheet("bad-link.xlsx", values, links.Replace("/xl/worksheets/sheet2.xml", "../sheet2.xml"))]),
            "sheet targets outside recognized worksheet parts are refused");
        Reject(() => BriefFiles.Read("", [Spreadsheet("external.xlsx", values, links.Replace("Id=\"two\"", "Id=\"two\" TargetMode=\"External\""))]),
            "external workbook relationships cannot be followed");
        Reject(() => BriefFiles.Read("", [Spreadsheet("bad-reference.xlsx", values.Replace("A4", "XFE4"), links)]),
            "out-of-range spreadsheet coordinates are not reinterpreted");
        Reject(() => BriefFiles.Read("", [Package("duplicate.docx", (word, ""), (word, ""))]), "ambiguous duplicate part names are refused");
        Reject(() => BriefFiles.Read("", [Package("large.docx", (word, new string('a', 6 * 1024 * 1024 + 1)))]),
            "part expansion limits apply before parsing XML");
        var textPath = Path.Combine(root.Workspace, "old.csv");
        File.WriteAllBytes(textPath, CodePagesEncodingProvider.Instance.GetEncoding(936)!.GetBytes("城市,金额\n上海,450"));
        var legacy = BriefFiles.Read("", [textPath]);
        Check(legacy.Addition.Contains("上海,450") && legacy.GuessedEncoding.SequenceEqual(["old.csv"]),
            "legacy Chinese CSV can be reviewed with an explicit encoding warning");
        var bom = Path.Combine(root.Workspace, "bom.txt");
        File.WriteAllText(bom, "汇总", Encoding.BigEndianUnicode);
        Check(BriefFiles.Read("", [bom]).Addition.EndsWith("汇总", StringComparison.Ordinal), "a Unicode BOM still selects the correct strict decoder");
        File.WriteAllBytes(bom, [0xef, 0xbb, 0xbf, 0xff, 0x20]);
        Reject(() => BriefFiles.Read("", [bom]), "invalid UTF-8 after a BOM never falls back to a different encoding");

        var calls = new Fixture();
        var prefs = new Settings { Chinese = true, Agents = [A("editor")], WorkingFolder = ExampleFolder("Quarterly") };
        var shell = new Workbench(root, prefs, new SessionQueue(root, calls));
        var ui = new DesktopView(() => shell);
        await ui.Layout();
        bool Has(string label) => ui.Buttons().Any(b => AutomationProperties.GetName(b) == label);
        TextBox Field(string name) => Walk<TextBox>(shell).Single(t => t.Name == name || AutomationProperties.GetName(t) == name);
        var original = "整理订单，核对合计。";
        Field("共同任务").Text = original;
        var cancel = shell.PreviewAttachments([doc, excel, slides]);
        Check(shell.HandleShortcut(System.Windows.Input.Key.Escape, System.Windows.Input.ModifierKeys.None), "local extraction can be cancelled");
        await cancel; await ui.Layout();
        Check(!Has("加入任务") && Field("共同任务").Text == original, "a cancelled read cannot reopen its modal or change a draft");
        await shell.PreviewAttachments([doc, excel]); await ui.Layout();
        Check(ui.Text("仅读取缓存") && Has("加入任务") && Field("AttachmentText").Text.Contains("C5=248"),
            "review shows the imported values, cached-results warning and editable text before any insertion");
        await ui.Shot("office-preview-zh", 1160, 830);
        var preview = Field("AttachmentText");
        Field("AttachmentSearch").Text = "东区";
        Check(shell.HandleShortcut(System.Windows.Input.Key.F, System.Windows.Input.ModifierKeys.Control) &&
            Field("AttachmentSearch").SelectedText == "东区", "Ctrl+F selects the preview query while editing attachments");
        await ui.Press("下一处");
        Check(preview.SelectedText == "东区" && Has("仅保留选中内容"), "find selects a matching passage in the local review");
        await ui.Press("仅保留选中内容");
        Check(preview.Text == "东区" && Has("恢复原文"), "review can keep only the selected text");
        await ui.Press("恢复原文");
        Check(preview.Text.Contains("季度汇总") && Field("共同任务").Text == original, "reset restores exactly the extracted body without changing the task");
        await ui.Press("取消");
        await shell.PreviewAttachments([secret]); await ui.Layout();
        Check(ui.Text("可能含有密钥") && !Has("加入任务"), "suspected credentials in a worksheet block insertion");
        preview = Field("AttachmentText");
        preview.Text = "核对西区订单数量。";
        await ui.Layout();
        Check(Has("加入任务") && !ui.Text("可能含有密钥"), "editing out private data rechecks the final candidate");
        await ui.Press("加入任务");
        original += "核对西区订单数量。";
        Check(Field("共同任务").Text == original && calls.Calls.Count == 0 && root.Load().Count() == 0,
            "only reviewed edits reach the draft with no external call or history entry");
        var longPath = Path.Combine(root.Workspace, "long.txt");
        File.WriteAllText(longPath, string.Concat(Enumerable.Repeat("unrelated report line\n", 3020)) + "摘录目标");
        await shell.PreviewAttachments([longPath]); await ui.Layout(880, 570);
        Check(!Has("加入任务") && ui.Text("请再减少") && Field("AttachmentText").Text.EndsWith("摘录目标", StringComparison.Ordinal),
            "oversized attachments are fully reviewable without silent clipping");
        Field("AttachmentSearch").Text = "摘录目标"; await ui.Press("下一处"); await ui.Press("仅保留选中内容");
        await ui.Press("加入任务");
        original += "摘录目标";
        Check(Field("共同任务").Text == original && new FileInfo(longPath).Length > 64000,
            "long file excerpt inserts only the selected passage and leaves the source untouched");
        await shell.PreviewAttachments([bad]); await ui.Layout();
        Check(!Has("加入任务") && ui.Text("invalid.docx") && Field("共同任务").Text == original, "invalid office input leaves the task intact and identifies the rejected file");
        Zh = false;
        await shell.PreviewAttachments([noCache, textPath]); await ui.Layout(880, 570);
        Check(ui.Text("GB18030") && ui.Text("No cached value") && Has("Insert text"), "compact English preview discloses both encoding and calculation uncertainty");
        await ui.Shot("office-preview-small-en", 880, 570);
        await ui.Press("Cancel");
        Zh = true;
        Check(calls.Calls.IsEmpty && Field("共同任务").Text == original && BriefFiles.Read("", [doc, excel, slides]).Addition != "" &&
            BriefFiles.Read("现有任务", [doc, excel, slides]).Addition == text, "preview editing and cancelling never mutate source files or issue calls");
    }
}
