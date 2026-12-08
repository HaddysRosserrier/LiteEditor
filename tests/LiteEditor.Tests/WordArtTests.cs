using System.IO;
using System.Windows;
using System.Windows.Media;
using LiteEditor.Imaging;
using LiteEditor.Models;
using static LiteEditor.Tests.TestImages;

namespace LiteEditor.Tests;

/// <summary>Text with an outline and a shadow.</summary>
public class WordArtTests
{
    private const uint Yellow = 0xFFFFFF00, Blue = 0xFF0000FF, Red = 0xFFFF0000;

    private static BoxLayer Text(double outline = 0, double shadow = 0) =>
        new BoxLayer("t", new Point(150, 60), new Size(260, 80))
        {
            Text = "Hey",
            FontSize = 60,
            Bold = true,
            TextColor = Colors.Yellow,
            TextOutline = Colors.Blue,
            TextOutlineWidth = outline,
            ShadowColor = Colors.Red,
            ShadowDistance = shadow,
        }.FitToText();

    private static uint[] Render(BoxLayer box) =>
        Pixels(CanvasRenderer.Render(new CanvasState(300, 160, Colors.White, [box]), 1));

    [Fact]
    public void The_outline_and_shadow_are_only_there_when_asked_for()
    {
        var plain = Render(Text());
        Assert.DoesNotContain(Blue, plain);
        Assert.DoesNotContain(Red, plain);

        var both = Render(Text(outline: 4, shadow: 8));
        Assert.Contains(Blue, both);
        Assert.Contains(Red, both);

        // The letters keep their full colour and weight: the outline goes under them.
        Assert.True(both.Count(p => p == Yellow) >= plain.Count(p => p == Yellow) * 0.9);
    }

    [Fact]
    public void The_shadow_falls_down_and_to_the_right()
    {
        var pixels = Render(Text(shadow: 10));
        int Average(Func<int, int> coordinate, uint color) =>
            (int)Enumerable.Range(0, pixels.Length).Where(i => pixels[i] == color).Average(i => coordinate(i));
        Assert.True(Average(i => i % 300, Red) > Average(i => i % 300, Yellow));
        Assert.True(Average(i => i / 300, Red) > Average(i => i / 300, Yellow));
    }

    [Fact]
    public void Effects_count_in_the_size_and_scale_with_the_text()
    {
        var plain = Text();
        var outlined = Text(outline: 5, shadow: 6);
        Assert.True(outlined.Size.Height > plain.Size.Height); // room for the outline
        Assert.True(outlined.Extent.Contains(Rect.Inflate(outlined.Bounds, 10, 10)));

        var bigger = (BoxLayer)outlined.ScaledBy(2);
        Assert.Equal((10.0, 12.0), (bigger.TextOutlineWidth, bigger.ShadowDistance));
    }

    [Fact]
    public void Every_style_has_an_outline_or_a_shadow_and_is_added_as_text()
    {
        foreach (var style in WordArt.Styles)
        {
            var document = new CanvasDocument("c", CanvasState.Blank(1000, 600));
            document.AddBox(BoxShape.None, style: style.Apply);
            var box = document.TargetBox!;
            Assert.Equal(BoxShape.None, box.Shape);
            Assert.True(box.TextOutlineWidth > 0 || box.ShadowDistance > 0, style.Name);
        }
    }

    [Fact]
    public void The_panel_changes_them_in_one_undo_step_each()
    {
        var document = new CanvasDocument("c", CanvasState.Blank(1000, 600));
        document.AddBox(BoxShape.None);
        document.BoxTextOutlineWidth = 3;
        document.BoxShadowDistance = 5;
        Assert.Equal((3.0, 5.0), (document.TargetBox!.TextOutlineWidth, document.TargetBox.ShadowDistance));
        document.Undo();
        Assert.Equal(0, document.TargetBox!.ShadowDistance);
        document.BoxTextOutlineWidth = -4;
        Assert.Equal(0, document.TargetBox!.TextOutlineWidth);
    }

    [Fact]
    public void Text_effects_survive_saving()
    {
        var box = Text(outline: 3.5, shadow: 7) with { ShadowColor = Color.FromArgb(128, 10, 20, 30) };
        var state = new CanvasState(300, 160, Colors.White, [box]);
        using var stream = new MemoryStream();
        CanvasFile.Save(state, stream);
        var loaded = (BoxLayer)CanvasFile.Load(stream).Layers.Single();
        Assert.Equal(box, loaded with { Id = box.Id });
    }
}
