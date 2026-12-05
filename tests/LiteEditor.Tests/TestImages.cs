using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LiteEditor.Imaging;

namespace LiteEditor.Tests;

internal static class TestImages
{
    /// <summary>Random opaque pixels: the hardest case for spotting any resampling or compression.</summary>
    public static BitmapSource Noise(int width, int height, int seed = 1)
    {
        var pixels = new uint[width * height];
        var random = new Random(seed);
        for (var i = 0; i < pixels.Length; i++) pixels[i] = 0xFF000000 | (uint)random.Next(0x1000000);
        return FromPixels(pixels, width, height);
    }

    public static LoadedPhoto NoisePhoto(int width, int height, int seed = 1) => new("noise", Noise(width, height, seed));

    public static BitmapSource FromPixels(uint[] pixels, int width, int height)
    {
        var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Pbgra32, null, pixels, width * 4);
        bitmap.Freeze();
        return bitmap;
    }

    public static uint[] Pixels(BitmapSource source)
    {
        if (source.Format != PixelFormats.Pbgra32) source = new FormatConvertedBitmap(source, PixelFormats.Pbgra32, null, 0);
        var pixels = new uint[source.PixelWidth * source.PixelHeight];
        source.CopyPixels(pixels, source.PixelWidth * 4, 0);
        return pixels;
    }

    public static uint[] Crop(BitmapSource source, int x, int y, int width, int height) =>
        Pixels(new CroppedBitmap(source, new Int32Rect(x, y, width, height)));

    /// <summary>Builds a new image by looking up, for each pixel, where it comes from in the old one.</summary>
    public static uint[] Rearrange(uint[] old, int oldWidth, int width, int height, Func<int, int, (int X, int Y)> from)
    {
        var result = new uint[width * height];
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var (ox, oy) = from(x, y);
                result[y * width + x] = old[oy * oldWidth + ox];
            }
        return result;
    }

    public static int MaxChannelDifference(uint[] a, uint[] b)
    {
        Assert.Equal(a.Length, b.Length);
        var worst = 0;
        for (var i = 0; i < a.Length; i++)
            for (var shift = 0; shift < 32; shift += 8)
                worst = Math.Max(worst, Math.Abs((int)(a[i] >> shift & 255) - (int)(b[i] >> shift & 255)));
        return worst;
    }
}
