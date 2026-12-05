using System.Windows;
using System.Windows.Media;
using LiteEditor.Imaging;

namespace LiteEditor.Models;

/// <summary>
/// The fill bucket. It fills whatever is clicked: a box, a pen line, an area closed in by pen
/// lines, similar colours in a photo, or otherwise the background. With a mask layer selected, it
/// fills on the mask instead and leaves everything underneath as it is.
/// </summary>
public static class Bucket
{
    private const string OutOfMemory = "There is not enough memory to do this with such a large photo.";

    /// <summary>Fills at a canvas point, as one undo step. Returns something to tell the user, or null.</summary>
    /// <param name="tolerance">How much colours in a photo may differ from the clicked colour, 0 to 255.</param>
    /// <param name="reach">How far from a line, in canvas pixels, a click still counts as on it.</param>
    public static async Task<string?> FillAsync(CanvasDocument document, Point point, Color color, int tolerance, double reach)
    {
        if (document.SelectedLayer is DrawingLayer { IsMask: true } mask)
            return await FillMaskAsync(document, mask, point, color, tolerance, reach);

        var state = document.State;
        for (var i = state.Layers.Count - 1; i >= 0; i--)
        {
            // Hidden layers cannot be seen, and mask layers are only filled when they are selected.
            if (state.Layers[i] is { Hidden: true } or DrawingLayer { IsMask: true }) continue;
            switch (state.Layers[i])
            {
                case BoxLayer box when box.Contains(point):
                    document.Apply(document.WithLayer(box.Shape == BoxShape.None ? box with { TextColor = color } : box with { Fill = color }));
                    return null;

                case DrawingLayer drawing:
                    if (drawing.StrokeAt(point, reach) is { } line)
                    {
                        document.Apply(document.WithLayer(drawing.WithStrokeColor(line, color)));
                        return null;
                    }
                    if (drawing.FillAt(point) is { } filled && drawing.Fills[filled] is AreaFill)
                    {
                        document.Apply(document.WithLayer(drawing.WithFillColor(filled, color)));
                        return null;
                    }
                    AreaFill? area;
                    try
                    {
                        area = EnclosedArea.Find(drawing, point, color);
                    }
                    catch (OutOfMemoryException)
                    {
                        return OutOfMemory;
                    }
                    if (area != null)
                    {
                        document.Apply(document.WithLayer(drawing.WithFill(area)));
                        return null;
                    }
                    break; // Not closed in, so the fill goes to whatever is underneath.

                case PhotoLayer photo when photo.Contains(point):
                    return await PaintAsync(document, photo, point, color, tolerance);
            }
        }

        if (state.Bounds.Contains(point)) document.Background = color;
        return null;
    }

    private static async Task<string?> FillMaskAsync(CanvasDocument document, DrawingLayer mask, Point point, Color color, int tolerance, double reach)
    {
        // Filling a hidden mask shows it again, or nothing would seem to happen.
        void Change(DrawingLayer changed) => document.Apply(document.WithLayer(changed with { Hidden = false }));

        if (mask.StrokeAt(point, reach) is { } line)
        {
            Change(mask.WithStrokeColor(line, color));
            return null;
        }
        // Brushed pixels have no one colour to change, so a new fill goes over them.
        if (mask.FillAt(point) is { } filled && mask.Fills[filled] is AreaFill)
        {
            Change(mask.WithFillColor(filled, color));
            return null;
        }
        var state = document.State;
        if (!state.Bounds.Contains(point)) return null;

        AreaFill? area;
        try
        {
            // A shape closed in by the mask's own lines fills right up to them.
            area = EnclosedArea.Find(mask, point, color);
            if (area == null)
            {
                var index = state.Layers.IndexOf(mask);
                var below = state with { Layers = state.Layers.GetRange(0, index).RemoveAll(l => l.Hidden) };
                await CanvasRenderer.RunInBackground(() => area = MaskArea.Find(mask, below, point, color, tolerance));
            }
        }
        catch (OutOfMemoryException)
        {
            return OutOfMemory;
        }
        if (area != null && document.State.Layers.Find(l => l.Id == mask.Id) is DrawingLayer now) Change(now.WithFill(area));
        return null;
    }

    private static async Task<string?> PaintAsync(CanvasDocument document, PhotoLayer photo, Point point, Color color, int tolerance)
    {
        var m = photo.PixelsToCanvas;
        m.Invert();
        var p = m.Transform(point);
        var (x, y) = ((int)Math.Floor(p.X), (int)Math.Floor(p.Y));

        PhotoMask? mask;
        try
        {
            // Photos can be large, so this happens in the background. It looks at the photo as it
            // is shown, so painting the same area again picks up all of the earlier paint.
            mask = await Task.Run(() => MagicWand.FindPaintArea(
                PhotoCutout.ReadPainted(photo.Source, photo.Paints), photo.Source.PixelWidth, photo.Source.PixelHeight,
                photo.Area, photo.Mask, x, y, tolerance));
        }
        catch (OutOfMemoryException)
        {
            return OutOfMemory;
        }
        if (mask == null) return null;

        // The photo may have been moved meanwhile, which does not matter, but not changed otherwise.
        if (document.State.Layers.Find(l => l.Id == photo.Id) is PhotoLayer now && now.Cutout == photo.Cutout)
            document.Apply(document.WithLayer(now.WithPaint(new PhotoPaint(color, mask))));
        return null;
    }
}
