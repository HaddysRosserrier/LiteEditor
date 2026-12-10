using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LiteEditor.Models;

namespace LiteEditor.Imaging;

/// <summary>Finds an area that pen lines close in on all sides, for the fill bucket.</summary>
public static class EnclosedArea
{
    private const int MaxSide = 4096;
    private const int Margin = 2;

    // Opacity from which a pixel counts as part of a line, so faint edges do not leave gaps.
    private const uint WallAlpha = 32;

    /// <summary>Returns the area around the point, or null if the lines do not close it in.</summary>
    public static AreaFill? Find(DrawingLayer drawing, Point canvasPoint, Color color)
    {
        if (drawing.Strokes.Count == 0) return null;
        var content = drawing.Strokes.Select(s => s.Bounds).Aggregate(Rect.Union);
        var point = drawing.ToDrawing(canvasPoint);
        if (!content.Contains(point)) return null;

        // Two pixels per canvas pixel, so the edge of the fill stays hidden under even thin lines.
        var resolution = Math.Min(2 * drawing.Scale, MaxSide / Math.Max(content.Width, content.Height));
        var width = (int)Math.Ceiling(content.Width * resolution) + 2 * Margin;
        var height = (int)Math.Ceiling(content.Height * resolution) + 2 * Margin;
        var toPixels = Matrix.Identity;
        toPixels.Translate(-content.X, -content.Y);
        toPixels.Scale(resolution, resolution);
        toPixels.Translate(Margin, Margin);

        var wall = FindLines(drawing, toPixels, width, height);
        var start = toPixels.Transform(point);
        var (x, y) = ((int)start.X, (int)start.Y);
        if (wall[y * width + x]) return null;

        var region = new byte[width * height];
        if (!Flood(wall, region, width, height, x, y)) return null;

        // Reach in under the lines, so that no light seam shows along them.
        for (var i = 0; i < Margin; i++) Grow(region, wall, width, height);
        for (var i = 0; i < region.Length; i++) region[i] = (byte)(region[i] * 255);

        var area = new Rect(content.X - Margin / resolution, content.Y - Margin / resolution, width / resolution, height / resolution);
        return new AreaFill(color, PhotoMask.FromAlpha(region, width, height), area);
    }

    /// <summary>Where the drawing's lines are, as one value per pixel.</summary>
    internal static bool[] FindLines(DrawingLayer drawing, Matrix toPixels, int width, int height)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.PushTransform(new MatrixTransform(toPixels));
            foreach (var s in drawing.Strokes)
                dc.DrawGeometry(null, PenStroke.CreatePen(Colors.Black, s.Width), PenStroke.CreateGeometry(s.Points));
        }
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);

        var pixels = new uint[width * height];
        bitmap.CopyPixels(pixels, width * 4, 0);
        return Array.ConvertAll(pixels, p => p >> 24 >= WallAlpha);
    }

    /// <summary>Marks everything reachable from the start. Returns false if that leads out of the lines.</summary>
    private static bool Flood(bool[] wall, byte[] region, int width, int height, int startX, int startY)
    {
        var todo = new Stack<(int X, int Y)>();
        todo.Push((startX, startY));
        while (todo.TryPop(out var p))
        {
            var row = p.Y * width;
            if (region[row + p.X] != 0 || wall[row + p.X]) continue;

            int left = p.X, right = p.X;
            while (left > 0 && !wall[row + left - 1]) left--;
            while (right < width - 1 && !wall[row + right + 1]) right++;
            if (left == 0 || right == width - 1 || p.Y == 0 || p.Y == height - 1) return false;
            region.AsSpan(row + left, right - left + 1).Fill(1);

            foreach (var y in (ReadOnlySpan<int>)[p.Y - 1, p.Y + 1])
                for (var x = left; x <= right; x++)
                {
                    var i = y * width + x;
                    if (region[i] == 0 && !wall[i] && (x == left || wall[i - 1] || region[i - 1] != 0)) todo.Push((x, y));
                }
        }
        return true;
    }

    /// <summary>Adds the line pixels next to the region.</summary>
    internal static void Grow(byte[] region, bool[] wall, int width, int height)
    {
        var added = new List<int>();
        for (var y = 1; y < height - 1; y++)
            for (var x = 1; x < width - 1; x++)
            {
                var i = y * width + x;
                if (region[i] != 0 || !wall[i]) continue;
                if ((region[i - 1] | region[i + 1] | region[i - width] | region[i + width]
                     | region[i - width - 1] | region[i - width + 1] | region[i + width - 1] | region[i + width + 1]) != 0)
                    added.Add(i);
            }
        foreach (var i in added) region[i] = 1;
    }
}
