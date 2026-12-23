using System.IO;
using System.Text.Json;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using static TaskChoir.Words;

namespace TaskChoir.Tests;

internal static partial class Checks
{
    private static async Task TestNativeArt(string drawing)
    {
        Zh = true;
        var store = new Store(Path.Combine(sandbox, "native-art"));
        var dsh = new Agent { Kind = Adapter.DeepSeekHarness, Location = Path.Combine(sandbox, "dsh.cmd") };
        var request = new Request(dsh, "draw", "draw", store.Workspace, true) { ImageRequested = true };
        static BitmapSource Pixels(int width, int height)
        {
            byte[] data = new byte[width * height * 3];
            new Random(42).NextBytes(data);
            return BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr24, null, data, width * 3);
        }
        static string Update(object content, string session = "ours", string kind = "agent_message_chunk") =>
            JsonSerializer.Serialize(new { method = "session/update", @params = new { sessionId = session, update = new { sessionUpdate = kind, content } } });
        static object ImageBlock(byte[] image, string mime = "image/png") =>
            new { type = "image", mimeType = mime, data = Convert.ToBase64String(image) };
        const string open = """
            {"id":1,"result":{"protocolVersion":1}}
            {"id":2,"result":{"sessionId":"ours"}}
            """;
        const string end = """{"id":4,"result":{"stopReason":"end_turn"}}""";
        using var sent = new StringWriter();
        Task<Output> Read(Request r, params string[] chunks) =>
            ProcessAdapter.SpeakAcp(new StringReader(open + "\n" + string.Join("\n", chunks)), sent, r, default);

        var split = drawing.Length / 2;
        if (char.IsHighSurrogate(drawing[split - 1])) split++;
        var svg = await Read(request, Update(new { type = "text", text = drawing[..split] }),
            Update(new { type = "text", text = drawing[split..] }), end);
        Check(svg.Text == drawing && AgentArtwork.Parse(svg.Text)?.TryDraw() != null, "render an agent drawing received across ACP chunks");
        try
        {
            await Read(request, """{"id":4,"error":{"message":"401 invalid api key secret-placeholder"}}""");
            throw new Exception("Expected rejection");
        }
        catch (InvalidDataException e)
        {
            Check(e.Message.Contains("执行任务") && e.Message.Contains("密钥") && !e.Message.Contains("secret-placeholder"),
                "ACP rejection identifies the action and credential issue without echoing the server response");
        }
        var image = ImageBlock(NativeImage.Encode(Pixels(3, 2)));
        var other = ImageBlock(NativeImage.Encode(Pixels(7, 1)));
        var bad = ImageBlock([0, 1, 2]);
        var receipt = CallTrace.Begin(dsh, 1, false, request.Prompt);
        var answer = await Read(request with { Trace = receipt }, Update(other, "stale"), Update(other, kind: "tool_call"),
            Update(other, kind: "agent_thought_chunk"), Update(bad), Update(image), Update(other), end);
        Check(receipt.Data.FirstTextAt != null, "image-only ACP completion records reply arrival");
        Check(answer.ImagePng is { } png && NativeImage.Open(png) is { PixelWidth: 3, PixelHeight: 2 } &&
            answer.Text == "成员已返回图片。" && !sent.ToString().Contains("iVBOR") &&
            !JsonSerializer.Serialize(answer).Contains("iVBOR"), "ACP only keeps the first valid image in the active reply, outside prompt and text");
        string caption = Update(new { type = "text", text = "caption" });
        var plain = await Read(request with { ImageRequested = false }, Update(image), caption, end);
        Check(plain.ImagePng == null && plain.Text == "caption", "ignore unsolicited ACP images");

        static string TextChunk(string value) => Update(new { type = "text", text = value });
        string encoded = Convert.ToBase64String(NativeImage.Encode(Pixels(256, 256)));
        string[] splitImage = [TextChunk("排名\n![图](da"), TextChunk("ta:image/png;bas"),
            TextChunk("e64," + encoded[..99]), TextChunk(encoded[99..] + ")\n来源")];
        using var watch = new CallWatch(new WaitPolicy(WaitMode.Notify, TimeSpan.FromMinutes(1)), TimeProvider.System, default);
        var trace = CallTrace.Begin(dsh, 1, false, request.Prompt);
        trace.Watch = watch;
        var monitored = request with { Trace = trace };
        try
        {
            await Read(monitored, [.. splitImage, end.Replace("end_turn", "max_tokens")]);
            throw new Exception("Truncated ACP artwork accepted");
        }
        catch (InvalidDataException e)
        {
            Check(watch.Capture(trace.Data.Id).Fragment == null && !e.Message.Contains("iVBOR") && trace.Data.FirstTextAt == null,
                "an unfinished ACP image cannot reach a checkpoint or preview");
        }
        var artwork = await Read(monitored, [.. splitImage, end]);
        Check(encoded.Length > TextLimits.Answer && artwork.ImagePng is { } inline &&
            NativeImage.Open(inline) is { PixelWidth: 256 } && artwork.Text.StartsWith("排名") && artwork.Text.EndsWith("来源") &&
            !artwork.Text.Contains("iVBOR") && !trace.Metadata().Contains("iVBOR") && watch.ReadText(trace.Data.Id) == null,
            "ACP assembles split image URIs and keeps only the caption and source in answer text");
        try
        {
            await Read(request, TextChunk(new string('x', TextLimits.Answer + 1)), end);
            throw new Exception("Oversized ACP caption accepted");
        }
        catch (InvalidDataException) { Check(true, "ACP image tasks retain the final text limit"); }

        using var jpg = new MemoryStream();
        var encoder = new JpegBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(Pixels(5, 4)));
        encoder.Save(jpg);
        var mixed = await Read(request, caption, Update(ImageBlock(jpg.ToArray(), "image/jpeg")), end);
        Check(mixed.Text == "caption" && mixed.ImagePng is { } converted &&
            NativeImage.Open(converted) is { PixelWidth: 5, PixelHeight: 4 }, "ACP JPEG is normalized to PNG and preserves caption");
        foreach (string[] frames in new[] { new[] { Update(bad), end }, new[] { Update(image), end.Replace("end_turn", "max_tokens") } })
        {
            try
            {
                await Read(request, frames);
                throw new Exception("Invalid or incomplete image accepted");
            }
            catch (InvalidDataException e) { Check(!e.Message.Contains("iVBOR"), "reject invalid or incomplete image without echoing data"); }
        }

        List<Agent> team = [A("one"), A("two")];
        var run = Conductor.Create("画一张图", store.Workspace, Flow.Parallel, 1, [new Seat("one")], "two", team, true, HistoryMode.Encrypted);
        var fake = new Fixture((r, _) => Task.FromResult(new Output(r.ImageRequested ? "" : "draft") { ImagePng = answer.ImagePng }));
        var queue = new SessionQueue(store, fake);
        queue.Submit(run, team, new WaitPolicy(WaitMode.Fixed, TimeSpan.FromSeconds(10)));
        await queue.Completion.WaitAsync(TimeSpan.FromSeconds(15));
        var restored = Store.ReadSession(store.History, run.Id);
        Check(run.Done && fake.Calls.Select(x => x.ImageRequested).SequenceEqual([false, true]) &&
            restored.Parts[0].ImagePng == null && restored.Parts[1].ImagePng is { } saved && saved.SequenceEqual(answer.ImagePng!) &&
            !fake.Calls.Last().Prompt.Contains("iVBOR") && !Store.Report(restored).Contains("iVBOR") &&
            !JsonSerializer.Serialize(restored.Parts[1].Calls).Contains("iVBOR"), "only the drawing step stores the image, with encrypted reopen and text-only logs");

        var local = new Fixture();
        var shell = new Workbench(store, new Settings { Chinese = true, Agents = team }, local)
            { SelectArtworkPath = name => Path.Combine(store.Workspace, name) };
        var ui = new DesktopView(() => shell);
        await ui.Layout();
        await ui.Press(run.Title);
        Check(Walk<Image>(shell).Any(i => i.Name == "AgentImage" && i.Source is BitmapSource { PixelWidth: 3, PixelHeight: 2 }) &&
            !Walk<Button>(shell).Any(b => AutomationProperties.GetName(b) == "保存 SVG" || Walk<TextBlock>(b).Any(t => t.Text == "保存 SVG")),
            "reopened native image is visible without an SVG export action");
        await ui.Press("保存 PNG");
        string file = Path.Combine(store.Workspace, "TaskChoir.png");
        static byte[] ReadPixels(BitmapSource source)
        {
            var pixels = new byte[source.PixelWidth * source.PixelHeight * 4];
            source.CopyPixels(pixels, source.PixelWidth * 4, 0);
            return pixels;
        }
        Check(NativeImage.Open(File.ReadAllBytes(file)) is { PixelWidth: 3, PixelHeight: 2 } exported &&
            ReadPixels(exported).SequenceEqual(ReadPixels(NativeImage.Open(answer.ImagePng!)!)) &&
            !File.Exists(Path.ChangeExtension(file, "svg")) && local.Calls.IsEmpty,
            "native PNG save preserves the agent pixels and makes no new calls");

        byte[] large = NativeImage.Encode(Pixels(1024, 1024));
        var limited = Conductor.Create("做一张图", store.Workspace, Flow.Parallel, 2, [new Seat("one"), new Seat("two")], "", team, true);
        var budget = new Fixture((r, _) => Task.FromResult(new Output("caption") { ImagePng = large }));
        await new Conductor(budget, TimeSpan.FromSeconds(10)).Execute(limited, team);
        var failed = limited.Parts.Single(x => x.Status == Step.Failed);
        Check(limited.Count == 1 && failed.ImagePng == null && failed.Error.Contains("6 MB"), "parallel images share a session budget");
        failed.ImagePng = large;
        await new Conductor(new Fixture(), TimeSpan.FromSeconds(10)).Execute(limited, team, failed);
        Check(limited.Done && failed.ImagePng == null, "retry clears stale image before accepting a text response");

        var stopped = Conductor.Create("做一张图", store.Workspace, Flow.Parallel, 2, [new Seat("one"), new Seat("two")], "", team, true);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var late = new TaskCompletionSource<Output>(TaskCreationOptions.RunContinuationsAsynchronously);
        var delayed = new Fixture((r, _) =>
        {
            if (r.Agent.Id == "one") return Task.FromResult(answer);
            started.TrySetResult();
            return late.Task;
        });
        var engine = new Conductor(delayed, TimeSpan.FromSeconds(10));
        var running = engine.Execute(stopped, team);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var cancelled = stopped.Parts[1];
        engine.Stop(cancelled.Id);
        late.SetResult(answer);
        await running.WaitAsync(TimeSpan.FromSeconds(5));
        Check(cancelled.Status == Step.Cancelled && cancelled.ImagePng == null && cancelled.Answer.Length == 0 &&
            stopped.Parts[0].ImagePng?.SequenceEqual(answer.ImagePng!) == true, "ignore a late image after cancellation without losing the sibling image");
        var retry = new Fixture((_, _) => Task.FromResult(mixed));
        await new Conductor(retry, TimeSpan.FromSeconds(10)).Execute(stopped, team, cancelled);
        Check(stopped.Done && retry.Calls.Single().Agent.Id == "two" && cancelled.ImagePng?.SequenceEqual(mixed.ImagePng!) == true &&
            stopped.Parts[0].ImagePng?.SequenceEqual(answer.ImagePng!) == true, "retry updates just the cancelled agent's image");
    }
}
