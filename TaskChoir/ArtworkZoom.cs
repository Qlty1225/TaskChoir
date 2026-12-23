using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using static TaskChoir.Ui;
using static TaskChoir.Words;

namespace TaskChoir;

internal sealed partial class Workbench
{
    private void ZoomArtwork(BitmapSource bitmap, Action savePng)
    {
        var image = new Image { Name = "ZoomedArtwork", Source = bitmap, Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        var view = new ScrollViewer
        {
            Name = "ArtworkViewport", Content = image, Background = Paint(CanvasColor),
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        AutomationProperties.SetName(view, T("图片预览", "Image preview"));
        var percent = Txt("", 13, Violet, true);
        percent.Width = 54;
        percent.TextAlignment = TextAlignment.Center;
        double[] stops = [.05, .10, .15, .25, .33, .5, .67, .75, 1, 1.25, 1.5, 2, 3, 4];
        double scale = 1;
        bool fitting = true;
        Button minus = null!, plus = null!;

        void SetScale(double? requested, Point? anchor = null)
        {
            fitting = requested == null;
            if (view.ActualWidth < 2 || view.ActualHeight < 2) return;
            var dpi = VisualTreeHelper.GetDpi(view);
            double width = bitmap.PixelWidth / dpi.DpiScaleX, height = bitmap.PixelHeight / dpi.DpiScaleY;
            double fit = Math.Min((view.ActualWidth - 2) / width, (view.ActualHeight - 2) / height);
            var at = anchor ?? new Point(view.ViewportWidth / 2, view.ViewportHeight / 2);
            var onImage = view.TranslatePoint(at, image);
            double ratioX = image.ActualWidth > 0 ? Math.Clamp(onImage.X / image.ActualWidth, 0, 1) : .5;
            double ratioY = image.ActualHeight > 0 ? Math.Clamp(onImage.Y / image.ActualHeight, 0, 1) : .5;
            scale = Math.Min(requested ?? fit, stops[^1]);
            image.Width = width * scale;
            image.Height = height * scale;
            percent.Text = $"{Math.Round(scale * 100)}%";
            minus.IsEnabled = scale > stops[0];
            plus.IsEnabled = scale < stops[^1];
            image.Cursor = scale > fit ? Cursors.Hand : Cursors.Arrow;
            if (fitting) return;
            // Hold the same detail under the pointer, or at the viewport centre for button zooms.
            view.ScrollToHorizontalOffset(Math.Max(0, ratioX * image.Width - at.X));
            view.ScrollToVerticalOffset(Math.Max(0, ratioY * image.Height - at.Y));
        }

        void StepZoom(bool larger, Point? anchor = null)
        {
            double next = larger ? stops.FirstOrDefault(s => s > scale) : stops.LastOrDefault(s => s < scale);
            if (next > 0) SetScale(next, anchor);
        }
        minus = IconBtn("\uE738", T("缩小图片", "Zoom out"), () => StepZoom(false), "soft");
        plus = IconBtn("\uE710", T("放大图片", "Zoom in"), () => StepZoom(true), "soft");
        view.SizeChanged += (_, _) => { if (fitting) SetScale(null); };
        view.PreviewMouseWheel += (_, e) =>
        {
            if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) return;
            StepZoom(e.Delta > 0, e.GetPosition(view));
            e.Handled = true;
        };
        Point start = default;
        image.MouseLeftButtonDown += (_, e) =>
        {
            if (view.ScrollableWidth == 0 && view.ScrollableHeight == 0) return;
            var p = e.GetPosition(view);
            start = new Point(p.X + view.HorizontalOffset, p.Y + view.VerticalOffset);
            e.Handled = image.CaptureMouse();
        };
        image.MouseMove += (_, e) =>
        {
            if (!image.IsMouseCaptured || e.LeftButton != MouseButtonState.Pressed) return;
            var p = e.GetPosition(view);
            view.ScrollToHorizontalOffset(start.X - p.X);
            view.ScrollToVerticalOffset(start.Y - p.Y);
        };
        image.MouseLeftButtonUp += (_, _) => image.ReleaseMouseCapture();
        var tools = Row(minus, percent, plus, X(12),
            Btn(T("适合窗口", "Fit to window"), () => SetScale(null), style: "soft", small: true), X(6),
            Btn(T("原始大小", "Actual size"), () => SetScale(1), small: true));
        var footer = Spread(tools, Buttons(Btn(T("保存 PNG", "Save PNG"), savePng, style: "main"),
            Btn(T("关闭", "Close"), CancelDialog, style: "quiet")));
        var caption = Spread(Txt($"{bitmap.PixelWidth} × {bitmap.PixelHeight} px", 12, Muted),
            Txt(T("Ctrl + 滚轮缩放，拖动画面查看细节", "Ctrl + wheel to zoom, drag to pan"), 12, Muted));
        Modal(T("图片预览", "Image preview"), Col(caption, Space(8), view), footer, 1280, focus: view, fit: () =>
        {
            if (layer.Child is Border card) card.MaxWidth = Math.Max(360, ActualWidth - 56);
            view.Height = Math.Max(120, ActualHeight - 272);
        });
    }
}
