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

/// <summary>The brush: paint, smudge and clone.</summary>
[Collection(PenSettings.Name)]
public class BrushTests
{
    private const uint Red = 0xFFFF0000, Blue = 0xFF0000FF;

    private static uint PixelAt(CanvasState state, double x, double y) =>
        Crop(CanvasRenderer.Render(state, 1), (int)x, (int)y, 1, 1)[0];

    private static void Stroke(BrushTool tool, params Point[] points)
    {
        Assert.True(tool.PointerDown(points[0], Matrix.Identity, ModifierKeys.None, 1));
        foreach (var p in points[1..]) tool.PointerMove(p, Matrix.Identity, ModifierKeys.None);
        tool.PointerUp(cancelled: false);
        tool.Flush(); // as the window does before anything reads the document
    }

    /// <summary>A 200 × 100 canvas that is one photo: red on the left half, blue on the right.</summary>
    private static CanvasDocument RedAndBlue()
    {
        var pixels = new uint[200 * 100];
        for (var i = 0; i < pixels.Length; i++) pixels[i] = i % 200 < 100 ? Red : Blue;
        return CanvasDocument.FromPhoto(new LoadedPhoto("p", FromPixels(pixels, 200, 100)));
    }

    private static DrawingLayer Mask(CanvasDocument document) =>
        Assert.IsType<DrawingLayer>(document.State.Layers.Single(l => l is DrawingLayer { IsMask: true }));

    [Fact]
    public void Smudging_drags_colour_onto_a_new_mask_and_leaves_the_photo_alone()
    {
        var document = RedAndBlue();
        var photo = document.State.Layers[0];
        var before = Pixels(CanvasRenderer.Render(document.State, 1));

        Stroke(new BrushTool(document, BrushMode.Smudge) { Size = 20, Strength = 0.9 },
            new(85, 50), new(95, 50), new(105, 50), new(115, 50), new(125, 50));

        Assert.Same(photo, document.State.Layers[0]);
        var mask = Mask(document);
        Assert.Same(mask, document.SelectedLayer);
        Assert.IsType<ImagePatch>(Assert.Single(mask.Fills));

        var dragged = PixelAt(document.State, 120, 50);
        Assert.True((dragged >> 16 & 255) > 120, $"red was carried into the blue: {dragged:X8}");
        Assert.Equal(Blue, PixelAt(document.State, 120, 20)); // outside the brush
        Assert.Equal(Blue, PixelAt(document.State, 180, 50));

        // Outside the brush nothing changes at all, so hiding the mask gives the same picture there.
        var after = Pixels(CanvasRenderer.Render(document.State, 1));
        for (var y = 0; y < 100; y++)
            for (var x = 0; x < 200; x++)
                if (Math.Abs(y - 50) > 11 || x < 73 || x > 137) Assert.Equal(before[y * 200 + x], after[y * 200 + x]);

        document.ToggleHidden(Mask(document));
        Assert.Equal(0, MaxChannelDifference(before, Pixels(CanvasRenderer.Render(document.State, 1))));
        document.Undo();
        document.Undo();
        Assert.Single(document.State.Layers); // the new mask goes with the stroke's undo step
    }

    [Fact]
    public void Clone_paints_an_exact_copy_of_the_marked_spot()
    {
        var source = Noise(200, 100);
        var document = CanvasDocument.FromPhoto(new LoadedPhoto("n", source));
        var tool = new BrushTool(document, BrushMode.Clone) { Size = 12 };

        Assert.False(tool.PointerDown(new Point(150, 50), Matrix.Identity, ModifierKeys.None, 1));
        Assert.NotNull(tool.Message);
        Assert.Single(document.State.Layers);

        tool.PointerDown(new Point(40, 40), Matrix.Identity, ModifierKeys.Alt, 1);
        Assert.True(tool.HasSource);
        Stroke(tool, new Point(140, 40), new Point(150, 40));

        // The middle of the brush is copied exactly, offset and all.
        var original = Pixels(CanvasRenderer.Render(document.State with { Layers = [document.State.Layers[0]] }, 1));
        var now = Pixels(CanvasRenderer.Render(document.State, 1));
        for (var x = 138; x <= 150; x++)
            for (var y = 38; y <= 42; y++)
                Assert.Equal(original[y * 200 + x - 100], now[y * 200 + x]);
        Assert.Equal(original[40 * 200 + 40], now[40 * 200 + 40]); // the spot itself is untouched

        // The next stroke keeps the same offset.
        Stroke(tool, new Point(140, 70));
        now = Pixels(CanvasRenderer.Render(document.State, 1));
        Assert.Equal(original[70 * 200 + 40], now[70 * 200 + 140]);
        Assert.Equal(2, Mask(document).Fills.Count);
    }

    [Fact]
    public void Strokes_go_onto_the_selected_mask_and_can_be_erased_or_filled_over()
    {
        var document = RedAndBlue();
        var mask = document.AddMask();
        Stroke(new BrushTool(document, BrushMode.Smudge) { Size = 30, Strength = 1 }, new(90, 50), new(110, 50), new(130, 50));
        Assert.Equal(2, document.State.Layers.Count);
        Assert.Equal(mask.Id, Mask(document).Id);
        Assert.Single(Mask(document).Fills);

        // The bucket fills over brushed pixels rather than trying to recolour them.
        Assert.Null(Bucket.FillAsync(document, new Point(10, 10), Colors.Yellow, 10, 2).Result);
        Assert.Equal(2, Mask(document).Fills.Count);

        // The pen's eraser is for pen lines and leaves brushed paint alone.
        var smudged = PixelAt(document.State, 130, 50);
        Assert.NotEqual(Blue, smudged);
        var pen = new PenTool(document) { Erasing = true };
        pen.Width = 8;
        pen.PointerDown(new Point(130, 50), Matrix.Identity, ModifierKeys.None, 1);
        pen.PointerUp(cancelled: false);
        pen.Flush();
        Assert.Equal(smudged, PixelAt(document.State, 130, 50));

        // The brush's eraser takes it away where it goes, and leaves the rest.
        var before = PixelAt(document.State, 110, 50);
        Stroke(new BrushTool(document, BrushMode.Erase) { Size = 8, Fade = 0 }, new Point(130, 50));
        Assert.Equal(2, Mask(document).Fills.Count);
        Assert.Equal(Blue, PixelAt(document.State, 130, 50));
        Assert.Equal(before, PixelAt(document.State, 110, 50));
        document.Undo();
        Assert.Equal(smudged, PixelAt(document.State, 130, 50)); // one undo step
    }

    [Fact]
    public void Erasing_with_a_soft_brush_fades_paint_out_towards_the_edge()
    {
        var document = RedAndBlue();
        Stroke(new BrushTool(document, BrushMode.Paint) { Color = Colors.Lime, Size = 60, Fade = 0 }, new(20, 50), new(180, 50));
        var painted = Pixels(CanvasRenderer.Render(document.State, 1));
        Assert.Equal(0xFF00FF00u, painted[50 * 200 + 100]);

        var eraser = new BrushTool(document, BrushMode.Erase) { Size = 40, Fade = 1 };
        Stroke(eraser, new Point(100, 50));
        var middle = PixelAt(document.State, 100, 50);
        var edge = PixelAt(document.State, 116, 50);
        Assert.True((middle >> 8 & 255) < 40, $"the middle is gone: {middle:X8}");
        Assert.True((edge >> 8 & 255) > (middle >> 8 & 255) + 60, $"the edge keeps some: {edge:X8}");
        Assert.Equal(0xFF00FF00u, PixelAt(document.State, 140, 50)); // outside

        // Rubbing everything out takes the stroke away.
        Stroke(new BrushTool(document, BrushMode.Erase) { Size = 120, Fade = 0 },
            new(0, 50), new(50, 50), new(100, 50), new(150, 50), new(200, 50));
        Assert.Empty(Mask(document).Fills);
        Assert.Equal(Red, PixelAt(document.State, 20, 50));
    }

    [Fact]
    public void The_pen_eraser_still_erases_lines_after_brushing_selects_a_mask()
    {
        var document = RedAndBlue();
        var pen = new PenTool(document) { Color = Colors.Black, Width = 6 };
        pen.PointerDown(new Point(20, 80), Matrix.Identity, ModifierKeys.None, 1);
        pen.PointerMove(new Point(180, 80), Matrix.Identity, ModifierKeys.None);
        pen.PointerUp(cancelled: false);
        Stroke(new BrushTool(document, BrushMode.Paint) { Color = Colors.Lime, Size = 10 }, new Point(100, 20));
        Assert.True(document.SelectedLayer is DrawingLayer { IsMask: true });

        pen.Erasing = true;
        pen.Width = 20;
        pen.PointerDown(new Point(100, 80), Matrix.Identity, ModifierKeys.None, 1);
        pen.PointerUp(cancelled: false);
        pen.Flush();
        Assert.Equal(Blue, PixelAt(document.State, 100, 80));
        Assert.Equal(0xFF000000u, PixelAt(document.State, 40, 80));
    }

    [Fact]
    public void Erasing_with_no_mask_says_so()
    {
        var document = RedAndBlue();
        var tool = new BrushTool(document, BrushMode.Erase) { Size = 10 };
        Assert.False(tool.PointerDown(new Point(50, 50), Matrix.Identity, ModifierKeys.None, 1));
        Assert.NotNull(tool.Message);
    }

    [Fact]
    public void Brushed_pixels_are_saved_exactly()
    {
        var document = RedAndBlue();
        var tool = new BrushTool(document, BrushMode.Smudge) { Size = 24, Strength = 0.7 };
        Stroke(tool, new(80, 30), new(120, 70));
        tool.Mode = BrushMode.Clone;
        tool.PointerDown(new Point(20, 20), Matrix.Identity, ModifierKeys.Alt, 1);
        Stroke(tool, new Point(170, 80));

        using var stream = new MemoryStream();
        CanvasFile.Save(document.State, stream);
        stream.Position = 0;
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true))
        using (var json = zip.GetEntry("canvas.json")!.Open())
            Assert.Equal(6, JsonDocument.Parse(json).RootElement.GetProperty("version").GetInt32());

        stream.Position = 0;
        var loaded = CanvasFile.Load(stream);
        Assert.Equal(2, ((DrawingLayer)loaded.Layers[1]).Fills.Count(f => f is ImagePatch));
        Assert.Equal(0, MaxChannelDifference(Pixels(CanvasRenderer.Render(document.State, 1)), Pixels(CanvasRenderer.Render(loaded, 1))));
        Assert.Equal(Red, PixelAt(loaded, 170, 80));
    }

    private static int Channel(uint pixel, int shift) => (int)(pixel >> shift & 255);

    [Fact]
    public void Strokes_are_finished_in_the_background_and_go_in_in_order()
    {
        var document = RedAndBlue();
        var tool = new BrushTool(document, BrushMode.Paint) { Color = Colors.Lime, Size = 20, Fade = 0 };
        try
        {
            var before = document.State;
            foreach (var y in new[] { 30, 70 })
            {
                Assert.True(tool.PointerDown(new(50, y), Matrix.Identity, ModifierKeys.None, 1));
                tool.PointerMove(new(150, y), Matrix.Identity, ModifierKeys.None);
                tool.PointerUp(cancelled: false);
            }
            Assert.Same(before, document.State); // the next stroke did not have to wait for the first

            tool.Flush();
            var mask = Mask(document); // both in the one new mask, not a mask each
            Assert.Equal(2, mask.Fills.Count);
            Assert.Equal(0xFF00FF00, PixelAt(document.State, 100, 30));
            Assert.Equal(0xFF00FF00, PixelAt(document.State, 100, 70));
            Assert.True(document.CanUndo);
            document.Undo();
            Assert.Single(Mask(document).Fills); // one undo step per stroke
        }
        finally
        {
            (tool.Color, tool.Fade) = (Colors.Black, 0.5);
        }
    }

    [Fact]
    public void Strokes_quicker_than_they_can_be_painted_all_arrive_whole()
    {
        var document = RedAndBlue();
        var tool = new BrushTool(document, BrushMode.Paint) { Color = Colors.Lime, Size = 6, Fade = 0 };
        try
        {
            // Every stroke and point is handed over without waiting for the painting to catch up.
            for (var y = 5; y <= 95; y += 10)
            {
                Assert.True(tool.PointerDown(new(5, y), Matrix.Identity, ModifierKeys.None, 1));
                for (var x = 6; x <= 195; x++) tool.PointerMoves([new Point(x, y)], Matrix.Identity, ModifierKeys.None);
                tool.PointerUp(cancelled: false);
            }
            tool.Flush();

            var mask = Mask(document);
            Assert.Equal(10, mask.Fills.Count);
            for (var y = 5; y <= 95; y += 10)
            {
                Assert.Equal(0xFF00FF00, PixelAt(document.State, 20, y));
                Assert.Equal(0xFF00FF00, PixelAt(document.State, 180, y));
            }
            Assert.Equal(Red, PixelAt(document.State, 20, 10)); // between the strokes
            document.Undo();
            Assert.Equal(9, Mask(document).Fills.Count);
            Assert.Equal(Red, PixelAt(document.State, 20, 95)); // the last stroke went last
        }
        finally
        {
            (tool.Color, tool.Fade) = (Colors.Black, 0.5);
        }
    }

    /// <summary>Across a horizontal stroke at x: how many pixels in that column the paint covers by more than half.</summary>
    private static int Thickness(CanvasState state, int x)
    {
        var column = Crop(CanvasRenderer.Render(state, 1), x, 0, 1, state.Height);
        return column.Count(p => (p >> 16 & 255) < 128); // blue over white: little red left
    }

    private static void PressedStroke(BrushTool tool, float down, Point[] points, float[] pressures)
    {
        tool.DownPressure = down;
        Assert.True(tool.PointerDown(points[0], Matrix.Identity, ModifierKeys.None, 1));
        tool.PointerMoves(points[1..], pressures, Matrix.Identity, ModifierKeys.None);
        tool.PointerUp(cancelled: false);
        tool.Flush();
    }

    [Fact]
    public void Pressing_lightly_paints_thinner_and_firmly_at_full_size()
    {
        var document = new CanvasDocument("c", CanvasState.Blank(300, 100));
        var tool = new BrushTool(document, BrushMode.Paint) { Color = Colors.Blue, Size = 40, Fade = 0 };
        try
        {
            Point[] points = [.. Enumerable.Range(0, 51).Select(i => new Point(25 + i * 5, 50))];
            var pressures = points[1..].Select((_, i) => i < 25 ? 0.05f : 1f).ToArray();
            PressedStroke(tool, 0.05f, points, pressures);

            var light = Thickness(document.State, 60);
            var firm = Thickness(document.State, 240);
            Assert.InRange(firm, 38, 42);
            Assert.True(light < firm / 2, $"light {light} px, firm {firm} px");

            // Without the option, pressure is not used.
            document.Undo();
            tool.PressureSize = false;
            PressedStroke(tool, 0.05f, points, pressures);
            Assert.InRange(Thickness(document.State, 60), 38, 42);
        }
        finally
        {
            (tool.Color, tool.Fade, tool.PressureSize) = (Colors.Black, 0.5, true);
        }
    }

    [Fact]
    public void The_mouse_paints_at_full_size()
    {
        var document = new CanvasDocument("c", CanvasState.Blank(200, 100));
        var tool = new BrushTool(document, BrushMode.Paint) { Color = Colors.Blue, Size = 30, Fade = 0 };
        try
        {
            tool.DownPressure = null;
            Stroke(tool, new(40, 50), new(160, 50));
            Assert.InRange(Thickness(document.State, 100), 28, 32);
        }
        finally
        {
            (tool.Color, tool.Fade) = (Colors.Black, 0.5);
        }
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(0.5)]
    public void A_stroke_that_grows_looks_the_same_while_painted_as_once_it_is_done(double fade)
    {
        var document = new CanvasDocument("c", CanvasState.Blank(300, 100));
        var tool = new BrushTool(document, BrushMode.Paint) { Color = Colors.Blue, Size = 60, Fade = fade };
        try
        {
            // Over 200 points, so the preview keeps finished pieces and builds only the newest.
            Point[] points = [.. Enumerable.Range(0, 201).Select(i => new Point(40 + i, 50))];
            var pressures = points[1..].Select((_, i) => (float)(0.1 + 0.9 * i / 199.0)).ToArray();
            PressedStroke(tool, 0.1f, points, pressures);

            var scales = new List<double>();
            float? smoothed = null;
            foreach (var p in (float[])[0.1f, .. pressures])
            {
                smoothed = smoothed is { } s ? s + (p - s) * 0.5f : p;
                scales.Add(BrushTool.PressureScale(smoothed.Value));
            }
            var preview = new BrushTool.PressedPreview(60, fade);
            Drawing drawing = null!;
            for (var n = 1; n <= points.Length; n += 37) drawing = preview.Update(points[..n], scales, Colors.Blue); // as frames go by
            drawing = preview.Update(points, scales, Colors.Blue);

            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, 300, 100));
                dc.DrawDrawing(drawing);
            }
            var target = new System.Windows.Media.Imaging.RenderTargetBitmap(300, 100, 96, 96, PixelFormats.Pbgra32);
            target.Render(visual);
            var shown = Pixels(target);
            var done = Pixels(CanvasRenderer.Render(document.State, 1));

            var (worst, at, off, painted) = (0, 0, 0, 0);
            for (var y = 0; y < 100; y++)
                for (var x = 0; x < 300; x++)
                {
                    var i = y * 300 + x;
                    var d = Math.Abs((int)(done[i] >> 16 & 255) - (int)(shown[i] >> 16 & 255));
                    if (d > worst) (worst, at) = (d, i);
                    if (d > 24) off++;
                    if ((done[i] >> 16 & 255) < 250) painted++;
                }
            // No dark spots where the pieces overlap, and the edge in the same place. A sharp edge is
            // one pixel that a drawn shape smooths a little differently, as for strokes of one size.
            Assert.True(worst <= (fade == 0 ? 72 : 32), $"fade {fade}: differs by up to {worst} at ({at % 300}, {at / 300}): done {done[at]:X8}, shown {shown[at]:X8}");
            Assert.True(off < painted / 25, $"fade {fade}: {off} of {painted} pixels differ by more than 24");
            Assert.True(Thickness(document.State, 60) < Thickness(document.State, 230));
        }
        finally
        {
            (tool.Color, tool.Fade) = (Colors.Black, 0.5);
        }
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(0.5)]
    [InlineData(1.0)]
    public void Paint_looks_the_same_while_painted_as_once_it_is_done(double fade)
    {
        var document = new CanvasDocument("c", CanvasState.Blank(200, 100));
        var tool = new BrushTool(document, BrushMode.Paint) { Color = Colors.Blue, Size = 40, Fade = fade };
        try
        {
            Stroke(tool, new(40, 50), new(160, 50));

            // The preview, as it is shown while painting, over the same white canvas.
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, 200, 100));
                dc.DrawDrawing(BrushTool.PaintPreview([new(40, 50), new(160, 50)], Colors.Blue, 40, fade));
            }
            var target = new System.Windows.Media.Imaging.RenderTargetBitmap(200, 100, 96, 96, PixelFormats.Pbgra32);
            target.Render(visual);
            var shown = Pixels(target);

            // Across the stroke, from its middle out past its edge.
            foreach (var y in new[] { 50, 56, 62, 66, 69, 72 })
            {
                var done = PixelAt(document.State, 100, y);
                var preview = shown[y * 200 + 100];
                // The red channel shows how much blue covers the white.
                var difference = Math.Abs((int)(done >> 16 & 255) - (int)(preview >> 16 & 255));
                // The one pixel at a sharp edge is smoothed a little differently by a drawn line.
                var allowed = fade == 0 && y == 69 ? 40 : 24;
                Assert.True(difference <= allowed, $"fade {fade}, {y - 50} px from the middle: done {done:X8}, while painting {preview:X8}");
            }
        }
        finally
        {
            (tool.Color, tool.Fade) = (Colors.Black, 0.5);
        }
    }

    [Fact]
    public void Paint_is_kept_as_pure_colour_on_a_mask()
    {
        var document = RedAndBlue();
        var tool = new BrushTool(document, BrushMode.Paint) { Color = Colors.Lime, Size = 20, Fade = 0 };
        try
        {
            Stroke(tool, new(50, 50), new(150, 50));
            Assert.Equal(0xFF00FF00, PixelAt(document.State, 100, 50));
            Assert.Equal(0xFF00FF00, PixelAt(document.State, 100, 58)); // inside the sharp edge
            Assert.Equal(Blue, PixelAt(document.State, 120, 62)); // outside it
            Assert.Equal(Red, PixelAt(document.State, 20, 50)); // beyond the end

            // The paint does not hold any of the photo underneath.
            var mask = Mask(document);
            var alone = document.State with { Layers = [mask], Background = Colors.Transparent };
            Assert.Equal(0xFF00FF00, PixelAt(alone, 60, 50));
            Assert.Equal(0xFF00FF00, PixelAt(alone, 140, 50));
            Assert.Equal(0u, PixelAt(alone, 100, 75));
        }
        finally
        {
            (tool.Color, tool.Fade) = (Colors.Black, 0.5);
        }
    }

    [Fact]
    public void Half_opaque_paint_stays_half_opaque_however_often_it_is_painted_over()
    {
        var document = RedAndBlue();
        var tool = new BrushTool(document, BrushMode.Paint) { Color = Color.FromArgb(128, 0, 255, 0), Size = 30, Fade = 0 };
        try
        {
            // Back and forth over the same spot in one stroke.
            Stroke(tool, new(40, 50), new(60, 50), new(40, 52), new(60, 48), new(40, 50));
            var mixed = PixelAt(document.State, 50, 50);
            Assert.InRange(Channel(mixed, 16), 125, 129); // red half covered
            Assert.InRange(Channel(mixed, 8), 126, 130); // green half shown

            // A second stroke adds a second coat, as it should.
            Stroke(tool, new Point(50, 50));
            Assert.InRange(Channel(PixelAt(document.State, 50, 50), 16), 62, 66);
        }
        finally
        {
            (tool.Color, tool.Fade) = (Colors.Black, 0.5);
        }
    }

    [Theory]
    [InlineData(0.0, 0.9, 1.0)] // a sharp edge is solid up to its last pixel
    [InlineData(0.5, 0.25, 1.0)]
    [InlineData(0.5, 0.75, 0.5)]
    [InlineData(1.0, 0.0, 1.0)] // fading from the middle
    [InlineData(1.0, 0.5, 0.5)]
    [InlineData(1.0, 0.8, 0.104)]
    public void Fade_decides_how_soft_the_edge_is(double fade, double distance, double expected)
    {
        Assert.Equal(expected, BrushTool.Weight(distance, fade, radius: 100), 3);
        Assert.Equal(0, BrushTool.Weight(1, fade, radius: 100));
    }

    [Fact]
    public void Even_a_sharp_edge_is_smoothed_over_one_pixel()
    {
        Assert.InRange(BrushTool.Weight(0.95, 0, radius: 10), 0.05, 0.95); // the outer pixel of 10
        Assert.Equal(1, BrushTool.Weight(0.85, 0, radius: 10));
    }

    [Fact]
    public void A_soft_brush_paints_less_towards_its_edge()
    {
        var document = RedAndBlue();
        var tool = new BrushTool(document, BrushMode.Paint) { Color = Colors.White, Size = 40, Fade = 1 };
        try
        {
            Stroke(tool, new Point(150, 50));
            var (middle, edge) = (PixelAt(document.State, 150, 50), PixelAt(document.State, 150, 66));
            Assert.InRange(Channel(middle, 16), 250, 255); // the middle pixel is half a pixel off-centre
            Assert.InRange(Channel(edge, 16), 1, 60); // mostly still blue
        }
        finally
        {
            (tool.Color, tool.Fade) = (Colors.Black, 0.5);
        }
    }

    [Fact]
    public void Alt_click_takes_the_paint_colour_but_marks_the_spot_when_cloning()
    {
        var document = RedAndBlue();
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var s = new EditorSurface { Document = document, ShowRulers = false };
                s.Measure(new Size(800, 600));
                s.Arrange(new Rect(0, 0, 800, 600));
                var tool = new BrushTool(document, BrushMode.Paint) { Color = Color.FromArgb(200, 0, 0, 0) };
                s.StartTool(tool);
                s.PointerDown(s.ToScreen(new Point(150, 50)), 1, ModifierKeys.Alt);
                Assert.Equal(Color.FromArgb(200, 0, 0, 255), tool.Color);
                Assert.Single(document.State.Layers);

                tool.Mode = BrushMode.Clone;
                s.PointerDown(s.ToScreen(new Point(20, 50)), 1, ModifierKeys.Alt);
                Assert.True(tool.HasSource);
                Assert.Equal(Color.FromArgb(200, 0, 0, 255), tool.Color);
                tool.Color = Colors.Black;
            }
            catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failure);
    }

    [Fact]
    public void A_gradient_stroke_runs_from_the_first_colour_to_the_second()
    {
        var document = CanvasDocument.FromPhoto(new LoadedPhoto("w", FromPixels(Enumerable.Repeat(0xFFFFFFFFu, 200 * 100).ToArray(), 200, 100)));
        var tool = new BrushTool(document, BrushMode.Paint) { Size = 16, Fade = 0, Color = Colors.Red, Color2 = Colors.Blue, Gradient = true };
        try
        {
            Stroke(tool, new(20, 50), new(60, 50), new(100, 50), new(140, 50), new(180, 50));
        }
        finally
        {
            tool.Gradient = false;
            tool.Color = Colors.Black;
        }

        uint start = PixelAt(document.State, 22, 50), middle = PixelAt(document.State, 100, 50), end = PixelAt(document.State, 178, 50);
        Assert.True((start >> 16 & 255) > 220 && (start & 255) < 30, $"start {start:X8}");
        Assert.True((end & 255) > 220 && (end >> 16 & 255) < 30, $"end {end:X8}");
        Assert.True((middle >> 16 & 255) is > 90 and < 170 && (middle & 255) is > 90 and < 170, $"middle {middle:X8}");
        Assert.Equal(0xFFFFFFFF, PixelAt(document.State, 100, 80));
    }

    [Fact]
    public void A_gradient_fill_on_the_background_goes_on_a_new_mask_in_the_dragged_direction()
    {
        var document = CanvasDocument.FromPhoto(new LoadedPhoto("w", FromPixels(Enumerable.Repeat(0xFFFFFFFFu, 200 * 100).ToArray(), 200, 100)));
        var photo = document.State.Layers[0];

        Assert.Null(Bucket.FillGradientAsync(document, new Point(0, 50), new Point(200, 50), Colors.Red, Colors.Blue, 10).Result);

        Assert.Same(photo, document.State.Layers[0]);
        var fill = Assert.IsType<AreaFill>(Assert.Single(Mask(document).Fills));
        Assert.NotNull(fill.Gradient);
        uint left = PixelAt(document.State, 2, 50), right = PixelAt(document.State, 197, 50), top = PixelAt(document.State, 100, 2);
        Assert.True((left >> 16 & 255) > 240 && (left & 255) < 15, $"left {left:X8}");
        Assert.True((right & 255) > 240 && (right >> 16 & 255) < 15, $"right {right:X8}");
        Assert.Equal(top, PixelAt(document.State, 100, 97)); // the same all the way across the drag

        // Dragging again on the filled area turns the gradient around, in the same fill.
        Assert.Null(Bucket.FillGradientAsync(document, new Point(100, 0), new Point(100, 100), Colors.Green, Colors.Yellow, 10).Result);
        Assert.Single(Mask(document).Fills);
        Assert.NotEqual(PixelAt(document.State, 100, 2), PixelAt(document.State, 100, 97));

        var reopened = CanvasFile.Load(SaveToStream(document.State));
        var again = Assert.IsType<AreaFill>(Assert.Single(reopened.Layers.OfType<DrawingLayer>().Single().Fills));
        Assert.Equal(Assert.IsType<AreaFill>(Mask(document).Fills[0]).Gradient, again.Gradient);
    }

    private static MemoryStream SaveToStream(CanvasState state)
    {
        var stream = new MemoryStream();
        CanvasFile.Save(state, stream);
        stream.Position = 0;
        return stream;
    }

    [Fact]
    public void A_cancelled_stroke_changes_nothing()
    {
        var document = RedAndBlue();
        var tool = new BrushTool(document, BrushMode.Smudge) { Size = 20 };
        tool.PointerDown(new Point(90, 50), Matrix.Identity, ModifierKeys.None, 1);
        tool.PointerMove(new Point(130, 50), Matrix.Identity, ModifierKeys.None);
        tool.PointerUp(cancelled: true);
        Assert.Single(document.State.Layers);
        Assert.False(document.CanUndo);

        // And the next stroke starts from the real picture again.
        Stroke(tool, new Point(150, 50));
        Assert.Null(document.State.Layers.OfType<DrawingLayer>().FirstOrDefault()); // a click on one colour changes nothing
    }

    [Fact]
    public void Spray_scatters_specks_of_pure_colour_within_the_brush()
    {
        var document = RedAndBlue();
        var tool = new BrushTool(document, BrushMode.Spray) { Color = Colors.Lime, Size = 40, Fade = 0, Strength = 0.5 };
        try
        {
            Assert.True(tool.UsesColor);
            Stroke(tool, new Point(50, 50));
            var mask = Mask(document);
            Assert.IsType<ImagePatch>(Assert.Single(mask.Fills));

            // Specks, not a solid dab: some of the brush is painted and some is not, and only in lime.
            var alone = Pixels(CanvasRenderer.Render(document.State with { Layers = [mask], Background = Colors.Transparent }, 1));
            int painted = 0, inside = 0;
            for (var y = 0; y < 100; y++)
                for (var x = 0; x < 200; x++)
                {
                    var p = alone[y * 200 + x];
                    var distance = Math.Sqrt((x + 0.5 - 50) * (x + 0.5 - 50) + (y + 0.5 - 50) * (y + 0.5 - 50));
                    if (distance > 22) Assert.Equal(0u, p); // never past the edge (a speck is under a pixel wide)
                    if (distance >= 20) continue;
                    inside++;
                    if (p >> 24 == 0) continue;
                    painted++;
                    Assert.Equal(0, Channel(p, 16));
                    Assert.Equal(0, Channel(p, 0));
                }
            Assert.InRange(painted, 1, inside * 0.6);

            // Sweeping it along sprays more.
            Stroke(tool, new(30, 30), new(70, 30), new(110, 30), new(150, 30), new(190, 30));
            Assert.Equal(2, Mask(document).Fills.Count);
        }
        finally
        {
            (tool.Color, tool.Fade, tool.Strength) = (Colors.Black, 0.5, 0.6);
        }
    }

    [Fact]
    public void More_density_sprays_more_specks()
    {
        int Specks(double density)
        {
            var document = RedAndBlue();
            var tool = new BrushTool(document, BrushMode.Spray) { Color = Colors.Lime, Size = 60, Fade = 0.5, Strength = density };
            try
            {
                Stroke(tool, new Point(100, 50));
                var alone = document.State with { Layers = [Mask(document)], Background = Colors.Transparent };
                return Pixels(CanvasRenderer.Render(alone, 1)).Count(p => p >> 24 != 0);
            }
            finally
            {
                (tool.Color, tool.Fade, tool.Strength) = (Colors.Black, 0.5, 0.6);
            }
        }
        Assert.True(Specks(1) > 2 * Specks(0.05));
    }
}
