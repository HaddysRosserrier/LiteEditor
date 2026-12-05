using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace LiteEditor.Models;

/// <summary>The shapes of a box. New ones go at the end, because saved canvases name them.</summary>
public enum BoxShape { None, Box, Rounded, Oval, Speech, SpeechOval, Thought, Shout }

/// <summary>
/// A shape that can hold text. A text box is one without a visible shape, and a speech box is one
/// with a tail: a pointed one, or a trail of little circles for a thought bubble. Drawn as vectors,
/// so it is sharp at any export size.
/// </summary>
public sealed record BoxLayer(string Name, Point Center, Size Size, double Rotation = 0)
    : Layer(Name, Center, Size, Rotation), IDrawnLayer
{
    public const double MinFontSize = 4, MaxFontSize = 4000, MaxOutlineWidth = 500;

    // The largest rectangle in an ellipse is this much of its width and height.
    private const double OvalInside = 0.7071;

    // How far in the points between the spikes of a shout go, as a fraction of the box.
    private const double BurstInner = 0.78;

    public BoxShape Shape { get; init; }

    public string Text { get; init; } = "";
    public string Font { get; init; } = "Segoe UI";
    public double FontSize { get; init; } = 48;
    public bool Bold { get; init; }
    public bool Italic { get; init; }
    public TextAlignment Alignment { get; init; } = TextAlignment.Center;
    public Color TextColor { get; init; } = Colors.Black;

    public Color Fill { get; init; } = Colors.White;
    public Color Outline { get; init; } = Colors.Black;
    public double OutlineWidth { get; init; } = 4;

    /// <summary>A dashed outline, as for a whisper.</summary>
    public bool Dashed { get; init; }

    /// <summary>A tail that bends on its way to the speaker, rather than a straight one.</summary>
    public bool CurvedTail { get; init; }

    /// <summary>The tip of a speech box's tail, as a fraction of the size, measured from the centre.</summary>
    public Vector Tail { get; init; } = new(-0.25, 0.85);

    public bool HasTail => Shape is BoxShape.Speech or BoxShape.SpeechOval or BoxShape.Thought or BoxShape.Shout;

    /// <summary>A thought bubble has a trail of circles, which does not bend.</summary>
    public bool CanCurveTail => HasTail && Shape != BoxShape.Thought;

    public bool HasText => !string.IsNullOrWhiteSpace(Text);

    /// <summary>What to call it, such as "Thought bubble".</summary>
    public string Kind => Shape switch
    {
        BoxShape.None => "Text",
        BoxShape.Thought => "Thought bubble",
        BoxShape.Shout => "Shout",
        _ when HasTail => Dashed ? "Whisper" : "Speech box",
        _ => "Box",
    };

    private bool IsOval => Shape is BoxShape.Oval or BoxShape.SpeechOval;

    /// <summary>The largest rectangle that fits in the shape, as a fraction of the box, for the text.</summary>
    private double Inside => Shape switch
    {
        BoxShape.Oval or BoxShape.SpeechOval => OvalInside,
        BoxShape.Thought => 0.64,
        BoxShape.Shout => OvalInside * (BurstInner - 0.05), // the spikes go in a little further here and there
        _ => 1,
    };

    private double VisibleOutline => Shape == BoxShape.None || Outline.A == 0 ? 0 : OutlineWidth;

    /// <summary>Converts positions relative to the unrotated centre to canvas positions.</summary>
    private Matrix LocalToCanvas
    {
        get
        {
            var m = Matrix.Identity;
            m.Rotate(Rotation);
            m.Translate(Center.X, Center.Y);
            return m;
        }
    }

    private Point ToLocal(Point canvasPoint)
    {
        var m = LocalToCanvas;
        m.Invert();
        return m.Transform(canvasPoint);
    }

    private Point LocalTip => new(Tail.X * Size.Width, Tail.Y * Size.Height);

    public Point TailTip => LocalToCanvas.Transform(LocalTip);

    public BoxLayer WithTailTip(Point canvasPoint)
    {
        var p = ToLocal(canvasPoint);
        return this with { Tail = new Vector(p.X / Size.Width, p.Y / Size.Height) };
    }

    public override Rect Extent
    {
        get
        {
            if (!HasTail) return Bounds;
            // The tail can bend, and a thought bubble's circles are wider than its tip.
            var body = CreateBody();
            body.Transform = new MatrixTransform(LocalToCanvas);
            var reach = VisibleOutline / 2;
            var tail = Rect.Union(body.Bounds, new Rect(TailTip, TailTip));
            return Rect.Union(Bounds, Rect.Inflate(tail, reach, reach));
        }
    }

    /// <summary>Changes the shape, making sure that a text box turned into a box can be seen.</summary>
    public BoxLayer WithShape(BoxShape shape)
    {
        var changed = this with { Shape = shape };
        return Shape == BoxShape.None && Fill.A == 0 ? changed with { Fill = Colors.White } : changed;
    }

    // ---- Size ----

    /// <summary>Space between the edge of the box and the text.</summary>
    private double Margin => VisibleOutline + FontSize * (Shape == BoxShape.None ? 0.1 : Inside < 1 ? 0.15 : 0.4);

    private double TextWidth(double width) => Math.Max(1, width * Inside - 2 * Margin);

    private double HeightFor(double width)
    {
        if (!HasText && Shape != BoxShape.None) return MinSide;
        return Math.Max(MinSide, (LayOut(width).Height + 2 * Margin) / Inside);
    }

    /// <summary>Text boxes are exactly as high as their text; other boxes only grow to hold it.</summary>
    private double FittedHeight(double width, double height) =>
        Shape == BoxShape.None ? HeightFor(width) : Math.Max(height, HeightFor(width));

    /// <summary>Adjusts the height after the text or its style has changed. The top edge stays where it is.</summary>
    public BoxLayer FitToText()
    {
        var height = FittedHeight(Size.Width, Size.Height);
        return Math.Abs(height - Size.Height) < 1e-6 ? this : Placed(Size.Width, height, 0, 1);
    }

    /// <summary>Resizes with one side or corner held in place: the one opposite to the given direction.</summary>
    private BoxLayer Placed(double width, double height, int sideX, int sideY)
    {
        var shift = new Vector(sideX * (width - Size.Width) / 2, sideY * (height - Size.Height) / 2);
        return this with { Center = LocalToCanvas.Transform((Point)shift), Size = new Size(width, height) };
    }

    /// <summary>
    /// Drags a side (one of the directions is 0) or a corner to <paramref name="pointer"/>. Changes
    /// only the box: the text wraps to the new width and keeps its size.
    /// </summary>
    /// <param name="sideX">-1 for the left side, 1 for the right side.</param>
    /// <param name="sideY">-1 for the top, 1 for the bottom.</param>
    public BoxLayer ResizedFrom(int sideX, int sideY, Point pointer)
    {
        var p = ToLocal(pointer);
        var width = sideX == 0 ? Size.Width : Math.Max(MinSide, p.X * sideX + Size.Width / 2);
        var height = sideY == 0 ? Size.Height : Math.Max(MinSide, p.Y * sideY + Size.Height / 2);
        return Placed(width, FittedHeight(width, height), sideX, sideY == 0 ? 1 : sideY);
    }

    public override Layer WithWidth(double width) => Placed(width, FittedHeight(width, Size.Height), 0, 1);

    public override Layer WithHeight(double height) => Placed(Size.Width, FittedHeight(Size.Width, height), 0, 1);

    /// <summary>Scales everything, including the text.</summary>
    public override Layer ScaledBy(double factor)
    {
        var size = Scaled(factor);
        var applied = size.Width / Size.Width;
        return this with { Size = size, FontSize = FontSize * applied, OutlineWidth = OutlineWidth * applied };
    }

    // ---- Drawing ----

    private FormattedText LayOut(double width) =>
        new(Text.Length == 0 ? " " : Text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily(Font), Italic ? FontStyles.Italic : FontStyles.Normal,
                Bold ? FontWeights.Bold : FontWeights.Normal, FontStretches.Normal),
            FontSize, Brushes.Black, pixelsPerDip: 1)
        {
            MaxTextWidth = TextWidth(width),
            TextAlignment = Alignment,
        };

    /// <summary>The shape, relative to the unrotated centre. The outline lies inside the box.</summary>
    private Geometry CreateBody()
    {
        var t = VisibleOutline;
        var (w, h) = (Math.Max(0.1, Size.Width - t), Math.Max(0.1, Size.Height - t));
        var r = new Rect(-w / 2, -h / 2, w, h);
        var radius = Shape is BoxShape.Rounded or BoxShape.Speech ? 0.18 * Math.Min(w, h) : 0;
        Geometry body = Shape switch
        {
            BoxShape.Thought => Cloud(w, h),
            BoxShape.Shout => Burst(w, h),
            _ when IsOval => new EllipseGeometry(r),
            _ => new RectangleGeometry(r, radius, radius),
        };
        if (!HasTail) return body;

        var tip = LocalTip;
        if (Shape == BoxShape.Thought) return WithTrail(body, w, h, tip);

        // The tail grows out of the part of the box that is closest to its tip.
        var halfWidth = 0.13 * Math.Min(w, h);
        Point root;
        if (Shape == BoxShape.Shout)
        {
            var v = new Vector(tip.X / (w / 2), tip.Y / (h / 2));
            if (v.Length <= 1) return body;
            v.Normalize();
            root = new Point(v.X * 0.6 * w / 2, v.Y * 0.6 * h / 2);
        }
        else if (IsOval)
        {
            var v = new Vector(tip.X / (w / 2), tip.Y / (h / 2));
            if (v.Length <= 1) return body;
            v.Normalize();
            root = new Point(v.X * 0.75 * w / 2, v.Y * 0.75 * h / 2);
        }
        else
        {
            if (r.Contains(tip)) return body;
            var inset = Math.Min(radius + halfWidth, Math.Min(w, h) / 2);
            root = new Point(Math.Clamp(tip.X, r.Left + inset, r.Right - inset), Math.Clamp(tip.Y, r.Top + inset, r.Bottom - inset));
        }

        return Geometry.Combine(body, PointedTail(root, tip, halfWidth, CurvedTail), GeometryCombineMode.Union, null, 0.01, ToleranceType.Absolute);
    }

    /// <summary>A pointed tail from the root to the tip, straight or bending.</summary>
    private static Geometry PointedTail(Point root, Point tip, double halfWidth, bool curved)
    {
        var along = tip - root;
        var length = along.Length;
        along.Normalize();
        var side = new Vector(-along.Y, along.X);
        var across = side * halfWidth;
        if (!curved)
        {
            return new PathGeometry([new PathFigure(root + across,
                [new LineSegment(tip, true), new LineSegment(root - across, true)], closed: true)]);
        }

        // Leaves the box more upright and sweeps sideways towards the tip, as drawn by hand.
        var bend = side * (0.3 * length * (along.X * along.Y < 0 ? -1 : 1));
        var middle = root + (tip - root) / 2 + bend;
        return new PathGeometry([new PathFigure(root + across,
        [
            new QuadraticBezierSegment(middle + across * 0.45, tip, true),
            new QuadraticBezierSegment(middle - across * 0.45, root - across, true),
        ], closed: true)]);
    }

    /// <summary>
    /// How far apart bumps or spikes are: in proportion to the size of the box, so that a wide box does
    /// not get many thin ones, but never so far apart that they get too big for its short side.
    /// </summary>
    private static double Spacing(double w, double h, double ofSize, double ofShortSide) =>
        Math.Min(ofSize * Math.Sqrt(w * h), ofShortSide * Math.Min(w, h));

    /// <summary>The perimeter of an ellipse, closely enough (Ramanujan).</summary>
    private static double Perimeter(double a, double b) => Math.PI * (3 * (a + b) - Math.Sqrt((3 * a + b) * (a + 3 * b)));

    /// <summary>Points that divide an ellipse into equally long pieces, clockwise from the right.</summary>
    private static Point[] AroundEllipse(double a, double b, int count)
    {
        const int Samples = 720;
        var lengths = new double[Samples + 1];
        Point At(int i) => new(a * Math.Cos(i * 2 * Math.PI / Samples), b * Math.Sin(i * 2 * Math.PI / Samples));
        for (var i = 1; i <= Samples; i++) lengths[i] = lengths[i - 1] + (At(i) - At(i - 1)).Length;

        var points = new Point[count];
        var j = 0;
        for (var k = 0; k < count; k++)
        {
            var wanted = lengths[Samples] * k / count;
            while (lengths[j + 1] < wanted) j++;
            var f = (wanted - lengths[j]) / Math.Max(1e-9, lengths[j + 1] - lengths[j]);
            points[k] = At(j) + (At(j + 1) - At(j)) * f;
        }
        return points;
    }

    /// <summary>A cloud of round bumps that just fits in the box, for a thought bubble.</summary>
    private static Geometry Cloud(double w, double h)
    {
        // Each bump is an arc with a radius of 0.6 times its width, so it sticks out 0.27 times its width.
        const double Radius = 0.6, Bulge = 0.27;
        var (a, b, count) = (w / 2, h / 2, 0);
        for (var pass = 0; pass < 2; pass++)
        {
            count = Math.Max(7, (int)Math.Round(Perimeter(a, b) / Spacing(w, h, 0.3, 0.5)));
            var bulge = Bulge * Perimeter(a, b) / count;
            (a, b) = (Math.Max(0.5, w / 2 - bulge), Math.Max(0.5, h / 2 - bulge));
        }

        var points = AroundEllipse(a, b, count);
        var figure = new PathFigure { StartPoint = points[0], IsClosed = true };
        for (var i = 0; i < count; i++)
        {
            var next = points[(i + 1) % count];
            var r = Radius * (next - points[i]).Length;
            figure.Segments.Add(new ArcSegment(next, new Size(r, r), 0, false, SweepDirection.Clockwise, true));
        }
        return new PathGeometry([figure]);
    }

    /// <summary>The circles that lead from a thought bubble to the one thinking it, getting smaller.</summary>
    private static Geometry WithTrail(Geometry cloud, double w, double h, Point tip)
    {
        var v = new Vector(tip.X / (w / 2), tip.Y / (h / 2));
        if (v.Length <= 1) return cloud;
        v.Normalize();
        var edge = new Point(v.X * w / 2, v.Y * h / 2);
        var direction = tip - edge;
        var length = direction.Length;
        direction.Normalize();

        var size = Math.Min(w, h);
        double[] radii = [0.1 * size, 0.07 * size, 0.045 * size];
        for (var i = 0; i < radii.Length; i++) radii[i] = Math.Min(radii[i], length * (0.2 - 0.04 * i));

        // The smallest circle ends at the tip; the others are spread out between it and the cloud.
        var last = tip - direction * radii[^1];
        double[] along = [0.25, 0.6, 1];
        Geometry result = cloud;
        for (var i = 0; i < radii.Length; i++)
        {
            var center = edge + (last - edge) * along[i];
            result = Geometry.Combine(result, new EllipseGeometry(center, radii[i], radii[i]),
                GeometryCombineMode.Union, null, 0.01, ToleranceType.Absolute);
        }
        return result;
    }

    /// <summary>A jagged star that just fits in the box, for shouting.</summary>
    private static Geometry Burst(double w, double h)
    {
        var count = Math.Max(10, (int)Math.Round(Perimeter(w / 2, h / 2) / Spacing(w, h, 0.22, 0.45)));
        var points = AroundEllipse(w / 2, h / 2, 2 * count);
        var figure = new PathFigure { IsClosed = true };
        for (var i = 0; i < points.Length; i++)
        {
            // Uneven, but the same every time it is drawn.
            var jag = (i * 7919 % 11) / 11.0;
            var scale = i % 2 == 0 ? 1 - 0.06 * jag : BurstInner - 0.06 * jag;
            var p = new Point(points[i].X * scale, points[i].Y * scale);
            if (i == 0) figure.StartPoint = p;
            else figure.Segments.Add(new LineSegment(p, true));
        }
        return new PathGeometry([figure]);
    }

    public void Draw(DrawingContext dc)
    {
        dc.PushTransform(new MatrixTransform(LocalToCanvas));
        if (Shape != BoxShape.None)
        {
            // A pointed join would overshoot the tip of a tail or a spike.
            var pen = VisibleOutline > 0
                ? new Pen(new SolidColorBrush(Outline), VisibleOutline) { LineJoin = HasTail ? PenLineJoin.Round : PenLineJoin.Miter }
                : null;
            if (pen != null && Dashed)
            {
                // In widths of the line; the round ends make each dash one width longer.
                pen.DashStyle = new DashStyle([1.5, 2.5], 0);
                pen.DashCap = PenLineCap.Round;
            }
            dc.DrawGeometry(new SolidColorBrush(Fill), pen, CreateBody());
        }
        if (HasText)
        {
            // Drawn as outlines, so that letters look and wrap the same at every zoom and export size.
            var text = LayOut(Size.Width);
            dc.DrawGeometry(new SolidColorBrush(TextColor), null,
                text.BuildGeometry(new Point(-text.MaxTextWidth / 2, -text.Height / 2)));
        }
        dc.Pop();
    }

    /// <summary>An empty box without a fill is only its outline, so what it frames can still be picked.</summary>
    public override bool Contains(Point canvasPoint)
    {
        var p = ToLocal(canvasPoint);
        if (Shape == BoxShape.None || HasText)
        {
            if (new Rect(-Size.Width / 2, -Size.Height / 2, Size.Width, Size.Height).Contains(p)) return true;
            if (Shape == BoxShape.None) return false;
        }
        var body = CreateBody();
        return (Fill.A > 0 && body.FillContains(p))
            || body.StrokeContains(new Pen(Brushes.Black, Math.Max(12, OutlineWidth)), p);
    }
}
