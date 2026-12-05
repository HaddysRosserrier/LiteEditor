using System.IO;
using System.IO.Compression;
using System.Text;
using System.Windows;
using System.Windows.Media;
using LiteEditor.Imaging;
using LiteEditor.Models;
using static LiteEditor.Tests.TestImages;

namespace LiteEditor.Tests;

/// <summary>The kinds of speech bubble: thought, shout, whisper and curved tails.</summary>
public class BubbleTests
{
    private const uint Red = 0xFFFF0000, Black = 0xFF000000;

    private static BoxLayer Bubble(BoxShape shape, string text = "", bool dashed = false, bool curved = false, Vector? tail = null) =>
        new BoxLayer("b", new Point(200, 150), new Size(240, 120))
        {
            Shape = shape,
            Text = text,
            FontSize = 24,
            TextColor = Colors.Red,
            Fill = Colors.White,
            Outline = Colors.Black,
            OutlineWidth = 4,
            Dashed = dashed,
            CurvedTail = curved,
            Tail = tail ?? new Vector(-0.25, 0.85),
        }.FitToText();

    private static (uint[] Pixels, int Width) Render(BoxLayer box, int width = 400, int height = 340)
    {
        var state = new CanvasState(width, height, Colors.Transparent, [box]);
        return (Pixels(CanvasRenderer.Render(state, 1)), width);
    }

    [Theory]
    [InlineData(BoxShape.Thought, false, "Thought bubble")]
    [InlineData(BoxShape.Shout, false, "Shout")]
    [InlineData(BoxShape.Speech, true, "Whisper")]
    [InlineData(BoxShape.SpeechOval, false, "Speech box")]
    public void Each_kind_is_added_with_its_own_name(BoxShape shape, bool dashed, string kind)
    {
        var document = new CanvasDocument("c", CanvasState.Blank(1000, 600));
        document.AddBox(shape, dashed);
        var box = (BoxLayer)document.State.Layers[^1];
        Assert.Equal((shape, dashed, kind, kind), (box.Shape, box.Dashed, box.Kind, box.Name));
        Assert.Equal(kind, document.TargetHeading);
        Assert.True(box.HasTail);
    }

    [Fact]
    public void A_thought_bubble_has_no_tail_to_curve()
    {
        var document = new CanvasDocument("c", CanvasState.Blank(1000, 600));
        document.AddBox(BoxShape.Thought);
        Assert.False(document.BoxCanCurveTail);
        document.BoxShape = BoxShape.Shout;
        Assert.True(document.BoxCanCurveTail);

        document.BoxCurvedTail = true;
        document.BoxDashed = true;
        Assert.True(document.TargetBox!.CurvedTail && document.TargetBox.Dashed);
        document.Undo();
        Assert.False(document.TargetBox!.Dashed);
    }

    // Every row with text in it must have the outline on both sides of the text.
    [Theory]
    [InlineData(BoxShape.Thought)]
    [InlineData(BoxShape.Shout)]
    [InlineData(BoxShape.SpeechOval)]
    [InlineData(BoxShape.Speech)]
    public void The_text_stays_inside_the_bubble(BoxShape shape)
    {
        var box = Bubble(shape, "A few words that\nneed more than one line to fit");
        var (pixels, width) = Render(box, 400, 500);
        var rowsWithText = 0;
        for (var y = 0; y < pixels.Length / width; y++)
        {
            var row = pixels.AsSpan(y * width, width);
            var first = row.IndexOf(Red);
            if (first < 0) continue;
            rowsWithText++;
            var last = row.LastIndexOf(Red);
            Assert.True(row[..first].Contains(Black) && row[(last + 1)..].Contains(Black), $"{shape}: text at row {y} is not inside the outline");
        }
        Assert.True(rowsWithText > 20);
    }

    [Fact]
    public void A_thought_trail_is_separate_circles_ending_at_the_tip()
    {
        var box = Bubble(BoxShape.Thought, tail: new Vector(0, 1.2));
        var tip = box.TailTip;
        Assert.True(box.Contains(tip - new Vector(0, 4)));
        Assert.True(box.Extent.Contains(tip));

        // Between the circles is nothing.
        var (pixels, width) = Render(box);
        var column = Enumerable.Range(0, pixels.Length / width).Select(y => pixels[y * width + (int)tip.X]).ToArray();
        var below = column[(int)box.Center.Y..((int)tip.Y + 1)];
        var gaps = below.Zip(below.Skip(1)).Count(p => p.First != 0 && p.Second == 0);
        Assert.True(gaps >= 3, $"expected three circles below the cloud, found {gaps} gaps");
    }

    [Theory]
    [InlineData(BoxShape.Thought)]
    [InlineData(BoxShape.Shout)]
    public void A_tip_inside_the_bubble_means_no_tail(BoxShape shape)
    {
        var box = Bubble(shape, tail: new Vector(0.1, 0.1));
        Assert.Equal(box.Bounds, box.Extent);
        Render(box);
    }

    [Fact]
    public void A_curved_tail_bends_and_a_dashed_line_has_gaps()
    {
        var plain = Render(Bubble(BoxShape.Speech, tail: new Vector(-0.3, 1.3))).Pixels;
        var curved = Render(Bubble(BoxShape.Speech, curved: true, tail: new Vector(-0.3, 1.3))).Pixels;
        Assert.NotEqual(plain, curved);

        // A dashed outline leaves some of the line out, so less of it is black.
        var dashed = Render(Bubble(BoxShape.Speech, dashed: true)).Pixels;
        var solid = Render(Bubble(BoxShape.Speech)).Pixels;
        Assert.InRange(dashed.Count(p => p == Black), solid.Count(p => p == Black) / 4, solid.Count(p => p == Black) * 3 / 4);
    }

    [Fact]
    public void The_new_kinds_survive_saving_as_version_7()
    {
        BoxLayer[] boxes =
        [
            Bubble(BoxShape.Thought, "Hmm"),
            Bubble(BoxShape.Shout, "Hey!", curved: true),
            Bubble(BoxShape.Speech, "psst", dashed: true),
        ];
        var state = new CanvasState(400, 300, Colors.White, [.. boxes]);

        using var stream = new MemoryStream();
        CanvasFile.Save(state, stream);
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true))
        {
            var json = new StreamReader(zip.GetEntry("canvas.json")!.Open(), Encoding.UTF8).ReadToEnd();
            Assert.Contains("\"version\": 7", json);
        }
        var loaded = CanvasFile.Load(stream);
        foreach (var (a, b) in state.Layers.Zip(loaded.Layers)) Assert.Equal(a, b with { Id = a.Id });
    }
}
