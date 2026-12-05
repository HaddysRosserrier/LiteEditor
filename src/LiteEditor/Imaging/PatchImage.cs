using System.IO;
using System.Runtime.InteropServices;
using SkiaSharp;

namespace LiteEditor.Imaging;

/// <summary>Compresses brushed pixels as PNG, and back. Pixels are premultiplied BGRA, as WPF's Pbgra32.</summary>
internal static class PatchImage
{
    public static byte[] Encode(uint[] pixels, int width, int height)
    {
        var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
        var pin = GCHandle.Alloc(pixels, GCHandleType.Pinned);
        try
        {
            using var pixmap = new SKPixmap(info, pin.AddrOfPinnedObject(), width * 4);
            using var stream = new MemoryStream();
            if (!pixmap.Encode(stream, new SKPngEncoderOptions(SKPngEncoderFilterFlags.AllFilters, 3)))
                throw new IOException("The brushed pixels could not be encoded.");
            return stream.ToArray();
        }
        finally
        {
            pin.Free();
        }
    }

    /// <exception cref="InvalidDataException">The data is not an image of the expected size.</exception>
    public static uint[] Decode(byte[] png, int width, int height)
    {
        using var data = SKData.CreateCopy(png);
        using var codec = SKCodec.Create(data);
        if (codec == null || codec.Info.Width != width || codec.Info.Height != height)
            throw new InvalidDataException("brushed pixels in the canvas file are damaged");

        var pixels = new uint[width * height];
        var pin = GCHandle.Alloc(pixels, GCHandleType.Pinned);
        try
        {
            var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
            if (codec.GetPixels(info, pin.AddrOfPinnedObject()) != SKCodecResult.Success)
                throw new InvalidDataException("brushed pixels in the canvas file are damaged");
            return pixels;
        }
        finally
        {
            pin.Free();
        }
    }
}
