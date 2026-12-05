using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LiteEditor.Imaging;
using LiteEditor.Models;
using SkiaSharp;
using static LiteEditor.Tests.TestImages;

namespace LiteEditor.Tests;

/// <summary>Checks that photos come out of the editor as good as they went in.</summary>
public class QualityTests
{
    private static BitmapSource ExportAndReload(CanvasState state, ExportOptions options)
    {
        using var stream = new MemoryStream();
        PhotoExporter.Export(state, options, stream);
        return PhotoLoader.Decode(stream.ToArray());
    }

    [Theory]
    [InlineData(ExportFormat.Png)]
    [InlineData(ExportFormat.WebP)]
    [InlineData(ExportFormat.Tiff)]
    [InlineData(ExportFormat.Bmp)]
    public void Opened_photo_exports_pixel_for_pixel(ExportFormat format)
    {
        var photo = NoisePhoto(643, 427);
        var result = ExportAndReload(CanvasDocument.FromPhoto(photo).State, new ExportOptions(format));

        Assert.Equal((643, 427), (result.PixelWidth, result.PixelHeight));
        Assert.Equal(Pixels(photo.Source), Pixels(result));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Quarter_turns_lose_nothing(int turns)
    {
        const int w = 301, h = 200;
        var photo = NoisePhoto(w, h);
        var document = CanvasDocument.FromPhoto(photo);
        for (var i = 0; i < turns; i++) document.RotateQuarter(clockwise: true);

        var expected = turns switch
        {
            1 => Rearrange(Pixels(photo.Source), w, h, w, (x, y) => (y, h - 1 - x)),
            2 => Rearrange(Pixels(photo.Source), w, w, h, (x, y) => (w - 1 - x, h - 1 - y)),
            _ => Rearrange(Pixels(photo.Source), w, h, w, (x, y) => (w - 1 - y, x)),
        };
        Assert.Equal(expected, Pixels(ExportAndReload(document.State, new ExportOptions(ExportFormat.Png))));
    }

    [Fact]
    public void Rotating_and_resizing_back_restores_the_original()
    {
        var photo = NoisePhoto(320, 240);
        var document = CanvasDocument.FromPhoto(photo);
        document.LayerRotation = 33.3;
        document.LayerWidth = 20;
        document.LayerRotation = 0;
        document.LayerWidth = 320;

        Assert.Equal(Pixels(photo.Source), Pixels(CanvasRenderer.Render(document.State, 1)));
    }

    [Fact]
    public void Full_detail_export_restores_photos_that_were_shrunk_to_fit()
    {
        var photo = NoisePhoto(800, 600);
        var document = new CanvasDocument("c", CanvasState.Blank(200, 200));
        document.AddPhotos([photo]);

        var scale = CanvasRenderer.FullDetailScale(document.State, out var limited);
        var result = CanvasRenderer.Render(document.State, scale);

        Assert.False(limited);
        Assert.Equal(4, scale, 6);
        Assert.Equal((800, 800), (result.PixelWidth, result.PixelHeight));
        Assert.Equal(Pixels(photo.Source), Crop(result, 0, 100, 800, 600));
    }

    [Fact]
    public void Full_detail_scale_is_limited_for_tiny_photos()
    {
        var document = new CanvasDocument("c", CanvasState.Blank(1920, 1080));
        document.AddPhotos([NoisePhoto(2000, 1000)]);
        document.LayerWidth = 16;

        var scale = CanvasRenderer.FullDetailScale(document.State, out var limited);
        var (w, h) = CanvasRenderer.OutputSize(document.State, scale);

        Assert.True(limited);
        Assert.True(w <= 16000 && h <= 16000 && (long)w * h <= 121_000_000);
    }

    [Fact]
    public void Jpeg_keeps_colour_at_full_resolution()
    {
        // One-pixel red and blue stripes turn purple if colour is stored at reduced resolution.
        var stripes = new uint[64 * 64];
        for (var i = 0; i < stripes.Length; i++) stripes[i] = i % 2 == 0 ? 0xFFFF0000 : 0xFF0000FF;
        var document = CanvasDocument.FromPhoto(new LoadedPhoto("stripes", FromPixels(stripes, 64, 64)));

        var result = Pixels(ExportAndReload(document.State, new ExportOptions(ExportFormat.Jpeg)));
        Assert.InRange(MaxChannelDifference(stripes, result), 0, 6);
    }

    [Theory]
    [InlineData(ExportFormat.Png)]
    [InlineData(ExportFormat.WebP)]
    [InlineData(ExportFormat.Tiff)]
    public void Transparency_survives(ExportFormat format)
    {
        uint[] pixels = [0x00000000, 0xFFFF0000, 0x80800000, 0x40004000];
        var document = CanvasDocument.FromPhoto(new LoadedPhoto("alpha", FromPixels(pixels, 2, 2)));
        Assert.InRange(MaxChannelDifference(pixels, Pixels(ExportAndReload(document.State, new ExportOptions(format)))), 0, 1);
    }

    [Theory]
    [InlineData(ExportFormat.Jpeg)]
    [InlineData(ExportFormat.Bmp)]
    public void Transparency_becomes_white_where_unsupported(ExportFormat format)
    {
        var document = CanvasDocument.FromPhoto(new LoadedPhoto("clear", FromPixels(new uint[256], 16, 16)));
        Assert.All(Pixels(ExportAndReload(document.State, new ExportOptions(format))), p => Assert.Equal(0xFFFFFFFF, p));
    }

    [Theory]
    [InlineData(1), InlineData(2), InlineData(3), InlineData(4)]
    [InlineData(5), InlineData(6), InlineData(7), InlineData(8)]
    public void Camera_orientation_is_applied(int orientation)
    {
        const int w = 48, h = 32;
        var stored = new uint[w * h];
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
                stored[y * w + x] = (x < 24, y < 16) switch
                {
                    (true, true) => 0xFFFF0000,
                    (false, true) => 0xFF00FF00,
                    (true, false) => 0xFF0000FF,
                    _ => 0xFFFFFFFF,
                };

        using var stream = new MemoryStream();
        PhotoExporter.Encode(FromPixels(stored, w, h), new ExportOptions(ExportFormat.Jpeg), stream);
        var result = PhotoLoader.Decode(WithExifOrientation(stream.ToArray(), (byte)orientation));

        // What the EXIF standard says each value means.
        Func<int, int, (int, int)> from = orientation switch
        {
            1 => (x, y) => (x, y),
            2 => (x, y) => (w - 1 - x, y),
            3 => (x, y) => (w - 1 - x, h - 1 - y),
            4 => (x, y) => (x, h - 1 - y),
            5 => (x, y) => (y, x),
            6 => (x, y) => (y, h - 1 - x),
            7 => (x, y) => (w - 1 - y, h - 1 - x),
            _ => (x, y) => (w - 1 - y, x),
        };
        var (uw, uh) = orientation >= 5 ? (h, w) : (w, h);
        Assert.Equal((uw, uh), (result.PixelWidth, result.PixelHeight));
        Assert.InRange(MaxChannelDifference(Rearrange(stored, w, uw, uh, from), Pixels(result)), 0, 6);
    }

    private static byte[] WithExifOrientation(byte[] jpeg, byte orientation)
    {
        byte[] exif =
        [
            0xFF, 0xE1, 0, 34, (byte)'E', (byte)'x', (byte)'i', (byte)'f', 0, 0,
            (byte)'M', (byte)'M', 0, 42, 0, 0, 0, 8, // big-endian TIFF header
            0, 1, 0x01, 0x12, 0, 3, 0, 0, 0, 1, 0, orientation, 0, 0, // one tag: orientation
            0, 0, 0, 0,
        ];
        return [.. jpeg[..2], .. exif, .. jpeg[2..]];
    }

    [Fact]
    public void Tiff_orientation_is_applied()
    {
        var metadata = new BitmapMetadata("tiff");
        metadata.SetQuery("/ifd/{ushort=274}", (ushort)6);
        var image = Noise(30, 20);
        var encoder = new TiffBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image, null, metadata, null));
        using var stream = new MemoryStream();
        encoder.Save(stream);

        var expected = Rearrange(Pixels(image), 30, 20, 30, (x, y) => (y, 19 - x));
        Assert.Equal(expected, Pixels(PhotoLoader.Decode(stream.ToArray())));
    }

    [Fact]
    public void Wide_gamut_photos_are_converted_to_srgb()
    {
        using var p3 = SKColorSpace.CreateRgb(SKColorSpaceTransferFn.Srgb, SKColorSpaceXyz.DisplayP3);
        using var bitmap = new SKBitmap(new SKImageInfo(4, 4, SKColorType.Bgra8888, SKAlphaType.Opaque, p3));
        for (var i = 0; i < 16; i++) System.Runtime.InteropServices.Marshal.WriteInt32(bitmap.GetPixels(), i * 4, unchecked((int)0xFF64B464));
        using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);

        // Display P3 (100, 180, 100) is about sRGB (65, 182, 90).
        var p = Pixels(PhotoLoader.Decode(png.ToArray()))[0];
        Assert.InRange((int)(p >> 16 & 255), 60, 85);
        Assert.InRange((int)(p >> 8 & 255), 178, 186);
    }

    [Fact]
    public void Failed_export_leaves_the_existing_file_alone()
    {
        var folder = Directory.CreateTempSubdirectory("LiteEditorTests");
        try
        {
            var path = Path.Combine(folder.FullName, "photo.webp");
            File.WriteAllText(path, "precious");
            var state = CanvasState.Blank(16000, 10);

            Assert.Throws<NotSupportedException>(() =>
                PhotoExporter.Export(state, new ExportOptions(ExportFormat.WebP, Scale: 2), path));
            Assert.Equal("precious", File.ReadAllText(path));
            Assert.Single(folder.GetFiles());

            PhotoExporter.Export(state, new ExportOptions(ExportFormat.WebP), path);
            Assert.Equal(16000, PhotoLoader.Load(path).Source.PixelWidth);
            Assert.Single(folder.GetFiles());
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void Other_programs_receive_the_rotated_photo_at_full_resolution()
    {
        var photo = Noise(400, 200);
        var layer = new PhotoLayer("p", photo, new Point(50, 50), new Size(40, 20), Rotation: 90);
        var data = new DataObject(new PhotoClipboard.CopiedPhoto(layer, "token"));

        var received = PhotoClipboard.ReadImage(data)!;
        Assert.Equal(Rearrange(Pixels(photo), 400, 200, 400, (x, y) => (y, 199 - x)), Pixels(received));
    }

    [Fact]
    public void Damaged_files_are_reported()
    {
        Assert.ThrowsAny<Exception>(() => PhotoLoader.Decode([1, 2, 3, 4]));
        Assert.ThrowsAny<Exception>(() => PhotoLoader.Decode([]));
    }
}
