using System.IO.Compression;
using System.Text;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LiteEditor.Controls;
using LiteEditor.Imaging;
using LiteEditor.Models;
using static LiteEditor.Tests.TestImages;

namespace LiteEditor.Tests;

/// <summary>Cropping and the magic wand.</summary>
public class CutoutTests
{
    private const uint White = 0xFFFFFFFF, Red = 0xFFFF0000, Blue = 0xFF0000FF;

    /// <summary>Draws a picture from text: one character per pixel.</summary>
    private static BitmapSource Picture(string rows)
    {
        var lines = rows.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var pixels = lines.SelectMany(l => l).Select(c => c switch { 'r' => Red, 'b' => Blue, _ => White }).ToArray();
        return FromPixels(pixels, lines[0].Length, lines.Length);
    }

    private static string Show(byte[] selection, int width) => string.Join("\n",
        selection.Chunk(width).Select(row => string.Concat(row.Select(s => s == 1 ? '#' : '.'))));

    private static string Rows(string text) => string.Join("\n", text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    private static Int32Rect Whole(BitmapSource s) => new(0, 0, s.PixelWidth, s.PixelHeight);

    private static WandClick Click(int x, int y, WandMode mode = WandMode.Replace, int tolerance = 10, bool connected = true) =>
        new(x, y, mode, tolerance, connected);

    // ---- Wand: selecting ----

    private const string Islands = """
        wwwwwwww
        wrrrrrrw
        wrwwwwrw
        wrwwwwrw
        wrrrrrrw
        wwwwwwww
        """;

    [Fact]
    public void Wand_selects_connected_pixels_or_the_colour_everywhere()
    {
        var wand = new MagicWand(Picture(Islands), new Int32Rect(0, 0, 8, 6), null);
        Assert.Equal(Rows("""
            ########
            #......#
            #......#
            #......#
            #......#
            ########
            """), Show(wand.Select([Click(0, 0)]), 8));
        Assert.Equal(Rows("""
            ########
            #......#
            #.####.#
            #.####.#
            #......#
            ########
            """), Show(wand.Select([Click(0, 0, connected: false)]), 8));
    }

    [Fact]
    public void Wand_adds_takes_away_and_starts_again()
    {
        var wand = new MagicWand(Picture(Islands), new Int32Rect(0, 0, 8, 6), null);
        var outer = Click(0, 0);
        var inner = Click(3, 2, WandMode.Add);
        Assert.Equal(32, wand.Select([outer, inner]).Sum(b => b));
        Assert.Equal(8, wand.Select([outer, inner, Click(0, 0, WandMode.Subtract)]).Sum(b => b));
        Assert.Equal(16, wand.Select([outer, inner, Click(1, 1)]).Sum(b => b)); // a plain click: only red
        Assert.Equal(32, wand.Select([outer, inner]).Sum(b => b)); // and taken back again
        Assert.Equal(0, wand.Select([]).Sum(b => b));
    }

    [Fact]
    public void Wand_tolerance_decides_how_different_a_colour_may_be()
    {
        var ramp = Enumerable.Range(0, 256).SelectMany(v => Enumerable.Repeat(0xFF000000 | (uint)v * 0x010101, 1)).ToArray();
        var wand = new MagicWand(FromPixels(ramp, 256, 1), new Int32Rect(0, 0, 256, 1), null);
        var selected = wand.Select([Click(100, 0, tolerance: 20)]);
        var (first, last) = (Array.IndexOf(selected, (byte)1), Array.LastIndexOf(selected, (byte)1));
        Assert.Equal(last - first + 1, selected.Sum(b => b));
        Assert.InRange(first, 78, 84); // about 20 steps of grey either way
        Assert.InRange(last, 116, 122);
        Assert.Equal(256, wand.Select([Click(100, 0, tolerance: WandTool.MaxTolerance)]).Sum(b => b));
    }

    /// <summary>The smallest tolerance at which clicking the first colour also selects the second.</summary>
    private static int ToleranceBetween(uint a, uint b)
    {
        // Two halves, so that neither is so small that it counts as a speck.
        var pixels = Enumerable.Range(0, 32).Select(i => i % 8 < 4 ? a : b).ToArray();
        var wand = new MagicWand(FromPixels(pixels, 8, 4), new Int32Rect(0, 0, 8, 4), null);
        return Enumerable.Range(0, 256).First(t => wand.Select([Click(0, 0, tolerance: t)])[7] == 1);
    }

    [Fact]
    public void Wand_compares_colours_as_they_look()
    {
        // The same change counts for more in green, which the eye sees best, than in blue.
        Assert.True(ToleranceBetween(0xFF808080, 0xFF809880) > ToleranceBetween(0xFF808080, 0xFF808098) * 6 / 5);
        // A shade of a strong red is closer than the same change in grey.
        Assert.True(ToleranceBetween(0xFFFF0000, 0xFFFF2000) < ToleranceBetween(0xFF404040, 0xFF406040) / 2);
        Assert.Equal(0, ToleranceBetween(0xFF123456, 0xFF123456));
        // Opacity counts as well.
        Assert.True(ToleranceBetween(0xFF808080, 0x80404040) > 100);
    }

    [Fact]
    public void Following_gradients_selects_a_whole_fading_sky_but_stops_at_an_edge()
    {
        // A sky that fades from deep blue to pale over 300 pixels, slightly noisy, above a dark rock.
        const int w = 300, h = 60;
        var random = new Random(5);
        var pixels = new uint[w * h];
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                byte C(double from, double to) => (byte)Math.Clamp(from + (to - from) * x / (w - 1) + random.Next(-2, 3), 0, 255);
                pixels[y * w + x] = y < 40
                    ? 0xFF000000u | (uint)C(30, 220) << 16 | (uint)C(80, 235) << 8 | C(200, 255)
                    : 0xFF000000u | (uint)C(90, 110) << 16 | (uint)C(60, 75) << 8 | C(40, 50);
            }
        var wand = new MagicWand(FromPixels(pixels, w, h), new Int32Rect(0, 0, w, h), null);

        var plain = wand.Select([Click(10, 10, tolerance: 24)]);
        Assert.InRange(plain.Sum(b => b), 1, w * 40 / 3);

        var sky = wand.Select([Click(10, 10, tolerance: 24) with { FollowGradients = true }]);
        Assert.Equal(w * 40, sky.Sum(b => b));
        Assert.All(sky.Skip(w * 40), b => Assert.Equal(0, b));

        // It only ever adds to what the wand selects without it.
        Assert.All(Enumerable.Range(0, w * h), i => Assert.True(sky[i] >= plain[i]));
        var everywhere = wand.Select([Click(10, 10, tolerance: 24, connected: false) with { FollowGradients = true }]);
        Assert.Equal(w * 40, everywhere.Sum(b => b));
    }

    // ---- Wand: refining ----

    private static MagicWand Plain(int w, int h, Int32Rect? area = null, PhotoMask? mask = null) =>
        new(FromPixels(Enumerable.Repeat(White, w * h).ToArray(), w, h), area ?? new Int32Rect(0, 0, w, h), mask);

    private static BrushStroke Stroke(double radius, bool erase, params Point[] points) => new([.. points], radius, erase);

    [Fact]
    public void The_brush_paints_into_and_out_of_the_selection()
    {
        const int w = 40, h = 30;
        var wand = Plain(w, h, new Int32Rect(0, 0, 30, 30));
        bool At(byte[] s, int x, int y) => s[y * w + x] == 1;

        var painted = wand.Select([Stroke(3, false, new(5, 15), new(35, 15))]);
        Assert.True(At(painted, 20, 12)); // its middle is 2.5 from the line
        Assert.False(At(painted, 20, 11)); // 3.5
        Assert.True(At(painted, 3, 15)); // round ends
        Assert.False(At(painted, 1, 15));
        Assert.False(At(painted, 31, 15)); // outside the area that can be selected

        // Painting out, after a click that selected everything.
        var rubbed = wand.Select([Click(0, 0), Stroke(2, true, new Point(10, 10))]);
        Assert.False(At(rubbed, 10, 10));
        Assert.True(At(rubbed, 13, 10));
        Assert.Equal(30 * 30 - 12, rubbed.Sum(b => b)); // a disc of 12 pixels

        // A single point is a dot, and a click that starts again forgets the strokes.
        Assert.Equal(4, wand.Select([Stroke(1, false, new Point(20, 20))]).Sum(b => b));
        Assert.Equal(900, wand.Select([Stroke(1, false, new Point(20, 20)), Click(0, 0)]).Sum(b => b));
    }

    [Fact]
    public void Grow_and_shrink_move_the_edge_evenly()
    {
        const int w = 41, h = 41;
        var wand = Plain(w, h);
        var square = Stroke(0.5, false, Enumerable.Range(18, 5).SelectMany(y => Enumerable.Range(18, 5).Select(x => new Point(x + 0.5, y + 0.5))).ToArray());
        bool At(byte[] s, int x, int y) => s[y * w + x] == 1;
        Assert.Equal(25, wand.Select([square]).Sum(b => b));

        var grown = wand.Select([square, new GrowStep(3)]);
        Assert.True(At(grown, 15, 20) && At(grown, 25, 20) && At(grown, 20, 15) && At(grown, 20, 25)); // 3 straight out
        Assert.False(At(grown, 14, 20) || At(grown, 26, 20));
        Assert.True(At(grown, 16, 16)); // corners are rounded: 2 diagonally is near enough
        Assert.False(At(grown, 15, 15)); // 3 diagonally is not

        var back = wand.Select([square, new GrowStep(3), new GrowStep(-3)]);
        Assert.Equal(25, back.Sum(b => b));
        Assert.Equal(1, wand.Select([square, new GrowStep(-2)]).Sum(b => b)); // only the middle
        Assert.Equal(0, wand.Select([square, new GrowStep(-3)]).Sum(b => b));

        // The photo's edges do not count as unselected: a band along the left side only loses its right edge.
        Assert.Equal(41 * 41, wand.Select([Click(0, 0), new GrowStep(-2)]).Sum(b => b));
        var band = Stroke(0.5, false, Enumerable.Range(0, 41).SelectMany(y => Enumerable.Range(0, 10).Select(x => new Point(x + 0.5, y + 0.5))).ToArray());
        Assert.Equal(8 * 41, wand.Select([band, new GrowStep(-2)]).Sum(b => b));
    }

    [Fact]
    public void Invert_selects_everything_else_that_is_visible()
    {
        var alpha = Enumerable.Repeat((byte)255, 48).ToArray();
        alpha[5 * 8 + 7] = 0; // a corner that was cut away already
        var wand = new MagicWand(Picture(Islands), new Int32Rect(0, 0, 8, 6), PhotoMask.FromAlpha(alpha, 8, 6));
        var outer = wand.Select([Click(0, 0)]);
        Assert.Equal(23, outer.Sum(b => b));
        var inverted = wand.Select([Click(0, 0), new InvertStep()]);
        Assert.Equal(24, inverted.Sum(b => b)); // the red ring and the white inside it
        Assert.Equal(0, inverted[5 * 8 + 7]);
        Assert.Equal(48 - 1, wand.Select([new InvertStep()]).Sum(b => b));
        Assert.Equal(outer, wand.Select([Click(0, 0), new InvertStep(), new InvertStep()]));
    }

    [Fact]
    public void The_wand_tool_brush_grows_shrinks_and_takes_steps_back() => OnUiThread(async () =>
    {
        var document = CanvasDocument.FromPhoto(new LoadedPhoto("p", FromPixels(Enumerable.Repeat(White, 100 * 100).ToArray(), 100, 100)));
        document.Select(document.TargetPhoto);
        var tool = new WandTool(document, document.TargetPhoto!) { Brushing = true, BrushSize = 10, GrowBy = 2 };
        try
        {
            var toScreen = Matrix.Identity;
            Assert.True(tool.PointerDown(new Point(20, 50), toScreen, ModifierKeys.None, 1));
            tool.PointerMove(new Point(50, 50), toScreen, ModifierKeys.None);
            tool.PointerMove(new Point(80, 50), toScreen, ModifierKeys.None);
            tool.Brushing = false; // not in the middle of a stroke
            Assert.True(tool.Brushing);
            tool.PointerUp(cancelled: false);
            await tool.WhenIdleAsync();
            Assert.True(tool.HasSelection);

            // Taking away with Alt, and Esc during a stroke.
            tool.PointerDown(new Point(50, 50), toScreen, ModifierKeys.Alt, 1);
            tool.PointerMove(new Point(50, 60), toScreen, ModifierKeys.None);
            tool.PointerUp(cancelled: true);

            tool.Grow();
            tool.Grow(); // one step of 4
            tool.Invert();
            Assert.True(tool.UndoClick());
            Assert.True(tool.UndoClick());
            Assert.True(tool.UndoClick());
            Assert.False(tool.UndoClick());
            Assert.False(tool.HasSteps);

            // A real cut after brushing: the stroke is 10 wide and 70 long with round ends.
            tool.PointerDown(new Point(20, 50), toScreen, ModifierKeys.None, 1);
            tool.PointerMove(new Point(80, 50), toScreen, ModifierKeys.None);
            tool.PointerUp(cancelled: false);
            tool.Softness = 0;
            await tool.CutAsync(keepSelection: true);
            var kept = document.TargetPhoto!.Mask!.ToAlpha().Count(a => a == 255);
            Assert.InRange(kept, 60 * 10 + 70, 60 * 10 + 85);
        }
        finally
        {
            (tool.Softness, tool.GrowBy) = (1, 3); // kept for the next wand
        }
    });

    [Fact]
    public void Dragging_sideways_after_a_click_changes_its_tolerance() => OnUiThread(async () =>
    {
        var document = CanvasDocument.FromPhoto(new LoadedPhoto("p", Picture(Islands)));
        document.Select(document.TargetPhoto);
        var tool = new WandTool(document, document.TargetPhoto!) { Tolerance = 10 };
        var toScreen = Matrix.Identity;
        toScreen.Scale(10, 10);
        try
        {
            Assert.True(tool.PointerDown(new Point(5, 5), toScreen, ModifierKeys.None, 1));
            Assert.Equal("Tolerance: 10", tool.Tip);
            tool.PointerMove(new Point(45, 9), toScreen, ModifierKeys.None);
            Assert.Equal(30, tool.Tolerance);
            tool.PointerMove(new Point(-1000, 9), toScreen, ModifierKeys.None);
            Assert.Equal(0, tool.Tolerance);
            tool.PointerMove(new Point(5000, 9), toScreen, ModifierKeys.None);
            Assert.Equal(WandTool.MaxTolerance, tool.Tolerance);
            tool.PointerUp(cancelled: false);
            Assert.Null(tool.Tip);
            await tool.WhenIdleAsync();
            Assert.True(tool.HasSelection);

            // Esc during the drag puts the tolerance back.
            tool.PointerDown(new Point(5, 5), toScreen, ModifierKeys.None, 1);
            tool.PointerMove(new Point(-200, 5), toScreen, ModifierKeys.None);
            tool.PointerUp(cancelled: true);
            Assert.Equal(WandTool.MaxTolerance, tool.Tolerance);
            await tool.WhenIdleAsync();
        }
        finally
        {
            tool.Tolerance = 32; // the setting is kept for the next wand
        }
    });

    [Theory]
    [InlineData(true, 1)]
    [InlineData(true, 2)]
    [InlineData(false, 3)]
    [InlineData(true, 4)]
    public void Wand_agrees_with_a_simple_version_on_random_pictures(bool connected, int seed)
    {
        const int w = 61, h = 47;
        var random = new Random(seed);
        var pixels = new uint[w * h];
        for (var i = 0; i < pixels.Length; i++) pixels[i] = random.NextDouble() < 0.62 ? White : Red;
        var alpha = new byte[w * h];
        for (var i = 0; i < alpha.Length; i++) alpha[i] = (byte)(random.NextDouble() < 0.05 ? 0 : 255);
        var area = new Int32Rect(3, 4, 50, 40);
        var start = Enumerable.Range(0, w * h).First(i => pixels[i] == White && alpha[i] > 0 && i % w > 20 && i / w > 20);

        bool Inside(int i) => i % w >= area.X && i % w < area.X + area.Width && i / w >= area.Y && i / w < area.Y + area.Height && alpha[i] > 0;
        IEnumerable<int> Neighbours(int i)
        {
            if (i % w > 0) yield return i - 1;
            if (i % w < w - 1) yield return i + 1;
            if (i >= w) yield return i - w;
            if (i < w * (h - 1)) yield return i + w;
        }
        HashSet<int> Flood(int from, Func<int, bool> allowed)
        {
            var found = new HashSet<int> { from };
            var queue = new Queue<int>(found);
            while (queue.TryDequeue(out var i))
                foreach (var n in Neighbours(i))
                    if (allowed(n) && found.Add(n)) queue.Enqueue(n);
            return found;
        }

        // White pixels in the area, then any enclosed spot of at most two pixels.
        bool IsWhite(int i) => Inside(i) && pixels[i] == White;
        var expected = connected ? Flood(start, IsWhite) : Enumerable.Range(0, w * h).Where(IsWhite).ToHashSet();
        var region = expected.ToHashSet();
        foreach (var i in Enumerable.Range(0, w * h).Where(i => Inside(i) && !region.Contains(i)))
            if (Flood(i, n => Inside(n) && !region.Contains(n)) is { Count: <= 2 } spot) expected.UnionWith(spot);

        var wand = new MagicWand(FromPixels(pixels, w, h), area, PhotoMask.FromAlpha(alpha, w, h));
        var actual = wand.Select([Click(start % w, start / w, connected: connected)]);
        Assert.Equal(Enumerable.Range(0, w * h).Select(i => (byte)(expected.Contains(i) ? 1 : 0)), actual);
    }

    [Fact]
    public void Wand_ignores_clicks_outside_the_crop_and_on_removed_parts()
    {
        var alpha = Enumerable.Repeat((byte)255, 48).ToArray();
        alpha[0] = 0;
        var wand = new MagicWand(Picture(Islands), new Int32Rect(0, 0, 4, 6), PhotoMask.FromAlpha(alpha, 8, 6));
        Assert.Equal(0, wand.Select([Click(0, 0)]).Sum(b => b));
        Assert.Equal(0, wand.Select([Click(7, 0)]).Sum(b => b));
        Assert.Equal(0, wand.Select([Click(-1, 99)]).Sum(b => b));
        Assert.Equal(3, wand.Select([Click(1, 0)]).Sum(b => b)); // the removed corner cuts off the left side
    }

    // ---- Wand: cutting ----

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(4)]
    public void Cutting_fades_only_inside_the_part_that_stays(int softness)
    {
        // White on the left, a noisy subject on the right.
        const int w = 60, h = 40, edge = 25;
        var pixels = Pixels(Noise(w, h));
        for (var i = 0; i < pixels.Length; i++) if (i % w < edge) pixels[i] = White;
        var photo = FromPixels(pixels, w, h);
        var wand = new MagicWand(photo, Whole(photo), null);
        var selection = new byte[w * h];
        for (var i = 0; i < selection.Length; i++) selection[i] = (byte)(i % w < edge ? 1 : 0);

        var mask = wand.Cut(selection, keepSelection: false, softness)!;
        var result = Pixels(new PhotoCutout(photo, Whole(photo), mask).Image);
        for (var i = 0; i < result.Length; i++)
        {
            if (i % w < edge) Assert.Equal(0u, result[i]);
            else if (i % w >= edge + softness) Assert.Equal(pixels[i], result[i]); // also along the photo's own border
            else Assert.InRange(result[i] >> 24, 1u, 254u);
        }
    }

    [Fact]
    public void Keeping_the_selection_is_the_opposite_of_removing_it()
    {
        var photo = Picture(Islands);
        var wand = new MagicWand(photo, Whole(photo), null);
        var selection = wand.Select([Click(1, 1)]);
        var removed = wand.Cut(selection, false, 0)!.ToAlpha();
        var kept = wand.Cut(selection, true, 0)!.ToAlpha();
        Assert.All(removed.Zip(kept), p => Assert.Equal(255, p.First + p.Second));
    }

    [Fact]
    public void Cutting_twice_does_not_eat_into_the_first_edge()
    {
        var photo = Noise(40, 40);
        var left = Enumerable.Range(0, 1600).Select(i => (byte)(i % 40 < 10 ? 1 : 0)).ToArray();
        var right = Enumerable.Range(0, 1600).Select(i => (byte)(i % 40 >= 30 ? 1 : 0)).ToArray();
        var wand = new MagicWand(photo, Whole(photo), null);
        var first = wand.Cut(left, false, 3)!;
        var second = wand.With(Whole(photo), first).Cut(right, false, 3)!.ToAlpha();
        for (var i = 0; i < 1600; i++)
            if (i % 40 < 20) Assert.Equal(first.ToAlpha()[i], second[i]);
    }

    [Fact]
    public void Removing_everything_is_refused()
    {
        var photo = Picture("wwww\nwwww");
        var wand = new MagicWand(photo, Whole(photo), null);
        Assert.Null(wand.Cut(wand.Select([Click(0, 0)]), false, 1));
    }

    [Fact]
    public void Masks_are_stored_exactly_and_small()
    {
        var every = Enumerable.Range(0, 256 * 3).Select(i => (byte)(i * 7)).ToArray();
        var mask = PhotoMask.FromAlpha(every, 256, 3);
        Assert.Equal(every, mask.ToAlpha());
        Assert.Equal(every, PhotoMask.FromPng(mask.Png, 256, 3).ToAlpha());
        Assert.Throws<InvalidDataException>(() => PhotoMask.FromPng(mask.Png, 3, 256));

        var circle = new byte[2000 * 1500];
        for (var i = 0; i < circle.Length; i++)
            if (Math.Pow(i % 2000 - 900, 2) + Math.Pow(i / 2000 - 700, 2) < 500 * 500) circle[i] = 255;
        var large = PhotoMask.FromAlpha(circle, 2000, 1500);
        Assert.True(large.Png.Length < 60_000, $"{large.Png.Length} bytes");
        Assert.Equal(new Int32Rect(401, 201, 999, 999), large.FindVisibleBounds(new Int32Rect(0, 0, 2000, 1500)));
        Assert.True(large.IsVisible(900, 700));
        Assert.False(large.IsVisible(100, 100));
    }

    // ---- Cropping ----

    [Theory]
    [InlineData(0)]
    [InlineData(90)]
    [InlineData(180)]
    [InlineData(-90)]
    public void Cropped_photo_exports_pixel_for_pixel_and_takes_the_canvas_along(double rotation)
    {
        var photo = NoisePhoto(120, 80);
        var document = CanvasDocument.FromPhoto(photo);
        while (document.TargetPhoto!.Rotation != rotation) document.RotateQuarter(clockwise: true);
        var before = document.State;
        var area = new Int32Rect(31, 12, 47, 33);
        document.SetCutout(document.TargetPhoto, area, null);

        var upright = Crop(photo.Source, 31, 12, 47, 33);
        var expected = rotation switch
        {
            90 => Rearrange(upright, 47, 33, 47, (x, y) => (y, 32 - x)),
            180 => Rearrange(upright, 47, 47, 33, (x, y) => (46 - x, 32 - y)),
            -90 => Rearrange(upright, 47, 33, 47, (x, y) => (46 - y, x)),
            _ => upright,
        };
        Assert.Equal(expected, Pixels(CanvasRenderer.Render(document.State, 1)));
        Assert.Equal(1, CanvasRenderer.FullDetailScale(document.State, out _));

        // Showing the whole photo again restores the canvas exactly.
        document.SetCutout(document.TargetPhoto!, document.TargetPhoto!.WholeArea, null);
        Assert.Equal((before.Width, before.Height), (document.State.Width, document.State.Height));
        Assert.Equal(Pixels(CanvasRenderer.Render(before, 1)), Pixels(CanvasRenderer.Render(document.State, 1)));
        document.Undo();
        document.Undo();
        Assert.Same(before, document.State);
    }

    [Fact]
    public void Cropping_in_a_collage_does_not_move_what_stays_visible()
    {
        var document = new CanvasDocument("c", CanvasState.Blank(1000, 800));
        document.AddPhotos([NoisePhoto(600, 400)]);
        document.AddPhotos([NoisePhoto(300, 200)]);
        document.LayerRotation = 33;
        document.LayerWidth = 170;
        var before = document.TargetPhoto!;
        document.SetCutout(before, new Int32Rect(50, 20, 100, 90), null);
        var after = document.TargetPhoto!;

        Assert.Equal((1000, 800), (document.State.Width, document.State.Height));
        foreach (var p in new[] { new Point(50, 20), new Point(150, 110), new Point(0, 0) })
            Assert.True((before.PixelsToCanvas.Transform(p) - after.PixelsToCanvas.Transform(p)).Length < 1e-9);
        Assert.Equal(after.Corners[0], after.PixelsToCanvas.Transform(new Point(50, 20)), (a, b) => (a - b).Length < 1e-9);
    }

    [Fact]
    public void Guides_stay_put_relative_to_a_cropped_photo()
    {
        var document = CanvasDocument.FromPhoto(NoisePhoto(100, 100));
        document.Apply(document.State with { Guides = [new Guide(true, 50), new Guide(false, 60)] });
        document.SetCutout(document.TargetPhoto!, new Int32Rect(10, 20, 80, 70), null);
        Assert.Equal([new Guide(true, 40), new Guide(false, 40)], document.State.Guides);
    }

    [Fact]
    public void Photos_can_be_picked_through_a_hole()
    {
        var alpha = Enumerable.Range(0, 10000).Select(i => (byte)(i % 100 < 50 ? 0 : 255)).ToArray();
        var document = CanvasDocument.FromPhoto(NoisePhoto(100, 100));
        var layer = document.TargetPhoto!.WithCutout(new Int32Rect(0, 0, 100, 100), PhotoMask.FromAlpha(alpha, 100, 100));
        Assert.False(layer.Contains(new Point(20, 50)));
        Assert.True(layer.Contains(new Point(80, 50)));
        Assert.False(layer.Contains(new Point(180, 50)));
    }

    // ---- Saving ----

    [Fact]
    public void Crop_and_cut_out_survive_saving()
    {
        var photo = NoisePhoto(90, 60);
        var alpha = Enumerable.Range(0, 5400).Select(i => (byte)(i % 251)).ToArray();
        var document = new CanvasDocument("c", CanvasState.Blank(200, 100));
        document.AddPhotos([photo]);
        document.SetCutout(document.TargetPhoto!, new Int32Rect(5, 6, 70, 50), PhotoMask.FromAlpha(alpha, 90, 60));
        document.PasteLayer(document.TargetPhoto!, 1);

        using var stream = new MemoryStream();
        CanvasFile.Save(document.State, stream);
        var loaded = CanvasFile.Load(stream);

        Assert.Equal(new Int32Rect(5, 6, 70, 50), ((PhotoLayer)loaded.Layers[0]).Area);
        Assert.Equal(alpha, ((PhotoLayer)loaded.Layers[1]).Mask!.ToAlpha());
        Assert.Equal(Pixels(photo.Source), Pixels(((PhotoLayer)loaded.Layers[0]).Source)); // the hidden parts are still there
        Assert.Equal(Pixels(CanvasRenderer.Render(document.State, 1)), Pixels(CanvasRenderer.Render(loaded, 1)));
        using var zip = new ZipArchive(stream);
        Assert.Single(zip.Entries, e => e.FullName.StartsWith("masks/"));
    }

    [Fact]
    public void Canvases_without_cuts_can_still_be_opened_by_older_copies()
    {
        string Json(CanvasState state)
        {
            using var stream = new MemoryStream();
            CanvasFile.Save(state, stream);
            using var zip = new ZipArchive(stream);
            return new StreamReader(zip.GetEntry("canvas.json")!.Open(), Encoding.UTF8).ReadToEnd();
        }
        var document = CanvasDocument.FromPhoto(NoisePhoto(50, 50));
        Assert.Contains("\"version\": 1", Json(document.State));
        Assert.DoesNotContain("crop", Json(document.State));
        document.SetCutout(document.TargetPhoto!, new Int32Rect(0, 0, 20, 20), null);
        Assert.Contains("\"version\": 2", Json(document.State));
    }

    // ---- Tools ----

    /// <summary>Runs a test on a thread with a message loop, like the one the app has.</summary>
    private static void OnUiThread(Func<Task> test)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            dispatcher.BeginInvoke(async () =>
            {
                try { await test(); }
                catch (Exception ex) { failure = ex; }
                dispatcher.InvokeShutdown();
            });
            Dispatcher.Run();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(30)), "The test did not finish.");
        if (failure != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failure);
    }

    private static EditorSurface CreateSurface(CanvasDocument document)
    {
        var surface = new EditorSurface { Document = document };
        surface.Measure(new Size(800, 600));
        surface.Arrange(new Rect(0, 0, 800, 600));
        return surface;
    }

    private static Point At(EditorSurface s, double x, double y) =>
        s.ToScreen(((PhotoTool)s.Tool!).Layer!.PixelsToCanvas.Transform(new Point(x, y)));

    private static void Drag(EditorSurface s, Point from, Point to, bool shift = false)
    {
        s.PointerDown(from, 1);
        s.PointerMove(to, shift);
        s.PointerUp();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(25)]
    public void Crop_frame_can_be_drawn_moved_and_resized(double rotation) => OnUiThread(() =>
    {
        var document = new CanvasDocument("c", CanvasState.Blank(1000, 800));
        document.AddPhotos([NoisePhoto(400, 300)]);
        document.LayerRotation = rotation;
        var before = document.State;
        var s = CreateSurface(document);
        var tool = new CropTool(document, document.TargetPhoto!);
        s.StartTool(tool);

        Drag(s, At(s, 100, 80), At(s, 300, 200));
        Assert.Equal(new Int32Rect(100, 80, 200, 120), tool.Area);
        Drag(s, At(s, 200, 140), At(s, 230, 100));
        Assert.Equal(new Int32Rect(130, 40, 200, 120), tool.Area);
        Drag(s, At(s, 130, 100), At(s, 90, 100)); // left edge
        Assert.Equal(new Int32Rect(90, 40, 240, 120), tool.Area);
        Drag(s, At(s, 330, 160), At(s, 999, 999)); // corner, stopped by the photo's border
        Assert.Equal(new Int32Rect(90, 40, 310, 260), tool.Area);
        Drag(s, At(s, 20, 20), At(s, 21, 20)); // just a click beside the frame
        Assert.Equal(new Int32Rect(90, 40, 310, 260), tool.Area);
        Assert.Same(before, document.State);

        s.CloseTool(apply: true);
        Assert.Equal(new Int32Rect(90, 40, 310, 260), document.TargetPhoto!.Area);
        document.Undo();
        Assert.Same(before, document.State);
        return Task.CompletedTask;
    });

    [Fact]
    public void Crop_keeps_a_chosen_shape_and_can_be_cancelled() => OnUiThread(() =>
    {
        var document = CanvasDocument.FromPhoto(NoisePhoto(400, 300));
        document.Select(document.TargetPhoto);
        var before = document.State;
        var s = CreateSurface(document);
        var tool = new CropTool(document, document.TargetPhoto!);
        s.StartTool(tool);

        tool.Ratio = 1;
        Assert.Equal(new Int32Rect(50, 0, 300, 300), tool.Area);
        Drag(s, At(s, 350, 300), At(s, 250, 180));
        Assert.Equal(new Int32Rect(50, 0, 200, 200), tool.Area);
        Drag(s, At(s, 250, 100), At(s, 390, 100)); // right edge: height follows, but only as far as there is room
        Assert.Equal((200, 200), (tool.Area.Width, tool.Area.Height));

        tool.ShowWhole();
        Drag(s, At(s, 400, 300), At(s, 200, 290), shift: true); // Shift: 4:3 like the frame was
        Assert.Equal(4 / 3.0, tool.Area.Width / (double)tool.Area.Height, 2);

        s.CloseTool(apply: false);
        Assert.Same(before, document.State);
        return Task.CompletedTask;
    });

    [Fact]
    public void Wand_tool_selects_cuts_undoes_and_restores() => OnUiThread(async () =>
    {
        var photo = new LoadedPhoto("p", Picture(Islands));
        var document = CanvasDocument.FromPhoto(photo);
        document.Select(document.TargetPhoto);
        var before = document.State;
        var s = CreateSurface(document);
        var tool = new WandTool(document, document.TargetPhoto!) { Softness = 0, Tolerance = 10, Connected = true };
        s.StartTool(tool);

        void Click(double x, double y, ModifierKeys modifiers = ModifierKeys.None)
        {
            s.PointerDown(At(s, x, y), 1, modifiers);
            s.PointerUp();
        }

        Click(0.5, 0.5);
        await tool.WhenIdleAsync();
        Assert.True(tool.HasSelection);
        Click(3.5, 2.5, ModifierKeys.Shift);
        await tool.WhenIdleAsync();
        Assert.True(tool.UndoClick());
        await tool.CutAsync(keepSelection: false);
        Assert.Equal(24, document.TargetPhoto!.Mask!.ToAlpha().Count(a => a == 0));
        Assert.False(tool.HasSelection);
        Assert.Same(tool, s.Tool);

        document.Undo();
        Assert.Same(before, document.State);
        await tool.WhenIdleAsync();

        // Asking for a cut straight after a click has to wait for the selection.
        Click(1.5, 1.5);
        await tool.CutAsync(keepSelection: true);
        Assert.Equal(16, document.TargetPhoto!.Mask!.ToAlpha().Count(a => a == 255));

        Click(1.5, 1.5);
        await tool.CutAsync(keepSelection: false);
        Assert.NotNull(tool.Message); // nothing would be left
        Assert.Equal(16, document.TargetPhoto!.Mask!.ToAlpha().Count(a => a == 255));

        tool.Restore();
        Assert.Null(document.TargetPhoto!.Cutout);
        document.DeleteTarget();
        Assert.Null(s.Tool);
        tool.Softness = 1;
        tool.Tolerance = 32;
    });

    [Fact]
    public void Switching_canvas_applies_a_crop_in_progress() => OnUiThread(() =>
    {
        var document = CanvasDocument.FromPhoto(NoisePhoto(400, 300));
        document.Select(document.TargetPhoto);
        var s = CreateSurface(document);
        s.StartTool(new CropTool(document, document.TargetPhoto!));
        Drag(s, At(s, 100, 100), At(s, 200, 200));
        s.Document = new CanvasDocument("other", CanvasState.Blank(10, 10));
        Assert.Null(s.Tool);
        Assert.Equal((100, 100), (document.State.Width, document.State.Height));
        return Task.CompletedTask;
    });
}
