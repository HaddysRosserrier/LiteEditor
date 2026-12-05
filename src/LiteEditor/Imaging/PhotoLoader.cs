using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SkiaSharp;

namespace LiteEditor.Imaging;

/// <param name="Original">The encoded file, kept when it can be decoded the same way on any computer.</param>
public sealed record LoadedPhoto(string Name, BitmapSource Source, byte[]? Original = null);

/// <summary>
/// Decodes photos at full resolution, upright (EXIF orientation applied) and converted to sRGB.
/// The results are frozen, so they can be used from any thread.
/// </summary>
public static class PhotoLoader
{
    public const string Patterns =
        "*.jpg;*.jpeg;*.jfif;*.png;*.webp;*.tif;*.tiff;*.bmp;*.gif;*.ico;*.heic;*.heif;*.avif";

    public static LoadedPhoto Load(string path) => Load(Path.GetFileNameWithoutExtension(path), File.ReadAllBytes(path));

    public static LoadedPhoto Load(string name, byte[] bytes) => DecodeWithSkia(bytes) is { } source
        ? new LoadedPhoto(name, source, bytes)
        : new LoadedPhoto(name, DecodeWithWindows(bytes));

    public static BitmapSource Decode(byte[] bytes) => DecodeWithSkia(bytes) ?? DecodeWithWindows(bytes);

    private static BitmapSource? DecodeWithSkia(byte[] bytes)
    {
        using var data = SKData.CreateCopy(bytes);
        using var codec = SKCodec.Create(data);
        if (codec == null) return null;

        using var srgb = SKColorSpace.CreateSrgb();
        var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Bgra8888, SKAlphaType.Premul, srgb);
        using var bitmap = new SKBitmap(info);

        // IncompleteInput means a truncated file: keep the part that could be read.
        if (codec.GetPixels(info, bitmap.GetPixels()) is not (SKCodecResult.Success or SKCodecResult.IncompleteInput))
            return null;

        var source = BitmapSource.Create(info.Width, info.Height, 96, 96, PixelFormats.Pbgra32, null,
            bitmap.GetPixels(), checked((int)bitmap.ByteCount), bitmap.RowBytes);
        return Upright(source, (int)codec.EncodedOrigin);
    }

    /// <summary>Handles formats Skia cannot read: TIFF, and HEIC or AVIF when Windows has the codec.</summary>
    private static BitmapSource DecodeWithWindows(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes);
        var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];

        var orientation = 1;
        if (frame.Decoder is TiffBitmapDecoder && frame.Metadata is BitmapMetadata metadata
            && metadata.GetQuery("/ifd/{ushort=274}") is ushort value)
            orientation = value;

        return Upright(new FormatConvertedBitmap(frame, PixelFormats.Pbgra32, null, 0), orientation);
    }

    /// <summary>Applies an EXIF orientation (1-8) and freezes the result.</summary>
    private static BitmapSource Upright(BitmapSource source, int orientation)
    {
        // Mirror left-right first, then turn clockwise.
        var (mirror, degrees) = orientation switch
        {
            2 => (true, 0),
            3 => (false, 180),
            4 => (true, 180),
            5 => (true, 270),
            6 => (false, 90),
            7 => (true, 90),
            8 => (false, 270),
            _ => (false, 0),
        };
        if (mirror) source = new TransformedBitmap(source, new ScaleTransform(-1, 1));
        if (degrees != 0) source = new TransformedBitmap(source, new RotateTransform(degrees));
        return Materialize(source);
    }

    /// <summary>Copies a lazily evaluated bitmap into memory and freezes it.</summary>
    internal static BitmapSource Materialize(BitmapSource source)
    {
        var copy = new CachedBitmap(source, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        copy.Freeze();
        return copy;
    }
}
