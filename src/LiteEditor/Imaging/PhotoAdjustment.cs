using System.Runtime.CompilerServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace LiteEditor.Imaging;

/// <summary>Brightness and contrast for photos, worked out from the untouched pixels each time.</summary>
public static class PhotoAdjustment
{
    private sealed record Last(int Brightness, int Contrast, BitmapSource Image);

    // The last result for each photo, so redrawing it does not adjust every pixel again. Goes with the photo.
    private static readonly ConditionalWeakTable<BitmapSource, Last> s_last = new();

    /// <summary>
    /// The image with brightness and contrast from -100 to 100 applied. Contrast stretches the
    /// colours away from mid grey, or pulls them towards it; brightness then moves them all up or down.
    /// </summary>
    public static BitmapSource Adjusted(BitmapSource image, int brightness, int contrast)
    {
        if (brightness == 0 && contrast == 0) return image;
        lock (s_last)
            if (s_last.TryGetValue(image, out var last) && last.Brightness == brightness && last.Contrast == contrast)
                return last.Image;

        var result = Apply(image, Curve(brightness, contrast));
        lock (s_last) s_last.AddOrUpdate(image, new Last(brightness, contrast, result));
        return result;
    }

    /// <summary>What each colour level from 0 to 255 becomes.</summary>
    internal static byte[] Curve(int brightness, int contrast)
    {
        var c = Math.Clamp(contrast, -100, 100) / 100.0 * 0.9;
        var factor = (1 + c) / (1 - c); // 1/19 to 19, 1 in the middle
        var shift = Math.Clamp(brightness, -100, 100) / 100.0 * 0.5;
        var curve = new byte[256];
        for (var i = 0; i < 256; i++)
        {
            var v = (i / 255.0 - 0.5) * factor + 0.5 + shift;
            curve[i] = (byte)Math.Round(Math.Clamp(v, 0, 1) * 255);
        }
        return curve;
    }

    private static BitmapSource Apply(BitmapSource image, byte[] curve)
    {
        BitmapSource source = image.Format == PixelFormats.Pbgra32 ? image : new FormatConvertedBitmap(image, PixelFormats.Pbgra32, null, 0);
        int width = source.PixelWidth, height = source.PixelHeight;
        var pixels = new uint[width * height];
        source.CopyPixels(pixels, width * 4, 0);

        Parallel.For(0, height, y =>
        {
            var row = y * width;
            for (var i = row; i < row + width; i++)
            {
                var p = pixels[i];
                var a = p >> 24;
                if (a == 0) continue;
                if (a == 255)
                {
                    pixels[i] = 0xFF000000 | (uint)curve[p >> 16 & 255] << 16 | (uint)curve[p >> 8 & 255] << 8 | curve[p & 255];
                    continue;
                }
                // Premultiplied: the curve is for the colour itself, so take the opacity out and put it back.
                uint Channel(int shift)
                {
                    var straight = Math.Min(255, ((p >> shift & 255) * 255 + a / 2) / a);
                    return (curve[straight] * a + 127) / 255;
                }
                pixels[i] = a << 24 | Channel(16) << 16 | Channel(8) << 8 | Channel(0);
            }
        });

        var result = BitmapSource.Create(width, height, image.DpiX, image.DpiY, PixelFormats.Pbgra32, null, pixels, width * 4);
        result.Freeze();
        return result;
    }
}
