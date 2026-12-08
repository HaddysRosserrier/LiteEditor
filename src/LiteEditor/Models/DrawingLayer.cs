using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LiteEditor.Imaging;

namespace LiteEditor.Models;

/// <summary>A line drawn with the pen, in the coordinates of the drawing it belongs to.</summary>
public sealed record PenStroke(Point[] Points, Color Color, double Width)
{
    // Built once per line, not on every redraw. Keyed by the line itself, which never changes.
    private static readonly ConditionalWeakTable<PenStroke, GeometryDrawing> Drawings = [];

    public GeometryDrawing Drawing => Drawings.GetValue(this, s =>
    {
        var drawing = new GeometryDrawing(null, CreatePen(s.Color, s.Width), CreateGeometry(s.Points));
        drawing.Freeze();
        return drawing;
    });

    public Rect Bounds
    {
        get
        {
            double left = double.MaxValue, top = double.MaxValue, right = double.MinValue, bottom = double.MinValue;
            foreach (var p in Points)
                (left, top, right, bottom) = (Math.Min(left, p.X), Math.Min(top, p.Y), Math.Max(right, p.X), Math.Max(bottom, p.Y));
            return new Rect(left - Width / 2, top - Width / 2, right - left + Width, bottom - top + Width);
        }
    }

    public double DistanceTo(Point p)
    {
        if (Points.Length == 1) return (p - Points[0]).Length;
        var best = double.MaxValue;
        for (var i = 1; i < Points.Length; i++) best = Math.Min(best, DistanceToSegment(p, Points[i - 1], Points[i]));
        return best;
    }

    public static double DistanceToSegment(Point p, Point a, Point b)
    {
        var ab = b - a;
        var t = ab.LengthSquared == 0 ? 0 : Math.Clamp((p - a) * ab / ab.LengthSquared, 0, 1);
        return (p - (a + ab * t)).Length;
    }

    public static Pen CreatePen(Color color, double width)
    {
        var pen = new Pen(new SolidColorBrush(color), width)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round,
        };
        pen.Freeze();
        return pen;
    }

    /// <summary>A smooth curve through the points: it bends at each point and passes through the middles between them.</summary>
    public static Geometry CreateGeometry(IReadOnlyList<Point> points)
    {
        var geometry = new StreamGeometry();
        using (var c = geometry.Open())
        {
            c.BeginFigure(points[0], false, false);
            if (points.Count == 1)
            {
                // A line too short to see, so that its round ends make a dot.
                c.LineTo(points[0] + new Vector(0.01, 0), true, true);
            }
            else
            {
                for (var i = 1; i < points.Count - 1; i++)
                    c.QuadraticBezierTo(points[i], points[i] + (points[i + 1] - points[i]) / 2, true, true);
                c.LineTo(points[^1], true, true);
            }
        }
        geometry.Freeze();
        return geometry;
    }
}

/// <summary>
/// An image placed on a rectangle of a drawing, in drawing coordinates: an area filled with one
/// colour, or pixels changed with the smudge or clone brush. Kept compressed; the image is made
/// when needed.
/// </summary>
public abstract class AreaItem(Rect area)
{
    private readonly object _lock = new();

    // Weak, so that only items in use take up memory and not every one in the undo history.
    private WeakReference<BitmapSource>? _image;
    private WeakReference<byte[]>? _alpha;

    public Rect Area { get; } = area;

    public abstract int PixelWidth { get; }
    public abstract int PixelHeight { get; }

    /// <summary>True where the item is mostly opaque, for picking it with the eraser or the bucket.</summary>
    public bool Covers(Point drawingPoint)
    {
        if (!Area.Contains(drawingPoint)) return false;
        var x = Math.Min(PixelWidth - 1, (int)((drawingPoint.X - Area.X) / Area.Width * PixelWidth));
        var y = Math.Min(PixelHeight - 1, (int)((drawingPoint.Y - Area.Y) / Area.Height * PixelHeight));
        return Alpha[y * PixelWidth + x] >= 128;
    }

    private byte[] Alpha
    {
        get
        {
            lock (_lock)
            {
                if (_alpha != null && _alpha.TryGetTarget(out var alpha)) return alpha;
                alpha = CreateAlpha();
                _alpha = new WeakReference<byte[]>(alpha);
                return alpha;
            }
        }
    }

    /// <summary>Works on any thread.</summary>
    public BitmapSource Image
    {
        get
        {
            lock (_lock)
            {
                if (_image != null && _image.TryGetTarget(out var image)) return image;
                image = CreateImage();
                image.Freeze();
                _image = new WeakReference<BitmapSource>(image);
                return image;
            }
        }
    }

    protected abstract byte[] CreateAlpha();
    protected abstract BitmapSource CreateImage();
}

/// <summary>An area of a drawing filled with colour: a mask placed on a rectangle.</summary>
public sealed class AreaFill(Color color, PhotoMask mask, Rect area) : AreaItem(area)
{
    public Color Color { get; } = color;
    public PhotoMask Mask { get; } = mask;

    public override int PixelWidth => Mask.Width;
    public override int PixelHeight => Mask.Height;

    public AreaFill WithColor(Color color) => new(color, Mask, Area);

    protected override byte[] CreateAlpha() => Mask.ToAlpha();

    protected override BitmapSource CreateImage()
    {
        var alpha = Mask.ToAlpha();
        var pixels = new uint[alpha.Length];
        for (var i = 0; i < alpha.Length; i++)
        {
            var a = (uint)(alpha[i] * Color.A + 127) / 255;
            if (a == 0) continue;
            pixels[i] = a << 24 | (Color.R * a + 127) / 255 << 16 | (Color.G * a + 127) / 255 << 8 | (Color.B * a + 127) / 255;
        }
        return BitmapSource.Create(Mask.Width, Mask.Height, 96, 96, PixelFormats.Pbgra32, null, pixels, Mask.Width * 4);
    }
}

/// <summary>Pixels changed by a stroke of the smudge or clone brush, stored as PNG.</summary>
public sealed class ImagePatch : AreaItem
{
    private ImagePatch(byte[] png, int width, int height, Rect area) : base(area) =>
        (Png, PixelWidth, PixelHeight) = (png, width, height);

    public byte[] Png { get; }
    public override int PixelWidth { get; }
    public override int PixelHeight { get; }

    /// <param name="pixels">Premultiplied BGRA, as WPF's Pbgra32.</param>
    public static ImagePatch FromPixels(uint[] pixels, int width, int height, Rect area) =>
        new(PatchImage.Encode(pixels, width, height), width, height, area);

    /// <exception cref="System.IO.InvalidDataException">The data is not an image of the expected size.</exception>
    public static ImagePatch FromPng(byte[] png, int width, int height, Rect area)
    {
        PatchImage.Decode(png, width, height); // checked now, rather than when it is first drawn
        return new ImagePatch(png, width, height, area);
    }

    protected override byte[] CreateAlpha() => Array.ConvertAll(PatchImage.Decode(Png, PixelWidth, PixelHeight), p => (byte)(p >> 24));

    protected override BitmapSource CreateImage() =>
        BitmapSource.Create(PixelWidth, PixelHeight, 96, 96, PixelFormats.Pbgra32, null, PatchImage.Decode(Png, PixelWidth, PixelHeight), PixelWidth * 4);
}

/// <summary>
/// Lines drawn with the pen, and areas filled between them. Drawn as vectors, so lines are sharp at
/// any export size. Lines are kept in their own coordinates, which are canvas pixels at the time the
/// first line was drawn; <see cref="Origin"/> and <see cref="BaseSize"/> say which part of that space
/// the layer shows. Moving, turning and scaling the layer then never has to touch the lines.
/// A mask layer is a drawing that lies over the whole canvas, to draw and fill on without changing
/// anything underneath. It cannot be picked on the canvas, only in the list of layers.
/// </summary>
public sealed record DrawingLayer(string Name, Point Center, Size Size, double Rotation = 0)
    : Layer(Name, Center, Size, Rotation), IDrawnLayer
{
    public ImmutableList<PenStroke> Strokes { get; init; } = [];

    /// <summary>
    /// Filled areas and brushed pixels, in the order they were made. All of them are drawn below the lines.
    /// </summary>
    public ImmutableList<AreaItem> Fills { get; init; } = [];

    /// <summary>The middle of the content, in drawing coordinates.</summary>
    public Point Origin { get; init; }

    /// <summary>The size of the content, in drawing coordinates.</summary>
    public Size BaseSize { get; init; } = new(1, 1);

    /// <summary>True for a mask layer, which covers the canvas and can be empty.</summary>
    public bool IsMask { get; init; }

    public override bool IsPinned => IsMask;

    /// <summary>Canvas pixels per drawing unit. Drawings only ever scale in proportion.</summary>
    public double Scale => Size.Width / BaseSize.Width;

    public Matrix DrawingToCanvas
    {
        get
        {
            var m = Matrix.Identity;
            m.Translate(-Origin.X, -Origin.Y);
            m.Scale(Scale, Scale);
            ApplyMirror(ref m);
            m.Rotate(Rotation);
            m.Translate(Center.X, Center.Y);
            return m;
        }
    }

    public Point ToDrawing(Point canvasPoint)
    {
        var m = DrawingToCanvas;
        m.Invert();
        return m.Transform(canvasPoint);
    }

    /// <summary>A new drawing holding one line.</summary>
    public static DrawingLayer Create(string name, IEnumerable<Point> canvasPoints, Color color, double width) =>
        new DrawingLayer(name, new Point(), new Size(1, 1)).WithStroke(canvasPoints, color, width);

    /// <summary>An empty mask layer over a canvas of the given size, where drawing and canvas coordinates are the same.</summary>
    public static DrawingLayer CreateMask(string name, int canvasWidth, int canvasHeight)
    {
        var middle = new Point(canvasWidth / 2.0, canvasHeight / 2.0);
        var size = new Size(canvasWidth, canvasHeight);
        return new DrawingLayer(name, middle, size) { IsMask = true, Origin = middle, BaseSize = size };
    }

    public DrawingLayer WithStroke(IEnumerable<Point> canvasPoints, Color color, double canvasWidth)
    {
        var m = DrawingToCanvas;
        m.Invert();
        // Rounded so that saving and reopening gives exactly the same drawing.
        var points = canvasPoints.Select(p => m.Transform(p)).Select(p => new Point(Math.Round(p.X, 2), Math.Round(p.Y, 2))).ToArray();
        return Rebuilt(Strokes.Add(new PenStroke(points, color, Math.Round(canvasWidth / Scale, 3))), Fills)!;
    }

    public DrawingLayer WithFill(AreaItem fill) => this with { Fills = Fills.Add(fill) };

    public DrawingLayer WithStrokeColor(int index, Color color) =>
        this with { Strokes = Strokes.SetItem(index, Strokes[index] with { Color = color }) };

    /// <summary>Changes the colour of a filled area. Brushed pixels have no one colour, so they stay as they are.</summary>
    public DrawingLayer WithFillColor(int index, Color color) =>
        Fills[index] is AreaFill fill ? this with { Fills = Fills.SetItem(index, fill.WithColor(color)) } : this;

    /// <summary>
    /// Removes the lines within reach of a point and the fill under it. Returns null if nothing is
    /// left, except for a mask layer, which stays even when empty.
    /// </summary>
    public DrawingLayer? Erased(Point canvasPoint, double canvasReach)
    {
        var p = ToDrawing(canvasPoint);
        var reach = canvasReach / Scale;
        var strokes = Strokes.RemoveAll(s => s.DistanceTo(p) <= s.Width / 2 + reach);
        var fills = Fills.RemoveAll(f => f.Covers(p));
        return strokes.Count == Strokes.Count && fills.Count == Fills.Count ? this : Rebuilt(strokes, fills);
    }

    /// <summary>
    /// Fits the layer around new content, keeping everything where it is on the canvas. Returns null
    /// if there is no content. A mask layer keeps its place over the canvas.
    /// </summary>
    private DrawingLayer? Rebuilt(ImmutableList<PenStroke> strokes, ImmutableList<AreaItem> fills)
    {
        if (IsMask) return this with { Strokes = strokes, Fills = fills };

        var content = strokes.Count > 0 ? strokes.Select(s => s.Bounds).Aggregate(Rect.Union)
            : fills.Count > 0 ? fills.Select(f => f.Area).Aggregate(Rect.Union)
            : Rect.Empty;
        if (content.IsEmpty) return null;

        var size = new Size(Math.Max(content.Width, 0.01), Math.Max(content.Height, 0.01));
        var origin = new Point(content.X + content.Width / 2, content.Y + content.Height / 2);
        return this with
        {
            Strokes = strokes,
            Fills = fills,
            Origin = origin,
            BaseSize = size,
            Center = DrawingToCanvas.Transform(origin),
            Size = new Size(size.Width * Scale, size.Height * Scale),
        };
    }

    /// <summary>The topmost line within reach of a point, if any.</summary>
    public int? StrokeAt(Point canvasPoint, double canvasReach)
    {
        var p = ToDrawing(canvasPoint);
        for (var i = Strokes.Count - 1; i >= 0; i--)
            if (Strokes[i].DistanceTo(p) <= Strokes[i].Width / 2 + canvasReach / Scale) return i;
        return null;
    }

    public int? FillAt(Point canvasPoint)
    {
        var p = ToDrawing(canvasPoint);
        for (var i = Fills.Count - 1; i >= 0; i--)
            if (Fills[i].Covers(p)) return i;
        return null;
    }

    /// <summary>
    /// Fills can stick out where the lines around them were erased. A mask layer only counts what
    /// is drawn on it, and nothing if it is empty.
    /// </summary>
    public override Rect Extent
    {
        get
        {
            var extent = IsMask ? Rect.Empty : Bounds;
            var m = DrawingToCanvas;
            var areas = Fills.Select(f => f.Area);
            if (IsMask) areas = areas.Concat(Strokes.Select(s => s.Bounds));
            foreach (var a in areas)
            {
                Point[] corners = [a.TopLeft, a.TopRight, a.BottomRight, a.BottomLeft];
                m.Transform(corners);
                foreach (var c in corners) extent.Union(c);
            }
            return extent;
        }
    }

    /// <summary>Mask layers let clicks through, so that what is underneath can still be picked.</summary>
    public override bool Contains(Point canvasPoint) =>
        !IsMask && (StrokeAt(canvasPoint, 6) != null || FillAt(canvasPoint) != null);

    public void Draw(DrawingContext dc)
    {
        dc.PushTransform(new MatrixTransform(DrawingToCanvas));
        foreach (var f in Fills) dc.DrawImage(f.Image, f.Area);
        foreach (var s in Strokes) dc.DrawDrawing(s.Drawing);
        dc.Pop();
    }
}
