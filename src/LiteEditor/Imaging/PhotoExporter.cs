using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LiteEditor.Models;
using SkiaSharp;

namespace LiteEditor.Imaging;

public enum ExportFormat { Png, Jpeg, WebP, Tiff, Bmp }

public sealed record ExportFormatInfo(
    ExportFormat Format, string Name, string Description, string[] Extensions, bool Transparency, int MaxSide)
{
    public static IReadOnlyList<ExportFormatInfo> All { get; } =
    [
        new(ExportFormat.Png, "PNG", "Lossless. Keeps every pixel exactly, including transparency.", [".png"], true, int.MaxValue),
        new(ExportFormat.Jpeg, "JPEG", "Opens everywhere. Slightly lossy, but keeps full colour detail.", [".jpg", ".jpeg"], false, 65535),
        new(ExportFormat.WebP, "WebP (lossless)", "Lossless, and usually smaller than PNG.", [".webp"], true, 16383),
        new(ExportFormat.Tiff, "TIFF", "Lossless. Good for printing and other editors.", [".tif", ".tiff"], true, int.MaxValue),
        new(ExportFormat.Bmp, "BMP", "Uncompressed. Makes very large files.", [".bmp"], false, int.MaxValue),
    ];

    public static ExportFormatInfo For(ExportFormat format) => All.First(f => f.Format == format);

    public override string ToString() => Name;
}

public sealed record ExportOptions(ExportFormat Format, double Scale = 1, int JpegQuality = 100);

public static class PhotoExporter
{
    public static void Export(CanvasState state, ExportOptions options, string path) =>
        AtomicFile.Write(path, stream => Export(state, options, stream));

    public static void Export(CanvasState state, ExportOptions options, Stream stream)
    {
        var format = ExportFormatInfo.For(options.Format);
        var (width, height) = CanvasRenderer.OutputSize(state, options.Scale);
        if (Math.Max(width, height) > format.MaxSide)
            throw new NotSupportedException($"{format.Name} files can be at most {format.MaxSide} pixels on each side.");

        Encode(CanvasRenderer.Render(state, options.Scale, opaque: !format.Transparency), options, stream);
    }

    public static void Encode(BitmapSource bitmap, ExportOptions options, Stream stream)
    {
        switch (options.Format)
        {
            case ExportFormat.Tiff:
                EncodeWithWindows(new TiffBitmapEncoder { Compression = TiffCompressOption.Lzw }, PixelFormats.Bgra32);
                break;
            case ExportFormat.Bmp:
                EncodeWithWindows(new BmpBitmapEncoder(), PixelFormats.Bgr24);
                break;
            default:
                EncodeWithSkia(bitmap, options, stream);
                break;
        }

        void EncodeWithWindows(BitmapEncoder encoder, PixelFormat format)
        {
            encoder.Frames.Add(BitmapFrame.Create(new FormatConvertedBitmap(bitmap, format, null, 0)));
            encoder.Save(stream);
        }
    }

    private static void EncodeWithSkia(BitmapSource bitmap, ExportOptions options, Stream stream)
    {
        if (bitmap.Format != PixelFormats.Pbgra32)
            bitmap = new FormatConvertedBitmap(bitmap, PixelFormats.Pbgra32, null, 0);

        using var srgb = SKColorSpace.CreateSrgb();
        var info = new SKImageInfo(bitmap.PixelWidth, bitmap.PixelHeight, SKColorType.Bgra8888, SKAlphaType.Premul, srgb);
        using var pixels = new SKBitmap(info);
        bitmap.CopyPixels(Int32Rect.Empty, pixels.GetPixels(), checked((int)pixels.ByteCount), pixels.RowBytes);

        // Leaving out an unused alpha channel makes smaller files that more programs accept.
        if (IsOpaque(pixels.GetPixelSpan())) info = info.WithAlphaType(SKAlphaType.Opaque);
        using var pixmap = new SKPixmap(info, pixels.GetPixels(), pixels.RowBytes);

        var ok = options.Format switch
        {
            ExportFormat.Png => pixmap.Encode(stream, SKPngEncoderOptions.Default),
            // 4:4:4 keeps colour at full resolution; the usual 4:2:0 blurs it even at quality 100.
            ExportFormat.Jpeg => pixmap.Encode(stream, new SKJpegEncoderOptions(
                options.JpegQuality, SKJpegEncoderDownsample.Downsample444, SKJpegEncoderAlphaOption.Ignore)),
            // In lossless mode the number is compression effort, not quality.
            ExportFormat.WebP => pixmap.Encode(stream, new SKWebpEncoderOptions(SKWebpEncoderCompression.Lossless, 75)),
            _ => throw new ArgumentOutOfRangeException(nameof(options)),
        };
        if (!ok) throw new IOException("The image could not be encoded.");
    }

    private static bool IsOpaque(ReadOnlySpan<byte> bgra)
    {
        for (var i = 3; i < bgra.Length; i += 4)
            if (bgra[i] != 255) return false;
        return true;
    }
}
