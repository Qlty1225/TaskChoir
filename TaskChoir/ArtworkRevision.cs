using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using static TaskChoir.Ui;
using static TaskChoir.Words;

namespace TaskChoir;

internal sealed partial class Workbench
{
    private static string RevisionScope(ArtworkAction mode) => mode switch
    {
        ArtworkAction.EditSvg => T("附上原图的 SVG 和配文，便于保留数据、布局和文字。",
            "The agent receives the previous SVG and notes to preserve the data, layout and text."),
        ArtworkAction.EditPixels => T("附上以下参考图和配文。透明背景会铺白，长边最多 1,600 像素。",
            "The reference and its caption are included. Transparency becomes white. The longest edge is at most 1,600 pixels."),
        _ => T("仅凭原任务、配文和修改要求重绘，不发送图片。外观或细节可能变化。",
            "Redraw using the brief, caption and changes only. No pixels are sent. Visual details may differ.")
    };

    private void EditArtwork(Session source, Part part, BitmapSource bitmap, string text = "", bool pixels = true)
    {
        if (!byId.TryGetValue(part.AgentId, out var member))
            throw new InvalidOperationException(T("请先恢复原出图成员的连接。", "Reconnect the original artist first."));
        bool raster = part.ImagePng != null;
        bool supported = raster && ScreenFrame.Supported(member);
        var sendImage = new CheckBox { Name = "IncludeReference", IsChecked = supported && pixels, IsEnabled = supported,
            Content = T("向原成员发送参考图", "Share the reference with the original agent") };
        var original = new Image { Source = bitmap, MaxHeight = 230, Name = "EditOriginal" };
        var entry = Input(text, T("修改要求", "Changes"), 2000, true);
        entry.Name = "ImageChanges";
        entry.MaxHeight = 140;
        entry.CaretIndex = entry.Text.Length;
        var count = Txt("", 12, Muted);
        var scope = Txt("", 12.5, Muted, false, true);
        var review = Btn(T("预览改图请求", "Review request"), () => Safe(() =>
        {
            bool included = sendImage.IsChecked == true;
            string change = entry.Text;
            var run = ImageRepair.Revise(source, part, member, change, included);
            ConfirmSend(run, run.Parts, T("核对改图请求", "Review image changes"), T("确认改图", "Request changes"),
                () => Start(run), T("将发送原任务、上次答复中的相关材料和本次修改要求。结果单独保留，原图不变。",
                    "The agent receives the brief, reference material and changes. The original stays intact."),
                back: () => EditArtwork(source, part, bitmap, change, included));
        }), style: "main");
        void Update()
        {
            review.IsEnabled = !string.IsNullOrWhiteSpace(entry.Text);
            count.Text = $"{entry.Text.Length:N0} / 2,000";
            scope.Text = !raster ? RevisionScope(ArtworkAction.EditSvg) : sendImage.IsChecked == true
                ? T("需要接收方支持图片输入。下一步可核对实际发送的图片。", "Requires vision support. Check the reference before sending.")
                : (supported ? "" : T("此连接不支持附图。", "This connection does not support image input. ")) + RevisionScope(ArtworkAction.Redraw);
        }
        sendImage.Checked += (_, _) => Update();
        sendImage.Unchecked += (_, _) => Update();
        entry.TextChanged += (_, _) => Update();
        Update();
        var body = Col(Spread(Txt(part.Name, 14, Ink, true, true), Pill(T("仅调用一次", "One call"))), Space(10),
            Box(original, White, 10, 8), Space(12),
            Spread(Txt(T("修改要求", "Changes"), 14, Ink, true), count), Space(6),
            Hint(entry, T("例如，改成深色横向条形图，突出第一名，保留各项数据。", "For example, use a dark bar chart, highlight the leader and keep all values."), 12, 8), Space(10));
        if (raster) { body.Children.Add(sendImage); body.Children.Add(Space(5)); }
        body.Children.Add(scope);
        Modal(T("修改这张图", "Edit image"), body, Buttons(
            Btn(T("取消", "Cancel"), CancelDialog, style: "quiet"), review), 645, focus: entry);
    }

    private void CompareArtwork(ImageRepair edit, Part part, BitmapSource after)
    {
        var before = edit.ReferencePng != null ? NativeImage.Open(edit.ReferencePng) :
            AgentArtwork.Parse(edit.Previous)?.TryDraw();
        if (before == null) throw new InvalidOperationException(T("无法显示上一版。", "Previous image unavailable."));
        var images = new List<Image>();
        FrameworkElement Side(BitmapSource picture, string label, string name)
        {
            var image = new Image { Source = picture, Name = name, MaxHeight = 600 };
            images.Add(image);
            AutomationProperties.SetName(image, label);
            return Box(Col(Spread(Txt(label, 14, Ink, true),
                Txt($"{picture.PixelWidth} × {picture.PixelHeight} px", 12, Muted)), Space(10), image), White, 10, 10);
        }
        var body = Col(Readable(part.Role, 14, 95), Space(12),
            Columns([Side(before, T("上一版", "Previous"), "PreviousImage"),
                Side(after, T("这一版", "Current"), "CurrentImage")]));
        Modal(T("对比前后", "Compare versions"), body, Buttons(
            Btn(T("关闭", "Close"), CancelDialog, style: "main")), 1280, fit: () =>
        {
            if (layer.Child is Border card) card.MaxWidth = Math.Max(360, ActualWidth - 56);
            foreach (var image in images) image.MaxHeight = Math.Clamp(ActualHeight - 315, 125, 720);
        });
    }
}
