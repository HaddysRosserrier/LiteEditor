using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LiteEditor.Controls;
using LiteEditor.Imaging;
using LiteEditor.Models;
using static LiteEditor.Tests.TestImages;

namespace LiteEditor.Tests;

/// <summary>Mask layers, and hiding and showing layers.</summary>
[Collection(PenSettings.Name)]
public class MaskTests
{
    private const uint White = 0xFFFFFFFF, Black = 0xFF000000, Red = 0xFFFF0000, Green = 0xFF00FF00, Blue = 0xFF0000FF;
    private static readonly Color GreenColor = Color.FromRgb(0, 255, 0);

    private static uint PixelAt(CanvasState state, double x, double y) =>
        Crop(CanvasRenderer.Render(state, 1), (int)x, (int)y, 1, 1)[0];

    private static void Draw(PenTool pen, params Point[] points)
    {
        pen.PointerDown(points[0], Matrix.Identity, ModifierKeys.None, 1);
        foreach (var p in points[1..]) pen.PointerMove(p, Matrix.Identity, ModifierKeys.None);
        pen.PointerUp(cancelled: false);
        pen.Flush(); // as the window does before anything reads the document
    }

    /// <summary>A 200 × 200 canvas that is one photo: red on the left half, blue on the right.</summary>
    private static CanvasDocument RedAndBlue(out BitmapSource source)
    {
        var pixels = new uint[200 * 200];
        for (var i = 0; i < pixels.Length; i++) pixels[i] = i % 200 < 100 ? Red : Blue;
        source = FromPixels(pixels, 200, 200);
        return CanvasDocument.FromPhoto(new LoadedPhoto("p", source));
    }

    private static DrawingLayer Mask(CanvasDocument document) =>
        Assert.IsType<DrawingLayer>(document.State.Layers.Single(l => l is DrawingLayer { IsMask: true }));

    [Fact]
    public void Lines_on_a_mask_layer_leave_the_photo_alone()
    {
        var document = RedAndBlue(out var source);
        var photo = document.State.Layers[0];
        var mask = document.AddMask();
        Assert.Equal("Mask 1", mask.Name);
        Assert.Same(mask, document.SelectedLayer);
        Assert.True(mask.IsPinned);
        Assert.Equal("Mask layer", document.TargetHeading);
        Assert.False(document.HasMovableTarget);

        Draw(new PenTool(document) { Color = Colors.Black, Width = 6 }, new(20, 50), new(180, 50));
        Assert.Equal(2, document.State.Layers.Count);
        Assert.Same(photo, document.State.Layers[0]);
        Assert.Single(Mask(document).Strokes);
        Assert.Equal(Black, PixelAt(document.State, 100, 50));

        // The mask stays over the whole canvas, and clicks go through to the photo.
        Assert.Equal(new Rect(0, 0, 200, 200), Mask(document).Bounds);
        Assert.False(Mask(document).Contains(new Point(100, 50)));
        document.MoveSelected(new Vector(10, 0));
        document.RotateQuarter(clockwise: true);
        Assert.Equal(new Rect(0, 0, 200, 200), Mask(document).Bounds);

        // Erasing everything leaves an empty mask, ready for more.
        var eraser = new PenTool(document) { Erasing = true };
        eraser.Width = 200;
        Draw(eraser, new Point(100, 50));
        Assert.Empty(Mask(document).Strokes);
        Assert.Same(source, ((PhotoLayer)document.State.Layers[0]).Source);
        Assert.Equal(Red, PixelAt(document.State, 50, 50));
        Assert.Equal("Mask 2", document.AddMask().Name);
    }

    [Fact]
    public void The_eraser_only_touches_the_selected_layer()
    {
        var document = new CanvasDocument("c", CanvasState.Blank(300, 200));
        var pen = new PenTool(document) { Width = 4 };
        Draw(pen, new(20, 100), new(280, 100)); // a drawing
        document.AddMask();
        Draw(pen, new(150, 20), new(150, 180)); // crosses it, on the mask

        pen.Erasing = true;
        pen.Width = 200; // enough to take both lines completely
        Draw(pen, new Point(150, 100));
        Assert.Empty(Mask(document).Strokes);
        Assert.Single(document.State.Layers.OfType<DrawingLayer>().Single(d => !d.IsMask).Strokes);

        // With nothing selected it erases whatever can be seen, on drawings and masks alike.
        pen.Erasing = false;
        Draw(pen, new(150, 20), new(150, 180));
        document.Select(null);
        pen.Erasing = true;
        Draw(pen, new Point(10, 100), new Point(290, 100));
        Assert.Empty(Mask(document).Strokes);
        Assert.DoesNotContain(document.State.Layers, l => l is DrawingLayer { IsMask: false });
    }

    [Fact]
    public async Task The_bucket_fills_on_the_mask_and_hiding_it_shows_the_photo_as_it_was()
    {
        var document = RedAndBlue(out _);
        var before = Pixels(CanvasRenderer.Render(document.State, 1));
        document.AddMask();

        // A line on the mask across the red half is a border for the fill.
        Draw(new PenTool(document) { Color = Colors.Black, Width = 4 }, new(-10, 100), new(110, 100));
        await Bucket.FillAsync(document, new Point(50, 50), GreenColor, tolerance: 10, reach: 2);

        var photo = Assert.IsType<PhotoLayer>(document.State.Layers[0]);
        Assert.Empty(photo.Paints);
        var fill = Assert.Single(Mask(document).Fills);
        Assert.Equal(Green, PixelAt(document.State, 50, 50));
        Assert.Equal(Green, PixelAt(document.State, 1, 1));
        Assert.Equal(Green, PixelAt(document.State, 98, 50));
        Assert.Equal(Green, PixelAt(document.State, 50, 97.5)); // right up to the line, no seam
        Assert.Equal(Black, PixelAt(document.State, 50, 100));
        Assert.Equal(Red, PixelAt(document.State, 50, 150)); // the other side of the line
        Assert.Equal(Blue, PixelAt(document.State, 150, 50));
        Assert.True(fill.Area.Width < 120 && fill.Area.Height < 110); // only as large as what is filled

        // Clicking the fill again changes its colour, and hiding the mask brings back the original.
        await Bucket.FillAsync(document, new Point(50, 50), Colors.Yellow, tolerance: 10, reach: 2);
        Assert.Single(Mask(document).Fills);
        Assert.Equal(0xFFFFFF00, PixelAt(document.State, 50, 50));

        document.ToggleHidden(Mask(document));
        Assert.Equal(0, MaxChannelDifference(before, Pixels(CanvasRenderer.Render(document.State, 1))));

        // Filling a hidden mask shows it again.
        await Bucket.FillAsync(document, new Point(150, 50), GreenColor, tolerance: 10, reach: 2);
        Assert.False(Mask(document).Hidden);
        Assert.Equal(Green, PixelAt(document.State, 150, 50));
    }

    [Fact]
    public async Task Without_a_mask_selected_the_bucket_leaves_masks_and_hidden_layers_alone()
    {
        var document = RedAndBlue(out _);
        var mask = document.AddMask();
        document.Select(null);
        await Bucket.FillAsync(document, new Point(50, 50), GreenColor, tolerance: 10, reach: 2);
        Assert.Empty(Mask(document).Fills);
        Assert.Single(((PhotoLayer)document.State.Layers[0]).Paints);

        // A hidden photo cannot be seen, so the fill goes to the background behind it.
        document.SetHidden(document.State.Layers[0], true);
        await Bucket.FillAsync(document, new Point(50, 50), Colors.Yellow, tolerance: 10, reach: 2);
        Assert.Single(((PhotoLayer)document.State.Layers[0]).Paints);
        Assert.Equal(Colors.Yellow, document.State.Background);
        Assert.Same(mask, Mask(document));
    }

    [Fact]
    public void Switching_a_layer_on_and_off_to_compare_is_at_most_one_undo_step()
    {
        var document = new CanvasDocument("c", CanvasState.Blank(100, 100));
        document.AddBox(BoxShape.Box);
        document.Background = Colors.Black;
        Layer Box() => document.State.Layers[0];
        Assert.Equal(White, PixelAt(document.State, 50, 50)); // a white box

        document.ToggleHidden(Box());
        Assert.Equal(Black, PixelAt(document.State, 50, 50));
        document.ToggleHidden(Box());
        document.ToggleHidden(Box());
        Assert.True(Box().Hidden);

        document.Undo();
        Assert.False(Box().Hidden);
        Assert.Equal(Colors.Black, document.State.Background); // the step before is still there

        // Switching it back to how it was leaves no step at all.
        document.ToggleHidden(Box());
        document.ToggleHidden(Box());
        Assert.False(Box().Hidden);
        document.Undo();
        Assert.Equal(Colors.White, document.State.Background);
    }

    [Fact]
    public void Clicks_on_the_canvas_go_through_masks_and_skip_hidden_layers()
    {
        var document = RedAndBlue(out _);
        document.AddBox(BoxShape.Box);
        document.AddMask();
        var box = document.State.Layers[1];

        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var surface = new EditorSurface { Document = document };
                surface.Measure(new Size(800, 600));
                surface.Arrange(new Rect(0, 0, 800, 600));
                surface.PointerDown(surface.ToScreen(box.Center), 1);
                surface.PointerUp();
                Assert.Same(box, document.SelectedLayer);

                document.SetHidden(box, true);
                surface.PointerDown(surface.ToScreen(box.Center), 1);
                surface.PointerUp();
                Assert.IsType<PhotoLayer>(document.SelectedLayer);
            }
            catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failure);
    }

    [Fact]
    public void Turning_and_cropping_an_opened_photo_takes_its_masks_along()
    {
        var document = RedAndBlue(out _);
        document.AddMask();
        Draw(new PenTool(document) { Color = Colors.Black, Width = 4 }, new(150, 20), new(150, 60));
        document.Select(null);

        document.RotateQuarter(clockwise: true);
        Assert.Equal((200, 200), (document.State.Width, document.State.Height));
        Assert.Equal(Red, PixelAt(document.State, 100, 50)); // red is now on top
        Assert.Equal(Black, PixelAt(document.State, 160, 150)); // and the line turned with it

        document.SetCutout(document.TargetPhoto!, new Int32Rect(0, 0, 200, 100), null); // the right half now
        Assert.Equal((100, 200), (document.State.Width, document.State.Height));
        Assert.Equal(Black, PixelAt(document.State, 60, 150));
    }

    [Fact]
    public async Task Masks_and_hidden_layers_are_saved_exactly()
    {
        var document = RedAndBlue(out _);
        document.AddBox(BoxShape.Speech);
        document.SetHidden(document.State.Layers[1], true);
        document.AddMask();
        await Bucket.FillAsync(document, new Point(50, 50), GreenColor, tolerance: 10, reach: 2);
        document.AddMask(); // empty

        using var stream = new MemoryStream();
        CanvasFile.Save(document.State, stream);
        stream.Position = 0;
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true))
        using (var json = zip.GetEntry("canvas.json")!.Open())
            Assert.Equal(5, JsonDocument.Parse(json).RootElement.GetProperty("version").GetInt32());

        stream.Position = 0;
        var loaded = CanvasFile.Load(stream);
        Assert.Equal(document.State.Layers.Select(l => (l.GetType(), l.Hidden, l.IsPinned, l.Name)),
            loaded.Layers.Select(l => (l.GetType(), l.Hidden, l.IsPinned, l.Name)));
        Assert.Empty(((DrawingLayer)loaded.Layers[3]).Strokes);
        Assert.Equal(0, MaxChannelDifference(Pixels(CanvasRenderer.Render(document.State, 1)), Pixels(CanvasRenderer.Render(loaded, 1))));
        Assert.Equal(Green, PixelAt(loaded, 50, 50));
    }

    [Fact]
    public void Canvases_without_masks_or_hidden_layers_keep_their_version()
    {
        var document = RedAndBlue(out _);
        document.AddBox(BoxShape.Box);
        using var stream = new MemoryStream();
        CanvasFile.Save(document.State, stream);
        stream.Position = 0;
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
        using var json = zip.GetEntry("canvas.json")!.Open();
        var root = JsonDocument.Parse(json).RootElement;
        Assert.Equal(3, root.GetProperty("version").GetInt32());
        Assert.False(root.GetProperty("boxes")[0].TryGetProperty("hidden", out _));
    }
}
