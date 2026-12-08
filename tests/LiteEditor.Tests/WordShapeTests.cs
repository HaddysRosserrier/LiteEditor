using System.IO;
using System.IO.Compression;
using System.Text;
using System.Windows;
using System.Windows.Media;
using LiteEditor.Imaging;
using LiteEditor.Models;
using static LiteEditor.Tests.TestImages;

namespace LiteEditor.Tests;

/// <summary>The square shout box, letters bent into an arch, wave or bulge, and gradient letters.</summary>
public class WordShapeTests
{
    private const uint Black = 0xFF000000, White = 0xFFFFFFFF;

    private static BoxLayer Text(TextWarp warp = TextWarp.None, double amount = 0.5) =>
        new BoxLayer("t", new Point(200, 100), new Size(360, 60))
        {
            Text = "WORD ART",
            FontSize = 50,
            Bold = true,
            TextColor = Colors.Black,
            Fill = Colors.Transparent,
            Warp = warp,
            WarpAmount = amount,
        }.FitToText();

    private static uint[] Render(BoxLayer box, int width = 400, int height = 200) =>
        Pixels(CanvasRenderer.Render(new CanvasState(width, height, Colors.White, [box]), 1));

    /// <summary>The middle row of the darkest pixels in each column, or -1 where there are none.</summary>
    private static double MiddleOfInk(uint[] pixels, int width, int fromX, int toX)
    {
        var rows = new List<int>();
        for (var i = 0; i < pixels.Length; i++)
            if (i % width >= fromX && i % width < toX && (pixels[i] & 255) < 100) rows.Add(i / width);
        return rows.Count == 0 ? -1 : rows.Average();
    }

    [Fact]
    public void A_shout_box_has_straight_sides_and_spikes_at_its_corners()
    {
        var box = new BoxLayer("s", new Point(200, 150), new Size(240, 140))
        {
            Shape = BoxShape.ShoutBox,
            Fill = Colors.White,
            Outline = Colors.Black,
            OutlineWidth = 3,
            Tail = new Vector(-0.25, 0.9),
        };
        Assert.True(box.HasTail);
        Assert.True(box.CanCurveTail);
        Assert.Equal("Shout box", box.Kind);

        var pixels = Pixels(CanvasRenderer.Render(new CanvasState(400, 320, Colors.Gray, [box]), 1));
        uint At(double x, double y) => pixels[(int)y * 400 + (int)x];

        const uint Gray = 0xFF808080;

        // A spike reaches out to each corner of the box; the middle is filled.
        foreach (var (x, y) in new[] { (84, 84), (316, 84), (316, 216), (84, 216) }) Assert.NotEqual(Gray, At(x, y));
        Assert.Equal(White, At(200, 150));

        // Next to it, a spike out of each side, with a gap between them.
        Assert.NotEqual(Gray, At(123, 85));
        Assert.Equal(Gray, At(103, 84));

        // Between the corners the sides are straight, well inside the box.
        for (var x = 145; x <= 255; x++)
        {
            Assert.Equal(Gray, At(x, 96));
            Assert.Equal(White, At(x, 110));
        }
        for (var y = 140; y <= 160; y++)
        {
            Assert.Equal(Gray, At(98, y));
            Assert.Equal(White, At(112, y));
        }

        // The tail reaches below the box.
        Assert.NotEqual(0xFF808080, At(140, 222));
        Assert.True(box.Extent.Bottom >= box.TailTip.Y);
    }

    [Fact]
    public void Text_fits_inside_a_shout_box()
    {
        var box = new BoxLayer("s", new Point(200, 150), new Size(240, 60))
        {
            Shape = BoxShape.ShoutBox,
            Text = "BOOM!",
            FontSize = 40,
        }.FitToText();
        Assert.True(box.Size.Height > 60);

        // The word is not cut short, so it is drawn on one line as wide as it is alone.
        var alone = new BoxLayer("t", box.Center, new Size(400, 60)) { Text = "BOOM!", FontSize = 40, Fill = Colors.Transparent }.FitToText();
        int Ink(BoxLayer b) => Pixels(CanvasRenderer.Render(new CanvasState(400, 300, Colors.White, [b with { Fill = Colors.Transparent, Outline = Colors.Transparent }]), 1)).Count(p => p != White);
        Assert.InRange(Ink(box), Ink(alone) * 0.97, Ink(alone) * 1.03);
    }

    [Theory]
    [InlineData(TextWarp.Arch)]
    [InlineData(TextWarp.Wave)]
    [InlineData(TextWarp.Bulge)]
    [InlineData(TextWarp.Slant)]
    public void Bent_letters_look_different_and_the_box_grows_to_hold_them(TextWarp warp)
    {
        var straight = Text();
        var bent = Text(warp);
        Assert.True(bent.Size.Height >= straight.Size.Height, $"{bent.Size.Height} vs {straight.Size.Height}");
        Assert.True(MaxChannelDifference(Render(straight), Render(bent)) > 200);

        // Nothing is cut off: there is no ink at the edge of the box.
        var pixels = Render(bent);
        var b = bent.Bounds;
        for (var x = (int)b.Left + 1; x < b.Right - 1; x++)
        {
            Assert.Equal(White, pixels[(int)(b.Top + 0.5) * 400 + x]);
            Assert.Equal(White, pixels[(int)(b.Bottom - 1.5) * 400 + x]);
        }
    }

    [Fact]
    public void An_arch_lifts_the_middle_and_a_negative_amount_drops_it()
    {
        double Lift(double amount)
        {
            var pixels = Render(Text(TextWarp.Arch, amount));
            var ends = (MiddleOfInk(pixels, 400, 40, 90) + MiddleOfInk(pixels, 400, 310, 360)) / 2;
            return ends - MiddleOfInk(pixels, 400, 170, 230); // above the ends is a positive lift
        }
        Assert.True(Lift(0.6) > 10);
        Assert.True(Lift(-0.6) < -10);
        Assert.InRange(Lift(0), -2, 2);
    }

    [Fact]
    public void A_wave_lifts_one_side_and_drops_the_other()
    {
        var pixels = Render(Text(TextWarp.Wave, 0.8));
        Assert.True(MiddleOfInk(pixels, 400, 90, 140) < MiddleOfInk(pixels, 400, 260, 310) - 10);
    }

    [Fact]
    public void A_slant_rises_to_the_right_and_a_negative_amount_falls()
    {
        double Rise(double amount)
        {
            var pixels = Render(Text(TextWarp.Slant, amount));
            return MiddleOfInk(pixels, 400, 40, 90) - MiddleOfInk(pixels, 400, 310, 360);
        }
        Assert.True(Rise(0.5) > 30);
        Assert.True(Rise(-0.5) < -30);
    }

    [Fact]
    public void A_bulge_makes_the_middle_letters_taller()
    {
        int Height(uint[] pixels, int fromX, int toX)
        {
            var rows = Enumerable.Range(0, pixels.Length).Where(i => i % 400 >= fromX && i % 400 < toX && (pixels[i] & 255) < 100).Select(i => i / 400).ToList();
            return rows.Max() - rows.Min();
        }
        var straight = Render(Text());
        var bulged = Render(Text(TextWarp.Bulge, 0.8));
        Assert.True(Height(bulged, 180, 220) > Height(straight, 180, 220) * 1.4);
    }

    [Fact]
    public void Gradient_letters_blend_from_top_to_bottom()
    {
        var box = Text() with { TextGradient = true, TextColor = Colors.Blue, TextColor2 = Colors.Red };
        var pixels = Render(box);
        double Redness(int fromRow, int toRow)
        {
            var ink = Enumerable.Range(fromRow * 400, (toRow - fromRow) * 400).Where(i => pixels[i] != White).ToList();
            return ink.Average(i => (double)(pixels[i] >> 16 & 255) / Math.Max(1, (pixels[i] >> 16 & 255) + (pixels[i] & 255)));
        }
        var b = box.Bounds;
        var middle = (int)(b.Top + b.Height / 2);
        Assert.True(Redness(middle - 15, middle - 5) < 0.4);
        Assert.True(Redness(middle + 5, middle + 15) > 0.6);
        // No green from anywhere: at most as much as the white that the edges of the letters blend with.
        Assert.DoesNotContain(pixels, p => (p >> 8 & 255) > Math.Min(p >> 16 & 255, p & 255) + 8);
    }

    [Fact]
    public void The_panel_changes_the_shape_and_gradient_of_the_text()
    {
        var document = new CanvasDocument("c", CanvasState.Blank(1000, 600));
        document.AddBox(BoxShape.None);
        Assert.False(document.BoxIsWarped);
        document.BoxWarp = TextWarp.Arch;
        Assert.True(document.BoxIsWarped);
        document.BoxWarpAmount = 250;
        Assert.Equal(1, document.TargetBox!.WarpAmount);
        document.BoxWarpAmount = -30;
        Assert.Equal(-0.3, document.TargetBox!.WarpAmount, 6);
        document.BoxTextGradient = true;
        document.BoxTextColor2 = Colors.Green;
        Assert.Equal(Colors.Green, document.TargetBox!.TextColor2);
        document.Undo();
        Assert.False(document.TargetBox!.TextGradient);
    }

    [Fact]
    public void Bent_and_gradient_text_and_shout_boxes_survive_saving_as_version_9()
    {
        var text = Text(TextWarp.Wave, -0.7) with { TextGradient = true, TextColor2 = Color.FromArgb(200, 1, 2, 3) };
        var box = new BoxLayer("s", new Point(100, 100), new Size(120, 80)) { Shape = BoxShape.ShoutBox, CurvedTail = true };
        var state = new CanvasState(400, 200, Colors.White, [text, box]);
        using var stream = new MemoryStream();
        CanvasFile.Save(state, stream);
        var loaded = CanvasFile.Load(stream);
        Assert.Equal(text, loaded.Layers[0] with { Id = text.Id });
        Assert.Equal(box, loaded.Layers[1] with { Id = box.Id });
        Assert.Equal(9, Version(stream));

        // Plain text is still written as an older version.
        using var plain = new MemoryStream();
        CanvasFile.Save(new CanvasState(400, 200, Colors.White, [Text()]), plain);
        Assert.True(Version(plain) < 9);
    }

    private static int Version(Stream stream)
    {
        stream.Position = 0;
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
        using var reader = new StreamReader(zip.GetEntry("canvas.json")!.Open(), Encoding.UTF8);
        var json = reader.ReadToEnd();
        var at = json.IndexOf("\"version\":", StringComparison.Ordinal) + 10;
        return int.Parse(json[at..].TrimStart().Split(',', '}')[0]);
    }
}
