using System.IO;
using System.IO.Compression;
using System.Windows.Controls;
using System.Windows.Documents;
using static TaskChoir.Words;

namespace TaskChoir.Tests;

internal static partial class Checks
{
    // Optional local capture, never a live client. Replay the same reply through
    // saved history, WPF, clipboard and the same background export as the UI.
    private static async Task TestIllustratedReply(string? report)
    {
        Zh = true;
        const string sample = """
            # 门店复盘
            | 门店 | 净额 |
            | --- | ---: |
            | 云岭 | 1,500 |
            | 星桥 | 1,200 |

            ~~~svg
            <svg viewBox="0 0 520 200">
            <rect width="520" height="200" fill="#182344"/>
            <text x="24" y="44" fill="#FFFFFF" font-size="24">订单净额</text>
            <rect x="24" y="60" width="440" height="43" fill="#2FBC90"/>
            <rect x="24" y="120" width="352" height="43" fill="#7266EB"/>
            </svg>
            ~~~

            ## 复核
            1. 保留原始数值。
            """;
        Check(ReplyFigure.Read("~~~~text\n" + sample + "\n~~~~") == null,
            "full audit reports retain original SVG and code fences verbatim");
        string text = report == null ? sample : File.ReadAllText(report);
        var store = new Store(Path.Combine(sandbox, "illustrated"));
        var agents = Voters();
        if (report != null) agents.Single(a => a.Id == "beta").Name = "Codex";
        var run = Conductor.Create("对比门店业绩并绘制图片排行", store.Workspace, Flow.Relay, 1,
            [new("alpha"), new("beta")], "", agents, true, HistoryMode.Encrypted);
        foreach (var part in run.Parts) part.Status = Step.Done;
        run.Parts[0].Answer = "待复核的初稿";
        run.Parts[1].Answer = text;
        Check(AnswerReader.Open(run)?.Items[0].Part == run.Parts[1], "a relay opens on the final handoff, not the draft");
        store.Write(run);
        var runner = new Fixture();
        string copied = "";
        string file = Path.Combine(store.Workspace, "report.docx");
        var shell = new Workbench(store, new Settings { Chinese = true, Agents = agents }, runner)
            { CopyReplyText = t => copied = t, SelectReplyPath = _ => file };
        var ui = new DesktopView(() => shell);
        await ui.Layout();
        await ui.Press(run.Title);
        await ui.Press("阅读答复");
        RichTextBox Reader() => Walk<RichTextBox>(shell).Single(t => t.Name == "ReadingLayout");
        var body = Reader().Document;
        var picture = body.Blocks.OfType<BlockUIContainer>().Single();
        Check(picture.Child is Image { Source: not null } && body.Blocks.OfType<Table>().Any() &&
            picture.NextBlock != null && !new TextRange(body.ContentStart, body.ContentEnd).Text.Contains("<svg"),
            "reading retains the table, inline image and subsequent analysis");
        await ui.Shot("layout-mixed", 1270, 1030);
        picture.BringIntoView();
        await ui.Shot("layout-figure", 1270, 1030);
        await ui.Press("复制纯文本");
        Check(copied.Contains("［图片］") && !copied.Contains("<svg") && copied.Contains('\t'), "copy uses a placeholder for the drawing");
        await ui.Press("复制整份");
        Check(copied == text, "original reply includes complete drawing markup");
        await ui.Press("导出这份答复");
        Walk<ComboBox>(shell).Single(t => t.Name == "ExportFormat").SelectedIndex = 2;
        await ui.Layout();
        await ui.Press("排版预览");
        Check(Walk<RichTextBox>(shell).Single(t => t.Name == "PrintPreview").Document.Blocks.OfType<BlockUIContainer>().Any(),
            "export preview retains the illustration");
        await ui.Press("另存为");
        await ui.Until(() => Walk<RichTextBox>(shell).Any(t => t.Name == "ReadingLayout"));
        using var zip = ZipFile.OpenRead(file);
        Check(zip.GetEntry("word/media/figure.png") is { Length: > 100 } && runner.Calls.IsEmpty,
            "background Word export embeds the image without contacting an agent");
        string html = Path.Combine(store.Workspace, "report.html");
        await Task.Run(() => ReportFile.Save(html, ReportFormat.Html, text));
        Check(File.ReadAllText(html).Contains("data:image/png;base64,"), "background HTML export embeds the same image");
        if (report != null && Environment.GetEnvironmentVariable("TASKCHOIR_SNAPSHOTS") is { Length: > 0 } output)
        {
            Directory.CreateDirectory(output);
            File.Copy(file, Path.Combine(output, "replay.docx"), true);
            File.Copy(html, Path.Combine(output, "replay.html"), true);
        }
    }
}
