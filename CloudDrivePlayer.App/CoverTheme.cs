using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace CloudDrivePlayer.App;

internal static class CoverTheme
{
    private const int MaximumFileBytes = 8 * 1024 * 1024;
    private const long MaximumPixels = 16_000_000;

    internal static (BitmapSource? Image, Color? Accent) Read(string directory, string? cacheKey, long maxBytes)
    {
        if (cacheKey is not { Length: 64 } || !cacheKey.All(Uri.IsHexDigit) || maxBytes <= 0)
            return default;

        try
        {
            using var file = File.OpenRead(Path.Combine(directory, cacheKey + ".img"));
            if (file.Length < 8 || file.Length > Math.Min(maxBytes, MaximumFileBytes)) return default;
            var bytes = new byte[(int)file.Length];
            file.ReadExactly(bytes);
            if (file.ReadByte() != -1) return default;

            // Only invoke the built-in PNG/JPEG decoders. Other artwork can remain
            // cached without needing codecs, huge allocations, or a network fetch.
            if (!(bytes[0] == 0xff && bytes[1] == 0xd8 && bytes[2] == 0xff) &&
                !bytes.AsSpan(0, 8).SequenceEqual(new byte[] { 0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a }))
                return default;

            using var stream = new MemoryStream(bytes, writable: false);
            var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.OnDemand);
            if (decoder.Frames.Count == 0) return default;
            var frame = decoder.Frames[0];
            var width = frame.PixelWidth;
            var height = frame.PixelHeight;
            if (width <= 0 || height <= 0 || (long)width * height > MaximumPixels) return default;

            using var imageStream = new MemoryStream(bytes, writable: false);
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = imageStream;
            if (width >= height) image.DecodePixelWidth = Math.Min(width, 256);
            else image.DecodePixelHeight = Math.Min(height, 256);
            image.EndInit();
            image.Freeze();
            return (image, Sample(image));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or FormatException or ArgumentException or InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            return default;
        }
    }

    private static Color? Sample(BitmapSource image)
    {
        var source = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
        var stride = source.PixelWidth * 4;
        var pixels = new byte[stride * source.PixelHeight];
        source.CopyPixels(pixels, stride, 0);
        double red = 0, green = 0, blue = 0, total = 0;
        for (var i = 0; i < pixels.Length; i += 4)
        {
            if (pixels[i + 3] < 128) continue;
            var range = Math.Max(pixels[i], Math.Max(pixels[i + 1], pixels[i + 2])) - Math.Min(pixels[i], Math.Min(pixels[i + 1], pixels[i + 2]));
            if (range < 24) continue;
            red += pixels[i + 2] * range;
            green += pixels[i + 1] * range;
            blue += pixels[i] * range;
            total += range;
        }
        if (total <= 0) return null;
        return Color.FromRgb((byte)Math.Round(red / total), (byte)Math.Round(green / total), (byte)Math.Round(blue / total));
    }
}
