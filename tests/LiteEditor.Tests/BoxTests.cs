using System.IO.Compression;
using System.Text;
using System.Windows;
using System.Windows.Media;
using LiteEditor.Controls;
using LiteEditor.Imaging;
using LiteEditor.Models;
using static LiteEditor.Tests.TestImages;

namespace LiteEditor.Tests;

/// <summary>Text, boxes and speech boxes.</summary>
public class BoxTests
{
    private const uint White = 0xFFFFFFFF, Black = 0xFF000000, Red = 0xFFFF0000;

    private static CanvasDocument With(BoxShape shape, int width = 1000, int height = 500)
    {
        var document = new CanvasDocument("c", CanvasState.Blank(width, height));
        document.AddBox(shape);
        return document;
    }

    private static CanvasDocument With(BoxLayer box, int width = 400, int height = 300)
    {
        var document = new CanvasDocument("c", CanvasState.Blank(width, height) with { Layers = [box] });
        document.Select(box);
        return document;
    }

    private static uint PixelAt(CanvasState state, double x, double y, double scale = 1) =>
        Crop(CanvasRenderer.Render(state, scale), (int)(x * scale), (int)(y * scale), 1, 1)[0];

    private static void AssertClose(Point expected, Point actual) =>
        Assert.True((expected - actual).Length < 1e-6, $"{expected} is not {actual}");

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

    // ---- Text ----

    [Fact]
    public void Text_box_is_as_high_as_its_text_and_grows_downwards()
    {
        var document = With(BoxShape.None);
        var oneLine = document.TargetBox!;
        document.BoxText = "one\ntwo\nthree";
        var threeLines = document.TargetBox!;

        Assert.InRange(threeLines.Size.Height / oneLine.Size.Height, 2.4, 3);
        Assert.Equal(oneLine.Bounds.Top, threeLines.Bounds.Top, 6);
        Assert.Equal(oneLine.Size.Width, threeLines.Size.Width);

        document.BoxText = "a few words that need to wrap";
        document.LayerWidth = 150;
        Assert.True(document.TargetBox!.Size.Height > threeLines.Size.Height);
    }

    [Fact]
    public void Box_grows_for_its_text_but_does_not_shrink()
    {
        var document = With(BoxShape.Rounded);
        document.LayerHeight = 30;
        var small = document.LayerHeight;
        document.BoxText = "one\ntwo\nthree\nfour";
        var grown = document.LayerHeight;
        Assert.True(grown > small);
        document.BoxText = "one";
        Assert.Equal(grown, document.LayerHeight);
    }

    [Fact]
    public void Typing_is_one_undo_step_and_an_empty_text_box_disappears()
    {
        var document = With(BoxShape.None);
        var added = document.State;
        foreach (var text in new[] { "H", "He", "Hel", "Hello" }) document.BoxText = text;
        document.FinishText();
        Assert.Equal("Hello", document.TargetBox!.Text);
        document.Undo();
        Assert.Same(added, document.State);

        document.BoxText = "  ";
        document.FinishText();
        Assert.Empty(document.State.Layers);
        document.Undo();
        Assert.Same(added, document.State);

        var box = With(BoxShape.Box);
        box.BoxText = "";
        box.FinishText();
        Assert.Single(box.State.Layers); // a box is visible without text
    }

    [Fact]
    public void Unfinished_typing_is_kept_when_switching_canvas()
    {
        var workspace = new Workspace();
        var document = workspace.NewCanvas();
        document.AddBox(BoxShape.None);
        document.BoxText = "half a sent";
        workspace.NewCanvas();
        document.Undo();
        Assert.Equal("Text", document.TargetBox!.Text);
        document.Redo();
        Assert.Equal("half a sent", document.TargetBox!.Text);
    }

    [Fact]
    public void Text_is_drawn_in_its_colour_inside_its_box_at_every_size()
    {
        var document = With(BoxShape.None, 600, 300);
        document.BoxText = "Many words that wrap over several lines in this box";
        document.BoxTextColor = Colors.Red;
        document.FinishText();
        foreach (var scale in new[] { 1.0, 3.0 })
        {
            var image = CanvasRenderer.Render(document.State, scale);
            var pixels = Pixels(image);
            var b = document.TargetBox!.Bounds;
            b.Scale(scale, scale);
            var inked = Enumerable.Range(0, pixels.Length).Where(i => pixels[i] != White)
                .Select(i => new Point(i % image.PixelWidth + 0.5, i / image.PixelWidth + 0.5)).ToList();
            Assert.Contains(Red, pixels);
            Assert.All(inked, p => Assert.True(b.Contains(p)));
            // The last line is inked too, so nothing was cut off.
            Assert.True(inked.Max(p => p.Y) > b.Bottom - b.Height / 4);
        }
    }

    [Fact]
    public void Unknown_fonts_fall_back()
    {
        var document = With(BoxShape.None);
        document.BoxFont = "No Such Font 123";
        Assert.Contains(Pixels(CanvasRenderer.Render(document.State, 1)), p => p == Black);
    }

    // ---- Boxes ----

    [Fact]
    public void Box_has_exact_edges_with_the_outline_inside()
    {
        var document = With(new BoxLayer("b", new Point(100, 80), new Size(120, 60))
            { Shape = BoxShape.Box, Fill = Colors.Red, OutlineWidth = 4 });
        Assert.Equal(White, PixelAt(document.State, 39, 80));
        Assert.Equal(Black, PixelAt(document.State, 40, 80));
        Assert.Equal(Black, PixelAt(document.State, 43, 80));
        Assert.Equal(Red, PixelAt(document.State, 44, 80));
        Assert.Equal(Black, PixelAt(document.State, 159, 109));
        Assert.Equal(White, PixelAt(document.State, 160, 109));
        Assert.Equal(1, CanvasRenderer.FullDetailScale(document.State, out _));
    }

    [Theory]
    [InlineData(BoxShape.Speech, 0)]
    [InlineData(BoxShape.SpeechOval, 0)]
    [InlineData(BoxShape.Speech, 35)]
    [InlineData(BoxShape.SpeechOval, -120)]
    public void Speech_box_points_to_its_tip(BoxShape shape, double rotation)
    {
        foreach (var tip in new[] { new Point(60, 280), new Point(380, 150), new Point(200, 20), new Point(20, 20) })
        {
            var box = new BoxLayer("b", new Point(200, 150), new Size(120, 70), rotation)
                { Shape = shape, Fill = Colors.Red, OutlineWidth = 0 }.WithTailTip(tip);
            AssertClose(tip, box.TailTip);
            var document = With(box);

            // Filled all the way from inside the box to just short of the tip, and nothing beyond it.
            // The tail of an oval comes from its centre, and that of a box from the nearest part of it.
            var toCanvas = Matrix.Identity;
            toCanvas.Rotate(rotation);
            toCanvas.Translate(200, 150);
            var root = shape == BoxShape.SpeechOval ? box.Center
                : toCanvas.Transform(new Point(Math.Clamp(box.Tail.X * 120, -38, 38), Math.Clamp(box.Tail.Y * 70, -13, 13)));
            var direction = tip - root;
            for (var share = 0.0; share < 0.9; share += 0.05)
            {
                var p = root + direction * share;
                Assert.Equal(Red, PixelAt(document.State, p.X, p.Y));
                Assert.True(box.Contains(p));
            }
            var beyond = root + direction * 1.04;
            Assert.Equal(White, PixelAt(document.State, beyond.X, beyond.Y));
            Assert.True(Rect.Inflate(box.Extent, 1e-6, 1e-6).Contains(tip));
        }
    }

    [Fact]
    public void Tail_inside_the_box_is_simply_not_there()
    {
        var box = new BoxLayer("b", new Point(200, 150), new Size(120, 70)) { Shape = BoxShape.Speech, Tail = new Vector(0, 0) };
        Assert.True(box.Contains(box.Center));
        CanvasRenderer.Render(With(box).State, 1);
    }

    [Fact]
    public void Text_box_turned_into_a_box_becomes_visible()
    {
        var document = With(BoxShape.None);
        document.BoxShape = BoxShape.Speech;
        Assert.Equal(Colors.White, document.BoxFill);
        Assert.Equal("Speech box", document.TargetHeading);
        document.BoxFill = Colors.Red;
        document.Commit();
        document.BoxShape = BoxShape.Oval;
        Assert.Equal(Colors.Red, document.BoxFill);
    }

    [Fact]
    public void Empty_outline_can_frame_a_photo_without_covering_it()
    {
        var frame = new BoxLayer("b", new Point(100, 100), new Size(100, 100)) { Shape = BoxShape.Box, Fill = Colors.Transparent, OutlineWidth = 4 };
        Assert.False(frame.Contains(new Point(100, 100)));
        Assert.True(frame.Contains(new Point(52, 100)));
        Assert.True((frame with { Text = "Hi" }).Contains(new Point(100, 100)));
        Assert.True((frame with { Fill = Colors.White }).Contains(new Point(100, 100)));
    }

    [Fact]
    public void Turning_a_box_never_turns_the_canvas()
    {
        var document = With(new BoxLayer("b", new Point(200, 150), new Size(400, 300)) { Shape = BoxShape.Box });
        document.RotateQuarter(clockwise: true);
        Assert.Equal((400, 300), (document.State.Width, document.State.Height));
    }

    [Fact]
    public void Fitting_the_canvas_includes_the_tail()
    {
        var document = With(new BoxLayer("b", new Point(200, 100), new Size(100, 60)) { Shape = BoxShape.Speech, OutlineWidth = 0 }
            .WithTailTip(new Point(130, 220)));
        document.FitCanvasToContents();
        Assert.Equal((120, 150), (document.State.Width, document.State.Height));
        AssertClose(new Point(0, 150), document.TargetBox!.TailTip);
    }

    // ---- Resizing ----

    [Theory]
    [InlineData(0)]
    [InlineData(40)]
    public void Dragging_a_side_changes_only_that_side_and_not_the_text(double rotation) =>
        OnSurface(With(new BoxLayer("b", new Point(200, 150), new Size(160, 90), rotation) { Shape = BoxShape.Box, Text = "Hi", FontSize = 20 }), s =>
        {
            var document = s.Document!;
            var before = document.TargetBox!;
            var right = (Vector)before.Corners[1] - (Vector)before.Corners[0];
            right.Normalize();
            var handle = before.Center + right * 80;
            s.PointerDown(s.ToScreen(handle), 1);
            s.PointerMove(s.ToScreen(handle + right * 50), false);
            s.PointerUp();

            var after = document.TargetBox!;
            Assert.Equal(210, after.Size.Width, 3);
            Assert.Equal(90, after.Size.Height, 6);
            Assert.Equal(20, after.FontSize);
            AssertClose(before.Corners[0], after.Corners[0]);
            AssertClose(before.Corners[3], after.Corners[3]);
        });

    [Fact]
    public void Dragging_a_corner_reshapes_and_with_shift_scales_the_text() =>
        OnSurface(With(new BoxLayer("b", new Point(200, 150), new Size(160, 80)) { Shape = BoxShape.Box, Text = "Hi", FontSize = 20, OutlineWidth = 2 }), s =>
        {
            var document = s.Document!;
            var before = document.State;
            s.PointerDown(s.ToScreen(new Point(280, 190)), 1);
            s.PointerMove(s.ToScreen(new Point(300, 250)), false);
            s.PointerUp();
            Assert.Equal(new Rect(120, 110, 180, 140), document.TargetBox!.Bounds);
            Assert.Equal(20, document.TargetBox.FontSize);

            document.Undo();
            Assert.Same(before, document.State);
            s.PointerDown(s.ToScreen(new Point(280, 190)), 1);
            s.PointerMove(s.ToScreen(new Point(360, 230)), shift: true);
            s.PointerUp();
            Assert.Equal(240, document.TargetBox!.Size.Width, 6);
            Assert.Equal((30, 3), (document.TargetBox.FontSize, document.TargetBox.OutlineWidth));
        });

    [Fact]
    public void Dragged_sides_snap_unless_the_text_needs_the_room() =>
        OnSurface(With(new BoxLayer("b", new Point(200, 150), new Size(160, 120)) { Shape = BoxShape.Box, Text = "a\nb", FontSize = 30 }), s =>
        {
            var document = s.Document!;
            document.Apply(document.State with { Guides = [new Guide(true, 320), new Guide(false, 100)] });
            s.PointerDown(s.ToScreen(new Point(280, 150)), 1);
            s.PointerMove(s.ToScreen(new Point(318, 190)), false, snap: true);
            s.PointerUp();
            Assert.Equal(new Rect(120, 90, 200, 120), document.TargetBox!.Bounds);

            var needed = document.TargetBox.ResizedFrom(0, 1, new Point(220, 95)).Size.Height;
            Assert.True(needed > 60);
            s.PointerDown(s.ToScreen(new Point(220, 210)), 1);
            s.PointerMove(s.ToScreen(new Point(220, 101)), false, snap: true);
            s.PointerUp();
            Assert.Equal(90, document.TargetBox.Bounds.Top, 6);
            Assert.Equal(needed, document.TargetBox.Size.Height, 6);
        });

    [Fact]
    public void Tail_can_be_dragged_and_double_click_edits_the_text() =>
        OnSurface(With(new BoxLayer("b", new Point(200, 150), new Size(160, 90)) { Shape = BoxShape.Speech }.WithTailTip(new Point(150, 250))), s =>
        {
            var (edits, canvases) = (0, 0);
            s.EditTextRequested += (_, _) => edits++;
            s.NewCanvasRequested += (_, _) => canvases++;
            s.PointerDown(s.ToScreen(new Point(150, 250)), 1);
            s.PointerMove(s.ToScreen(new Point(330, 40)), false);
            s.PointerUp();
            AssertClose(new Point(330, 40), s.Document!.TargetBox!.TailTip);

            s.PointerDown(s.ToScreen(new Point(200, 150)), 2);
            Assert.False(s.IsDragging);
            Assert.Equal((1, 0), (edits, canvases));
        });

    // ---- Copying and saving ----

    [Fact]
    public void Other_programs_receive_a_box_with_its_tail()
    {
        var box = new BoxLayer("b", new Point(200, 100), new Size(100, 60)) { Shape = BoxShape.Speech, OutlineWidth = 0 }.WithTailTip(new Point(130, 220));
        var image = CanvasRenderer.RenderLayer(box);
        Assert.Equal((120, 150), (image.PixelWidth, image.PixelHeight));
        Assert.Equal(0u, Crop(image, 119, 149, 1, 1)[0]);
    }

    [Fact]
    public void Pasting_into_a_smaller_canvas_scales_text_and_box_together()
    {
        var copied = With(BoxShape.Speech, 2000, 1500).TargetBox!;
        var small = new CanvasDocument("s", CanvasState.Blank(200, 200));
        small.PasteLayer(copied, 1);
        Assert.Equal(copied.FontSize / copied.Size.Width, small.TargetBox!.FontSize / small.TargetBox.Size.Width, 6);
        Assert.True(small.TargetBox.Size.Width <= 200.001);
    }

    private static string LayoutJson(Stream stream)
    {
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
        return new StreamReader(zip.GetEntry("canvas.json")!.Open(), Encoding.UTF8).ReadToEnd();
    }

    [Fact]
    public void Boxes_survive_saving_in_the_right_order()
    {
        var document = new CanvasDocument("c", CanvasState.Blank(800, 600));
        document.AddBox(BoxShape.Oval);
        document.AddPhotos([NoisePhoto(100, 80)]);
        document.AddBox(BoxShape.Speech);
        document.BoxText = "Line one\r\n“två” ✓";
        document.BoxFont = "Georgia";
        document.BoxBold = document.BoxItalic = document.BoxAlignRight = true;
        document.BoxFill = Color.FromArgb(100, 1, 2, 3);
        document.BoxOutlineWidth = 2.5;
        document.LayerRotation = 12.5;
        document.AddPhotos([NoisePhoto(50, 50, 2)]);
        document.AddBox(BoxShape.None);

        using var stream = new MemoryStream();
        CanvasFile.Save(document.State, stream);
        Assert.Contains("\"version\": 3", LayoutJson(stream));
        var loaded = CanvasFile.Load(stream);

        Assert.Equal(document.State.Layers.Select(l => l.GetType()), loaded.Layers.Select(l => l.GetType()));
        foreach (var (a, b) in document.State.Layers.Zip(loaded.Layers))
            if (a is BoxLayer box) Assert.Equal(box, (BoxLayer)b with { Id = box.Id });
        Assert.Equal(Pixels(CanvasRenderer.Render(document.State, 1)), Pixels(CanvasRenderer.Render(loaded, 1)));
    }

    [Theory]
    [InlineData("\"shape\": \"Speech\"", "\"shape\": \"Cloud\"")]
    [InlineData("\"shape\": \"Speech\"", "\"shape\": 99")]
    [InlineData("\"index\": 0", "\"index\": 7")]
    [InlineData("\"fill\": \"#FFFFFFFF\"", "\"fill\": \"white-ish\"")]
    [InlineData("\"fontSize\": 33", "\"fontSize\": -1")]
    public void Damaged_boxes_give_a_clear_error(string good, string bad)
    {
        using var stream = new MemoryStream();
        CanvasFile.Save(With(BoxShape.Speech, 900, 600).State, stream);
        var json = LayoutJson(stream);
        Assert.Contains(good, json);

        using var damaged = new MemoryStream();
        using (var zip = new ZipArchive(damaged, ZipArchiveMode.Create, leaveOpen: true))
        using (var writer = new StreamWriter(zip.CreateEntry("canvas.json").Open())) writer.Write(json.Replace(good, bad));
        Assert.Contains("damaged", Assert.Throws<InvalidDataException>(() => CanvasFile.Load(damaged)).Message);
    }
}
