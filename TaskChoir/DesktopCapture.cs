using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Drawing = System.Drawing;
using PixelFormat = System.Drawing.Imaging.PixelFormat;
using Display = System.Windows.Forms.Screen;
using static TaskChoir.Ui;
using static TaskChoir.Words;

namespace TaskChoir;

internal sealed record ScreenArea(string Monitor, Drawing.Rectangle DisplayBounds, Drawing.Rectangle Region)
{
    internal static ScreenArea? Select(string monitor, Drawing.Rectangle bounds, Point start, Point end)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0 || !double.IsFinite(start.X) || !double.IsFinite(start.Y) ||
            !double.IsFinite(end.X) || !double.IsFinite(end.Y)) return null;
        // Physical pixels, including monitors to the left of the primary.
        // Round inwards. Never widen a request to a neighbouring display.
        var crop = Drawing.Rectangle.FromLTRB(
            (int)Math.Ceiling(Math.Clamp(Math.Min(start.X, end.X), bounds.Left, bounds.Right)),
            (int)Math.Ceiling(Math.Clamp(Math.Min(start.Y, end.Y), bounds.Top, bounds.Bottom)),
            (int)Math.Floor(Math.Clamp(Math.Max(start.X, end.X), bounds.Left, bounds.Right)),
            (int)Math.Floor(Math.Clamp(Math.Max(start.Y, end.Y), bounds.Top, bounds.Bottom)));
        return crop.Width >= 24 && crop.Height >= 24 && bounds.Contains(crop) &&
            (long)crop.Width * crop.Height <= 36_000_000 ? new(monitor, bounds, crop) : null;
    }
}

internal interface IScreenCapture
{
    Task<ScreenArea?> Pick(CancellationToken token);
    Task<ScreenFrame> Read(ScreenArea area, CancellationToken token);
}

internal sealed class DesktopCapture : IScreenCapture
{
    // Only requested by the explicit area picker. It draws a shade over the live
    // desktop, with no screenshot of anything outside the chosen region.
    public async Task<ScreenArea?> Pick(CancellationToken token)
    {
        var complete = new TaskCompletionSource<ScreenArea?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var guides = new List<Window>();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        using var cancel = timeout.Token.Register(() => complete.TrySetResult(null));
        try
        {
            token.ThrowIfCancellationRequested();
            foreach (var screen in Display.AllScreens)
            {
                var guide = Overlay(screen.DeviceName, screen.Bounds, result => complete.TrySetResult(result));
                guides.Add(guide);
                guide.Show();
                var bounds = screen.Bounds;
                if (!SetWindowPos(new WindowInteropHelper(guide).Handle, new IntPtr(-1), bounds.X, bounds.Y,
                        bounds.Width, bounds.Height, 0x0010))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
            }
            if (guides.Count == 0) return null;
            guides[0].Activate();
            return await complete.Task;
        }
        finally
        {
            foreach (var guide in guides) if (guide.IsVisible) guide.Close();
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr window, IntPtr above, int x, int y, int width, int height, uint flags);

    private static Window Overlay(string monitor, Drawing.Rectangle bounds, Action<ScreenArea?> finish)
    {
        var pad = new Grid { Background = Paint("#01000000"), Cursor = Cursors.Cross };
        var shade = new System.Windows.Shapes.Path { Fill = Paint("#6520243B"), IsHitTestVisible = false };
        var marker = new Border
        {
            BorderBrush = Paint("#9488FF"), BorderThickness = new Thickness(2),
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            Visibility = Visibility.Collapsed, IsHitTestVisible = false
        };
        var guide = Box(Txt(T("拖动框选要查看的区域，松开后预览   ·   Esc 或右键取消",
            "Drag to select an area and release to preview   ·   Esc or right-click to cancel"), 14, White, true, true), Navy, 11, 13, Clear);
        guide.HorizontalAlignment = HorizontalAlignment.Center;
        guide.VerticalAlignment = VerticalAlignment.Top;
        guide.Margin = new Thickness(18);
        guide.IsHitTestVisible = false;
        pad.Children.Add(shade); pad.Children.Add(marker); pad.Children.Add(guide);
        var window = new Window
        {
            Content = pad, Title = T("选择屏幕区域", "Select a screen area"), WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, AllowsTransparency = true,
            Background = Paint(Clear), Topmost = true, Width = 1, Height = 1,
            Left = bounds.Left, Top = bounds.Top, ShowActivated = false
        };
        Point? start = null;
        void Draw(Rect? region)
        {
            var all = new RectangleGeometry(new Rect(pad.RenderSize));
            shade.Data = region is Rect box ? new CombinedGeometry(GeometryCombineMode.Exclude, all, new RectangleGeometry(box)) : all;
            if (region is Rect r)
            {
                marker.Margin = new Thickness(r.Left, r.Top, 0, 0);
                marker.Width = r.Width; marker.Height = r.Height;
                marker.Visibility = Visibility.Visible;
                guide.Visibility = Visibility.Collapsed;
            }
        }
        pad.SizeChanged += (_, _) =>
        {
            if (start != null) finish(null);
            else Draw(null);
        };
        window.PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; finish(null); } };
        window.Closed += (_, _) => finish(null);
        pad.MouseRightButtonDown += (_, _) => finish(null);
        pad.MouseLeftButtonDown += (_, e) =>
        {
            start = e.GetPosition(pad);
            if (!pad.CaptureMouse()) finish(null);
        };
        pad.LostMouseCapture += (_, _) => { if (start != null) finish(null); };
        pad.MouseMove += (_, e) =>
        {
            if (start is not Point origin) return;
            var box = new Rect(origin, e.GetPosition(pad));
            box.Intersect(new Rect(pad.RenderSize));
            if (!box.IsEmpty) Draw(box);
        };
        pad.MouseLeftButtonUp += (_, e) =>
        {
            if (start is not Point origin) return;
            start = null;
            var area = ScreenArea.Select(monitor, bounds, pad.PointToScreen(origin), pad.PointToScreen(e.GetPosition(pad)));
            pad.ReleaseMouseCapture();
            finish(area);
        };
        return window;
    }

    public Task<ScreenFrame> Read(ScreenArea area, CancellationToken token) => Task.Run(() =>
    {
        token.ThrowIfCancellationRequested();
        var rect = area.Region;
        if (rect.Width < 24 || rect.Height < 24 || (long)rect.Width * rect.Height > 36_000_000 ||
            !area.DisplayBounds.Contains(rect) || !Display.AllScreens.Any(s =>
                s.DeviceName == area.Monitor && s.Bounds == area.DisplayBounds))
            throw new InvalidDataException(T("显示区域已变化，请重新框选。", "Display changed. Select the area again."));
        using var bitmap = new Drawing.Bitmap(rect.Width, rect.Height, PixelFormat.Format32bppRgb);
        using (var graphics = Drawing.Graphics.FromImage(bitmap))
        {
            token.ThrowIfCancellationRequested();
            graphics.CopyFromScreen(rect.Location, Drawing.Point.Empty, rect.Size, Drawing.CopyPixelOperation.SourceCopy);
        }
        token.ThrowIfCancellationRequested();
        return Pixels(bitmap);
    }, token);

    internal static ScreenFrame Pixels(Drawing.Bitmap bitmap)
    {
        var rect = new Drawing.Rectangle(Drawing.Point.Empty, bitmap.Size);
        var data = bitmap.LockBits(rect,
            Drawing.Imaging.ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
        try
        {
            var source = BitmapSource.Create(rect.Width, rect.Height, 96, 96, PixelFormats.Bgr32, null,
                data.Scan0, checked(data.Stride * rect.Height), data.Stride);
            return ScreenFrame.From(source);
        }
        finally { bitmap.UnlockBits(data); }
    }
}
