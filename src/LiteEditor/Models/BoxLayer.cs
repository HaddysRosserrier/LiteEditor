using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace LiteEditor.Models;

public enum BoxShape { None, Box, Rounded, Oval, Speech, SpeechOval }

/// <summary>
/// A shape that can hold text. A text box is one without a visible shape, and a speech box is one
/// with a tail. Drawn as vectors, so it is sharp at any export size.
/// </summary>
public sealed record BoxLayer(string Name, Point Center, Size Size, double Rotation = 0)
    : Layer(Name, Center, Size, Rotation), IDrawnLayer
{
    public const double MinFontSize = 4, MaxFontSize = 4000, MaxOutlineWidth = 500;

    // The largest rectangle in an ellipse is this much of its width and height.
    private const double OvalInside = 0.7071;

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

    /// <summary>The tip of a speech box's tail, as a fraction of the size, measured from the centre.</summary>
    public Vector Tail { get; init; } = new(-0.25, 0.85);

    public bool HasTail => Shape is BoxShape.Speech or BoxShape.SpeechOval;

    public bool HasText => !string.IsNullOrWhiteSpace(Text);

    private bool IsOval => Shape is BoxShape.Oval or BoxShape.SpeechOval;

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
            var reach = VisibleOutline / 2;
            return Rect.Union(Bounds, Rect.Inflate(new Rect(TailTip, TailTip), reach, reach));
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
    private double Margin => VisibleOutline + FontSize * (Shape == BoxShape.None ? 0.1 : IsOval ? 0.15 : 0.4);

    private double TextWidth(double width) => Math.Max(1, width * (IsOval ? OvalInside : 1) - 2 * Margin);

    private double HeightFor(double width)
    {
        if (!HasText && Shape != BoxShape.None) return MinSide;
        return Math.Max(MinSide, (LayOut(width).Height + 2 * Margin) / (IsOval ? OvalInside : 1));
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
        Geometry body = IsOval ? new EllipseGeometry(r) : new RectangleGeometry(r, radius, radius);
        if (!HasTail) return body;

        // The tail grows out of the part of the box that is closest to its tip.
        var tip = LocalTip;
        var halfWidth = 0.13 * Math.Min(w, h);
        Point root;
        if (IsOval)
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

        var along = tip - root;
        along.Normalize();
        var across = new Vector(-along.Y, along.X) * halfWidth;
        var tail = new PathGeometry([new PathFigure(root + across,
            [new LineSegment(tip, true), new LineSegment(root - across, true)], closed: true)]);
        return Geometry.Combine(body, tail, GeometryCombineMode.Union, null, 0.01, ToleranceType.Absolute);
    }

    public void Draw(DrawingContext dc)
    {
        dc.PushTransform(new MatrixTransform(LocalToCanvas));
        if (Shape != BoxShape.None)
        {
            var pen = VisibleOutline > 0
                ? new Pen(new SolidColorBrush(Outline), VisibleOutline) { LineJoin = HasTail ? PenLineJoin.Round : PenLineJoin.Miter } // a pointed join would overshoot the tip
                : null;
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
