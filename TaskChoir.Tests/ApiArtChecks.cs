using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace TaskChoir.Tests;

internal static partial class Checks
{
    private static void TestApiArtwork()
    {
        var pixels = BitmapSource.Create(2, 3, 96, 96, PixelFormats.Bgr32, null, new byte[24], 8);
        string data = Convert.ToBase64String(NativeImage.Encode(pixels));
        string url = "data:image/png;base64," + data;
        var image = new { type = "image_url", image_url = new { url } };
        var picture = new { role = "assistant", images = new[] { image } };
        static JsonElement Chat(object message, string finish_reason = "stop") => JsonSerializer.SerializeToElement(new
        {
            model = "fixture", usage = new { prompt_tokens = 17, completion_tokens = 9 },
            choices = new[] { new { finish_reason, message } }
        });
        static bool HasImage(Output value) => value.ImagePng is { } png &&
            NativeImage.Open(png) is { PixelWidth: 2, PixelHeight: 3 };

        var answer = ApiAdapter.Decode(Wire.Chat, Chat(picture), true);
        Check(HasImage(answer) && answer.Text.Length > 0 && answer is { Model: "fixture", Input: 17, OutputTokens: 9 } &&
            !JsonSerializer.Serialize(answer).Contains(data), "image-only Chat reply keeps usage and pixels outside the text receipt");
        var caption = new { role = "assistant", content = new object[] { new { type = "text", text = "Ranking" }, image } };
        var mixed = ApiAdapter.Decode(Wire.Azure, Chat(caption), true);
        Check(HasImage(mixed) && mixed.Text == "Ranking", "Chat content blocks keep the caption separate from the image");
        var echo = ApiAdapter.Decode(Wire.Chat, Chat(new { picture.role, picture.images, content = $"![image]({url})" }), true);
        Check(HasImage(echo) && !echo.Text.Contains(data), "a repeated image data URI is not forwarded as text");
        const string sourceNote = "来源 · 门店三季度模拟数据";
        string markdown = $"门店销量\n![排行]({url})\n{sourceNote}";
        var inline = ApiAdapter.Decode(Wire.Chat, Chat(new { picture.role, content = markdown }), true);
        Check(HasImage(inline) && inline.Text.StartsWith("门店销量") && inline.Text.EndsWith(sourceNote) &&
            !JsonSerializer.Serialize(inline).Contains(data) && !inline.Text.Contains("data:image"),
            "Markdown reply keeps its caption and source outside inline image bytes");
        var repeated = ApiAdapter.Decode(Wire.Azure, Chat(new { picture.role, picture.images, content = markdown + "\n" + url }), true);
        Check(HasImage(repeated) && repeated.Text == inline.Text, "native replies discard every copy of the URI but keep text");
        var raw = ApiAdapter.Decode(Wire.Chat, Chat(new { picture.role, content = url }), true);
        Check(HasImage(raw) && raw.Text.Length > 0 && !raw.Text.Contains(data), "an image-only data URI is displayable");
        var unchanged = ApiAdapter.Decode(Wire.Chat, Chat(new { picture.role, content = markdown }));
        Check(unchanged.ImagePng == null && unchanged.Text == markdown, "ordinary text retains original Markdown");

        using var jpgStream = new MemoryStream();
        var jpg = new JpegBitmapEncoder();
        jpg.Frames.Add(BitmapFrame.Create(pixels));
        jpg.Save(jpgStream);
        string jpeg = "DATA:IMAGE/JPEG;BASE64," + Convert.ToBase64String(jpgStream.ToArray());
        var textMessage = JsonSerializer.SerializeToElement(new
        {
            role = "assistant", stop_reason = "end_turn",
            content = new[] { new { type = "text", text = sourceNote + "\r\n" + jpeg } }
        });
        var converted = ApiAdapter.Decode(Wire.Messages, textMessage, true);
        Check(HasImage(converted) && converted.Text == sourceNote, "standalone JPEG URI preserves surrounding source notes");
        var response = JsonSerializer.SerializeToElement(new
        {
            status = "completed", output = new[] { new { type = "message", role = "assistant", status = "completed",
                content = new[] { new { type = "output_text", text = markdown } } } }
        });
        Check(HasImage(ApiAdapter.Decode(Wire.Responses, response, true)), "completed Responses text accepts inline artwork");
        foreach (string bad in new[] { url.Replace("png", "webp"), url.Replace("png", "jpeg"), "data:image/png;base64,broken!",
            $"![open]({url}", $"![external](https://example.invalid/?x={url})", $"<think>{markdown}", $"<analysis>{markdown}</analysis>" })
            Reject(() => ApiAdapter.Decode(Wire.Chat, Chat(new { picture.role, content = bad }), true),
                "reject an invalid, embedded or non-final URI without treating it as text");
        foreach (string stop in new[] { "length", "tool_calls", "" })
            Reject(() => ApiAdapter.Decode(Wire.Chat, Chat(new { picture.role, content = markdown }, stop), true),
                "an incomplete assistant message cannot supply a data URI");
        var thought = ApiAdapter.Decode(Wire.Chat, Chat(new { picture.role, content = $"<think>{markdown}</think>只保留正文" }), true);
        Check(thought is { ImagePng: null, Text: "只保留正文" }, "never collect images from reasoning");
        var hidden = ApiAdapter.Decode(Wire.Chat, Chat(new { picture.role, content = new object[]
        {
            new { type = "text", role = "tool", text = markdown }, new { type = "reasoning", text = markdown },
            new { type = "text", text = "![link](https://example.invalid/a.png)" }
        } }), true);
        Check(hidden.ImagePng == null && !hidden.Text.Contains(data), "ignore tool and reasoning blocks and never fetch Markdown links");
        var ordinary = ApiAdapter.Decode(Wire.Chat, Chat(new { picture.role, picture.images, content = "Text only" }));
        Check(ordinary.ImagePng == null && ordinary.Text == "Text only", "ordinary text requests never import pictures");
        Reject(() => ApiAdapter.Decode(Wire.Chat, Chat(picture)), "image-only reply requires an image task");
        foreach (string stop in new[] { "length", "tool_calls", "" })
            Reject(() => ApiAdapter.Decode(Wire.Chat, Chat(picture, stop), true), "unfinished Chat image rejected");
        foreach (var message in new object[]
        {
            new { role = "tool", picture.images }, new { picture.role, picture.images, refusal = "denied" },
            new { picture.role, content = new[] { new { image.type, role = "user", image.image_url } } },
            new { picture.role, content = new[] { new { type = "reasoning", image.image_url } } },
            new { picture.role, images = new[] { new { image_url = new { url = "https://example.invalid/a.png" } } } },
            new { picture.role, images = new[] { new { image_url = "file:mock.png" } } },
            new { picture.role, images = new[] { new { image_url = "data:image/jpeg;base64," + data } } }
        })
            Reject(() => ApiAdapter.Decode(Wire.Chat, Chat(message), true), "no tool, refusal, reasoning, link or mismatched image");

        var source = new { type = "base64", media_type = "image/png", data };
        var messages = JsonSerializer.SerializeToElement(new
        {
            role = "assistant", stop_reason = "end_turn", content = new[] { new { type = "image", source } }
        });
        Check(HasImage(ApiAdapter.Decode(Wire.Messages, messages, true)), "Messages accepts assistant base64 image blocks");

        JsonElement Response(string status = "completed", string call = "completed", string type = "image_generation_call") =>
            JsonSerializer.SerializeToElement(new { status, output = new[] { new { type, status = call, result = data } } });
        Check(HasImage(ApiAdapter.Decode(Wire.Responses, Response(), true)), "completed image generation result is displayed");
        Reject(() => ApiAdapter.Decode(Wire.Responses, Response("incomplete"), true), "unfinished response rejects complete image");
        Reject(() => ApiAdapter.Decode(Wire.Responses, Response(call: "in_progress"), true), "incomplete image generation rejected");
        Reject(() => ApiAdapter.Decode(Wire.Responses, Response(type: "reasoning"), true), "reasoning is never image output");

        // Same valid reply for both paths, padded to exact byte boundaries.
        var body = new byte[6_000_001];
        int length = Encoding.UTF8.GetBytes(Chat(new { picture.role, picture.images, content = "OK" }).GetRawText(), body);
        body.AsSpan(length).Fill((byte)' ');
        Output Receive(int size, bool requested)
        {
            using var http = new HttpClient(new MockHttp(_ => Task.FromResult(new HttpResponseMessage
            {
                Content = new ByteArrayContent(body, 0, size)
            })));
            var request = new Request(A("art"), "brief", "", sandbox, false) { ImageRequested = requested };
            return Task.Run(() => ApiAdapter.Run(request, default, http)).GetAwaiter().GetResult();
        }
        Check(Receive(4_000_000, false) is { Text: "OK", ImagePng: null }, "text response accepts exactly 4 MB");
        Reject(() => Receive(4_000_001, false), "text response rejects more than 4 MB");
        Check(HasImage(Receive(6_000_000, true)), "image response allows 6 MB including base64 and JSON");
        Reject(() => Receive(6_000_001, true), "image response rejects more than 6 MB");
    }
}
