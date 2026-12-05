using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using SkiaSharp;

namespace LiteEditor.Imaging;

/// <summary>
/// Which parts of a photo have been cut away: one opacity value per photo pixel. Kept compressed,
/// because every undo step can hold one and a plain mask is as many bytes as the photo has pixels.
/// </summary>
public sealed class PhotoMask
{
    private const int GridSide = 256;

    // A coarse map for finding out quickly whether the mouse is over a visible part.
    private readonly bool[] _visible;
    private readonly int _cell;
    private readonly int _gridWidth;

    private PhotoMask(byte[] alpha, int width, int height, byte[] png)
    {
        (Width, Height, Png) = (width, height, png);
        _cell = (Math.Max(width, height) + GridSide - 1) / GridSide;
        _gridWidth = (width + _cell - 1) / _cell;
        _visible = new bool[_gridWidth * ((height + _cell - 1) / _cell)];
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
                if (alpha[y * width + x] >= 128) _visible[y / _cell * _gridWidth + x / _cell] = true;
    }

    public int Width { get; }
    public int Height { get; }

    /// <summary>The mask as a greyscale PNG, white where the photo is visible.</summary>
    public byte[] Png { get; }

    public static PhotoMask FromAlpha(byte[] alpha, int width, int height)
    {
        var info = new SKImageInfo(width, height, SKColorType.Gray8, SKAlphaType.Opaque);
        var pin = GCHandle.Alloc(alpha, GCHandleType.Pinned);
        try
        {
            using var pixmap = new SKPixmap(info, pin.AddrOfPinnedObject(), width);
            using var stream = new MemoryStream();
            // Masks are mostly flat, so the fastest compression already shrinks them to almost nothing.
            if (!pixmap.Encode(stream, new SKPngEncoderOptions(SKPngEncoderFilterFlags.Up, 1)))
                throw new IOException("The mask could not be encoded.");
            return new PhotoMask(alpha, width, height, stream.ToArray());
        }
        finally
        {
            pin.Free();
        }
    }

    /// <exception cref="InvalidDataException">The data is not a mask of the expected size.</exception>
    public static PhotoMask FromPng(byte[] png, int width, int height) =>
        new(Decode(png, width, height), width, height, png);

    public byte[] ToAlpha() => Decode(Png, Width, Height);

    /// <summary>Approximate, to within a few pixels on large photos.</summary>
    public bool IsVisible(int x, int y) =>
        x >= 0 && y >= 0 && x < Width && y < Height && _visible[y / _cell * _gridWidth + x / _cell];

    /// <summary>The smallest area that holds everything visible inside <paramref name="area"/>.</summary>
    public Int32Rect FindVisibleBounds(Int32Rect area)
    {
        var alpha = ToAlpha();
        int left = int.MaxValue, top = int.MaxValue, right = -1, bottom = -1;
        for (var y = area.Y; y < area.Y + area.Height; y++)
            for (var x = area.X; x < area.X + area.Width; x++)
            {
                if (alpha[y * Width + x] == 0) continue;
                (left, right) = (Math.Min(left, x), Math.Max(right, x));
                (top, bottom) = (Math.Min(top, y), Math.Max(bottom, y));
            }
        return right < 0 ? area : new Int32Rect(left, top, right - left + 1, bottom - top + 1);
    }

    private static byte[] Decode(byte[] png, int width, int height)
    {
        using var data = SKData.CreateCopy(png);
        using var codec = SKCodec.Create(data);
        if (codec == null || codec.Info.Width != width || codec.Info.Height != height)
            throw new InvalidDataException("a cut-out in the canvas file is damaged");

        var alpha = new byte[width * height];
        var pin = GCHandle.Alloc(alpha, GCHandleType.Pinned);
        try
        {
            var info = new SKImageInfo(width, height, SKColorType.Gray8, SKAlphaType.Opaque);
            if (codec.GetPixels(info, pin.AddrOfPinnedObject()) != SKCodecResult.Success)
                throw new InvalidDataException("a cut-out in the canvas file is damaged");
            return alpha;
        }
        finally
        {
            pin.Free();
        }
    }
}
