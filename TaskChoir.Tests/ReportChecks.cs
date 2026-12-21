using System.IO;
using System.IO.Compression;
using System.Text;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Xml.Linq;
using static TaskChoir.Words;

namespace TaskChoir.Tests;

internal static partial class Checks
{
    private static async Task TestFormattedReport()
    {
        Zh = true;
        const string summary = """
            # 季度订单复核
            **应付总额 129 元**，本次订单符合包邮条件。

            ## 费用明细
            | 项目 | 计算依据 | 金额 |
            | --- | --- | ---: |
            | 商品 | 43 元 × 3 件 | **129 元** |
            | 运费 | 满 100 元免邮 | 0 元 |

            > 请在付款前核对送达地址和订单编号。
            """;
        var store = new Store(Path.Combine(sandbox, "export-tests"));
        string Local(string file) => Path.Combine(store.Workspace, file);
        string word = Local("报告.docx"), html = Local("报告.html");
        var attacker = "<script>ignored()</script><img src=\"https://invalid.example/a\" /> & 'quotes'";
        string fence = new((char)96, 3);
        var text = summary + "\r\n" + fence + "cs\r\n" + "# literal **example**\n" + attacker + "\n" + fence +
            "\n- 😀 横排\t单位\n---\n### [费用](https://invalid.example/data)\n" + attacker;
        var blocks = PaperLayout.Read(text).ToList();
        Check(blocks.First().Kind == PaperKind.Title && blocks.Single(b => b.Kind == PaperKind.Table).Cells![1][2] == "**129 元**" &&
            blocks.Count(b => b.Kind == PaperKind.Code) == 2 && blocks.Count(b => b.Kind == PaperKind.Rule) == 1,
            "formatted output recognizes headings, simple pipe tables and literal fenced code");
        Check(PaperLayout.Read("| a | b |\n| --- |\n| no | match |").All(b => b.Kind == PaperKind.Text) &&
            PaperLayout.Read("| a \\| b |\n| --- | --- |").All(b => b.Kind == PaperKind.Text),
            "ambiguous tables retain the original lines");
        Check(PaperLayout.Spans("**amount** & " + (char)96 + "price" + (char)96 + " **unclosed").ToList() is
            [{ Strong: true, Text: "amount" }, { Text: " & " }, { Code: true, Text: "price" }, { Text: " **unclosed" }],
            "only balanced strong and inline code spans are styled");
        ReportFile.Save(html, ReportFormat.Html, text);
        var page = File.ReadAllText(html);
        Check(page.Contains("<table>") && page.Contains("<h1>季度订单复核</h1>") && page.Contains("<strong>129 元</strong>") &&
            page.Contains("<pre># literal **example**") && page.Contains("@media print"), "the offline report has printable structure and keeps code literal");
        Check(page.Contains("default-src 'none'") && page.Contains("&lt;script&gt;") && !page.Contains("<script") &&
            !page.Contains("<img") && !page.Contains("<a ") && !page.Contains("href="), "HTML escapes markup and contains no active links, media, scripts or imports");
        ReportFile.Save(word, ReportFormat.Word, text);
        using (var zip = ZipFile.OpenRead(word))
        {
            XDocument Read(string entry)
            {
                using var stream = zip.GetEntry(entry)!.Open();
                return XDocument.Load(stream);
            }
            XNamespace w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
            var body = Read("word/document.xml");
            Check(zip.Entries.Count == 5 && Read("[Content_Types].xml").Root!.Elements().Count() == 4 &&
                Read("_rels/.rels").Root!.Elements().Single().Attribute("Target")?.Value == "word/document.xml" &&
                Read("word/_rels/document.xml.rels").Root!.Elements().Single().Attribute("Target")?.Value == "styles.xml",
                "DOCX is a self-contained package with internal document and styles relationships only");
            Check(body.Descendants(w + "tbl").Single().Elements(w + "tr").Count() == 3 &&
                body.Descendants(w + "tc").Count() == 9 && body.Descendants(w + "tab").Any() &&
                Read("word/styles.xml").Descendants(w + "style").Count() == 4, "Word content includes real table cells, text tabs and navigable heading styles");
            Check(body.Descendants(w + "t").Any(x => x.Value == attacker) && !body.Descendants(w + "hyperlink").Any() &&
                !body.Descendants(w + "instrText").Any(), "untrusted input remains text in the document");
        }
        var again = BriefFiles.Read("", [word]).Addition;
        Check(again.Contains("129 元") && again.Contains("😀 横排") && again.Contains(attacker), "Word output can be reviewed again as a local document");
        var original = File.ReadAllBytes(word);
        Reject(() => ReportFile.Save(word, ReportFormat.Word, "a\u0001b"), "invalid XML characters cannot leave a partial Word file");
        Check(original.SequenceEqual(File.ReadAllBytes(word)) && !Directory.EnumerateFiles(store.Workspace, "*.tmp").Any(), "a failed replacement leaves the existing file and no half-written report");
        Reject(() => ReportFile.Save(Local("report.exe"), ReportFormat.Html, text), "a mismatched file extension is rejected");
        foreach (var fmt in new[] { ReportFormat.Markdown, ReportFormat.Text })
        {
            string path = Local("source" + fmt.Suffix());
            File.WriteAllText(path, "remove");
            ReportFile.Save(path, fmt, text);
            Check(File.ReadAllBytes(path).SequenceEqual(Encoding.UTF8.GetBytes(text)), fmt + " keeps the exact UTF-8 text without adding metadata or a BOM");
        }

        var prefs = new Settings { Chinese = true, Agents = Voters() };
        var run = ReadableExample(prefs.Agents, false);
        run.Parts[2].Answer = summary;
        store.Write(run);
        var record = Path.Combine(store.History, run.Id + ".json");
        var before = File.ReadAllBytes(record);
        string? file = null;
        var runner = new Fixture();
        var shell = new Workbench(store, prefs, runner) { SelectReportPath = _ => file, SelectReplyPath = _ => file };
        var ui = new DesktopView(() => shell);
        TextBox Field(string name) => Walk<TextBox>(shell).Single(t => t.Name == name);
        ComboBox Picker(string name) => Walk<ComboBox>(shell).Single(c => c.Name == name);
        bool Has(string name) => ui.Buttons().Any(b => AutomationProperties.GetName(b) == name);
        await ui.Layout();
        await ui.Press(run.Title); await ui.Press("阅读汇总"); await ui.Press("导出这份答复");
        Check(Picker("ExportFormat").SelectedIndex == 0 && !Has("排版预览") && Field("SingleReplyPreview").Text == summary,
            "the default reply export still opens in editable Markdown with no other data");
        Picker("ExportFormat").SelectedIndex = 2; await ui.Layout();
        await ui.Press("排版预览");
        var surface = Walk<RichTextBox>(shell).Single(x => x.Name == "PrintPreview");
        Check(surface.IsReadOnly && surface.Document.Blocks.OfType<Table>().Single().RowGroups.Single().Rows.Count == 3 &&
            Has("编辑原文"), "WPF preview exposes the same real table and a way back to source");
        await ui.Shot("export-word-zh", 1148, 837);
        await ui.Press("另存为");
        Check(Has("编辑原文") && runner.Calls.IsEmpty, "cancelling the save chooser keeps the current formatted preview");
        await ui.Press("编辑原文");
        var edit = Field("SingleReplyPreview");
        edit.Text += "\n仅供讨论";
        file = Local("reviewed.docx");
        await ui.Press("另存为");
        await ui.Until(() => Has("完成阅读"));
        var saved = BriefFiles.Read("", [file]).Addition;
        Check(Has("完成阅读") && saved.Contains("仅供讨论") && !saved.Contains(run.Text) && !saved.Contains("ORD-42") &&
            Field("ReadingText").Text == summary, "formatted reply save respects the edited text, excludes other sections and returns to the reader");
        await ui.Press("完成阅读"); await ui.Press("导出");
        var scope = Picker("ExportScope");
        var source = Field("ExportText");
        Check(source.Text.Contains(run.Text), "full export still offers the original report");
        source.Text = "改写总报告"; scope.SelectedIndex = 1; await ui.Layout();
        Check(!source.Text.Contains(run.Text) && !source.Text.Contains("改写总报告"), "answer-only scope has independent editable content");
        source.Text = "只导出这一句。\n" + attacker;
        scope.SelectedIndex = 0;
        Check(source.Text == "改写总报告", "scope changes preserve earlier edits until the modal is closed");
        scope.SelectedIndex = 1; Picker("ExportFormat").SelectedIndex = 3;
        await ui.Layout(); await ui.Press("排版预览");
        file = Local("reviewed.html");
        await ui.Press("另存为");
        await ui.Until(() => Has("阅读汇总"));
        var output = File.ReadAllText(file);
        Check(output.Contains("只导出这一句") && !output.Contains(run.Text) && !output.Contains("<script") && !output.Contains("改写总报告"),
            "the chosen scope alone reaches a self-contained HTML export");
        await ui.Press("导出");
        Field("ExportText").Text = new string('y', 15999) + "😀" + new string('z', 12200) + "最后一行";
        Picker("ExportFormat").SelectedIndex = 3; await ui.Layout(); await ui.Press("排版预览");
        Check(ui.Text("仅显示开头"), "a bounded visual preview explicitly identifies a partial view");
        await ui.Press("另存为"); await ui.Until(() => Has("阅读汇总"));
        Check(File.ReadAllText(file).Contains("最后一行"), "a long formatted export never truncates to the preview boundary");
        Check(before.SequenceEqual(File.ReadAllBytes(record)) && runner.Calls.IsEmpty,
            "all export paths preserve encrypted history and never invoke a transport");
        Zh = false;
        await ui.Press("导出");
        Picker("ExportFormat").SelectedIndex = 3; await ui.Layout(880, 570); await ui.Press("Layout preview");
        await ui.Shot("report-small-en", 880, 570);
        await ui.Press("Cancel");
        Zh = true;
    }
}
