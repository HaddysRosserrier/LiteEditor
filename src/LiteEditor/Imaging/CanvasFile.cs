using System.Collections.Immutable;
using System.IO;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LiteEditor.Models;

namespace LiteEditor.Imaging;

/// <summary>
/// Saves and reopens canvases. A .lite file is a ZIP holding canvas.json (the layout) and the
/// photos, each stored once, as the original file where possible and as lossless PNG otherwise.
/// </summary>
public static class CanvasFile
{
    public const string Extension = ".lite";
    public const string Filter = "LiteEditor canvas|*" + Extension;

    // Version 2 added crops and cut-outs, version 3 boxes, version 4 drawings and paint, version 5
    // hidden layers and mask layers, version 6 pixels changed with the smudge and clone brush, and
    // version 7 thought and shout bubbles, dashed outlines and curved tails, and version 8 mirrored
    // photos and drawings and outlined or shadowed text, and version 9 shout boxes and bent or
    // gradient text, and version 10 pen lines, brush strokes and filled areas that blend from one
    // colour to another, and version 11 photo brightness and contrast, and version 12 the eraser
    // rubbing out parts of drawings.
    // Each canvas is written as the lowest version that can hold it, so that older copies can open as
    // much as possible.
    private const int CurrentVersion = 12;
    private const string LayoutEntry = "canvas.json";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) },
    };

    // Photos without an original file only need compressing the first time they are saved.
    private static readonly ConditionalWeakTable<BitmapSource, byte[]> EncodedPhotos = [];

    private sealed record Layout(
        int Version, int Width, int Height, string Background,
        double[] VerticalGuides, double[] HorizontalGuides, PhotoEntry[] Photos,
        BoxEntry[]? Boxes = null, DrawingEntry[]? Drawings = null);

    private sealed record PhotoEntry(
        string Name, string File, double CenterX, double CenterY, double Width, double Height, double Rotation,
        Crop? Crop = null, string? Mask = null, PaintEntry[]? Paints = null, bool? Hidden = null, bool? MirroredX = null, bool? MirroredY = null,
        int? Brightness = null, int? Contrast = null);

    private sealed record PaintEntry(string Color, string Mask);

    /// <param name="Index">Position among all layers, counted from the back.</param>
    private sealed record BoxEntry(
        int Index, string Name, double CenterX, double CenterY, double Width, double Height, double Rotation, BoxShape Shape,
        string Text, string Font, double FontSize, bool Bold, bool Italic, TextAlignment Alignment, string TextColor,
        string Fill, string Outline, double OutlineWidth, double TailX, double TailY, bool? Hidden = null,
        bool? Dashed = null, bool? CurvedTail = null,
        string? TextOutline = null, double? TextOutlineWidth = null, string? ShadowColor = null, double? ShadowDistance = null,
        TextWarp? Warp = null, double? WarpAmount = null, string? TextColor2 = null);

    /// <param name="Index">Position among all layers, counted from the back.</param>
    private sealed record DrawingEntry(
        int Index, string Name, double CenterX, double CenterY, double Width, double Height, double Rotation,
        double OriginX, double OriginY, double BaseWidth, double BaseHeight, StrokeEntry[] Strokes, FillEntry[] Fills,
        bool? Hidden = null, bool? Mask = null, bool? MirroredX = null, bool? MirroredY = null, EraseEntry[]? Erasures = null);

    /// <param name="Points">x and y of each point, one after the other.</param>
    /// <param name="Strokes">How many of the drawing's first lines it erases from.</param>
    /// <param name="Fills">How many of the drawing's first fills it erases from.</param>
    private sealed record EraseEntry(double Width, double[] Points, int Strokes, int Fills);

    /// <param name="Points">x and y of each point, one after the other.</param>
    /// <param name="Color2">The colour the line blends to by its end, if it has one.</param>
    private sealed record StrokeEntry(string Color, double Width, double[] Points, string? Color2 = null);

    /// <param name="Patch">True for brushed pixels: then Mask is a colour image and Color is not used.</param>
    /// <param name="Color2">For a gradient, the colour it ends in.</param>
    /// <param name="GradientLine">For a gradient, x and y of where it starts and ends.</param>
    private sealed record FillEntry(string Color, string Mask, int MaskWidth, int MaskHeight, double X, double Y, double Width, double Height,
        bool? Patch = null, string? Color2 = null, double[]? GradientLine = null);

    private sealed record Crop(int X, int Y, int Width, int Height);

    public static bool IsCanvasFile(string path) =>
        Path.GetExtension(path).Equals(Extension, StringComparison.OrdinalIgnoreCase);

    public static void Save(CanvasState state, string path) => AtomicFile.Write(path, stream => Save(state, stream));

    public static void Save(CanvasState state, Stream stream)
    {
        using var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true);
        var files = new Dictionary<BitmapSource, string>();
        var masks = new Dictionary<PhotoMask, string>();
        var photos = new List<PhotoEntry>();

        var boxes = state.Layers.OfType<BoxLayer>().Select(b => new BoxEntry(
            state.Layers.IndexOf(b), b.Name, b.Center.X, b.Center.Y, b.Size.Width, b.Size.Height, b.Rotation, b.Shape,
            b.Text, b.Font, b.FontSize, b.Bold, b.Italic, b.Alignment, b.TextColor.ToString(),
            b.Fill.ToString(), b.Outline.ToString(), b.OutlineWidth, b.Tail.X, b.Tail.Y, HiddenEntry(b),
            b.Dashed ? true : null, b.CurvedTail ? true : null,
            b.TextOutlineWidth > 0 ? b.TextOutline.ToString() : null, b.TextOutlineWidth > 0 ? b.TextOutlineWidth : null,
            b.ShadowDistance > 0 ? b.ShadowColor.ToString() : null, b.ShadowDistance > 0 ? b.ShadowDistance : null,
            b.Warp != TextWarp.None ? b.Warp : null, b.Warp != TextWarp.None ? b.WarpAmount : null,
            b.TextGradient ? b.TextColor2.ToString() : null)).ToArray();

        string AddMask(PhotoMask m)
        {
            if (masks.TryGetValue(m, out var name)) return name;
            name = $"masks/{masks.Count + 1}.png";
            masks.Add(m, name);
            using var entry = zip.CreateEntry(name, CompressionLevel.NoCompression).Open();
            entry.Write(m.Png);
            return name;
        }

        var patches = 0;
        string AddPatch(ImagePatch p)
        {
            var name = $"patches/{++patches}.png";
            using var entry = zip.CreateEntry(name, CompressionLevel.NoCompression).Open();
            entry.Write(p.Png);
            return name;
        }

        var drawings = state.Layers.OfType<DrawingLayer>().Select(d => new DrawingEntry(
            state.Layers.IndexOf(d), d.Name, d.Center.X, d.Center.Y, d.Size.Width, d.Size.Height, d.Rotation,
            d.Origin.X, d.Origin.Y, d.BaseSize.Width, d.BaseSize.Height,
            [.. d.Strokes.Select(s => new StrokeEntry(s.Color.ToString(), s.Width, [.. s.Points.SelectMany(p => new[] { p.X, p.Y })], s.Color2?.ToString()))],
            [.. d.Fills.Select(f => f switch
            {
                AreaFill fill => new FillEntry(fill.Color.ToString(), AddMask(fill.Mask), fill.Mask.Width, fill.Mask.Height,
                    f.Area.X, f.Area.Y, f.Area.Width, f.Area.Height, null, fill.Gradient?.Color.ToString(),
                    fill.Gradient is { } g ? [g.From.X, g.From.Y, g.To.X, g.To.Y] : null),
                ImagePatch patch => new FillEntry("#00000000", AddPatch(patch), patch.PixelWidth, patch.PixelHeight,
                    f.Area.X, f.Area.Y, f.Area.Width, f.Area.Height, true),
                _ => throw new NotSupportedException(),
            })],
            HiddenEntry(d), d.IsMask ? true : null, d.MirroredX ? true : null, d.MirroredY ? true : null,
            d.Erasures.IsEmpty ? null : [.. d.Erasures.Select(e => new EraseEntry(e.Width, [.. e.Points.SelectMany(p => new[] { p.X, p.Y })], e.Strokes, e.Fills))])).ToArray();

        foreach (var l in state.Layers.OfType<PhotoLayer>())
        {
            if (!files.TryGetValue(l.Source, out var file))
            {
                file = $"photos/{files.Count + 1}";
                files.Add(l.Source, file);
                using var entry = zip.CreateEntry(file, CompressionLevel.NoCompression).Open();
                entry.Write(l.Original ?? EncodedPhotos.GetValue(l.Source, ToPng));
            }

            var mask = l.Mask == null ? null : AddMask(l.Mask);
            var paints = l.Paints.IsEmpty ? null : l.Paints.Select(p => new PaintEntry(p.Color.ToString(), AddMask(p.Mask))).ToArray();
            var crop = l.Area == l.WholeArea ? null : new Crop(l.Area.X, l.Area.Y, l.Area.Width, l.Area.Height);
            photos.Add(new PhotoEntry(l.Name, file, l.Center.X, l.Center.Y, l.Size.Width, l.Size.Height, l.Rotation, crop, mask, paints, HiddenEntry(l), l.MirroredX ? true : null, l.MirroredY ? true : null,
                l.Brightness == 0 ? null : l.Brightness, l.Contrast == 0 ? null : l.Contrast));
        }

        var version = state.Layers.Any(l => l is DrawingLayer { Erasures.IsEmpty: false }) ? 12
            : state.Layers.Any(l => l is PhotoLayer { IsAdjusted: true }) ? 11
            : state.Layers.Any(l => l is DrawingLayer d && (d.Strokes.Any(s => s.Color2 != null) || d.Fills.Any(f => f is AreaFill { Gradient: not null }))) ? 10
            : state.Layers.Any(l => l is BoxLayer { Shape: BoxShape.ShoutBox } or BoxLayer { TextGradient: true }
                || l is BoxLayer b && b.Warp != TextWarp.None) ? 9
            : state.Layers.Any(l => l.IsMirrored || l is BoxLayer { TextOutlineWidth: > 0 } or BoxLayer { ShadowDistance: > 0 }) ? 8
            : state.Layers.Any(l => l is BoxLayer { Shape: BoxShape.Thought or BoxShape.Shout } or BoxLayer { Dashed: true } or BoxLayer { CurvedTail: true }) ? 7
            : patches > 0 ? 6
            : state.Layers.Any(l => l.Hidden || l.IsPinned) ? 5
            : drawings.Length > 0 || state.Layers.Any(l => l is PhotoLayer { Paints.IsEmpty: false }) ? 4
            : boxes.Length > 0 ? 3
            : state.Layers.Any(l => l is PhotoLayer { Cutout: not null }) ? 2 : 1;
        var layout = new Layout(version, state.Width, state.Height, state.Background.ToString(),
            [.. state.Guides.Where(g => g.Vertical).Select(g => g.Position)],
            [.. state.Guides.Where(g => !g.Vertical).Select(g => g.Position)],
            [.. photos], boxes.Length > 0 ? boxes : null, drawings.Length > 0 ? drawings : null);
        using var json = zip.CreateEntry(LayoutEntry).Open();
        JsonSerializer.Serialize(json, layout, Json);
    }

    // Left out unless hidden, so files without hidden layers stay as they were.
    private static bool? HiddenEntry(Layer layer) => layer.Hidden ? true : null;

    private static byte[] ToPng(BitmapSource source)
    {
        using var stream = new MemoryStream();
        PhotoExporter.Encode(source, new ExportOptions(ExportFormat.Png), stream);
        return stream.ToArray();
    }

    public static CanvasDocument Load(string path)
    {
        using var stream = File.OpenRead(path);
        return new CanvasDocument(Path.GetFileNameWithoutExtension(path), Load(stream)) { FilePath = Path.GetFullPath(path) };
    }

    /// <exception cref="InvalidDataException">The file is damaged or too new.</exception>
    public static CanvasState Load(Stream stream)
    {
        try
        {
            using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
            var layout = JsonSerializer.Deserialize<Layout>(Read(zip, LayoutEntry), Json) ?? throw Damaged();
            if (layout.Version > CurrentVersion)
                throw new InvalidDataException("it was saved by a newer version of LiteEditor");
            if (layout.Width is < 1 or > 100_000 || layout.Height is < 1 or > 100_000
                || layout.Photos.Any(p => p.Width <= 0 || p.Height <= 0)) throw Damaged();

            var loaded = new Dictionary<string, LoadedPhoto>();
            var masks = new Dictionary<string, PhotoMask>();
            var layers = ImmutableList.CreateBuilder<Layer>();
            foreach (var p in layout.Photos)
            {
                if (!loaded.TryGetValue(p.File, out var photo))
                    loaded.Add(p.File, photo = PhotoLoader.Load(p.Name, Read(zip, p.File)));

                var (w, h) = (photo.Source.PixelWidth, photo.Source.PixelHeight);
                var area = p.Crop is { } c ? new Int32Rect(c.X, c.Y, c.Width, c.Height) : new Int32Rect(0, 0, w, h);
                if (area.X < 0 || area.Y < 0 || area.Width < 1 || area.Height < 1
                    || area.Width > w - area.X || area.Height > h - area.Y) throw Damaged();

                PhotoMask ReadMask(string name, int width, int height)
                {
                    if (!masks.TryGetValue(name, out var m)) masks.Add(name, m = PhotoMask.FromPng(Read(zip, name), width, height));
                    if (m.Width != width || m.Height != height) throw Damaged();
                    return m;
                }

                var mask = p.Mask == null ? null : ReadMask(p.Mask, w, h);
                var paints = (p.Paints ?? []).Select(paint => new PhotoPaint(ToColor(paint.Color), ReadMask(paint.Mask, w, h))).ToImmutableList();

                layers.Add(new PhotoLayer(p.Name, photo.Source, new Point(p.CenterX, p.CenterY),
                    new Size(p.Width, p.Height), p.Rotation)
                {
                    Hidden = p.Hidden == true,
                    MirroredX = p.MirroredX == true,
                    MirroredY = p.MirroredY == true,
                    Brightness = PhotoLayer.ClampAdjustment(p.Brightness ?? 0),
                    Contrast = PhotoLayer.ClampAdjustment(p.Contrast ?? 0),
                    Original = photo.Original,
                    Cutout = p.Crop == null && mask == null && paints.IsEmpty ? null : new PhotoCutout(photo.Source, area, mask, paints),
                });
            }

            // Boxes and drawings know their place among the photos. Added from the back, each one fits in.
            var placed = (layout.Boxes ?? []).Select(b => (b.Index, Layer: (Func<Layer>)(() => ToBox(b))))
                .Concat((layout.Drawings ?? []).Select(d => (d.Index, Layer: (Func<Layer>)(() => ToDrawing(d, ReadFillMask, ReadPatch)))));
            foreach (var (index, layer) in placed.OrderBy(p => p.Index))
            {
                if (index < 0 || index > layers.Count) throw Damaged();
                layers.Insert(index, layer());
            }

            ImagePatch ReadPatch(FillEntry f)
            {
                if (f.MaskWidth is < 1 or > 20_000 || f.MaskHeight is < 1 or > 20_000) throw Damaged();
                return ImagePatch.FromPng(Read(zip, f.Mask), f.MaskWidth, f.MaskHeight, new Rect(f.X, f.Y, f.Width, f.Height));
            }

            PhotoMask ReadFillMask(string name, int width, int height)
            {
                if (width is < 1 or > 20_000 || height is < 1 or > 20_000) throw Damaged();
                if (!masks.TryGetValue(name, out var m)) masks.Add(name, m = PhotoMask.FromPng(Read(zip, name), width, height));
                if (m.Width != width || m.Height != height) throw Damaged();
                return m;
            }

            return new CanvasState(layout.Width, layout.Height, ToColor(layout.Background), layers.ToImmutable())
            {
                Guides = [.. layout.VerticalGuides.Select(x => new Guide(true, x)),
                          .. layout.HorizontalGuides.Select(y => new Guide(false, y))],
            };
        }
        catch (Exception ex) when (ex is JsonException or FormatException or NotSupportedException)
        {
            throw Damaged(ex);
        }
    }

    private static BoxLayer ToBox(BoxEntry b)
    {
        if (b.Width <= 0 || b.Height <= 0 || b.FontSize is <= 0 or > 100_000 || b.OutlineWidth < 0
            || b.TextOutlineWidth is < 0 or > 100_000 || b.ShadowDistance is < 0 or > 100_000
            || b.WarpAmount is not (null or (>= -1 and <= 1))) throw Damaged();
        return new BoxLayer(b.Name, new Point(b.CenterX, b.CenterY), new Size(b.Width, b.Height), b.Rotation)
        {
            Hidden = b.Hidden == true,
            Shape = b.Shape,
            Text = b.Text,
            Font = b.Font,
            FontSize = b.FontSize,
            Bold = b.Bold,
            Italic = b.Italic,
            Alignment = b.Alignment,
            TextColor = ToColor(b.TextColor),
            Fill = ToColor(b.Fill),
            Outline = ToColor(b.Outline),
            OutlineWidth = b.OutlineWidth,
            Tail = new Vector(b.TailX, b.TailY),
            Dashed = b.Dashed == true,
            CurvedTail = b.CurvedTail == true,
            TextOutline = b.TextOutline == null ? Colors.Black : ToColor(b.TextOutline),
            TextOutlineWidth = b.TextOutlineWidth ?? 0,
            ShadowColor = b.ShadowColor == null ? new BoxLayer("", default, default).ShadowColor : ToColor(b.ShadowColor),
            ShadowDistance = b.ShadowDistance ?? 0,
            Warp = b.Warp ?? TextWarp.None,
            WarpAmount = b.WarpAmount ?? 0.5,
            TextGradient = b.TextColor2 != null,
            TextColor2 = b.TextColor2 == null ? new BoxLayer("", default, default).TextColor2 : ToColor(b.TextColor2),
        };
    }

    private static DrawingLayer ToDrawing(DrawingEntry d, Func<string, int, int, PhotoMask> readMask, Func<FillEntry, ImagePatch> readPatch)
    {
        if (!(d.Width > 0 && d.Height > 0 && d.BaseWidth > 0 && d.BaseHeight > 0)
            || d.Strokes.Any(s => !(s.Width > 0) || s.Points.Length < 2 || s.Points.Length % 2 != 0)
            || d.Fills.Any(f => !(f.Width > 0 && f.Height > 0) || (f.Color2 == null) != (f.GradientLine == null) || f.GradientLine is { Length: not 4 })
            || (d.Erasures ?? []).Any(e => !(e.Width > 0) || e.Points.Length < 2 || e.Points.Length % 2 != 0
                || e.Strokes < 0 || e.Strokes > d.Strokes.Length || e.Fills < 0 || e.Fills > d.Fills.Length)
            || (d.Strokes.Length + d.Fills.Length == 0 && d.Mask != true)) throw Damaged(); // only a mask layer can be empty

        return new DrawingLayer(d.Name, new Point(d.CenterX, d.CenterY), new Size(d.Width, d.Height), d.Rotation)
        {
            Hidden = d.Hidden == true,
            IsMask = d.Mask == true,
            MirroredX = d.MirroredX == true,
            MirroredY = d.MirroredY == true,
            Origin = new Point(d.OriginX, d.OriginY),
            BaseSize = new Size(d.BaseWidth, d.BaseHeight),
            Strokes = [.. d.Strokes.Select(s => new PenStroke(
                [.. Enumerable.Range(0, s.Points.Length / 2).Select(i => new Point(s.Points[2 * i], s.Points[2 * i + 1]))],
                ToColor(s.Color), s.Width, s.Color2 == null ? null : ToColor(s.Color2)))],
            Fills = [.. d.Fills.Select(f => f.Patch == true ? (AreaItem)readPatch(f)
                : new AreaFill(ToColor(f.Color), readMask(f.Mask, f.MaskWidth, f.MaskHeight), new Rect(f.X, f.Y, f.Width, f.Height),
                    f.Color2 == null || f.GradientLine is not { } line ? null
                        : new FillGradient(ToColor(f.Color2), new Point(line[0], line[1]), new Point(line[2], line[3]))))],
            Erasures = [.. (d.Erasures ?? []).Select(e => new EraseStroke(
                [.. Enumerable.Range(0, e.Points.Length / 2).Select(i => new Point(e.Points[2 * i], e.Points[2 * i + 1]))], e.Width, e.Strokes, e.Fills))],
        };
    }

    private static Color ToColor(string text) => (Color)ColorConverter.ConvertFromString(text);

    private static byte[] Read(ZipArchive zip, string name)
    {
        using var entry = (zip.GetEntry(name) ?? throw Damaged()).Open();
        using var buffer = new MemoryStream();
        entry.CopyTo(buffer);
        return buffer.ToArray();
    }

    private static InvalidDataException Damaged(Exception? inner = null) =>
        new("the canvas file is damaged or incomplete", inner);
}
