using System.IO;
using System.IO.Compression;
using System.Text;
using System.Windows;
using System.Windows.Media;
using LiteEditor.Imaging;
using LiteEditor.Models;
using static LiteEditor.Tests.TestImages;

namespace LiteEditor.Tests;

/// <summary>Mirroring layers, and merging them into one.</summary>
public class MirrorMergeTests
{
    private static uint[] Render(CanvasState state) => Pixels(CanvasRenderer.Render(state, 1));

    private static uint[] FlippedLeftRight(uint[] pixels, int width, int height) =>
        Rearrange(pixels, width, width, height, (x, y) => (width - 1 - x, y));

    private static uint[] FlippedTopBottom(uint[] pixels, int width, int height) =>
        Rearrange(pixels, width, width, height, (x, y) => (x, height - 1 - y));

    private static CanvasDocument PhotoCanvas(int width = 120, int height = 80)
    {
        var document = new CanvasDocument("c", CanvasState.Blank(width, height));
        document.AddPhotos([NoisePhoto(40, 30)]);
        return document;
    }

    // ---- Mirror ----

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 0)]
    [InlineData(false, 90)]
    [InlineData(true, 270)]
    public void A_photo_is_mirrored_pixel_for_pixel_in_its_place(bool vertically, double rotation)
    {
        var document = PhotoCanvas();
        document.LayerRotation = rotation;
        var photo = document.Target!;
        var before = Crop(CanvasRenderer.Render(document.State, 1), (int)photo.Bounds.X, (int)photo.Bounds.Y, (int)photo.Bounds.Width, (int)photo.Bounds.Height);

        document.Mirror(vertically);
        var after = Crop(CanvasRenderer.Render(document.State, 1), (int)photo.Bounds.X, (int)photo.Bounds.Y, (int)photo.Bounds.Width, (int)photo.Bounds.Height);
        var (w, h) = ((int)photo.Bounds.Width, (int)photo.Bounds.Height);
        Assert.Equal(vertically ? FlippedTopBottom(before, w, h) : FlippedLeftRight(before, w, h), after);
        static Rect Rounded(Rect r) => new(Math.Round(r.X, 6), Math.Round(r.Y, 6), Math.Round(r.Width, 6), Math.Round(r.Height, 6));
        Assert.Equal(Rounded(photo.Bounds), Rounded(document.Target!.Bounds));
    }

    [Fact]
    public void Mirroring_twice_undoes_it_and_both_ways_is_half_a_turn()
    {
        var layer = new PhotoLayer("p", Noise(10, 10), new Point(50, 50), new Size(10, 10), 30);
        Assert.Equal(layer, layer.Mirror(false).Mirror(false));
        Assert.Equal(layer, layer.Mirror(true).Mirror(true));

        // Both ways round is the same as half a turn, but the frame keeps its angle.
        var both = layer.Mirror(false).Mirror(true);
        Assert.True(both.MirroredX && both.MirroredY);
        Assert.Equal(30, both.Rotation, 6);
    }

    [Fact]
    public void A_mirrored_photo_maps_its_pixels_to_the_other_side()
    {
        var layer = new PhotoLayer("p", Noise(10, 20), new Point(50, 50), new Size(10, 20)) { MirroredX = true };
        Assert.Equal(new Point(55, 40), layer.PixelsToCanvas.Transform(new Point(0, 0)));
        Assert.Equal(new Point(45, 60), layer.PixelsToCanvas.Transform(new Point(10, 20)));
    }

    [Fact]
    public void Drawing_on_a_mirrored_drawing_goes_where_the_pointer_is()
    {
        var drawing = DrawingLayer.Create("d", [new Point(10, 10), new Point(30, 10)], Colors.Red, 4);
        var mirrored = (DrawingLayer)drawing.Mirror(false);
        Assert.True(mirrored.Contains(new Point(12, 10)) && mirrored.Contains(new Point(28, 10)));

        var more = mirrored.WithStroke([new Point(15, 30), new Point(16, 30)], Colors.Blue, 4);
        Assert.True(more.Contains(new Point(15, 30)));
        Assert.False(more.Contains(new Point(25, 30)));
    }

    [Fact]
    public void A_box_keeps_its_text_readable_and_turns_its_tail()
    {
        var box = new BoxLayer("b", new Point(50, 50), new Size(80, 40), 20) { Shape = BoxShape.Speech, Text = "Hi", Tail = new Vector(-0.25, 0.85) };
        var left = (BoxLayer)box.Mirror(false);
        Assert.False(left.IsMirrored);
        Assert.Equal((-20.0, new Vector(0.25, 0.85)), (left.Rotation, left.Tail));
        var down = (BoxLayer)box.Mirror(true);
        Assert.Equal((-20.0, new Vector(-0.25, -0.85)), (down.Rotation, down.Tail));
    }

    [Fact]
    public void A_photo_that_fills_the_canvas_takes_what_is_drawn_over_it_along()
    {
        var document = new CanvasDocument("c", CanvasState.Blank(60, 40));
        document.AddPhotos([NoisePhoto(60, 40)]);
        var photo = document.Target!;
        var mask = document.AddMask();
        document.Apply(document.State with
        {
            Layers = document.State.Layers.SetItem(1, mask.WithStroke([new Point(8, 8), new Point(20, 30)], Colors.Red, 5)),
        });
        document.Select(photo);
        var before = Render(document.State);

        document.Mirror(vertically: false);
        var expected = FlippedLeftRight(before, 60, 40);
        var actual = Render(document.State);
        // The photo is the same pixels mirrored. The line is drawn again, mirrored, and smoothed a
        // little differently along its edges.
        var differing = Enumerable.Range(0, actual.Length).Count(i => actual[i] != expected[i]);
        Assert.True(differing < 150 && MaxChannelDifference(expected, actual) <= 48, $"{differing} pixels differ");
        Assert.Equal(0xFFFF0000, actual[19 * 60 + 45]); // the middle of the line, now on the right
        Assert.True(((DrawingLayer)document.State.Layers[1]).Contains(new Point(60 - 14, 19)) == false); // mask layers let clicks through
        Assert.True(document.State.Layers[1].MirroredX);
    }

    [Fact]
    public void Mirrored_layers_survive_saving_as_version_8()
    {
        var document = PhotoCanvas();
        document.Mirror(false);
        var drawing = DrawingLayer.Create("d", [new Point(10, 10), new Point(30, 20)], Colors.Red, 4).Mirror(true);
        var state = document.State with { Layers = document.State.Layers.Add(drawing) };

        using var stream = new MemoryStream();
        CanvasFile.Save(state, stream);
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true))
            Assert.Contains("\"version\": 8", new StreamReader(zip.GetEntry("canvas.json")!.Open(), Encoding.UTF8).ReadToEnd());
        var loaded = CanvasFile.Load(stream);
        Assert.True(loaded.Layers[0].MirroredX && loaded.Layers[1].MirroredY);
        Assert.Equal(Render(state), Render(loaded));
    }

    // ---- Merge ----

    private static CanvasDocument PhotoWithStroke()
    {
        var document = new CanvasDocument("c", CanvasState.Blank(120, 80));
        document.AddPhotos([NoisePhoto(40, 30)]);
        var mask = document.AddMask();
        document.Apply(document.State with
        {
            // Partly outside the photo, which must be kept too.
            Layers = document.State.Layers.SetItem(1, mask.WithStroke([new Point(50, 35), new Point(85, 45)], Colors.Red, 6)),
        });
        document.Select(document.State.Layers[1]);
        return document;
    }

    [Fact]
    public void Merging_down_looks_the_same_and_can_be_undone()
    {
        var document = PhotoWithStroke();
        var before = Render(document.State);
        Assert.True(document.CanMergeDown);

        document.MergeDown();
        var merged = Assert.IsType<PhotoLayer>(Assert.Single(document.State.Layers));
        Assert.Equal(merged.Id, document.SelectedLayer?.Id);
        Assert.Equal("noise", merged.Name);
        Assert.True(MaxChannelDifference(before, Render(document.State)) <= 1);

        document.Undo();
        Assert.Equal(2, document.State.Layers.Count);
    }

    [Fact]
    public void After_merging_the_lines_move_with_the_photo()
    {
        var document = PhotoWithStroke();
        document.MergeDown();
        var before = Render(document.State);
        document.MoveSelected(new Vector(10, 5));
        var after = Render(document.State);
        for (var y = 5; y < 80; y++)
            for (var x = 10; x < 120; x++)
                Assert.Equal(before[(y - 5) * 120 + x - 10], after[y * 120 + x]);
    }

    [Fact]
    public void Merging_keeps_the_full_detail_of_a_shrunken_photo()
    {
        var document = new CanvasDocument("c", CanvasState.Blank(300, 300));
        document.AddPhotos([NoisePhoto(200, 200)]);
        document.LayerWidth = 100;
        document.AddBox(BoxShape.Box);
        document.MergeDown();
        var merged = (PhotoLayer)document.State.Layers.Single();
        Assert.Equal(2.0, merged.Source.PixelWidth / merged.Size.Width, 2);
    }

    [Fact]
    public void Only_shown_layers_with_one_under_them_can_be_merged()
    {
        var document = PhotoWithStroke();
        document.Select(document.State.Layers[0]);
        Assert.False(document.CanMergeDown); // nothing under it

        document.Select(document.State.Layers[1]);
        document.ToggleHidden(document.State.Layers[1]);
        Assert.False(document.CanMergeDown);
        document.MergeDown();
        Assert.Equal(2, document.State.Layers.Count);
    }
}
