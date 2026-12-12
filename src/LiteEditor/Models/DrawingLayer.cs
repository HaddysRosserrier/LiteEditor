using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LiteEditor.Imaging;

namespace LiteEditor.Models;

/// <summary>
/// A line drawn with the pen, in the coordinates of the drawing it belongs to. With <paramref name="Color2"/>,
/// its colour blends from <paramref name="Color"/> where it starts to Color2 where it ends, along its path.
/// </summary>
public sealed record PenStroke(Point[] Points, Color Color, double Width, Color? Color2 = null)
{
    // Built once per line, not on every redraw. Keyed by the line itself, which never changes.
    private static readonly ConditionalWeakTable<PenStroke, Drawing> Drawings = [];

    public Drawing Drawing => Drawings.GetValue(this, s =>
    {
        Drawing drawing = s.Color2 is { } end && end != s.Color && s.Points.Length > 1
            ? CreateGradient(s.Points, s.Color, end, s.Width)
            : new GeometryDrawing(null, CreatePen(s.Color, s.Width), CreateGeometry(s.Points));
        drawing.Freeze();
        return drawing;
    });

    /// <summary>
    /// The line cut into short pieces along its course, each in the colour for how far along it is.
    /// The pieces are drawn opaque and the whole made see-through at once, so that where they
    /// overlap at their round ends it does not show.
    /// </summary>
    private static DrawingGroup CreateGradient(Point[] points, Color start, Color end, double width)
    {
        var course = Course(points, Math.Max(width / 4, 0.25));

        var along = new double[course.Count];
        for (var i = 1; i < course.Count; i++) along[i] = along[i - 1] + (course[i] - course[i - 1]).Length;
        var total = along[^1];

        var group = new DrawingGroup { Opacity = (start.A + end.A) / 2.0 / 255 };
        using (var dc = group.Open())
        {
            // Pieces about a third of the width long: short enough that the colour changes smoothly.
            var step = Math.Max(width / 3, 0.5);
            var from = 0;
            while (from < course.Count - 1)
            {
                var to = from + 1;
                while (to < course.Count - 1 && along[to] - along[from] < step) to++;
                var t = total == 0 ? 0 : (along[from] + along[to]) / 2 / total;
                var color = Blend(start, end, t);
                color.A = 255;
                var piece = new StreamGeometry();
                using (var c = piece.Open())
                {
                    c.BeginFigure(course[from], false, false);
                    for (var i = from + 1; i <= to; i++) c.LineTo(course[i], true, true);
                }
                piece.Freeze();
                dc.DrawGeometry(null, CreatePen(color, width), piece);
                from = to;
            }
        }
        return group;
    }

    /// <summary>Points close together along the same curve <see cref="CreateGeometry"/> makes.</summary>
    internal static List<Point> Course(IReadOnlyList<Point> points, double spacing)
    {
        var course = new List<Point> { points[0] };
        void Bend(Point from, Point control, Point to)
        {
            var steps = Math.Clamp((int)Math.Ceiling(((control - from).Length + (to - control).Length) / spacing), 1, 1000);
            for (var i = 1; i <= steps; i++)
            {
                var t = (double)i / steps;
                course.Add(new Point(
                    (1 - t) * (1 - t) * from.X + 2 * (1 - t) * t * control.X + t * t * to.X,
                    (1 - t) * (1 - t) * from.Y + 2 * (1 - t) * t * control.Y + t * t * to.Y));
            }
        }
        var at = points[0];
        for (var i = 1; i < points.Count - 1; i++)
        {
            var next = points[i] + (points[i + 1] - points[i]) / 2;
            Bend(at, points[i], next);
            at = next;
        }
        Bend(at, at + (points[^1] - at) / 2, points[^1]);
        return course;
    }

    public static Color Blend(Color a, Color b, double t) => Color.FromArgb(
        (byte)Math.Round(a.A + (b.A - a.A) * t), (byte)Math.Round(a.R + (b.R - a.R) * t),
        (byte)Math.Round(a.G + (b.G - a.G) * t), (byte)Math.Round(a.B + (b.B - a.B) * t));

    // Also worked out once per line: erasing asks for it again and again.
    private static readonly ConditionalWeakTable<PenStroke, StrongBox<Rect>> BoundsOf = [];

    public Rect Bounds => BoundsOf.GetValue(this, s => new StrongBox<Rect>(s.MeasureBounds())).Value;

    private Rect MeasureBounds()
    {
        double left = double.MaxValue, top = double.MaxValue, right = double.MinValue, bottom = double.MinValue;
        foreach (var p in Points)
            (left, top, right, bottom) = (Math.Min(left, p.X), Math.Min(top, p.Y), Math.Max(right, p.X), Math.Max(bottom, p.Y));
        return new Rect(left - Width / 2, top - Width / 2, right - left + Width, bottom - top + Width);
    }

    /// <summary>True if the line passes within <paramref name="reach"/> of its edge from a point.</summary>
    public bool IsWithin(Point p, double reach)
    {
        // Most lines are nowhere near, which their bounds tell without going through every point.
        var near = Bounds;
        near.Inflate(reach, reach);
        return near.Contains(p) && DistanceTo(p) <= Width / 2 + reach;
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

    // The area each line covers, for erasing: only worked out for lines the eraser reaches.
    private static readonly ConditionalWeakTable<PenStroke, Geometry> Outlines = [];

    public Geometry Area => Outlines.GetValue(this, s => Outline(s.Points, s.Width));

    /// <summary>The area a line through the points covers, as a shape.</summary>
    public static Geometry Outline(IReadOnlyList<Point> points, double width)
    {
        var outline = CreateGeometry(points).GetWidenedPathGeometry(CreatePen(Colors.Black, width), 0.05, ToleranceType.Absolute);
        outline.Freeze();
        return outline;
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
/// A sweep of the eraser over a drawing: it hides what it passes over, of the first
/// <paramref name="Strokes"/> lines and the first <paramref name="Fills"/> fills, which were there
/// before it. What is drawn later is not erased. In drawing coordinates.
/// </summary>
public sealed record EraseStroke(Point[] Points, double Width, int Strokes, int Fills)
{
    private sealed record Made(Geometry Area, Geometry Hole, Rect Bounds);

    // Worked out once for each sweep, which never changes.
    private static readonly ConditionalWeakTable<EraseStroke, Made> Shapes = [];

    // Far larger than any drawing, for "everything but the sweep".
    private static readonly Rect Everywhere = new(-1e6, -1e6, 2e6, 2e6);

    private Made Shape => Shapes.GetValue(this, e =>
    {
        // The sweep's outline without overlaps, so that with a frame around everything it makes the
        // hole by itself: worked out here once, not by the renderer every time it draws.
        var area = PenStroke.Outline(e.Points, e.Width).GetOutlinedPathGeometry(0.05, ToleranceType.Absolute);
        area.Freeze();
        var hole = new PathGeometry { FillRule = FillRule.EvenOdd };
        hole.Figures.Add(new PathFigure(Everywhere.TopLeft,
            [new PolyLineSegment([Everywhere.TopRight, Everywhere.BottomRight, Everywhere.BottomLeft], true)], true));
        foreach (var figure in area.Figures) hole.Figures.Add(figure);
        hole.Freeze();
        return new Made(area, hole, area.Bounds);
    });

    /// <summary>What the eraser passed over.</summary>
    public Geometry Area => Shape.Area;

    /// <summary>Everything but what the eraser passed over, to clip what it erases to.</summary>
    public Geometry Hole => Shape.Hole;

    public Rect Bounds => Shape.Bounds;

    public bool Erases(Point p) => Bounds.Contains(p) && Area.FillContains(p);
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
                if (_alpha != null && _alpha.TryGetTarget(out var alpha))
                {
                    RecentlyUsed.Keep(alpha, alpha.Length);
                    return alpha;
                }
                alpha = CreateAlpha();
                _alpha = new WeakReference<byte[]>(alpha);
                RecentlyUsed.Keep(alpha, alpha.Length);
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
                if (_image != null && _image.TryGetTarget(out var image))
                {
                    RecentlyUsed.Keep(image, PixelWidth * PixelHeight * 4L);
                    return image;
                }
                image = CreateImage();
                image.Freeze();
                _image = new WeakReference<BitmapSource>(image);
                RecentlyUsed.Keep(image, PixelWidth * PixelHeight * 4L);
                return image;
            }
        }
    }

    protected abstract byte[] CreateAlpha();
    protected abstract BitmapSource CreateImage();
}

/// <summary>
/// Holds on to the images and masks used most recently, up to a fixed amount of memory. They are
/// otherwise only weakly kept, and without this, memory pressure, as when erasing across many
/// brush strokes, would throw them away and have them decoded again at every step.
/// </summary>
internal static class RecentlyUsed
{
    private const long Budget = 512L * 1024 * 1024;

    private static readonly object Lock = new();
    private static readonly LinkedList<(object Item, long Bytes)> Order = new();
    private static readonly Dictionary<object, LinkedListNode<(object Item, long Bytes)>> Nodes = new(ReferenceEqualityComparer.Instance);
    private static long _bytes;

    public static void Keep(object item, long bytes)
    {
        lock (Lock)
        {
            if (Nodes.TryGetValue(item, out var node))
            {
                if (node != Order.First)
                {
                    Order.Remove(node);
                    Order.AddFirst(node);
                }
                return;
            }
            Nodes[item] = Order.AddFirst((item, bytes));
            _bytes += bytes;
            // The newest always stays, even if it alone is over the budget.
            while (_bytes > Budget && Order.Last is { } oldest && oldest != Order.First)
            {
                Order.RemoveLast();
                Nodes.Remove(oldest.Value.Item);
                _bytes -= oldest.Value.Bytes;
            }
        }
    }
}

/// <summary>
/// An area of a drawing filled with colour: a mask placed on a rectangle. With a <see cref="Gradient"/>,
/// the colour runs from <see cref="Color"/> to the gradient's end colour along a line.
/// </summary>
public sealed class AreaFill(Color color, PhotoMask mask, Rect area, FillGradient? gradient = null) : AreaItem(area)
{
    public Color Color { get; } = color;
    public PhotoMask Mask { get; } = mask;
    public FillGradient? Gradient { get; } = gradient;

    public override int PixelWidth => Mask.Width;
    public override int PixelHeight => Mask.Height;

    /// <summary>One colour all over, without a gradient.</summary>
    public AreaFill WithColor(Color color) => new(color, Mask, Area);

    public AreaFill WithGradient(Color start, FillGradient gradient) => new(start, Mask, Area, gradient);

    protected override byte[] CreateAlpha() => Mask.ToAlpha();

    protected override BitmapSource CreateImage()
    {
        var alpha = Mask.ToAlpha();
        var pixels = new uint[alpha.Length];
        var (w, h) = (Mask.Width, Mask.Height);
        var direction = Gradient is { } g ? g.To - g.From : new Vector();
        var length2 = direction.LengthSquared;
        for (var i = 0; i < alpha.Length; i++)
        {
            if (alpha[i] == 0) continue;
            var c = Color;
            if (Gradient is { } gradient)
            {
                // Where the middle of the pixel lies along the gradient's line, in drawing coordinates.
                var p = new Point(Area.X + (i % w + 0.5) / w * Area.Width, Area.Y + (i / w + 0.5) / h * Area.Height);
                var t = length2 == 0 ? 0 : Math.Clamp((p - gradient.From) * direction / length2, 0, 1);
                c = PenStroke.Blend(Color, gradient.Color, t);
            }
            var a = (uint)(alpha[i] * c.A + 127) / 255;
            if (a == 0) continue;
            pixels[i] = a << 24 | (c.R * a + 127) / 255 << 16 | (c.G * a + 127) / 255 << 8 | (c.B * a + 127) / 255;
        }
        return BitmapSource.Create(w, h, 96, 96, PixelFormats.Pbgra32, null, pixels, w * 4);
    }
}

/// <summary>
/// A fill's colour changing along a line: the fill's own colour up to <paramref name="From"/>, this
/// colour from <paramref name="To"/> on, and a blend between. In drawing coordinates.
/// </summary>
public sealed record FillGradient(Color Color, Point From, Point To);

/// <summary>Pixels changed by a stroke of the smudge or clone brush, stored as PNG.</summary>
public sealed class ImagePatch : AreaItem
{
    private ImagePatch(byte[]? png, uint[]? pixels, int width, int height, Rect area) : base(area) =>
        (_png, _pixels, PixelWidth, PixelHeight) = (png, pixels, width, height);

    private byte[]? _png;
    private uint[]? _pixels; // until encoded: a patch made while painting is drawn long before it is saved
    private readonly object _encoding = new();

    public byte[] Png
    {
        get
        {
            lock (_encoding)
            {
                if (_png == null)
                {
                    _png = PatchImage.Encode(_pixels!, PixelWidth, PixelHeight);
                    _pixels = null;
                }
                return _png;
            }
        }
    }

    public override int PixelWidth { get; }
    public override int PixelHeight { get; }

    /// <param name="pixels">Premultiplied BGRA, as WPF's Pbgra32. Kept, so it must not change afterwards.</param>
    public static ImagePatch FromPixels(uint[] pixels, int width, int height, Rect area)
    {
        var patch = new ImagePatch(null, pixels, width, height, area);
        // Compressed meanwhile, on another thread, so that history does not hold the pixels themselves.
        Task.Run(() => patch.Png);
        return patch;
    }

    private uint[] Decoded()
    {
        lock (_encoding)
            if (_pixels is { } pixels) return pixels;
        return PatchImage.Decode(Png, PixelWidth, PixelHeight);
    }

    /// <exception cref="System.IO.InvalidDataException">The data is not an image of the expected size.</exception>
    public static ImagePatch FromPng(byte[] png, int width, int height, Rect area)
    {
        PatchImage.Decode(png, width, height); // checked now, rather than when it is first drawn
        return new ImagePatch(png, null, width, height, area);
    }

    protected override byte[] CreateAlpha() => Array.ConvertAll(Decoded(), p => (byte)(p >> 24));

    protected override BitmapSource CreateImage() =>
        BitmapSource.Create(PixelWidth, PixelHeight, 96, 96, PixelFormats.Pbgra32, null, Decoded(), PixelWidth * 4);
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

    /// <summary>Sweeps of the eraser, in the order they were made. Each hides what was drawn before it.</summary>
    public ImmutableList<EraseStroke> Erasures { get; init; } = [];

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
    public static DrawingLayer Create(string name, IEnumerable<Point> canvasPoints, Color color, double width, Color? color2 = null) =>
        new DrawingLayer(name, new Point(), new Size(1, 1)).WithStroke(canvasPoints, color, width, color2);

    /// <summary>An empty mask layer over a canvas of the given size, where drawing and canvas coordinates are the same.</summary>
    public static DrawingLayer CreateMask(string name, int canvasWidth, int canvasHeight)
    {
        var middle = new Point(canvasWidth / 2.0, canvasHeight / 2.0);
        var size = new Size(canvasWidth, canvasHeight);
        return new DrawingLayer(name, middle, size) { IsMask = true, Origin = middle, BaseSize = size };
    }

    /// <param name="color2">If given, the colour the line blends to by its end.</param>
    public DrawingLayer WithStroke(IEnumerable<Point> canvasPoints, Color color, double canvasWidth, Color? color2 = null)
    {
        var m = DrawingToCanvas;
        m.Invert();
        // Rounded so that saving and reopening gives exactly the same drawing.
        var points = canvasPoints.Select(p => m.Transform(p)).Select(p => new Point(Math.Round(p.X, 2), Math.Round(p.Y, 2))).ToArray();
        return Rebuilt(Strokes.Add(new PenStroke(points, color, Math.Round(canvasWidth / Scale, 3), color2)), Fills)!;
    }

    public DrawingLayer WithFill(AreaItem fill) => this with { Fills = Fills.Add(fill) };

    public DrawingLayer WithStrokeColor(int index, Color color) =>
        this with { Strokes = Strokes.SetItem(index, Strokes[index] with { Color = color }) };

    /// <summary>Changes the colour of a filled area. Brushed pixels have no one colour, so they stay as they are.</summary>
    public DrawingLayer WithFillColor(int index, Color color) =>
        Fills[index] is AreaFill fill ? this with { Fills = Fills.SetItem(index, fill.WithColor(color)) } : this;

    /// <summary>Gives a filled area a gradient running between two canvas points.</summary>
    public DrawingLayer WithFillGradient(int index, Color start, Color end, Point canvasFrom, Point canvasTo) =>
        Fills[index] is AreaFill fill
            ? this with { Fills = Fills.SetItem(index, fill.WithGradient(start, GradientBetween(end, canvasFrom, canvasTo))) }
            : this;

    /// <summary>A gradient between two canvas points, in this drawing's coordinates.</summary>
    public FillGradient GradientBetween(Color end, Point canvasFrom, Point canvasTo)
    {
        static Point Round(Point p) => new(Math.Round(p.X, 2), Math.Round(p.Y, 2));
        return new FillGradient(end, Round(ToDrawing(canvasFrom)), Round(ToDrawing(canvasTo)));
    }

    /// <summary>
    /// Erases what lies under a sweep of the eraser through canvas points, as wide as
    /// <paramref name="canvasWidth"/>. The same drawing if the sweep does not reach anything on it.
    /// </summary>
    public DrawingLayer WithErasure(IEnumerable<Point> canvasPoints, double canvasWidth)
    {
        var m = DrawingToCanvas;
        m.Invert();
        var points = canvasPoints.Select(p => m.Transform(p)).Select(p => new Point(Math.Round(p.X, 2), Math.Round(p.Y, 2))).ToArray();
        if (points.Length == 0) return this;
        var erasure = new EraseStroke(points, Math.Round(canvasWidth / Scale, 3), Strokes.Count, 0); // pen lines only: brush paint has its own eraser
        return Reaches(erasure) ? this with { Erasures = Erasures.Add(erasure) } : this;
    }

    // Whether a sweep comes near anything it erases.
    private bool Reaches(EraseStroke e)
    {
        for (var i = 0; i < e.Strokes; i++) if (Strokes[i].Bounds.IntersectsWith(e.Bounds)) return true;
        for (var i = 0; i < e.Fills; i++) if (Fills[i].Area.IntersectsWith(e.Bounds)) return true;
        return false;
    }

    /// <summary>
    /// After erasing: takes away lines that sweeps since <paramref name="since"/> erased completely,
    /// and sweeps left with nothing to erase, so files do not keep what cannot be seen. Returns null
    /// if nothing is left, except for a mask layer, which stays even when empty.
    /// </summary>
    public DrawingLayer? Tidied(int since)
    {
        if (Erasures.Count <= since) return this;
        var gone = new List<int>();
        var tiny = 0.25 / (Scale * Scale); // a quarter of a canvas pixel
        for (var i = 0; i < Strokes.Count; i++)
        {
            var stroke = Strokes[i];
            // Only lines the latest sweeps reach can have been erased completely just now.
            if (!Erasures.Skip(since).Any(e => e.Strokes > i && e.Bounds.IntersectsWith(stroke.Bounds))) continue;
            var holes = Erasures.Where(e => e.Strokes > i && e.Bounds.IntersectsWith(stroke.Bounds));
            Geometry left = stroke.Area;
            foreach (var h in holes)
            {
                left = Geometry.Combine(left, h.Area, GeometryCombineMode.Exclude, null, 0.05, ToleranceType.Absolute);
                if (left.IsEmpty()) break;
            }
            if (left.IsEmpty() || left.GetArea(0.05, ToleranceType.Absolute) < tiny) gone.Add(i);
        }

        var fills = BakedFills();
        if (gone.Count == 0 && fills == Fills) return this;

        ImmutableList<PenStroke> strokes = [.. Strokes.Where((_, i) => !gone.Contains(i))];
        // The sweeps still erase the same lines, now counted without the ones taken away. Fills
        // have the erasing in their pixels now.
        var erasures = Erasures.Select(e => e with
        {
            Strokes = e.Strokes - gone.Count(i => i < e.Strokes),
            Fills = fills == Fills ? e.Fills : 0,
        }).ToList();
        var drawing = this with { Strokes = strokes, Fills = fills, Erasures = [.. erasures] };
        drawing = drawing with { Erasures = drawing.Erasures.RemoveAll(e => !drawing.Reaches(e)) };
        return drawing.Rebuilt(strokes, fills);
    }

    /// <summary>
    /// Filled areas and brushed pixels with what the eraser went over cleared from their pixels, so
    /// they no longer need the sweeps to be drawn: a drawing erased many times stays quick to show.
    /// Fills erased completely go. The same list if no sweep reaches a fill.
    /// </summary>
    private ImmutableList<AreaItem> BakedFills()
    {
        var fills = Fills;
        for (var i = Fills.Count - 1; i >= 0; i--)
        {
            var fill = Fills[i];
            var holes = Erasures.Where(e => e.Fills > i && e.Bounds.IntersectsWith(fill.Area)).ToList();
            if (holes.Count == 0) continue;
            var (width, height) = (fill.PixelWidth, fill.PixelHeight);
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                var m = Matrix.Identity;
                m.Translate(-fill.Area.X, -fill.Area.Y);
                m.Scale(width / fill.Area.Width, height / fill.Area.Height);
                dc.PushTransform(new MatrixTransform(m));
                foreach (var h in holes) dc.PushClip(h.Hole);
                dc.DrawImage(fill.Image, fill.Area);
            }
            var target = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            target.Render(visual);
            var pixels = new uint[width * height];
            target.CopyPixels(pixels, width * 4, 0);
            if (Array.TrueForAll(pixels, p => p >> 24 == 0))
            {
                fills = fills.RemoveAt(i);
                continue;
            }
            var baked = ImagePatch.FromPixels(pixels, width, height, fill.Area);
            _ = baked.Image; // made now, on whichever thread tidies up, rather than when it is first drawn
            fills = fills.SetItem(i, baked);
        }
        return fills;
    }

    private bool IsErased(Point drawingPoint, int index, bool fill) =>
        Erasures.Any(e => (fill ? e.Fills : e.Strokes) > index && e.Erases(drawingPoint));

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
            if (Strokes[i].DistanceTo(p) <= Strokes[i].Width / 2 + canvasReach / Scale && !IsErased(p, i, fill: false)) return i;
        return null;
    }

    public int? FillAt(Point canvasPoint)
    {
        var p = ToDrawing(canvasPoint);
        for (var i = Fills.Count - 1; i >= 0; i--)
            if (Fills[i].Covers(p) && !IsErased(p, i, fill: true)) return i;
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
        for (var i = 0; i < Fills.Count; i++)
        {
            var holes = PushHoles(dc, Fills[i].Area, i, fill: true);
            dc.DrawImage(Fills[i].Image, Fills[i].Area);
            for (var k = 0; k < holes; k++) dc.Pop();
        }
        for (var i = 0; i < Strokes.Count; i++)
        {
            var holes = PushHoles(dc, Strokes[i].Bounds, i, fill: false);
            dc.DrawDrawing(Strokes[i].Drawing);
            for (var k = 0; k < holes; k++) dc.Pop();
        }
        dc.Pop();
    }

    /// <summary>Clips to leave out each later sweep of the eraser that reaches the item. Returns how many to pop.</summary>
    private int PushHoles(DrawingContext dc, Rect item, int index, bool fill)
    {
        var count = 0;
        foreach (var e in Erasures)
        {
            if ((fill ? e.Fills : e.Strokes) <= index || !e.Bounds.IntersectsWith(item)) continue;
            // A frame only just around both: the window's graphics card loses precision with a huge one
            // and then erases nothing.
            var frame = Rect.Union(item, e.Bounds);
            frame.Inflate(4, 4);
            var hole = new PathGeometry { FillRule = FillRule.EvenOdd };
            hole.Figures.Add(new PathFigure(frame.TopLeft,
                [new PolyLineSegment([frame.TopRight, frame.BottomRight, frame.BottomLeft], true)], true));
            foreach (var figure in ((PathGeometry)e.Area).Figures) hole.Figures.Add(figure);
            hole.Freeze();
            dc.PushClip(hole);
            count++;
        }
        return count;
    }
}
