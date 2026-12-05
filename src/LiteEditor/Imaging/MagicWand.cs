using System.Collections.Immutable;
using System.Windows;
using System.Windows.Media.Imaging;

namespace LiteEditor.Imaging;

public enum WandMode { Replace, Add, Subtract }

/// <param name="Tolerance">How far each colour channel may differ from the clicked colour, 0 to 255.</param>
/// <param name="Connected">Select only pixels that touch, rather than that colour anywhere in the photo.</param>
public readonly record struct WandClick(int X, int Y, WandMode Mode, int Tolerance, bool Connected);

/// <summary>
/// Selects areas of similar colour in a photo and cuts them out. Holds the photo's pixels
/// uncompressed, so keep one only while it is being used. Not for use on two threads at once.
/// </summary>
public sealed class MagicWand
{
    private readonly uint[] _pixels;
    private readonly int _width;
    private readonly int _height;
    private readonly Int32Rect _area;
    private readonly byte[]? _alpha;

    // The result before the latest click, so changing that click's tolerance does not redo the others.
    private ImmutableList<WandClick> _cachedClicks = [];
    private byte[]? _cached;

    public MagicWand(BitmapSource photo, Int32Rect area, PhotoMask? mask)
        : this(ReadPixels(photo), photo.PixelWidth, photo.PixelHeight, area, mask?.ToAlpha()) { }

    private MagicWand(uint[] pixels, int width, int height, Int32Rect area, byte[]? alpha) =>
        (_pixels, _width, _height, _area, _alpha) = (pixels, width, height, area, alpha);

    /// <summary>A wand for the same photo after its cut-out has changed.</summary>
    public MagicWand With(Int32Rect area, PhotoMask? mask) => new(_pixels, _width, _height, area, mask?.ToAlpha());

    /// <summary>
    /// The connected area of similar colour around a pixel, as how strongly to paint each pixel, or
    /// null if there is nothing there to paint.
    /// </summary>
    public static PhotoMask? FindPaintArea(uint[] pixels, int width, int height, Int32Rect area, PhotoMask? mask,
        int x, int y, int tolerance) =>
        FindArea(pixels, width, height, area, mask?.ToAlpha(), x, y, tolerance) is { } region
            ? PhotoMask.FromAlpha(Soften(region, width, height, 1), width, height)
            : null;

    /// <summary>
    /// The connected area of similar colour around a pixel: 1 where it is, 0 elsewhere. Null if
    /// there is none. Only pixels where <paramref name="alpha"/> is above 0 can be part of it.
    /// </summary>
    internal static byte[]? FindArea(uint[] pixels, int width, int height, Int32Rect area, byte[]? alpha,
        int x, int y, int tolerance)
    {
        var wand = new MagicWand(pixels, width, height, area, alpha);
        var region = wand.Select([new WandClick(x, y, WandMode.Replace, tolerance, Connected: true)]);
        return region.AsSpan().Contains((byte)1) ? region : null;
    }

    private static uint[] ReadPixels(BitmapSource photo)
    {
        var pixels = new uint[photo.PixelWidth * photo.PixelHeight];
        photo.CopyPixels(pixels, photo.PixelWidth * 4, 0);
        return pixels;
    }

    public int Width => _width;

    // ---- Selecting ----

    /// <summary>Returns one byte per photo pixel: 1 where selected. Only visible pixels can be selected.</summary>
    public byte[] Select(ImmutableList<WandClick> clicks)
    {
        if (clicks.Count == 0) return new byte[_pixels.Length];

        var earlier = clicks.RemoveAt(clicks.Count - 1);
        if (_cached == null || !earlier.SequenceEqual(_cachedClicks))
        {
            // Nothing before the latest click that starts a new selection matters.
            var start = Math.Max(0, earlier.FindLastIndex(c => c.Mode == WandMode.Replace));
            var selection = new byte[_pixels.Length];
            for (var i = start; i < earlier.Count; i++) selection = Combine(selection, earlier[i]);
            (_cached, _cachedClicks) = (selection, earlier);
        }
        return Combine(_cached, clicks[^1]);
    }

    private byte[] Combine(byte[] before, WandClick click)
    {
        var region = FindRegion(click);
        if (click.Mode == WandMode.Replace) return region;
        var subtract = click.Mode == WandMode.Subtract;
        Parallel.For(0, _height, y =>
        {
            for (var i = y * _width; i < (y + 1) * _width; i++)
                region[i] = (byte)(subtract ? before[i] & ~region[i] : before[i] | region[i]);
        });
        return region;
    }

    private bool IsSelectable(int x, int y) =>
        x >= _area.X && y >= _area.Y && x < _area.X + _area.Width && y < _area.Y + _area.Height
        && (_alpha == null || _alpha[y * _width + x] > 0);

    private byte[] FindRegion(WandClick click)
    {
        var region = new byte[_pixels.Length];
        if (!IsSelectable(click.X, click.Y)) return region;

        var own = _pixels[click.Y * _width + click.X];
        var target = AverageAround(click.X, click.Y);
        if (!IsSimilar(own, target, click.Tolerance)) target = own;

        Parallel.For(_area.Y, _area.Y + _area.Height, y =>
        {
            for (int i = y * _width + _area.X, end = i + _area.Width; i < end; i++)
                if ((_alpha == null || _alpha[i] > 0) && IsSimilar(_pixels[i], target, click.Tolerance)) region[i] = 1;
        });

        if (click.Connected) KeepConnected(region, click.X, click.Y);
        FillSpecks(region);
        return region;
    }

    /// <summary>The average of the pixels around a click, so a single noisy pixel does not decide the colour.</summary>
    private uint AverageAround(int x, int y)
    {
        Span<int> sums = stackalloc int[4];
        var count = 0;
        for (var ny = y - 1; ny <= y + 1; ny++)
            for (var nx = x - 1; nx <= x + 1; nx++)
            {
                if (!IsSelectable(nx, ny)) continue;
                count++;
                for (var c = 0; c < 4; c++) sums[c] += (int)(_pixels[ny * _width + nx] >> c * 8 & 255);
            }
        var average = 0u;
        for (var c = 0; c < 4; c++) average |= (uint)((sums[c] + count / 2) / count) << c * 8;
        return average;
    }

    private static bool IsSimilar(uint a, uint b, int tolerance) =>
        Math.Abs((int)(a & 255) - (int)(b & 255)) <= tolerance
        && Math.Abs((int)(a >> 8 & 255) - (int)(b >> 8 & 255)) <= tolerance
        && Math.Abs((int)(a >> 16 & 255) - (int)(b >> 16 & 255)) <= tolerance
        && Math.Abs((int)(a >> 24) - (int)(b >> 24)) <= tolerance;

    /// <summary>Keeps only the pixels that can be reached from the start without leaving the region.</summary>
    private void KeepConnected(byte[] region, int startX, int startY)
    {
        const byte reached = 2;
        var todo = new Stack<(int X, int Y)>();
        todo.Push((startX, startY));
        while (todo.TryPop(out var p))
        {
            var row = p.Y * _width;
            if (region[row + p.X] != 1) continue;

            int left = p.X, right = p.X;
            while (left > 0 && region[row + left - 1] == 1) left--;
            while (right < _width - 1 && region[row + right + 1] == 1) right++;
            region.AsSpan(row + left, right - left + 1).Fill(reached);

            foreach (var y in (ReadOnlySpan<int>)[p.Y - 1, p.Y + 1])
            {
                if (y < 0 || y >= _height) continue;
                for (var x = left; x <= right; x++)
                    if (region[y * _width + x] == 1 && (x == left || region[y * _width + x - 1] != 1)) todo.Push((x, y));
            }
        }
        Parallel.For(0, _height, y =>
        {
            foreach (ref var r in region.AsSpan(y * _width, _width)) r = (byte)(r == reached ? 1 : 0);
        });
    }

    /// <summary>Selects tiny unselected spots inside the region, which are nearly always noise.</summary>
    private void FillSpecks(byte[] region)
    {
        const byte notSpeck = 2, removed = 3, visiting = 4;
        var limit = Math.Clamp(_pixels.Length / 200_000, 2, 200);

        if (_alpha != null)
            for (var i = 0; i < region.Length; i++)
                if (_alpha[i] == 0) region[i] = removed;

        var spot = new List<int>();
        for (var y = _area.Y; y < _area.Y + _area.Height; y++)
            for (var x = _area.X; x < _area.X + _area.Width; x++)
            {
                if (region[y * _width + x] != 0) continue;

                // Explore until the spot ends or proves too large. Larger ones are marked as they
                // are explored, so no pixel is looked at twice however large the photo is.
                spot.Clear();
                spot.Add(y * _width + x);
                region[y * _width + x] = visiting;
                var large = false;
                for (var next = 0; next < spot.Count && !large; next++)
                {
                    var (px, py) = (spot[next] % _width, spot[next] / _width);
                    large = spot.Count > limit
                        | Visit(px - 1, py) | Visit(px + 1, py) | Visit(px, py - 1) | Visit(px, py + 1);
                }
                foreach (var i in spot) region[i] = large ? notSpeck : (byte)1;
            }

        Parallel.For(0, _height, y =>
        {
            foreach (ref var r in region.AsSpan(y * _width, _width)) r = (byte)(r == 1 ? 1 : 0);
        });

        bool Visit(int x, int y)
        {
            if (x < _area.X || y < _area.Y || x >= _area.X + _area.Width || y >= _area.Y + _area.Height) return false;
            var i = y * _width + x;
            if (region[i] == notSpeck) return true;
            if (region[i] == 0)
            {
                region[i] = visiting;
                spot.Add(i);
            }
            return false;
        }
    }

    // ---- Cutting ----

    /// <summary>
    /// Removes the selection from the photo, or everything except the selection. Returns null if
    /// that would leave nothing visible.
    /// </summary>
    /// <param name="softness">Width in pixels of the fade along the cut.</param>
    public PhotoMask? Cut(byte[] selection, bool keepSelection, int softness)
    {
        var kept = new byte[selection.Length];
        Parallel.For(0, _height, y =>
        {
            for (var x = 0; x < _width; x++)
            {
                var i = y * _width + x;
                // Edges that were cut earlier, or come from the crop, must not be softened again.
                kept[i] = !keepSelection ? (byte)(1 - selection[i])
                    : IsSelectable(x, y) ? selection[i] : (byte)1;
            }
        });

        var alpha = Soften(kept, _width, _height, softness);
        var anythingLeft = 0;
        Parallel.For(0, _height, y =>
        {
            for (var x = 0; x < _width; x++)
            {
                var i = y * _width + x;
                var inArea = x >= _area.X && y >= _area.Y && x < _area.X + _area.Width && y < _area.Y + _area.Height;
                if (keepSelection && !inArea) alpha[i] = 0;
                else if (_alpha != null) alpha[i] = (byte)((alpha[i] * _alpha[i] + 127) / 255);
                if (inArea && alpha[i] >= 128) Volatile.Write(ref anythingLeft, 1);
            }
        });
        return anythingLeft == 0 ? null : PhotoMask.FromAlpha(alpha, _width, _height);
    }

    /// <summary>
    /// Turns kept (1) and removed (0) pixels into opacity. The fade lies entirely inside the kept
    /// part, so removed pixels are gone completely and their colour leaves no fringe.
    /// </summary>
    internal static byte[] Soften(byte[] kept, int width, int height, int radius)
    {
        var alpha = new byte[kept.Length];
        if (radius <= 0)
        {
            for (var i = 0; i < kept.Length; i++) alpha[i] = (byte)(kept[i] * 255);
            return alpha;
        }

        // Count the kept pixels in a square around each pixel, first along rows and then along columns.
        var rows = new byte[kept.Length];
        Parallel.For(0, height, y =>
        {
            var row = kept.AsSpan(y * width, width);
            var sum = 0;
            for (var x = -radius; x <= radius; x++) sum += row[Math.Clamp(x, 0, width - 1)];
            for (var x = 0; x < width; x++)
            {
                rows[y * width + x] = (byte)sum;
                sum += row[Math.Min(x + radius + 1, width - 1)] - row[Math.Max(x - radius, 0)];
            }
        });

        var side = 2 * radius + 1;
        var full = side * side;
        const int stripe = 256;
        Parallel.For(0, (width + stripe - 1) / stripe, s =>
        {
            var (from, to) = (s * stripe, Math.Min(width, (s + 1) * stripe));
            var sums = new int[to - from];
            for (var y = -radius; y <= radius; y++)
                for (var x = from; x < to; x++) sums[x - from] += rows[Math.Clamp(y, 0, height - 1) * width + x];
            for (var y = 0; y < height; y++)
            {
                var entering = Math.Min(y + radius + 1, height - 1) * width;
                var leaving = Math.Max(y - radius, 0) * width;
                for (var x = from; x < to; x++)
                {
                    var i = y * width + x;
                    if (kept[i] != 0) alpha[i] = (byte)Math.Max(0, (2 * sums[x - from] - full) * 255 / full);
                    sums[x - from] += rows[entering + x] - rows[leaving + x];
                }
            }
        });
        return alpha;
    }
}
