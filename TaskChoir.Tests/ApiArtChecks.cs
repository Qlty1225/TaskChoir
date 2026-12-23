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
