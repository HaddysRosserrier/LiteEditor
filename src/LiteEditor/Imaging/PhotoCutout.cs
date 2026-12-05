using System.Collections.Immutable;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace LiteEditor.Imaging;

/// <summary>Colour poured over part of a photo. The mask says how strongly each photo pixel is covered.</summary>
public sealed record PhotoPaint(Color Color, PhotoMask Mask);

/// <summary>
/// The part of a photo that is shown: a crop area in photo pixels and, optionally, a mask and
/// colour painted over it. The photo itself is not changed, so all of it can be undone or adjusted at any time.
/// </summary>
public sealed class PhotoCutout(BitmapSource source, Int32Rect area, PhotoMask? mask, ImmutableList<PhotoPaint>? paints = null)
{
    private readonly object _lock = new();

    // Weak, so that only cut-outs in use take up memory and not every one in the undo history.
    private WeakReference<BitmapSource>? _image;

    public Int32Rect Area { get; } = area;
    public PhotoMask? Mask { get; } = mask;
    public ImmutableList<PhotoPaint> Paints { get; } = paints ?? [];

    /// <summary>The cut photo at full resolution. Works on any thread.</summary>
    public BitmapSource Image
    {
        get
        {
            lock (_lock)
            {
                if (_image != null && _image.TryGetTarget(out var image)) return image;
                image = Create();
                _image = new WeakReference<BitmapSource>(image);
                return image;
            }
        }
    }

    private BitmapSource Create()
    {
        var (width, height) = (Area.Width, Area.Height);
        var pixels = new uint[width * height];
        source.CopyPixels(Area, pixels, width * 4, 0);
        Paint(pixels, Area, source.PixelWidth, Paints);

        if (Mask?.ToAlpha() is { } alpha)
        {
            Parallel.For(0, height, y =>
            {
                var maskRow = (Area.Y + y) * source.PixelWidth + Area.X;
                for (var x = 0; x < width; x++)
                {
                    var a = alpha[maskRow + x];
                    if (a != 255) pixels[y * width + x] = Fade(pixels[y * width + x], a);
                }
            });
        }

        var image = BitmapSource.Create(width, height, 96, 96, PixelFormats.Pbgra32, null, pixels, width * 4);
        image.Freeze();
        return image;
    }

    /// <summary>The whole photo with its paint, but without crop or mask.</summary>
    public static uint[] ReadPainted(BitmapSource source, IReadOnlyList<PhotoPaint> paints)
    {
        var (width, height) = (source.PixelWidth, source.PixelHeight);
        var pixels = new uint[width * height];
        source.CopyPixels(pixels, width * 4, 0);
        Paint(pixels, new Int32Rect(0, 0, width, height), width, paints);
        return pixels;
    }

    /// <summary>Paints over pixels that were copied from <paramref name="region"/> of a photo.</summary>
    private static void Paint(uint[] pixels, Int32Rect region, int photoWidth, IReadOnlyList<PhotoPaint> paints)
    {
        foreach (var paint in paints)
        {
            var alpha = paint.Mask.ToAlpha();
            var color = paint.Color;
            Parallel.For(0, region.Height, y =>
            {
                var maskRow = (region.Y + y) * photoWidth + region.X;
                for (var x = 0; x < region.Width; x++)
                {
                    var a = (alpha[maskRow + x] * color.A + 127) / 255;
                    if (a != 0) pixels[y * region.Width + x] = Over(pixels[y * region.Width + x], color, a);
                }
            });
        }
    }

    /// <summary>A colour with the given opacity on top of a premultiplied pixel.</summary>
    private static uint Over(uint pixel, Color color, int alpha)
    {
        var keep = 255 - alpha;
        uint Channel(int shift, int value) => (uint)((value * alpha + (int)(pixel >> shift & 255) * keep + 127) / 255) << shift;
        return Channel(0, color.B) | Channel(8, color.G) | Channel(16, color.R) | Channel(24, 255);
    }

    /// <summary>Multiplies all four channels, which is how premultiplied pixels become more transparent.</summary>
    private static uint Fade(uint pixel, uint alpha)
    {
        if (alpha == 0) return 0;
        var result = 0u;
        for (var shift = 0; shift < 32; shift += 8)
            result |= ((pixel >> shift & 255) * alpha + 127) / 255 << shift;
        return result;
    }
}
