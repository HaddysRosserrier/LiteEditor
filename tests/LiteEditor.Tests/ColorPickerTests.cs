using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using LiteEditor.Controls;
using LiteEditor.Imaging;
using LiteEditor.Models;
using static LiteEditor.Tests.TestImages;

namespace LiteEditor.Tests;

/// <summary>Picking colours from the canvas, and the colour area of the colour button.</summary>
[Collection(PenSettings.Name)]
public class ColorPickerTests
{
    private const uint Red = 0xFFFF0000, Blue = 0xFF0000FF;

    /// <summary>A 200 × 100 canvas with a transparent background and a photo on its left half: red above, blue below.</summary>
    private static CanvasDocument Canvas()
    {
        var pixels = new uint[100 * 100];
        for (var i = 0; i < pixels.Length; i++) pixels[i] = i < 5000 ? Red : Blue;
        var document = new CanvasDocument("c", CanvasState.Blank(200, 100) with { Background = Colors.Transparent });
        document.AddPhotos([new LoadedPhoto("p", FromPixels(pixels, 100, 100))], new Point(50, 50));
        document.Select(null);
        return document;
    }

    private static void OnSurface(CanvasDocument document, Action<EditorSurface> test)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var surface = new EditorSurface { Document = document, ShowRulers = false };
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

    [Fact]
    public void The_colour_at_a_point_is_what_would_be_exported()
    {
        var document = Canvas();
        var state = document.State;
        Assert.Equal(Color.FromRgb(255, 0, 0), CanvasRenderer.ColorAt(state, new Point(20, 20)));
        Assert.Equal(Color.FromRgb(0, 0, 255), CanvasRenderer.ColorAt(state, new Point(20, 80)));
        Assert.Equal(Colors.Transparent, CanvasRenderer.ColorAt(state, new Point(150, 50)));
        Assert.Null(CanvasRenderer.ColorAt(state, new Point(250, 50)));

        // A half-transparent white box over the red mixes with it, like on screen.
        document.AddBox(BoxShape.Box);
        var box = (BoxLayer)document.State.Layers[1];
        document.Apply(document.WithLayer(box with
        {
            Center = new Point(20, 20), Size = new Size(20, 20), OutlineWidth = 0, Fill = Color.FromArgb(128, 255, 255, 255),
        }));
        var mixed = CanvasRenderer.ColorAt(document.State, new Point(20, 20))!.Value;
        Assert.Equal(255, mixed.A);
        Assert.InRange(mixed.G, 125, 130);

        // Hidden layers are not part of it.
        document.SetHidden(document.State.Layers[1], true);
        Assert.Equal(Color.FromRgb(255, 0, 0), CanvasRenderer.ColorAt(document.State, new Point(20, 20)));
    }

    [Fact]
    public void Picking_takes_the_next_click_and_leaves_tools_and_selection_alone()
    {
        var document = Canvas();
        OnSurface(document, s =>
        {
            var pen = new PenTool(document) { Color = Color.FromArgb(100, 0, 0, 0), Width = 4 };
            s.StartTool(pen);
            Color? picked = null;
            s.PickColor(c => picked = c);
            Assert.True(s.IsPickingColor);

            s.PointerDown(s.ToScreen(new Point(150, 50)), 1); // nothing drawn there: keeps picking
            Assert.True(s.IsPickingColor);
            s.PointerDown(s.ToScreen(new Point(20, 80)), 1);
            Assert.False(s.IsPickingColor);
            Assert.Equal(Color.FromRgb(0, 0, 255), picked);
            Assert.Same(pen, s.Tool);
            Assert.Single(document.State.Layers); // no line was drawn
            Assert.Null(document.SelectedLayer);

            // Alt-click with the pen takes the colour and keeps the pen's opacity.
            s.PointerDown(s.ToScreen(new Point(20, 20)), 1, ModifierKeys.Alt);
            Assert.Equal(Color.FromArgb(100, 255, 0, 0), pen.Color);
            Assert.Single(document.State.Layers);

            s.PickColor(_ => throw new InvalidOperationException());
            s.CancelPicking();
            s.PointerDown(s.ToScreen(new Point(20, 20)), 1);
            s.PointerUp();
            Assert.Equal(2, document.State.Layers.Count); // back to drawing
        });
    }

    [Theory]
    [InlineData(255, 0, 0)]
    [InlineData(30, 136, 229)]
    [InlineData(128, 128, 128)]
    [InlineData(0, 0, 0)]
    [InlineData(253, 216, 53)]
    public void Colours_survive_the_colour_area(byte r, byte g, byte b)
    {
        var color = Color.FromRgb(r, g, b);
        var (hue, saturation, value) = ColorButton.ToHsv(color, 0);
        Assert.Equal(color, ColorButton.FromHsv(hue, saturation, value));
    }

    [Fact]
    public void Grey_keeps_the_hue_it_had()
    {
        var (hue, saturation, _) = ColorButton.ToHsv(Color.FromRgb(90, 90, 90), 200);
        Assert.Equal(200, hue);
        Assert.Equal(0, saturation);
        Assert.Equal(Color.FromArgb(255, 1, 2, 3), ColorButton.KeepOpacity(Colors.Transparent, Color.FromRgb(1, 2, 3)));
        Assert.Equal(Color.FromArgb(40, 1, 2, 3), ColorButton.KeepOpacity(Color.FromArgb(40, 9, 9, 9), Color.FromRgb(1, 2, 3)));
    }
}
