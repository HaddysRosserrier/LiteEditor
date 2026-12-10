using System.IO.Compression;
using System.Windows;
using System.Windows.Media;
using LiteEditor.Imaging;
using LiteEditor.Models;
using static LiteEditor.Tests.TestImages;

namespace LiteEditor.Tests;

/// <summary>Checks that a saved canvas comes back exactly as it was.</summary>
public class CanvasFileTests
{
    private static MemoryStream Save(CanvasState state)
    {
        var stream = new MemoryStream();
        CanvasFile.Save(state, stream);
        stream.Position = 0;
        return stream;
    }

    private static byte[] Jpeg(int width, int height)
    {
        using var stream = new MemoryStream();
        PhotoExporter.Encode(Noise(width, height), new ExportOptions(ExportFormat.Jpeg, JpegQuality: 80), stream);
        return stream.ToArray();
    }

    [Fact]
    public void Everything_survives_saving_and_reopening()
    {
        var document = new CanvasDocument("c", CanvasState.Blank(1234, 567));
        document.AddPhotos([PhotoLoader.Load("from file", Jpeg(300, 200)), NoisePhoto(2000, 900)]);
        document.LayerRotation = -33.3;
        document.Background = Color.FromArgb(0, 255, 255, 255);
        document.Apply(document.State with { Guides = [new Guide(true, 12.5), new Guide(false, 99)] });

        var before = document.State;
        var after = CanvasFile.Load(Save(before));

        Assert.Equal((before.Width, before.Height, before.Background), (after.Width, after.Height, after.Background));
        Assert.Equal(before.Guides, after.Guides);
        Assert.Equal(before.Layers.Count, after.Layers.Count);
        foreach (var (a, b) in before.Layers.Zip(after.Layers))
        {
            Assert.Equal((a.Name, a.Center, a.Size, a.Rotation), (b.Name, b.Center, b.Size, b.Rotation));
            Assert.Equal(Pixels(((PhotoLayer)a).Source), Pixels(((PhotoLayer)b).Source));
        }
        Assert.Equal(Pixels(CanvasRenderer.Render(before, 1)), Pixels(CanvasRenderer.Render(after, 1)));
    }

    [Fact]
    public void Transparent_photos_survive_repeated_saving()
    {
        // Every valid combination of alpha and premultiplied colour.
        var pixels = new uint[256 * 256];
        for (uint a = 0; a < 256; a++)
            for (uint c = 0; c <= a; c++) pixels[a * 256 + c] = a << 24 | c << 16 | c / 2 << 8 | (a - c);
        var state = CanvasDocument.FromPhoto(new LoadedPhoto("alpha", FromPixels(pixels, 256, 256))).State;

        for (var i = 0; i < 3; i++) state = CanvasFile.Load(Save(state with { Layers = [(PhotoLayer)state.Layers[0] with { Original = null }] }));
        Assert.Equal(pixels, Pixels(((PhotoLayer)state.Layers[0]).Source));
    }

    [Fact]
    public void Original_files_are_stored_unchanged_and_only_once()
    {
        var jpeg = Jpeg(300, 200);
        var document = CanvasDocument.FromPhoto(PhotoLoader.Load("p", jpeg));
        document.PasteLayer(document.Target!, 1);

        using var zip = new ZipArchive(Save(document.State));
        var photo = Assert.Single(zip.Entries, e => e.FullName.StartsWith("photos/"));
        using var stored = new MemoryStream();
        photo.Open().CopyTo(stored);
        Assert.Equal(jpeg, stored.ToArray());

        // Still true after reopening and saving again.
        var reopened = CanvasFile.Load(Save(document.State));
        Assert.Equal(jpeg, ((PhotoLayer)reopened.Layers[1]).Original);
        Assert.Same(((PhotoLayer)reopened.Layers[0]).Source, ((PhotoLayer)reopened.Layers[1]).Source);
    }

    [Fact]
    public void Saving_names_the_canvas_and_tracks_changes_against_the_file()
    {
        var folder = Directory.CreateTempSubdirectory("LiteEditorTests");
        try
        {
            var path = Path.Combine(folder.FullName, "Holiday.lite");
            var document = new CanvasDocument("Canvas 1", CanvasState.Blank(100, 100));
            document.AddPhotos([NoisePhoto(50, 50)]);
            CanvasFile.Save(document.State, path);
            document.MarkSaved(document.State, path);
            Assert.Equal("Holiday", document.Title);

            document.LayerRotation = 5;
            document.MarkExported(document.State);
            Assert.True(document.HasUnsavedWork); // the .lite file is still out of date

            var reopened = CanvasFile.Load(path);
            Assert.Equal(("Holiday", path), (reopened.Name, reopened.FilePath));
            Assert.False(reopened.HasUnsavedWork);
            reopened.DeleteTarget();
            Assert.True(reopened.HasUnsavedWork); // even though the canvas is now empty

            var workspace = new Workspace();
            workspace.Open(reopened);
            Assert.Same(reopened, workspace.FindByPath(path.ToUpperInvariant()));
            Assert.Single(folder.GetFiles());
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData("""{"version":1,"width":0,"height":5,"background":"#FFFFFFFF","verticalGuides":[],"horizontalGuides":[],"photos":[]}""")]
    [InlineData("""{"version":1,"width":5,"height":5,"background":"nonsense","verticalGuides":[],"horizontalGuides":[],"photos":[]}""")]
    [InlineData("""{"version":1,"width":5,"height":5,"background":"#FFFFFFFF","verticalGuides":[],"horizontalGuides":[],"photos":[{"name":"a","file":"photos/1","centerX":1,"centerY":1,"width":1,"height":1,"rotation":0}]}""")]
    public void Damaged_files_give_a_clear_error(string json) =>
        Assert.Contains("damaged", Assert.Throws<InvalidDataException>(() => CanvasFile.Load(WithLayout(json))).Message);

    [Fact]
    public void Gradient_pen_lines_survive_saving_and_reopening()
    {
        var plain = DrawingLayer.Create("plain", [new Point(10, 10), new Point(40, 10)], Colors.Black, 4);
        var blended = DrawingLayer.Create("blended", [new Point(10, 30), new Point(50, 40), new Point(90, 30)], Colors.Red, 6, Colors.Blue);
        var state = new CanvasState(100, 60, Colors.White, [plain, blended]);

        var reopened = CanvasFile.Load(Save(state));

        var strokes = reopened.Layers.OfType<DrawingLayer>().Select(d => d.Strokes.Single()).ToArray();
        Assert.Null(strokes[0].Color2);
        Assert.Equal(Colors.Red, strokes[1].Color);
        Assert.Equal(Colors.Blue, strokes[1].Color2);
        using var zip = new ZipArchive(Save(state));
        using var reader = new StreamReader(zip.GetEntry("canvas.json")!.Open());
        Assert.Contains("\"version\": 10", reader.ReadToEnd());
    }

    [Fact]
    public void A_gradient_line_starts_in_one_colour_and_ends_in_the_other()
    {
        var line = DrawingLayer.Create("d", [new Point(0, 10), new Point(200, 10)], Colors.Red, 10, Colors.Blue);
        var pixels = Render(new CanvasState(200, 20, Colors.White, [line]));

        var start = pixels[10 * 200 + 8];
        var end = pixels[10 * 200 + 191];
        Assert.True((start >> 16 & 0xFF) > 200 && (start & 0xFF) < 60, $"start {start:X8}");
        Assert.True((end & 0xFF) > 200 && (end >> 16 & 0xFF) < 60, $"end {end:X8}");
    }

    private static uint[] Render(CanvasState state)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, state.Width, state.Height));
            foreach (var d in state.Layers.OfType<DrawingLayer>()) d.Draw(dc);
        }
        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(state.Width, state.Height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var pixels = new uint[state.Width * state.Height];
        bitmap.CopyPixels(pixels, state.Width * 4, 0);
        return pixels;
    }

    [Fact]
    public void Files_from_a_newer_version_are_refused()
    {
        const string json = """{"version":99,"width":5,"height":5,"background":"#FFFFFFFF","verticalGuides":[],"horizontalGuides":[],"photos":[]}""";
        Assert.Contains("newer", Assert.Throws<InvalidDataException>(() => CanvasFile.Load(WithLayout(json))).Message);
        Assert.Throws<InvalidDataException>(() => CanvasFile.Load(new MemoryStream([1, 2, 3])));
    }

    private static MemoryStream WithLayout(string json)
    {
        var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        using (var writer = new StreamWriter(zip.CreateEntry("canvas.json").Open())) writer.Write(json);
        stream.Position = 0;
        return stream;
    }
}
