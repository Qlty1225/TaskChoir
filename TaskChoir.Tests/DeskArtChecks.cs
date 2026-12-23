using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using static TaskChoir.Words;

namespace TaskChoir.Tests;

internal static partial class Checks
{
    private static async Task TestDeskArtwork()
    {
        Zh = true;
        string folder = Directory.CreateDirectory(Path.Combine(sandbox, "desk-art")).FullName;
        var agent = A("Atlas");
        const string ask = "把城市的月均降雨量做成排名图";
        const string drawing = """
            <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 1200 600">
            <rect x="0" y="0" width="1200" height="600" fill="#336699"/>
            <text x="50" y="100" font-size="42" fill="#FFFFFF">mock</text></svg>
            """;
        var runner = new Fixture((_, _) => Task.FromResult(new Output(drawing)));
        var capture = new ArtificialCapture();
        using var panel = new DeskPanel(() => new([agent], folder), runner, () => new SpeechFixture(),
            capture, _ => { }, _ => false, TimeSpan.Zero) { SelectArtworkPath = name => Path.Combine(folder, name) };
        async Task Click(string label)
        {
            var button = Walk<Button>(panel).First(b => b.IsEnabled && b.Visibility == Visibility.Visible &&
                AutomationProperties.GetName(b) == label);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await DeskLayout(panel);
        }
        TextBox Field(string name) => Walk<TextBox>(panel).Single(x => x.Name == name);
        await DeskLayout(panel);
        Field("DeskQuestion").Text = ask;
        await Click("预览发送");
        string prompt = Field("DeskApprovedPrompt").Text;
        Check(prompt.Contains("<svg") && prompt.Contains("不运行工具") && runner.Calls.IsEmpty,
            "desktop guide reviews a read-only drawing request before sending");
        await Click("确认发送文字");
        for (int i = 0; i < 150 && panel.HasWork; i++) await Task.Delay(20);
        await DeskLayout(panel);
        Check(runner.Calls.Single() is { ImageRequested: true, Frame: null } call && call.Prompt == prompt &&
            Walk<Image>(panel).Any(i => i.Name == "AgentImage" && i.Source is BitmapSource { PixelWidth: 1200, PixelHeight: 600 }) &&
            !Field("DeskAnswer").Text.Contains("<svg") && capture.Picks == 0 && capture.Reads == 0,
            "the selected desktop agent's inline image appears without screen capture or raw markup");
        await Click("保存 PNG");
        Check(NativeImage.Open(File.ReadAllBytes(Path.Combine(folder, "TaskChoir.png"))) is { PixelWidth: 1200, PixelHeight: 600 } &&
            runner.Calls.Count == 1, "desktop reply card exports its image to PNG locally");
        Field("DeskQuestion").Text = "继续说明";
        await Click("预览发送");
        Check(!Field("DeskApprovedPrompt").Text.Contains("<svg") && !Field("DeskApprovedPrompt").Text.Contains("iVBOR"),
            "desktop follow-up includes no drawing or pixel bytes");

        var plan = DeskProposal.Review(agent, folder, ask, null, null, allowArtwork: true);
        var still = SolidFrame();
        var native = plan.Answer(new Output("") { ImagePng = still.Encode() });
        var mixed = plan.Answer(new Output("销量对比\n```svg\n" + drawing + "\n```\n来源为示例"));
        Check(mixed.Artwork != null && mixed.Text == "销量对比\n来源为示例" &&
            plan.Answer(new Output("数据来源 A") { ImagePng = still.Encode() }).Text == "数据来源 A",
            "keep captions and sources on the desktop without reading image markup");
        Check(native.Artwork?.PixelWidth == still.Width && native.Text == "成员已返回图片。" &&
            !DeskProposal.Review(agent, folder, ask, still, null, allowArtwork: true).ImageRequested &&
            !DeskProposal.Review(agent, folder, ask, null, null).ImageRequested,
            "native image-only replies use a local caption and screen or voice reviews retain their scope");
        Reject(() => plan.Answer(new Output("<svg><script/></svg>")), "desktop rejects unsupported markup instead of forwarding it");
    }
}
