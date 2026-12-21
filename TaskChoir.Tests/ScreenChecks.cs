using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using static TaskChoir.Words;

namespace TaskChoir.Tests;

internal static partial class Checks
{
    private static ScreenFrame SolidFrame(int width = 135, int height = 80, byte value = 175)
    {
        var raster = new byte[width * height * 3];
        raster.AsSpan().Fill(value);
        return ScreenFrame.From(BitmapSource.Create(width, height, 144, 144, PixelFormats.Bgr24, null, raster, width * 3));
    }

    private static async Task TestScreenViews()
    {
        Zh = true;
        var large = SolidFrame(2560, 1440);
        Check(large.Width == 1600 && large.Height == 900 && large.Picture.IsFrozen && large.Picture.DpiX == 96,
            "large captures are bounded, stripped of display scaling and safe across dispatchers");
        var initial = SolidFrame();
        var frame = initial.Hide(new Int32Rect(5, 11, 40, 12));
        var bytes = frame.Encode();
        using (var stream = new MemoryStream(bytes))
        {
            var approved = new PngBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
            var pixels = new byte[frame.Width * frame.Height * 3];
            new FormatConvertedBitmap(approved, PixelFormats.Bgr24, null, 0).CopyPixels(pixels, 3 * frame.Width, 0);
            Check(pixels.Select((color, i) => color == (i / 3 % frame.Width is >= 5 and < 45 && i / 3 / frame.Width is >= 11 and < 23 ?
                0 : 175)).All(b => b), "redactions overwrite only the requested pixels in the actual lossless PNG");
            Check(!bytes.SequenceEqual(initial.Encode()), "masking replaces the reviewed image without changing an earlier snapshot");
        }
        Reject(() => frame.Hide(new Int32Rect(1, 2, int.MaxValue, 8)), "out-of-bounds masks rejected");
        string encoded = Convert.ToBase64String(bytes);
        var fakeKey = Store.Seal(Guid.NewGuid().ToString("N"));
        foreach (var kind in new[] { Adapter.Compatible, Adapter.Azure, Adapter.CustomMessages, Adapter.CustomResponses })
        {
            var agent = A("synthetic") with { Kind = kind, SealedKey = fakeKey, Effort = "low",
                Location = kind == Adapter.Azure ? "fake-project" : "https://example.invalid/mock" };
            int calls = 0;
            var request = new Request(agent, "ask about this picture", "original stays out", sandbox, true, Frame: frame);
            Check(!JsonSerializer.Serialize(request).Contains("Frame") && !JsonSerializer.Serialize(request).Contains(encoded),
                $"{kind} frames cannot be serialized as request records");
            using var http = new HttpClient(new MockHttp(async req =>
            {
                calls++;
                string content = await req.Content!.ReadAsStringAsync();
                using var doc = JsonDocument.Parse(content);
                var root = doc.RootElement;
                var protocol = agent.Provider!.Protocol;
                var row = root.GetProperty(protocol == Wire.Responses ? "input" : "messages")[0];
                var blocks = row.GetProperty("content");
                var img = blocks[1];
                string expectedUrl = "data:image/png;base64," + encoded;
                bool correct = protocol switch
                {
                    Wire.Responses => !root.GetProperty("store").GetBoolean() && root.GetProperty("reasoning").Text("effort") == "low" &&
                        blocks[0].Text("type") == "input_text" && img.Text("type") == "input_image" && img.Text("image_url") == expectedUrl,
                    Wire.Messages => root.GetProperty("output_config").Text("effort") == "low" && img.Text("type") == "image" &&
                        img.GetProperty("source").Text("data") == encoded && img.GetProperty("source").Text("media_type") == "image/png",
                    _ => root.Text("reasoning_effort") == "low" && img.Text("type") == "image_url" &&
                        img.GetProperty("image_url").Text("url") == expectedUrl
                };
                Check(correct && blocks.GetArrayLength() == 2 && blocks[0].Text("text") == request.Prompt &&
                    !content.Contains(request.Original) && row.Text("role") == "user" && root.Text("model") == "test",
                    $"{kind} sends only the approved text, model, effort and exact reviewed image");
                string reply = protocol switch
                {
                    Wire.Messages => """{"stop_reason":"end_turn","content":[{"type":"text","text":"ok"}]}""",
                    Wire.Responses => """{"status":"completed","output":[{"type":"message","content":[{"type":"output_text","text":"ok"}]}]}""",
                    _ => """{"choices":[{"message":{"content":"ok"},"finish_reason":"stop"}]}"""
                };
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(reply) };
            }));
            var output = await ApiAdapter.Run(request, default, http);
            Check(output.Text == "ok" && calls == 1, $"{kind} processes one answer without silent retries");
        }
        string app = Path.Combine(AppContext.BaseDirectory, "TaskChoir.Tests.exe");
        var cli = new Agent { Kind = Adapter.Codex, Name = "fixture", Location = app };
        var area = Directory.CreateDirectory(Path.Combine(sandbox, "synthetic assistant workspace")).FullName;
        var req = new Request(cli, "synthetic brief image-echo", "synthetic brief", area, true, Frame: frame);
        Reject(() => ProcessAdapter.LaunchInfo(req), "a Codex image must have a corresponding temporary file");
        Reject(() => ProcessAdapter.LaunchInfo(req with { Agent = cli with { Kind = Adapter.Claude } }), "a text-only client never receives a silently downgraded call");
        using var guard = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var reply = await new AgentRunner().Run(req, guard.Token);
        string[] parts = reply.Text.Split(' ', 2);
        Check(parts[0] == Convert.ToHexString(SHA256.HashData(bytes)) && !File.Exists(parts[1]) && !Directory.EnumerateFiles(area).Any(),
            "the isolated read-only CLI fixture sees exactly the approved pixels and its image file is gone after exit");
        string name;
        using (var handle = ProcessAdapter.OpenImage(frame)) name = handle.Name;
        Check(!File.Exists(name), "temporary file cleanup does not depend on the CLI starting successfully");
        string acp = """
            {"id":1,"result":{"protocolVersion":1,"agentCapabilities":{"promptCapabilities":{"image":true}}}}
            {"id":2,"result":{"sessionId":"room"}}
            {"method":"session/update","params":{"sessionId":"room","update":{"sessionUpdate":"agent_message_chunk","content":{"type":"text","text":"good"}}}}
            {"id":4,"result":{"stopReason":"end_turn"}}
            """;
        var target = req with { Agent = cli with { Kind = Adapter.Acp } };
        using var sent = new StringWriter();
        var result = await ProcessAdapter.SpeakAcp(new StringReader(acp), sent, target, guard.Token);
        using (var json = JsonDocument.Parse(sent.ToString().Trim().Split('\n')[^1]))
        {
            var data = json.RootElement.GetProperty("params").GetProperty("prompt");
            Check(result.Text == "good" && data.GetArrayLength() == 2 && data[0].Text("text") == target.Prompt &&
                data[1].Text("data") == encoded && data[1].Text("type") == "image" && data[1].Text("mimeType") == "image/png",
                "ACP uses an inline PNG only after the session advertises image prompts");
        }
        foreach (var deny in new[] { "false", "null", "\"true\"", "1" })
        {
            using var blocked = new StringWriter();
            bool failed = false;
            try { await ProcessAdapter.SpeakAcp(new StringReader(acp.Replace("true", deny)), blocked, target, guard.Token); }
            catch (InvalidOperationException) { failed = true; }
            Check(failed && !blocked.ToString().Contains("session/new") && !blocked.ToString().Contains(encoded) &&
                !blocked.ToString().Contains(target.Prompt), "an ACP client without explicit image support gets no screen data or brief");
        }
        Check(!ScreenFrame.Supported(new Agent { Kind = Adapter.Actions }) && !ScreenFrame.Supported(new Agent { Kind = Adapter.Perplexity }),
            "unsupported destinations stay unavailable for image requests");
        await TestDeskScreen();
        await TestDeskPanel();
        await TestDeskHost();
    }
}
