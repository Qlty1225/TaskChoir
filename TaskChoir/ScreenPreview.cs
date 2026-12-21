using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using static TaskChoir.Ui;
using static TaskChoir.Words;

namespace TaskChoir;

// The preview has its own pixel coordinate system. Both the redaction drag
// and a suggested location remain aligned as the window changes size.
internal sealed class ScreenPreview : Viewbox
{
    internal static Int32Rect? Mask(Point a, Point b, int w, int h)
    {
        if (!double.IsFinite(a.X) || !double.IsFinite(a.Y) || !double.IsFinite(b.X) || !double.IsFinite(b.Y)) return null;
        int left = (int)Math.Floor(Math.Clamp(Math.Min(a.X, b.X), 0, w));
        int top = (int)Math.Floor(Math.Clamp(Math.Min(a.Y, b.Y), 0, h));
        int right = (int)Math.Ceiling(Math.Clamp(Math.Max(a.X, b.X), 0, w));
        int bottom = (int)Math.Ceiling(Math.Clamp(Math.Max(a.Y, b.Y), 0, h));
        return right > left && bottom > top ? new Int32Rect(left, top, right - left, bottom - top) : null;
    }

    internal ScreenPreview(ScreenFrame frame, double height, Action<Int32Rect>? hide = null, ScreenPoint? point = null,
        Action<ScreenPoint>? indicate = null)
    {
        MaxHeight = height;
        Stretch = Stretch.Uniform;
        var map = new Canvas { Width = frame.Width, Height = frame.Height, ClipToBounds = true };
        var image = new Image { Source = frame.Picture, Width = frame.Width, Height = frame.Height };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        AutomationProperties.SetName(image, T("所选区域预览", "Selected area preview"));
        map.Children.Add(image);
        Child = map;
        if (point != null)
        {
            double diameter = Math.Max(12, Math.Min(frame.Width, frame.Height) * .113);
            var ring = new Ellipse
            {
                Name = "SuggestedPoint", Width = diameter, Height = diameter,
                Stroke = Paint("#F64B39"), StrokeThickness = diameter / 7, Fill = Paint("#33FF4329")
            };
            Canvas.SetLeft(ring, frame.Width * point.X / 1000d - diameter / 2);
            Canvas.SetTop(ring, frame.Height * point.Y / 1000d - diameter / 2);
            map.Children.Add(ring);
        }
        if (hide == null)
        {
            if (indicate != null)
            {
                map.Cursor = Cursors.Cross;
                ToolTip = T("单击指向一个位置", "Click to point at a location");
                map.MouseLeftButtonDown += (_, e) =>
                {
                    indicate(ScreenLocation.Relative(e.GetPosition(map), frame.Width, frame.Height));
                    e.Handled = true;
                };
            }
            return;
        }
        map.Cursor = Cursors.Cross;
        var mask = new Border { Background = Paint("#CA000000"), IsHitTestVisible = false };
        map.Children.Add(mask);
        Point? first = null;
        map.MouseLeftButtonDown += (_, e) =>
        {
            first = e.GetPosition(map);
            if (!map.CaptureMouse()) first = null;
        };
        map.MouseMove += (_, e) =>
        {
            if (first is not Point from || Mask(from, e.GetPosition(map), frame.Width, frame.Height) is not { } rect) return;
            Canvas.SetLeft(mask, rect.X); Canvas.SetTop(mask, rect.Y);
            mask.Width = rect.Width; mask.Height = rect.Height;
        };
        map.LostMouseCapture += (_, _) => { first = null; mask.Width = mask.Height = 0; };
        map.MouseLeftButtonUp += (_, e) =>
        {
            if (first is not Point from) return;
            var rect = Mask(from, e.GetPosition(map), frame.Width, frame.Height);
            map.ReleaseMouseCapture();
            if (rect.HasValue) hide(rect.Value);
        };
    }
}
