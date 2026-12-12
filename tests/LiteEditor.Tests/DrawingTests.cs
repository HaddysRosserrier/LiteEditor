using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using LiteEditor.Controls;
using LiteEditor.Imaging;
using LiteEditor.Models;
using static LiteEditor.Tests.TestImages;

namespace LiteEditor.Tests;

/// <summary>The pen and the fill bucket.</summary>
[Collection(PenSettings.Name)]
public class DrawingTests
{
    private const uint White = 0xFFFFFFFF, Black = 0xFF000000, Red = 0xFFFF0000, Green = 0xFF00FF00, Blue = 0xFF0000FF;
    private static readonly Color RedColor = Color.FromRgb(255, 0, 0), BlueColor = Color.FromRgb(0, 0, 255);

    private static CanvasDocument Blank(int width = 400, int height = 300) => new("c", CanvasState.Blank(width, height));

    private static uint PixelAt(CanvasState state, double x, double y, double scale = 1) =>
        Crop(CanvasRenderer.Render(state, scale), (int)(x * scale), (int)(y * scale), 1, 1)[0];

    private static void Draw(PenTool pen, params Point[] points)
    {
        pen.PointerDown(points[0], Matrix.Identity, ModifierKeys.None, 1);
        foreach (var p in points[1..]) pen.PointerMove(p, Matrix.Identity, ModifierKeys.None);
        pen.PointerUp(cancelled: false);
        pen.Flush(); // as the window does before anything reads the document
    }

    [Fact]
    public void PenTabletPointsArriveTogetherAndDrawTheSameLine()
    {
        Point[] points = [new(50, 50), new(150, 50), new(150, 120), new(60, 120)];
        var one = Blank();
        Draw(new PenTool(one) { Color = RedColor, Width = 10 }, points);

        var all = Blank();
        var pen = new PenTool(all) { Color = RedColor, Width = 10 };
        var redraws = 0;
        pen.Changed += (_, _) => redraws++;
        pen.PointerDown(points[0], Matrix.Identity, ModifierKeys.None, 1);
        redraws = 0;
        pen.PointerMoves(points[1..], Matrix.Identity, ModifierKeys.None);
        Assert.Equal(1, redraws);
        pen.PointerUp(cancelled: false);

        Assert.Equal(OnlyDrawing(one).Bounds, OnlyDrawing(all).Bounds);
        Assert.Equal(Red, PixelAt(all.State, 100, 120));
    }

    [Fact]
    public void ErasingALongSwipeShowsTheResultOnce()
    {
        var document = Blank();
        var pen = new PenTool(document) { Color = RedColor, Width = 4 };
        for (var x = 20; x <= 380; x += 10) Draw(pen, new(x, 50), new(x, 250));
        Assert.Equal(37, OnlyDrawing(document).Strokes.Count);

        pen.Erasing = true;
        pen.Width = 10;
        pen.PointerDown(new(5, 150), Matrix.Identity, ModifierKeys.None, 1);
        var updates = 0;
        document.PropertyChanged += (_, _) => updates++;
        pen.PointerMove(new(395, 150), Matrix.Identity, ModifierKeys.None);
        Assert.Equal(1, updates);
        pen.PointerUp(cancelled: false);

        // Every line is cut where the eraser went, and the rest of each stays.
        Assert.Equal(37, OnlyDrawing(document).Strokes.Count);
        foreach (var x in new[] { 20, 200, 380 })
        {
            Assert.Equal(0xFFFFFFFF, PixelAt(document.State, x, 150));
            Assert.Equal(Red, PixelAt(document.State, x, 100));
            Assert.Equal(Red, PixelAt(document.State, x, 200));
        }
    }

    [Fact]
    public void A_long_sweep_erases_as_one_piece_would()
    {
        var document = Blank();
        var pen = new PenTool(document) { Color = RedColor, Width = 30 };
        Draw(pen, new(20, 150), new(380, 150));
        pen.Erasing = true;
        pen.Width = 12;
        // Many points, so the sweep is kept in several pieces.
        Draw(pen, [.. Enumerable.Range(0, 200).Select(i => new Point(30 + i * 1.7, 140 + 20 * Math.Sin(i / 15.0)))]);
        Assert.True(OnlyDrawing(document).Erasures.Count > 3);
        for (var i = 0; i < 200; i += 7)
        {
            var p = new Point(30 + i * 1.7, 140 + 20 * Math.Sin(i / 15.0));
            if (p.Y is > 137 and < 163) Assert.Equal(0xFFFFFFFF, PixelAt(document.State, p.X, p.Y));
        }
        Assert.Equal(Red, PixelAt(document.State, 25, 150));
    }

    [Fact]
    public void What_is_drawn_after_erasing_is_not_erased()
    {
        var document = Blank();
        var pen = new PenTool(document) { Color = RedColor, Width = 6 };
        Draw(pen, new(50, 100), new(350, 100));
        pen.Erasing = true;
        pen.Width = 40;
        Draw(pen, new(200, 60), new(200, 140));
        Assert.Equal(0xFFFFFFFF, PixelAt(document.State, 200, 100));

        pen.Erasing = false;
        Draw(pen, new(200, 80), new(200, 120)); // drawn again over the gap
        Assert.Equal(Red, PixelAt(document.State, 200, 100));
        Assert.Equal(White, PixelAt(document.State, 190, 100)); // still rubbed out beside it
        // Picking the drawing works on what can be seen, not on what was rubbed out.
        Assert.True(OnlyDrawing(document).Contains(new Point(200, 100)));
        Assert.False(OnlyDrawing(document).Contains(new Point(186, 100)));
    }

    [Fact]
    public void Erasing_survives_saving_as_version_12()
    {
        var document = Blank();
        var pen = new PenTool(document) { Color = RedColor, Width = 8 };
        Draw(pen, new(50, 100), new(350, 100));
        pen.Erasing = true;
        pen.Width = 20;
        Draw(pen, new(150, 60), new(250, 140));

        using var stream = new System.IO.MemoryStream();
        CanvasFile.Save(document.State, stream);
        using (var zip = new System.IO.Compression.ZipArchive(stream, System.IO.Compression.ZipArchiveMode.Read, leaveOpen: true))
            Assert.Contains("\"version\": 12", new System.IO.StreamReader(zip.GetEntry("canvas.json")!.Open()).ReadToEnd());
        var loaded = CanvasFile.Load(stream);
        Assert.Equal(Pixels(CanvasRenderer.Render(document.State, 1)), Pixels(CanvasRenderer.Render(loaded, 1)));
    }

    /// <summary>A closed square from (100,100) to (200,200), drawn with a black pen 4 pixels wide.</summary>
    private static CanvasDocument WithSquare()
    {
        var document = Blank();
        var pen = new PenTool(document) { Color = Colors.Black, Width = 4 };
        Draw(pen, new(100, 100), new(200, 100), new(200, 200), new(100, 200), new(100, 100));
        document.Select(null);
        return document;
    }

    private static DrawingLayer OnlyDrawing(CanvasDocument document) => Assert.IsType<DrawingLayer>(Assert.Single(document.State.Layers));

    private static Task<string?> Fill(CanvasDocument document, Point at, Color color, int tolerance = 32) =>
        Bucket.FillAsync(document, at, color, tolerance, reach: 3);

    private static void OnSurface(CanvasDocument document, Action<EditorSurface> test)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var surface = new EditorSurface { Document = document };
                surface.Measure(new Size(800, 600));
                surface.Arrange(new Rect(0, 0, 800, 600));
                test(surface);
            }
            catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failure);
    }

    // ---- Pen ----

    [Fact]
    public void Lines_drawn_in_one_go_make_one_drawing_with_one_undo_step_each()
    {
        var document = Blank();
        var pen = new PenTool(document) { Color = RedColor, Width = 10 };
        Draw(pen, new(50, 50), new(150, 50), new(150, 120));

        var drawing = OnlyDrawing(document);
        Assert.Equal(new Rect(45, 45, 110, 80), drawing.Bounds);
        Assert.Same(drawing, document.SelectedLayer);
        Assert.Equal(Red, PixelAt(document.State, 100, 50));
        Assert.Equal(Red, PixelAt(document.State, 150, 100));
        Assert.Equal(White, PixelAt(document.State, 100, 100));

        Draw(pen, new Point(300, 200));
        drawing = OnlyDrawing(document);
        Assert.Equal(2, drawing.Strokes.Count);
        Assert.Equal(new Rect(45, 45, 260, 160), drawing.Bounds);
        Assert.Equal(Red, PixelAt(document.State, 300, 200)); // a click makes a dot

        document.Undo();
        Assert.Single(OnlyDrawing(document).Strokes);
        document.Undo();
        Assert.Empty(document.State.Layers);
    }

    [Fact]
    public void Straight_lines_and_simplifying_keep_the_shape()
    {
        var document = Blank();
        var pen = new PenTool(document) { Width = 2 };
        pen.PointerDown(new Point(50, 50), Matrix.Identity, ModifierKeys.None, 1);
        pen.PointerMove(new Point(120, 90), Matrix.Identity, ModifierKeys.Shift);
        pen.PointerMove(new Point(250, 50), Matrix.Identity, ModifierKeys.Shift);
        pen.PointerUp(cancelled: false);
        Assert.Equal([new Point(50, 50), new Point(250, 50)], OnlyDrawing(document).Strokes[0].Points);

        List<Point> wobbly = [.. Enumerable.Range(0, 200).Select(i => new Point(i, i % 2 * 0.1))];
        Assert.Equal(2, PenTool.Simplify(wobbly, 0.3).Count);
        List<Point> corner = [new(0, 0), new(50, 0), new(100, 0), new(100, 50)];
        Assert.Equal([new Point(0, 0), new Point(100, 0), new Point(100, 50)], PenTool.Simplify(corner, 0.3));
    }

    [Fact]
    public void Drawings_move_scale_and_turn_without_their_lines_changing()
    {
        var document = WithSquare();
        var square = OnlyDrawing(document);
        Assert.Equal(Black, PixelAt(document.State, 100, 150));

        var scaled = (DrawingLayer)square.ScaledBy(2);
        Assert.Same(square.Strokes, scaled.Strokes);
        var state = document.State with { Layers = [scaled] };
        Assert.Equal(Black, PixelAt(state, 50, 150));
        Assert.Equal(Black, PixelAt(state, 53, 150)); // the line got wider too
        Assert.Equal(White, PixelAt(state, 100, 150));

        var turned = square with { Rotation = 90 };
        state = document.State with { Layers = [turned] };
        Assert.Equal(Black, PixelAt(state, 150, 100));
        Assert.True(turned.Contains(new Point(150, 100)));
        Assert.False(turned.Contains(new Point(150, 150))); // the inside is empty, so photos below can be picked

        // Adding a line to a turned drawing puts it where it was drawn.
        document.Apply(document.State with { Layers = [turned] });
        document.Select(turned);
        Draw(new PenTool(document) { Color = RedColor, Width = 6 }, new Point(300, 250), new Point(350, 250));
        Assert.Equal(Red, PixelAt(document.State, 325, 250));
        Assert.Equal(Black, PixelAt(document.State, 150, 100));
        Assert.Equal(90, OnlyDrawing(document).Rotation);
    }

    [Fact]
    public void Eraser_rubs_out_what_it_passes_over_in_one_undo_step_and_what_it_covers_goes()
    {
        var document = Blank();
        var pen = new PenTool(document) { Color = RedColor, Width = 4 };
        Draw(pen, new(50, 50), new(150, 50));
        Draw(pen, new(50, 150), new(150, 150));
        Draw(pen, new(50, 250), new(150, 250));

        pen.Erasing = true;
        pen.Width = 10;
        Draw(pen, new(100, 30), new(100, 170)); // one quick swipe across the first two
        Assert.Equal(3, OnlyDrawing(document).Strokes.Count);
        Assert.Equal(0xFFFFFFFF, PixelAt(document.State, 100, 50));
        Assert.Equal(0xFFFFFFFF, PixelAt(document.State, 100, 150));
        Assert.Equal(Red, PixelAt(document.State, 80, 50));
        Assert.Equal(Red, PixelAt(document.State, 100, 250));

        document.Undo();
        Assert.Equal(Red, PixelAt(document.State, 100, 50));
        document.Redo();

        // A line rubbed out completely goes from the drawing.
        pen.Width = 30;
        Draw(pen, new(40, 250), new(160, 250));
        Assert.Equal(2, OnlyDrawing(document).Strokes.Count);
        Assert.Equal(new Rect(48, 48, 104, 104), OnlyDrawing(document).Bounds);

        // And a drawing with nothing left goes too.
        pen.Width = 200;
        Draw(pen, new Point(100, 100));
        Assert.Empty(document.State.Layers);
    }

    [Fact]
    public void Pen_works_through_the_editor_and_escape_drops_the_line()
    {
        var document = Blank();
        OnSurface(document, s =>
        {
            s.StartTool(new PenTool(document) { Width = 4 });
            s.PointerDown(s.ToScreen(new Point(60, 60)), 1);
            s.PointerMove(s.ToScreen(new Point(160, 60)), false);
            s.PointerUp();
            Assert.Single(OnlyDrawing(document).Strokes);

            s.PointerDown(s.ToScreen(new Point(60, 200)), 1);
            s.PointerMove(s.ToScreen(new Point(160, 200)), false);
            s.CancelDrag();
            Assert.Single(OnlyDrawing(document).Strokes);

            s.PointerDown(new Point(300, 10), 1); // on the ruler
            s.PointerUp();
            Assert.Single(OnlyDrawing(document).Strokes);
        });
    }

    // ---- Bucket ----

    [Fact]
    public async Task Bucket_fills_the_background_boxes_and_text()
    {
        var document = Blank();
        await Fill(document, new Point(10, 10), RedColor);
        Assert.Equal(RedColor, document.State.Background);

        document.AddBox(BoxShape.Box);
        var box = document.TargetBox!;
        await Fill(document, box.Center, BlueColor);
        Assert.Equal(BlueColor, document.TargetBox!.Fill);

        document.AddBox(BoxShape.None);
        await Fill(document, document.TargetBox!.Center, BlueColor);
        Assert.Equal(BlueColor, document.TargetBox!.TextColor);

        var before = document.State;
        await Fill(document, new Point(-20, 10), Colors.Yellow);
        Assert.Same(before, document.State);
    }

    [Fact]
    public async Task Bucket_fills_a_closed_shape_right_up_to_and_under_its_lines()
    {
        var document = WithSquare();
        await Fill(document, new Point(150, 150), RedColor);
        var drawing = OnlyDrawing(document);
        Assert.Single(drawing.Fills);

        foreach (var scale in new[] { 1.0, 3.0 })
        {
            Assert.Equal(Red, PixelAt(document.State, 150, 150, scale));
            Assert.Equal(Red, PixelAt(document.State, 103.5, 150, scale)); // no seam inside the line
            Assert.Equal(Black, PixelAt(document.State, 100, 150, scale)); // the line stays on top
            Assert.Equal(White, PixelAt(document.State, 97.2, 150, scale)); // nothing leaks outside
        }

        // Filling again changes the colour rather than piling up fills, and lines change colour too.
        await Fill(document, new Point(150, 150), BlueColor);
        Assert.Single(OnlyDrawing(document).Fills);
        Assert.Equal(Blue, PixelAt(document.State, 150, 150));
        await Fill(document, new Point(100, 150), RedColor);
        Assert.Equal(Red, PixelAt(document.State, 100, 150));

        // Outside the shape is the background.
        await Fill(document, new Point(300, 50), Colors.Yellow);
        Assert.Equal(Colors.Yellow, document.State.Background);

        // The fill moves and scales with the drawing.
        var bigger = (DrawingLayer)OnlyDrawing(document).ScaledBy(2);
        Assert.Equal(Blue, PixelAt(document.State with { Layers = [bigger] }, 60, 150));
    }

    [Fact]
    public async Task Bucket_inside_an_open_shape_fills_what_is_underneath()
    {
        var document = Blank();
        Draw(new PenTool(document) { Width = 4 }, new(100, 100), new(100, 200), new(200, 200), new(200, 100));
        await Fill(document, new Point(150, 150), RedColor);
        Assert.Empty(OnlyDrawing(document).Fills);
        Assert.Equal(RedColor, document.State.Background);
    }

    [Fact]
    public async Task Bucket_paints_similar_colours_in_a_photo_without_changing_it()
    {
        var pixels = new uint[100 * 100];
        for (var i = 0; i < pixels.Length; i++) pixels[i] = i % 100 < 50 ? Red : Blue;
        var source = FromPixels(pixels, 100, 100);
        var document = new CanvasDocument("c", CanvasState.Blank(200, 200));
        document.AddPhotos([new LoadedPhoto("p", source)], new Point(100, 100));

        await Fill(document, new Point(70, 100), Color.FromRgb(0, 255, 0), tolerance: 10);
        var photo = document.TargetPhoto!;
        Assert.Same(source, photo.Source);
        Assert.Single(photo.Paints);
        Assert.Equal(Green, PixelAt(document.State, 60, 100));
        Assert.Equal(Green, PixelAt(document.State, 98, 100));
        Assert.Equal(Blue, PixelAt(document.State, 101, 100));

        // The paint stays with the photo when it is moved and cropped.
        document.LayerX = 0;
        document.SetCutout(document.TargetPhoto!, new Int32Rect(25, 0, 50, 100), null);
        Assert.Equal(Green, PixelAt(document.State, 30, 100));
        Assert.Equal(Blue, PixelAt(document.State, 60, 100));

        // Painting again picks up the painted area, not the colour that was there before.
        await Fill(document, new Point(30, 100), Colors.Yellow, tolerance: 10);
        Assert.Equal(0xFFFFFF00, PixelAt(document.State, 30, 100));
        Assert.Equal(Blue, PixelAt(document.State, 60, 100));

        document.Undo();
        document.Undo();
        document.Undo();
        document.Undo();
        Assert.Equal(Red, PixelAt(document.State, 60, 100));
    }

    // ---- Saving ----

    [Fact]
    public async Task Drawings_fills_and_paint_are_saved_exactly()
    {
        var document = WithSquare();
        await Fill(document, new Point(150, 150), RedColor);
        document.Apply(document.WithLayer(OnlyDrawing(document).ScaledBy(1.5) with { Rotation = 20 }));

        var pixels = new uint[60 * 60];
        Array.Fill(pixels, Blue);
        document.AddPhotos([new LoadedPhoto("p", FromPixels(pixels, 60, 60))], new Point(330, 220));
        await Fill(document, new Point(330, 220), Color.FromArgb(128, 0, 255, 0));
        document.AddBox(BoxShape.Speech);
        var layers = document.State.Layers;
        document.Apply(document.State with { Layers = layers.RemoveAt(2).Insert(0, layers[2]) });

        using var stream = new MemoryStream();
        CanvasFile.Save(document.State, stream);
        stream.Position = 0;
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true))
        using (var json = zip.GetEntry("canvas.json")!.Open())
            Assert.Equal(4, JsonDocument.Parse(json).RootElement.GetProperty("version").GetInt32());

        stream.Position = 0;
        var loaded = CanvasFile.Load(stream);
        Assert.Equal(document.State.Layers.Select(l => l.GetType()), loaded.Layers.Select(l => l.GetType()));
        var drawing = Assert.IsType<DrawingLayer>(loaded.Layers[1]);
        Assert.Equal(OnlyDrawing(new CanvasDocument("x", document.State with { Layers = [document.State.Layers[1]] })).Strokes[0].Points,
            drawing.Strokes[0].Points);
        Assert.Equal(0, MaxChannelDifference(Pixels(CanvasRenderer.Render(document.State, 1)), Pixels(CanvasRenderer.Render(loaded, 1))));
    }

    [Fact]
    public void Plain_canvases_are_still_saved_in_an_older_version()
    {
        var document = Blank();
        document.AddBox(BoxShape.Box);
        using var stream = new MemoryStream();
        CanvasFile.Save(document.State, stream);
        stream.Position = 0;
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
        using var json = zip.GetEntry("canvas.json")!.Open();
        Assert.Equal(3, JsonDocument.Parse(json).RootElement.GetProperty("version").GetInt32());
    }
}
