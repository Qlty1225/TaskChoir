using Microsoft.Win32;
using System.Windows;
using System.Windows.Controls;
using static TaskChoir.Ui;
using static TaskChoir.Words;

namespace TaskChoir;

internal sealed partial class Workbench
{
    internal Func<string, string?>? SelectArtworkPath { private get; init; }

    private void ConfirmImageRepair(Session source, Part part)
    {
        byId.TryGetValue(part.AgentId, out var current);
        var run = ImageRepair.Create(source, part, current);
        var note = T("只让原出图成员补图一次。仅发送原任务、补图要求和该成员上次的答复，不重跑其他步骤。补图会另存为一项任务。",
            "One call to the original artist with the brief, drawing instructions and their previous reply. Other steps stay unchanged. The image will appear in a separate session.");
        if (run.Repair is { Editing: true })
            note = T("按上次的改图要求重新请求一次，保留当时核对过的参考材料。不会附带本次未出图的答复。",
                "Repeat the edit once with the earlier reference and changes. This last reply will be omitted.");
        ConfirmSend(run, run.Parts, T("确认补图", "Review image retry"), T("确认补图", "Request image"),
            () => Start(run), note);
    }

    private void ShowArtwork(StackPanel page, Session run)
    {
        var items = run.Parts.Where(p => p.Status == Step.Done && p.Phase is Phase.Work or Phase.Synthesis or Phase.Refinement)
            .OrderByDescending(p => AgentArtwork.ExpectsImage(run, p)).ThenByDescending(p => p.Phase == Phase.Synthesis)
            .Select(p => (Part: p, Svg: AgentArtwork.Parse(p.Answer)))
            .Where(x => x.Svg != null || x.Part.ImagePng is { } png && NativeImage.Open(png) != null).ToArray();
        var missing = run.Parts.Where(p => AgentArtwork.ExpectsImage(run, p) && !items.Any(i => i.Part == p)).ToArray();
        if (run.Done && missing.Length > 0)
        {
            var warning = Col(Txt(T("以下成员未交付可展示的图片。支持基础 SVG 和内嵌 PNG、JPEG，不会自动打开路径或链接。",
                "Missing artwork from the agents below. Basic SVG or embedded PNG and JPEG are supported. Paths and links are never opened automatically."), 14, Red, true, true));
            foreach (var part in missing)
            {
                if (part.Latest == null) continue;
                warning.Children.Add(Space(8));
                var prompt = Btn(T("只补这张图", "Retry this image"), () => Safe(() => ConfirmImageRepair(run, part)), style: "main", small: true);
                warning.Children.Add(Spread(Txt(part.Name + T(" · 确认后仅调用一次", " · One call after review"), 13, Ink, true, true), prompt));
            }
            var retry = T("请直接交付一张图片，使用完整的内联 SVG。", "Deliver the image as a complete inline SVG.") + "\n" + run.Text;
            if (retry.Length <= TextLimits.Brief)
                warning.Children.Add(Buttons(Btn(T("编辑出图请求", "Edit image request"),
                    () => EditFromSession(run, retry, false), style: "link", small: true)));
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
            void Enlarge() => ZoomArtwork(bitmap, () => Save(false));
            string label = run.ImageRequested && !AgentArtwork.ExpectsImage(run, part)
                ? T("成员草稿 · ", "Draft · ") : T("图片 · ", "Image · ");
            var actions = new List<UIElement>();
            if (run.Repair is { Action: ArtworkAction.EditSvg or ArtworkAction.EditPixels } edit)
                actions.Add(Btn(T("对比前后", "Compare versions"), () => Safe(() => CompareArtwork(edit, part, bitmap)), style: "quiet", small: true));
            if (run.Done && part.Latest != null && AgentArtwork.ExpectsImage(run, part))
                actions.Add(Btn(T("修改这张图", "Edit image"), () => Safe(() => EditArtwork(run, part, bitmap)), style: "soft", small: true));
            actions.Add(Btn(T("放大", "Enlarge"), Enlarge, style: "quiet", small: true));
            if (image != null) actions.Add(Btn(T("保存 SVG", "Save SVG"), () => Save(true), style: "soft", small: true));
            actions.Add(Btn(T("保存 PNG", "Save PNG"), () => Save(false), style: "main", small: true));
            var head = Txt(label + part.Name, 14, Ink, true, true);
            var tools = Buttons([.. actions]);
            if (actions.Count > 4 && ActualWidth < 1080)
                panel.Children.Add(Col(head, Space(6), tools));
            else panel.Children.Add(Spread(head, tools));
            panel.Children.Add(Space(12));
            panel.Children.Add(new Image { Source = bitmap, MaxHeight = 520, Name = "AgentImage" });
            var caption = AgentArtwork.Caption(part.Answer);
            if (caption is not ("" or "成员已返回图片。" or "Image received from agent."))
            {
                panel.Children.Add(Space(8));
                panel.Children.Add(PagedText(caption, 14, 290, format: true));
            }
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
