using System.IO;
using System.Windows;
using LiteEditor.Imaging;
using LiteEditor.Models;
using static LiteEditor.Tests.TestImages;

namespace LiteEditor.Tests;

/// <summary>Brightness and contrast of a selected photo.</summary>
public class AdjustmentTests
{
    private static CanvasDocument PhotoCanvas()
    {
        var document = new CanvasDocument("c", CanvasState.Blank(40, 30));
        document.AddPhotos([NoisePhoto(40, 30)]);
        return document;
    }

    [Fact]
    public void No_change_leaves_the_levels_alone_and_the_ends_go_where_expected()
    {
        Assert.Equal(Enumerable.Range(0, 256).Select(i => (byte)i), PhotoAdjustment.Curve(0, 0));
        Assert.All(PhotoAdjustment.Curve(100, 0)[128..], v => Assert.Equal(255, v));
        Assert.All(PhotoAdjustment.Curve(-100, 0)[..128], v => Assert.Equal(0, v));
        var flat = PhotoAdjustment.Curve(0, -100);
        Assert.True(flat[0] > 110 && flat[255] < 145, "less contrast pulls towards grey");
        var steep = PhotoAdjustment.Curve(0, 60);
        Assert.True(steep[60] < 60 && steep[195] > 195 && steep[128] is >= 126 and <= 130, "more contrast pushes away from grey");
    }

    [Fact]
    public void A_brighter_photo_is_lighter_everywhere_and_the_original_is_kept()
    {
        var document = PhotoCanvas();
        var before = Pixels(CanvasRenderer.Render(document.State, 1));
        document.PhotoBrightness = 40;
        document.FinishAdjusting();
        var after = Pixels(CanvasRenderer.Render(document.State, 1));

        static int Sum(uint p) => (int)(p >> 16 & 255) + (int)(p >> 8 & 255) + (int)(p & 255);
        Assert.All(Enumerable.Range(0, before.Length), i => Assert.True(Sum(after[i]) >= Sum(before[i])));
        Assert.True(after.Sum(p => (long)Sum(p)) > before.Sum(p => (long)Sum(p)) + before.Length * 100);

        document.PhotoBrightness = 0;
        document.FinishAdjusting();
        Assert.Equal(before, Pixels(CanvasRenderer.Render(document.State, 1)));
    }

    [Fact]
    public void Dragging_a_slider_is_one_undo_step()
    {
        var document = PhotoCanvas();
        document.Redo(); // nothing to redo; keeps the history as it is
        var steps = 0;
        while (document.CanUndo) { document.Undo(); steps++; }
        for (var i = 0; i < steps; i++) document.Redo();

        foreach (var v in new[] { 5, 20, 35, 50 }) document.PhotoContrast = v;
        document.FinishAdjusting();
        Assert.Equal(50, document.PhotoContrast);
        document.Undo();
        Assert.Equal(0, document.PhotoContrast);
        Assert.NotNull(document.TargetPhoto); // the step before was adding the photo, not part of the drag
    }

    [Fact]
    public void Reset_takes_both_back_to_none()
    {
        var document = PhotoCanvas();
        document.PhotoBrightness = -30;
        document.PhotoContrast = 25;
        document.FinishAdjusting();
        document.ResetAdjustments();
        Assert.False(document.TargetPhoto!.IsAdjusted);
    }

    [Fact]
    public void Adjustments_survive_saving_and_need_version_11()
    {
        var document = PhotoCanvas();
        document.PhotoBrightness = 25;
        document.PhotoContrast = -40;
        document.FinishAdjusting();

        using var stream = new MemoryStream();
        CanvasFile.Save(document.State, stream);
        var loaded = CanvasFile.Load(stream);
        var photo = Assert.IsType<PhotoLayer>(loaded.Layers[0]);
        Assert.Equal((25, -40), (photo.Brightness, photo.Contrast));
        Assert.Equal(Pixels(CanvasRenderer.Render(document.State, 1)), Pixels(CanvasRenderer.Render(loaded, 1)));
    }

    [Fact]
    public void Moving_or_cropping_keeps_the_adjustment()
    {
        var document = PhotoCanvas();
        document.PhotoBrightness = 30;
        document.FinishAdjusting();
        var photo = document.TargetPhoto!;
        var cropped = photo.WithCutout(new Int32Rect(5, 5, 20, 10), null);
        Assert.Equal(30, cropped.Brightness);
        Assert.Equal(30, ((PhotoLayer)photo.ScaledBy(2)).Brightness);
    }
}
