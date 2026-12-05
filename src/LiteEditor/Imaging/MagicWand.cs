using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Windows;
using System.Windows.Media.Imaging;

namespace LiteEditor.Imaging;

public enum WandMode { Replace, Add, Subtract }

/// <summary>One step in making a selection with <see cref="MagicWand.Select"/>.</summary>
public abstract record SelectionStep;

/// <param name="Tolerance">
/// How different a colour may look from the clicked one. One unit is about one step of grey out of 255.
/// </param>
/// <param name="Connected">Select only pixels that touch, rather than that colour anywhere in the photo.</param>
/// <param name="FollowGradients">
/// Also spread from pixel to pixel while colours change only gradually, such as across a sky that
/// fades from blue to white. Sharp edges still stop it.
/// </param>
public sealed record WandClick(int X, int Y, WandMode Mode, int Tolerance, bool Connected, bool FollowGradients = false) : SelectionStep;

/// <summary>Paints pixels into the selection, or out of it, along a line through points in photo pixels.</summary>
public sealed record BrushStroke(ImmutableArray<Point> Points, double Radius, bool Erase) : SelectionStep;

/// <summary>Moves the edge of the selection outwards by a number of pixels, or inwards if negative.</summary>
public sealed record GrowStep(int Pixels) : SelectionStep
{
    public const int Max = 200;
}

/// <summary>Selects what was not selected, and the other way round.</summary>
public sealed record InvertStep : SelectionStep;

/// <summary>
/// Selects areas of similar colour in a photo and cuts them out. Holds the photo's pixels
/// uncompressed, so keep one only while it is being used. Not for use on two threads at once.
/// </summary>
/// <remarks>
/// Colours are compared as CIELAB, where the distance between two colours is close to how different
/// they look: a change of green counts for more than the same change of blue, and a shade of a
/// strong colour stays close to it.
/// </remarks>
public sealed class MagicWand
{
    /// <summary>With <see cref="WandClick.FollowGradients"/>, how much smaller a step between neighbours must be than the tolerance.</summary>
    private const int GradientStep = 12;

    // CIELAB colours, packed as described at Pack.
    private readonly uint[] _pixels;
    private readonly int _width;
    private readonly int _height;
    private readonly Int32Rect _area;
    private readonly byte[]? _alpha;

    // The colours averaged with their neighbours, so that noise does not stop gradients being
    // followed. Made when first needed.
    private uint[]? _smooth;

    // The result before the latest step, so changing that step (the tolerance of a click, or a
    // stroke as it is painted) does not redo the others.
    private ImmutableList<SelectionStep> _cachedSteps = [];
    private byte[]? _cached;

    public MagicWand(BitmapSource photo, Int32Rect area, PhotoMask? mask)
        : this(ReadPixels(photo), photo.PixelWidth, photo.PixelHeight, area, mask?.ToAlpha()) { }

    /// <param name="pixels">Premultiplied BGRA. Replaced by the wand's own form of the colours.</param>
    private MagicWand(uint[] pixels, int width, int height, Int32Rect area, byte[]? alpha)
        : this(area, alpha, ToPerceptual(pixels), width, height) { }

    private MagicWand(Int32Rect area, byte[]? alpha, uint[] perceptual, int width, int height) =>
        (_pixels, _width, _height, _area, _alpha) = (perceptual, width, height, area, alpha);

    /// <summary>A wand for the same photo after its cut-out has changed.</summary>
    public MagicWand With(Int32Rect area, PhotoMask? mask) => new(area, mask?.ToAlpha(), _pixels, _width, _height) { _smooth = _smooth };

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
    /// <paramref name="pixels"/> (premultiplied BGRA) are overwritten.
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
    public byte[] Select(ImmutableList<SelectionStep> steps)
    {
        if (steps.Count == 0) return new byte[_pixels.Length];
        if (steps[^1] is WandClick { Mode: WandMode.Replace } replace) return FindRegion(replace); // the earlier ones do not matter

        var earlier = steps.RemoveAt(steps.Count - 1);
        if (_cached == null || !earlier.SequenceEqual(_cachedSteps))
        {
            // Nothing before the latest click that starts a new selection matters.
            var start = Math.Max(0, earlier.FindLastIndex(s => s is WandClick { Mode: WandMode.Replace }));
            var selection = new byte[_pixels.Length];
            for (var i = start; i < earlier.Count; i++) selection = Apply(selection, earlier[i]);
            (_cached, _cachedSteps) = (selection, earlier);
        }
        return Apply(_cached, steps[^1]);
    }

    /// <summary>The selection after one more step. Leaves <paramref name="before"/> as it is.</summary>
    private byte[] Apply(byte[] before, SelectionStep step) => step switch
    {
        WandClick click => Combine(before, click),
        BrushStroke stroke => Paint(before, stroke),
        GrowStep grow => Grow(before, Math.Clamp(grow.Pixels, -GrowStep.Max, GrowStep.Max)),
        InvertStep => Invert(before),
        _ => throw new ArgumentException($"Unknown step {step}", nameof(step)),
    };

    // ---- Refining ----

    private byte[] Paint(byte[] before, BrushStroke stroke)
    {
        var selection = (byte[])before.Clone();
        if (stroke.Points.IsEmpty || stroke.Radius <= 0) return selection;
        var value = (byte)(stroke.Erase ? 0 : 1);
        var r = stroke.Radius;
        var points = stroke.Points;
        for (var k = 0; k < Math.Max(1, points.Length - 1); k++)
        {
            var (a, b) = (points[k], points[Math.Min(k + 1, points.Length - 1)]);
            var ab = b - a;
            var length2 = ab.LengthSquared;
            var left = Math.Max(_area.X, (int)Math.Floor(Math.Min(a.X, b.X) - r));
            var right = Math.Min(_area.X + _area.Width - 1, (int)Math.Ceiling(Math.Max(a.X, b.X) + r));
            var top = Math.Max(_area.Y, (int)Math.Floor(Math.Min(a.Y, b.Y) - r));
            var bottom = Math.Min(_area.Y + _area.Height - 1, (int)Math.Ceiling(Math.Max(a.Y, b.Y) + r));
            for (var y = top; y <= bottom; y++)
                for (var x = left; x <= right; x++)
                {
                    // The distance from the pixel's middle to the nearest point of the line.
                    var p = new Point(x + 0.5, y + 0.5);
                    var t = length2 == 0 ? 0 : Math.Clamp(Vector.Multiply(p - a, ab) / length2, 0, 1);
                    if ((p - (a + t * ab)).LengthSquared <= r * r && IsSelectable(x, y)) selection[y * _width + x] = value;
                }
        }
        return selection;
    }

    private byte[] Invert(byte[] before)
    {
        var selection = new byte[before.Length];
        Parallel.For(_area.Y, _area.Y + _area.Height, y =>
        {
            for (int i = y * _width + _area.X, end = i + _area.Width; i < end; i++)
                if (before[i] == 0 && (_alpha == null || _alpha[i] > 0)) selection[i] = 1;
        });
        return selection;
    }

    /// <summary>
    /// Selects what lies within <paramref name="pixels"/> of the selection, or with a negative
    /// number, unselects what lies that close to something unselected. The photo's own edges do
    /// not count as unselected, so a selected sky stays against the top of the photo.
    /// </summary>
    private byte[] Grow(byte[] before, int pixels)
    {
        var selection = (byte[])before.Clone();
        if (pixels == 0) return selection;
        var growing = pixels > 0;
        var reach = Math.Abs(pixels);

        // Only near the selection can anything change.
        int left = int.MaxValue, top = int.MaxValue, right = -1, bottom = -1;
        for (var y = _area.Y; y < _area.Y + _area.Height; y++)
        {
            var row = before.AsSpan(y * _width + _area.X, _area.Width);
            var first = row.IndexOf((byte)1);
            if (first < 0) continue;
            (top, bottom) = (Math.Min(top, y), y);
            (left, right) = (Math.Min(left, _area.X + first), Math.Max(right, _area.X + row.LastIndexOf((byte)1)));
        }
        if (right < 0) return selection;
        left = Math.Max(_area.X, left - reach - 1);
        top = Math.Max(_area.Y, top - reach - 1);
        right = Math.Min(_area.X + _area.Width - 1, right + reach + 1);
        bottom = Math.Min(_area.Y + _area.Height - 1, bottom + reach + 1);
        var (w, h) = (right - left + 1, bottom - top + 1);

        // Distances in thirds of a pixel (3 straight, 4 diagonal), from the nearest pixel that the
        // edge moves away from: selected ones when growing, unselected ones when shrinking.
        var limit = 3 * reach;
        var far = (ushort)(limit + 4);
        var distance = new ushort[w * h];
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                var i = (top + y) * _width + left + x;
                var from = growing ? before[i] == 1 : before[i] == 0 && (_alpha == null || _alpha[i] > 0);
                distance[y * w + x] = from ? (ushort)0 : far;
            }
        ushort Min(ushort d, int i, int step) => (ushort)Math.Min(d, Math.Min(far, distance[i] + step));
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                var i = y * w + x;
                var d = distance[i];
                if (d == 0) continue;
                if (x > 0) d = Min(d, i - 1, 3);
                if (y > 0)
                {
                    d = Min(d, i - w, 3);
                    if (x > 0) d = Min(d, i - w - 1, 4);
                    if (x < w - 1) d = Min(d, i - w + 1, 4);
                }
                distance[i] = d;
            }
        for (var y = h - 1; y >= 0; y--)
            for (var x = w - 1; x >= 0; x--)
            {
                var i = y * w + x;
                var d = distance[i];
                if (d == 0) continue;
                if (x < w - 1) d = Min(d, i + 1, 3);
                if (y < h - 1)
                {
                    d = Min(d, i + w, 3);
                    if (x < w - 1) d = Min(d, i + w + 1, 4);
                    if (x > 0) d = Min(d, i + w - 1, 4);
                }
                distance[i] = d;
            }

        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                var i = (top + y) * _width + left + x;
                var near = distance[y * w + x] <= limit;
                if (growing && near && (_alpha == null || _alpha[i] > 0)) selection[i] = 1;
                else if (!growing && near) selection[i] = 0;
            }
        return selection;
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
        var limit = new Limit(click.Tolerance);
        if (!limit.Allows(own, target)) target = own;

        Parallel.For(_area.Y, _area.Y + _area.Height, y =>
        {
            for (int i = y * _width + _area.X, end = i + _area.Width; i < end; i++)
                if ((_alpha == null || _alpha[i] > 0) && limit.Allows(_pixels[i], target)) region[i] = 1;
        });

        if (click.FollowGradients) FollowGradients(region, click);
        else if (click.Connected) KeepConnected(region, click.X, click.Y);
        FillSpecks(region);
        return region;
    }

    /// <summary>
    /// Grows the region from the click through neighbours that differ only a little from each other,
    /// as well as through pixels that are already in it. Keeps only what was reached, unless the
    /// colour is wanted everywhere.
    /// </summary>
    /// <remarks>
    /// Steps are measured on smoothed colours, so that noise does not stop the spread. The plain
    /// colours must not jump by much either, or smoothing would let it cross thin lines. Next to an
    /// edge the smoothed colour takes in the other side, so pixels there are taken by their plain
    /// colour alone, without spreading further from them.
    /// </remarks>
    private void FollowGradients(byte[] region, WandClick click)
    {
        const byte reached = 2, rim = 3;
        var step = new Limit(Math.Max(1.0, (double)click.Tolerance / GradientStep));
        var jump = new Limit(Math.Max(2.0, click.Tolerance / 2.0));
        var smooth = _smooth ??= Smoothed();
        var start = click.Y * _width + click.X;
        region[start] = reached;
        var todo = new Stack<int>();
        todo.Push(start);
        while (todo.TryPop(out var i))
        {
            var (x, y) = (i % _width, i / _width);
            var (colour, own) = (smooth[i], _pixels[i]);
            if (x > _area.X) Reach(i - 1);
            if (x < _area.X + _area.Width - 1) Reach(i + 1);
            if (y > _area.Y) Reach(i - _width);
            if (y < _area.Y + _area.Height - 1) Reach(i + _width);

            void Reach(int n)
            {
                if (region[n] == reached || _alpha != null && _alpha[n] == 0) return;
                // Against the neighbour's smoothed colour as well, which is free of its noise.
                var close = jump.Allows(_pixels[n], own) || jump.Allows(_pixels[n], colour);
                if (region[n] == 1 || close && step.Allows(smooth[n], colour))
                {
                    region[n] = reached;
                    todo.Push(n);
                }
                else if (close) region[n] = rim;
            }
        }
        var everywhere = !click.Connected;
        Parallel.For(0, _height, y =>
        {
            foreach (ref var r in region.AsSpan(y * _width, _width))
                r = (byte)(r is reached or rim || everywhere && r == 1 ? 1 : 0);
        });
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
                var p = _pixels[ny * _width + nx];
                sums[0] += Lightness(p);
                sums[1] += GreenRed(p);
                sums[2] += BlueYellow(p);
                sums[3] += Opacity(p);
            }
        return Packed((sums[0] + count / 2) / count, (sums[1] + count / 2) / count, (sums[2] + count / 2) / count, (sums[3] + count / 2) / count);
    }

    /// <summary>Each colour averaged with the eight around it.</summary>
    private uint[] Smoothed()
    {
        var smooth = new uint[_pixels.Length];
        Parallel.For(0, _height, y =>
        {
            Span<int> sums = stackalloc int[4];
            for (var x = 0; x < _width; x++)
            {
                sums.Clear();
                var count = 0;
                for (var ny = Math.Max(0, y - 1); ny <= Math.Min(_height - 1, y + 1); ny++)
                    for (var nx = Math.Max(0, x - 1); nx <= Math.Min(_width - 1, x + 1); nx++)
                    {
                        var p = _pixels[ny * _width + nx];
                        sums[0] += Lightness(p);
                        sums[1] += GreenRed(p);
                        sums[2] += BlueYellow(p);
                        sums[3] += Opacity(p);
                        count++;
                    }
                smooth[y * _width + x] = Packed((sums[0] + count / 2) / count, (sums[1] + count / 2) / count,
                    (sums[2] + count / 2) / count, (sums[3] + count / 2) / count);
            }
        });
        return smooth;
    }

    // ---- Colours as the eye sees them ----

    // Each pixel is packed into 32 bits: L* in steps of 0.2 (bits 0-8), a* and b* plus 128 in steps
    // of 0.5 (bits 9-17 and 18-26), and opacity in steps of 8 (bits 27-31).
    private static int Lightness(uint p) => (int)(p & 511);
    private static int GreenRed(uint p) => (int)(p >> 9 & 511);
    private static int BlueYellow(uint p) => (int)(p >> 18 & 511);
    private static int Opacity(uint p) => (int)(p >> 27);
    private static uint Packed(int l, int a, int b, int opacity) => (uint)(l | a << 9 | b << 18 | opacity << 27);

    private static readonly float[] Linear = Enumerable.Range(0, 256).Select(v =>
    {
        var c = v / 255f;
        return c <= 0.04045f ? c / 12.92f : MathF.Pow((c + 0.055f) / 1.055f, 2.4f);
    }).ToArray();

    /// <summary>Converts premultiplied BGRA pixels in place.</summary>
    private static uint[] ToPerceptual(uint[] pixels)
    {
        Parallel.ForEach(Partitioner.Create(0, pixels.Length, 1 << 16), range =>
        {
            for (var i = range.Item1; i < range.Item2; i++) pixels[i] = Pack(pixels[i]);
        });
        return pixels;
    }

    internal static uint Pack(uint bgra)
    {
        var alpha = bgra >> 24;
        if (alpha == 0) return Packed(0, 256, 256, 0); // every transparent pixel is alike
        float Channel(int shift)
        {
            var c = bgra >> shift & 255;
            return Linear[alpha == 255 ? c : Math.Min(255, (c * 255 + alpha / 2) / alpha)];
        }
        var (r, g, b) = (Channel(16), Channel(8), Channel(0));
        static float F(float t) => t > 0.008856f ? MathF.Cbrt(t) : 7.787f * t + 16f / 116;
        var fx = F((0.4124f * r + 0.3576f * g + 0.1805f * b) / 0.95047f);
        var fy = F(0.2126f * r + 0.7152f * g + 0.0722f * b);
        var fz = F((0.0193f * r + 0.1192f * g + 0.9505f * b) / 1.08883f);
        static int Clamp(float v) => Math.Clamp((int)MathF.Round(v), 0, 511);
        return Packed(Clamp((116 * fy - 16) * 5), Clamp((500 * (fx - fy) + 128) * 2), Clamp((200 * (fy - fz) + 128) * 2), (int)(alpha >> 3));
    }

    /// <summary>How different two colours may look.</summary>
    private readonly struct Limit
    {
        private readonly long _colour; // 100 × ΔE², in the packed steps
        private readonly double _opacity;

        /// <param name="tolerance">In steps of grey out of 255, which are about 0.39 of a ΔE each.</param>
        public Limit(double tolerance)
        {
            var e = tolerance * 100 / 255;
            (_colour, _opacity) = ((long)Math.Round(100 * e * e), tolerance / 8);
        }

        public bool Allows(uint a, uint b)
        {
            int dl = Lightness(a) - Lightness(b), da = GreenRed(a) - GreenRed(b), db = BlueYellow(a) - BlueYellow(b);
            return 4L * dl * dl + 25L * (da * da + db * db) <= _colour && Math.Abs(Opacity(a) - Opacity(b)) <= _opacity;
        }
    }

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
