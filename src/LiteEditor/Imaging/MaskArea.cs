using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LiteEditor.Models;

namespace LiteEditor.Imaging;

/// <summary>
/// Finds the area for the fill bucket on a mask layer: similar colours in everything that can be
/// seen underneath, with the mask's own lines as borders. The layers underneath are only looked at.
/// </summary>
public static class MaskArea
{
    // Enough for a full-size photo canvas, and a limit on memory for very large ones.
    private const double MaxPixels = 16_000_000;

    // How far the fill reaches in under the mask's lines, in pixels, so that no seam shows along them.
    private const int UnderLines = 2;

    /// <summary>Returns the area as a fill for the mask, or null if there is nothing to fill. Works on any thread that can render.</summary>
    /// <param name="below">The canvas with only the visible layers under the mask.</param>
    public static AreaFill? Find(DrawingLayer mask, CanvasState below, Point canvasPoint, Color color, int tolerance)
    {
        // The canvas, in the mask's own coordinates.
        var canvasToDrawing = mask.DrawingToCanvas;
        canvasToDrawing.Invert();
        var c = below.Bounds;
        Point[] corners = [c.TopLeft, c.TopRight, c.BottomRight, c.BottomLeft];
        canvasToDrawing.Transform(corners);
        var r = new Rect(new Point(corners.Min(p => p.X), corners.Min(p => p.Y)), new Point(corners.Max(p => p.X), corners.Max(p => p.Y)));

        var resolution = Math.Min(mask.Scale, Math.Sqrt(MaxPixels / (r.Width * r.Height)));
        var width = Math.Max(1, (int)Math.Ceiling(r.Width * resolution));
        var height = Math.Max(1, (int)Math.Ceiling(r.Height * resolution));
        var drawingToPixels = Matrix.Identity;
        drawingToPixels.Translate(-r.X, -r.Y);
        drawingToPixels.Scale(resolution, resolution);
        var canvasToPixels = Matrix.Multiply(canvasToDrawing, drawingToPixels);

        var start = canvasToPixels.Transform(canvasPoint);
        var (x, y) = ((int)Math.Floor(start.X), (int)Math.Floor(start.Y));
        if (x < 0 || y < 0 || x >= width || y >= height) return null;

        var pixels = RenderBelow(mask, below, canvasToPixels, drawingToPixels, width, height);
        var lines = EnclosedArea.FindLines(mask, drawingToPixels, width, height);
        var open = Array.ConvertAll(lines, l => l ? (byte)0 : (byte)255);
        if (MagicWand.FindArea(pixels, width, height, new Int32Rect(0, 0, width, height), open, x, y, tolerance) is not { } region)
            return null;

        for (var i = 0; i < UnderLines; i++) EnclosedArea.Grow(region, lines, width, height);
        var alpha = MagicWand.Soften(region, width, height, 1);
        return Trimmed(alpha, width, height, r.TopLeft, resolution, color);
    }

    private static uint[] RenderBelow(DrawingLayer mask, CanvasState below, Matrix canvasToPixels, Matrix drawingToPixels, int width, int height)
    {
        var visual = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
        using (var dc = visual.RenderOpen())
        {
            dc.PushTransform(new MatrixTransform(canvasToPixels));
            dc.DrawRectangle(new SolidColorBrush(below.Background), null, below.Bounds);
            foreach (var layer in below.Layers) CanvasRenderer.DrawLayer(dc, layer, 1);
            dc.Pop();

            // The mask's lines too, so that their soft edges do not count as a different colour.
            dc.PushTransform(new MatrixTransform(drawingToPixels));
            foreach (var s in mask.Strokes) dc.DrawDrawing(s.Drawing);
            dc.Pop();
        }
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var pixels = new uint[width * height];
        bitmap.CopyPixels(pixels, width * 4, 0);
        return pixels;
    }

    /// <summary>Keeps only the part that is filled, so a small area does not take up a canvas-sized image.</summary>
    private static AreaFill? Trimmed(byte[] alpha, int width, int height, Point topLeft, double resolution, Color color)
    {
        int left = width, top = height, right = -1, bottom = -1;
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                if (alpha[y * width + x] == 0) continue;
                (left, right) = (Math.Min(left, x), Math.Max(right, x));
                (top, bottom) = (Math.Min(top, y), Math.Max(bottom, y));
            }

        if (right < 0) return null; // a speck too small to paint
        var (w, h) = (right - left + 1, bottom - top + 1);
        var trimmed = new byte[w * h];
        for (var y = 0; y < h; y++) Array.Copy(alpha, (top + y) * width + left, trimmed, y * w, w);
        var area = new Rect(topLeft.X + left / resolution, topLeft.Y + top / resolution, w / resolution, h / resolution);
        return new AreaFill(color, PhotoMask.FromAlpha(trimmed, w, h), area);
    }
}
