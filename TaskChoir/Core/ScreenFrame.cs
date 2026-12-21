using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using static TaskChoir.Words;

namespace TaskChoir;

// Only pixels enter the request. Drop metadata, palettes, source paths and
// hidden alpha channels. The exact raster shown in review is the one encoded.
internal sealed class ScreenFrame
{
    internal const int MaxEdge = 1600;
    internal const int MaxBytes = 4_000_000;
    internal BitmapSource Picture { get; }
    internal int Width => Picture.PixelWidth;
    internal int Height => Picture.PixelHeight;
    private ScreenFrame(BitmapSource picture) => Picture = picture;

    internal static ScreenFrame From(BitmapSource source)
    {
        if (source.PixelWidth < 1 || source.PixelHeight < 1 ||
            (long)source.PixelHeight * source.PixelWidth > 36_000_000)
            throw new InvalidDataException(T("请缩小选区。", "Choose a smaller area."));
        double ratio = (double)MaxEdge / Math.Max(source.PixelWidth, source.PixelHeight);
        if (ratio < 1) source = new TransformedBitmap(source, new ScaleTransform(ratio, ratio));
        if (source.Format != PixelFormats.Bgr24)
            source = new FormatConvertedBitmap(source, PixelFormats.Bgr24, null, 0);
        int w = source.PixelWidth, h = source.PixelHeight;
        var pixels = new byte[checked(w * h * 3)];
        source.CopyPixels(pixels, w * 3, 0);
        return Clean(pixels, w, h);
    }

    private static ScreenFrame Clean(byte[] pixels, int w, int h)
    {
        var image = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr24, null, pixels, w * 3);
        image.Freeze();
        return new(image);
    }

    internal ScreenFrame Hide(Int32Rect box)
    {
        if (box.X < 0 || box.Y < 0 || box.Width <= 0 || box.Height <= 0 ||
            box.X > Width - box.Width || box.Y > Height - box.Height)
            throw new ArgumentOutOfRangeException(nameof(box));
        int stride = Width * 3;
        var pixels = new byte[stride * Height];
        Picture.CopyPixels(pixels, stride, 0);
        for (int y = box.Y; y < box.Y + box.Height; y++)
            pixels.AsSpan(y * stride + box.X * 3, box.Width * 3).Clear();
        return Clean(pixels, Width, Height);
    }

    internal byte[] Encode()
    {
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(Picture));
        using var bytes = new MemoryStream();
        png.Save(bytes);
        if (bytes.Length > MaxBytes)
            throw new InvalidDataException(T("画面超过 4 MB，请缩小选区后再发送。", "Image exceeds 4 MB. Select a smaller area before sending."));
        return bytes.ToArray();
    }

    internal bool Matches(ScreenFrame other, Int32Rect? ignore = null)
    {
        if (Width != other.Width || Height != other.Height) return false;
        int stride = Width * 3;
        var first = new byte[stride];
        var second = new byte[stride];
        for (int y = 0; y < Height; y++)
        {
            var line = new Int32Rect(0, y, Width, 1);
            Picture.CopyPixels(line, first, stride, 0);
            other.Picture.CopyPixels(line, second, stride, 0);
            if (ignore is { } box && y >= box.Y && y < box.Y + box.Height)
            {
                int start = Math.Clamp(box.X, 0, Width) * 3, end = Math.Clamp(box.X + box.Width, 0, Width) * 3;
                if (!first.AsSpan(0, start).SequenceEqual(second.AsSpan(0, start)) ||
                    !first.AsSpan(end).SequenceEqual(second.AsSpan(end))) return false;
            }
            else if (!first.AsSpan().SequenceEqual(second)) return false;
        }
        return true;
    }

    internal static bool Supported(Agent agent) => agent.Kind == Adapter.Codex || agent.IsAcp ||
        agent.Provider?.Protocol is Wire.Chat or Wire.Azure or Wire.Responses or Wire.Messages;

    internal static InvalidOperationException Unsupported() =>
        new(T("该连接未提供图片输入。请选择支持视觉的成员，或移除画面。", "Image input unavailable. Choose a vision-capable member or remove the image."));
}
