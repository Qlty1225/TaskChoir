using System.Buffers.Binary;
using System.IO;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace TaskChoir;

// Native replies stay outside the text handoff. Only fresh pixels are saved.
// Never ask WIC to autodetect the content type or resolve an external locator.
internal static class NativeImage
{
    internal const int MaxBytes = 4_000_000;
    private static bool Dimensions(int w, int h) =>
        w is > 0 and <= 4096 && h is > 0 and <= 4096 && (long)w * h <= 9_000_000;
    internal static bool IsPng(ReadOnlySpan<byte> data) =>
        data.Length >= 45 && data.Length <= MaxBytes && data[0] == 0x89 && data[1..8].SequenceEqual("PNG\r\n\x1a\n"u8) &&
        data[8..16].SequenceEqual("\0\0\0\rIHDR"u8) &&
        Dimensions(BinaryPrimitives.ReadInt32BigEndian(data[16..]), BinaryPrimitives.ReadInt32BigEndian(data[20..]));

    private static bool Jpeg(ReadOnlySpan<byte> data)
    {
        if (data.Length < 12 || data.Length > MaxBytes || data[0] != 0xff || data[1] != 0xd8) return false;
        int at = 2;
        while (at < data.Length && data[at++] == 0xff)
        {
            while (at < data.Length && data[at] == 0xff) at++;
            if (at + 3 > data.Length) return false;
            int marker = data[at++];
            int len = BinaryPrimitives.ReadUInt16BigEndian(data[at..]);
            if (len < 2 || at + len > data.Length || marker == 0xda) return false;
            if (marker is 0xc0 or 0xc1 or 0xc2)
                return len >= 8 && Dimensions(BinaryPrimitives.ReadUInt16BigEndian(data[(at + 5)..]),
                    BinaryPrimitives.ReadUInt16BigEndian(data[(at + 3)..]));
            at += len;
        }
        return false;
    }

    private static BitmapSource Pixels(byte[] bytes, bool png)
    {
        const BitmapCreateOptions options = BitmapCreateOptions.IgnoreColorProfile | BitmapCreateOptions.IgnoreImageCache;
        using var stream = new MemoryStream(bytes, false);
        BitmapDecoder decoder = png ? new PngBitmapDecoder(stream, options, BitmapCacheOption.OnDemand)
            : new JpegBitmapDecoder(stream, options, BitmapCacheOption.OnDemand);
        var frame = decoder.Frames[0];
        int w = frame.PixelWidth, h = frame.PixelHeight;
        if (!Dimensions(w, h)) throw new InvalidDataException();
        var bitmap = new FormatConvertedBitmap(frame, PixelFormats.Pbgra32, null, 0);
        var buffer = new byte[w * h * 4];
        bitmap.CopyPixels(buffer, w * 4, 0);
        if (buffer.AsSpan().IndexOfAnyExcept((byte)0) < 0) throw new InvalidDataException();
        var result = BitmapSource.Create(w, h, 96, 96, PixelFormats.Pbgra32, null, buffer, w * 4);
        result.Freeze();
        return result;
    }

    internal static void Save(string file, BitmapSource image) =>
        ReportFile.SaveBinary(file, ".png", stream => stream.Write(Encode(image)));

    internal static byte[] Encode(BitmapSource source)
    {
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(source));
        using var buffer = new MemoryStream();
        enc.Save(buffer);
        return buffer.ToArray();
    }

    private static bool DecodeFailure(Exception e) => e is IOException or InvalidDataException or ArgumentException
        or FormatException or OverflowException or InvalidOperationException or NotSupportedException
        or System.Runtime.InteropServices.COMException;

    internal static byte[]? Decode(string mimeType, string base64)
    {
        bool png = mimeType == "image/png";
        if ((!png && mimeType != "image/jpeg") || base64.Length is 0 or > 5_333_336) return null;
        try
        {
            byte[] data = Convert.FromBase64String(base64);
            if (!(png ? IsPng(data) : Jpeg(data))) return null;
            var value = Encode(Pixels(data, png));
            return value.Length <= MaxBytes ? value : null;
        }
        catch (Exception e) when (DecodeFailure(e)) { return null; }
    }

    // A native image can be checked by the list, cards and repair view
    // in one redraw. Share frozen pixels without rooting a large bitmap.
    // The array is mutable, so identity alone is not a valid cache key.
    private sealed class CachedImage
    {
        internal byte[] Digest = [];
        internal WeakReference<BitmapSource>? Image;
    }
    private static readonly ConditionalWeakTable<byte[], CachedImage> cache = new();

    internal static BitmapSource? Open(byte[] bytes)
    {
        if (!IsPng(bytes)) return null;
        var entry = cache.GetValue(bytes, static _ => new());
        lock (entry)
        {
            var digest = SHA256.HashData(bytes);
            if (entry.Digest.AsSpan().SequenceEqual(digest) && entry.Image?.TryGetTarget(out var bitmap) == true)
                return bitmap;
            try
            {
                var decoded = Pixels(bytes, true);
                entry.Image = new(decoded);
                entry.Digest = digest;
                return decoded;
            }
            catch (Exception e) when (DecodeFailure(e)) { return null; }
        }
    }
}
