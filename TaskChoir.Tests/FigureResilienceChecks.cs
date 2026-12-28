using System.IO;
using System.IO.Compression;
using static TaskChoir.Words;

namespace TaskChoir.Tests;

internal static partial class Checks
{
    private static async Task TestFigureIsolation()
    {
        Zh = true;
        var store = new Store(Path.Combine(sandbox, "artwork-integrity"));
        string Wrap(string content) => $"<svg viewBox='0 0 1200 600'>{content}</svg>";
        const string intro = "以下是 <svg> 图。\r\n来源为样例，估算金额 720 元。";
        string svg = Wrap("<rect x='12' y='24' width='120' height='90' fill='#335577'/>");
        var artist = A("artist");
        var request = DeskProposal.Review(artist, store.Workspace, "请绘制图表", null, null, allowArtwork: true);
        foreach (string marker in new[] { "```", "~~~~" })
        {
            string reply = $"{intro}\r\n{marker}svg\r\n{svg}\r\n{marker}\r\n保留附注。";
            var note = request.Answer(new Output(reply));
            Check(note.Text == intro + "\n保留附注。" && note.Artwork != null &&
                DeskProposal.Review(artist, store.Workspace, "费用如何？", null, note).Prompt.Contains("720 元") &&
                ReplyFigure.Read(reply) is { Before: intro, After: "保留附注。" },
                "a literal SVG tag in the introduction survives the preview, follow-up and document split");
            string html = Path.Combine(store.Workspace, "chart.html");
            string word = Path.Combine(store.Workspace, "chart.docx");
            await Task.Run(() =>
            {
                ReportFile.Save(html, ReportFormat.Html, reply);
                ReportFile.Save(word, ReportFormat.Word, reply);
            });
            using var archive = ZipFile.OpenRead(word);
            using var doc = new StreamReader(archive.GetEntry("word/document.xml")!.Open());
            string page = File.ReadAllText(html), xml = doc.ReadToEnd();
            Check(page.Contains("<img") && page.Contains("&lt;svg&gt;") && page.Contains("720") &&
                xml.Contains("&lt;svg&gt;") && xml.Contains("720") && archive.GetEntry("word/media/figure.png") != null,
                "HTML and Word include a single image and retain the literal tag, source and amount");
        }
        const string caption = "原生 PNG，未使用 <svg>。估算 720 元，来源为示例。";
        byte[] original = SolidFrame().Encode();
        byte[] pixels = [.. original];
        var cached = NativeImage.Open(pixels);
        Check(cached is { IsFrozen: true } && ReferenceEquals(cached, await Task.Run(() => NativeImage.Open(pixels))),
            "status, preview and background checks share one frozen native bitmap");
        pixels.AsSpan(33).Clear();
        Check(NativeImage.IsPng(pixels) && NativeImage.Open(pixels) == null,
            "an edited PNG with the original header cannot reuse earlier pixels");
        var native = request.Answer(new Output(caption) { ImagePng = original });
        Check(native.Text == caption && native.Artwork != null &&
            DeskProposal.Review(artist, store.Workspace, "费用如何？", null, native).Prompt.Contains(caption),
            "a native image with an unmatched tag in its caption retains the complete text");
        foreach (var unsafeText in new[] { svg + "\n" + svg, intro + "\n<svg>", "<svg><script/></svg>", "~~~~text\n" + svg + "\n~~~~" })
            Check(AgentArtwork.Caption(unsafeText) == unsafeText && ReplyFigure.Read(unsafeText) == null,
                "ambiguous, incomplete, unsupported and quoted figures remain literal");

        foreach (var blank in new[] {
            "<line x1='-100' y1='20' x2='20' y2='-100' stroke='#336699' stroke-width='2'/>",
            "<circle cx='600' cy='300' r='800' fill='none' stroke='#336699' stroke-width='2'/>",
            "<text x='-100' y='120' font-size='20'>111111</text>"
        })
        {
            var run = Conductor.Create("请绘制图表", store.Workspace, Flow.Parallel, 1, [new Seat(artist.Id)], "",
                [artist], true, HistoryMode.Encrypted);
            var queue = new SessionQueue(store, new Fixture((_, _) => Task.FromResult(new Output(Wrap(blank)))));
            queue.Submit(run, [artist], new WaitPolicy(WaitMode.Fixed, TimeSpan.FromSeconds(10)));
            await queue.Completion;
            var reload = await Task.Run(() => Store.ReadSession(store.History, run.Id));
            Check(run.Done && AgentArtwork.CountImages(run) == (0, 1) && AgentArtwork.Preview(run.Parts.Single()) == null &&
                await Task.Run(() => SessionStatus.From(reload).Outcome) == SessionOutcome.ImageMissing &&
                ReplyFigure.Read(Wrap(blank)) == null, "fully transparent rendered SVGs are missing in history and cannot be delivered");
        }
        string edge = Wrap("<line x1='-100' y1='20' x2='25' y2='12' stroke='#336699' stroke-width='2'/>");
        var worker = await Task.Run(() => AgentArtwork.Parse(edge)?.TryDraw());
        Check(worker is { IsFrozen: true, PixelWidth: 1200, PixelHeight: 600 } && ReplyFigure.Read(edge)?.Image != null,
            "thin visible edge pixels are accepted on background and UI threads");
    }
}
