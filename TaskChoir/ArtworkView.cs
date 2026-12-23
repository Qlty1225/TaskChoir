using Microsoft.Win32;
using System.Windows;
using System.Windows.Controls;
using static TaskChoir.Ui;
using static TaskChoir.Words;

namespace TaskChoir;

internal sealed partial class Workbench
{
    internal Func<string, string?>? SelectArtworkPath { private get; init; }

    private void ShowArtwork(StackPanel page, Session run)
    {
        var items = run.Parts.Where(p => p.Status == Step.Done && p.Phase is Phase.Work or Phase.Synthesis or Phase.Refinement)
            .OrderByDescending(p => AgentArtwork.ExpectsImage(run, p)).ThenByDescending(p => p.Phase == Phase.Synthesis)
            .Select(p => (Part: p, Svg: AgentArtwork.Parse(p.Answer)))
            .Where(x => x.Svg != null || x.Part.ImagePng != null).ToArray();
        if (run.ImageRequested && run.Done && !items.Any(x => AgentArtwork.ExpectsImage(run, x.Part)))
        {
            var warning = Col(Txt(T("最终答复中没有可展示的图片。成员需返回完整的基础 SVG 或内嵌 PNG、JPEG。文件路径和链接不会自动打开。",
                "No supported final image. Ask for basic inline SVG or embedded PNG or JPEG. Paths and links are never opened automatically."), 14, Red, true, true));
            var retry = T("请直接交付一张图片，使用完整的内联 SVG。", "Deliver the image as a complete inline SVG.") + "\n" + run.Text;
            if (retry.Length <= TextLimits.Brief)
                warning.Children.Add(Buttons(Btn(T("编辑出图请求", "Edit image request"),
                    () => EditFromSession(run, retry, false), style: "soft", small: true)));
            page.Children.Add(Box(warning));
            page.Children.Add(Space(12));
        }
        if (items.Length == 0) return;
        var panel = Col();
        void Display(int i)
        {
            panel.Children.Clear();
            var (part, image) = items[i];
            var bitmap = part.ImagePng is { } bytes ? NativeImage.Open(bytes) : null;
            if (bitmap == null) bitmap = image?.TryDraw();
            else image = null;
            if (bitmap == null)
            {
                panel.Children.Add(Txt(T("无法显示这张图。下方保留了成员原答复。", "Unable to show this image. The original reply is below."), 14, Red, true, true));
                return;
            }
            void Save(bool svg) => Safe(() =>
            {
                string suffix = svg ? ".svg" : ".png";
                var picker = new SaveFileDialog { FileName = "TaskChoir" + suffix, DefaultExt = suffix,
                    Filter = (svg ? "SVG" : "PNG") + "|*" + suffix, OverwritePrompt = true, DereferenceLinks = false };
                if (System.IO.Directory.Exists(run.Folder)) picker.InitialDirectory = run.Folder;
                string? target = SelectArtworkPath != null ? SelectArtworkPath(picker.FileName) :
                    picker.ShowDialog(Window.GetWindow(this)) == true ? picker.FileName : null;
                if (target == null) return;
                if (image != null) image.Save(target, bitmap, svg);
                else NativeImage.Save(target, bitmap);
                Notify(T("图片已保存", "Image saved") + " · " + target);
            });
            void Enlarge() => Modal(T("图片预览", "Image preview"),
                new Image { Source = bitmap, MaxHeight = 1600 }, Buttons(
                    Btn(T("保存 PNG", "Save PNG"), () => Save(false), style: "main"),
                    Btn(T("关闭", "Close"), CancelDialog, style: "quiet")), 950);
            string label = run.ImageRequested && !AgentArtwork.ExpectsImage(run, part)
                ? T("成员草稿 · ", "Draft · ") : T("图片 · ", "Image · ");
            var actions = new List<UIElement> { Btn(T("放大", "Enlarge"), Enlarge, style: "quiet", small: true) };
            if (image != null) actions.Add(Btn(T("保存 SVG", "Save SVG"), () => Save(true), style: "soft", small: true));
            actions.Add(Btn(T("保存 PNG", "Save PNG"), () => Save(false), style: "main", small: true));
            panel.Children.Add(Spread(Txt(label + part.Name, 14, Ink, true, true), Buttons([.. actions])));
            panel.Children.Add(Space(12));
            panel.Children.Add(new Image { Source = bitmap, MaxHeight = 520, Name = "AgentImage" });
            panel.Children.Add(Space(8));
            panel.Children.Add(Txt(T("由成员生成，请核对内容。导出文件未加密。", "Agent-generated image. Verify the content. Exports are unencrypted."), 12, Muted, false, true));
        }
        if (items.Length > 1)
            page.Children.Add(Pick(items.Select(x => x.Part.Name + " · " + x.Part.Phase.Caption()), 0, Display, T("选择图片", "Choose image")));
        Display(0);
        page.Children.Add(Box(panel));
        page.Children.Add(Space(12));
    }
}
