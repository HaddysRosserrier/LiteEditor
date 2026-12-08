using System.Windows;
using System.Windows.Media;

namespace LiteEditor.Models;

/// <summary>A layer that draws itself as vectors, in canvas coordinates.</summary>
public interface IDrawnLayer
{
    void Draw(DrawingContext dc);
}

/// <summary>
/// Something placed on a canvas: a photo, a box, a drawing or a mask layer. Immutable, and all coordinates are in canvas pixels.
/// </summary>
public abstract record Layer(string Name, Point Center, Size Size, double Rotation)
{
    public const double MinSide = 8;

    public Guid Id { get; init; } = Guid.NewGuid();

    /// <summary>Switched off: not shown, not exported and not picked by clicking, but kept.</summary>
    public bool Hidden { get; init; }

    /// <summary>Shown mirrored left to right in its own frame, before it is rotated.</summary>
    public bool MirroredX { get; init; }

    /// <summary>Shown mirrored top to bottom in its own frame, before it is rotated.</summary>
    public bool MirroredY { get; init; }

    public bool IsMirrored => MirroredX || MirroredY;

    /// <summary>
    /// Mirrors the layer in place, left to right or top to bottom as it is seen on the canvas. A
    /// rotated layer then leans the other way.
    /// </summary>
    public virtual Layer Mirror(bool vertically) => vertically
        ? this with { MirroredY = !MirroredY, Rotation = NormalizeAngle(-Rotation) }
        : this with { MirroredX = !MirroredX, Rotation = NormalizeAngle(-Rotation) };

    /// <summary>Adds the mirroring to a transform in the layer's own frame, before it is rotated.</summary>
    protected void ApplyMirror(ref Matrix m)
    {
        if (IsMirrored) m.Scale(MirroredX ? -1 : 1, MirroredY ? -1 : 1);
    }

    /// <summary>Stays put over the whole canvas, so it has no frame to move, resize or turn it by.</summary>
    public virtual bool IsPinned => false;

    /// <summary>Rotation as 0-3 clockwise quarter turns, or null for any other angle.</summary>
    public int? QuarterTurns
    {
        get
        {
            var turns = Rotation / 90;
            var nearest = Math.Round(turns);
            return Math.Abs(turns - nearest) < 1e-6 ? (((int)nearest % 4) + 4) % 4 : null;
        }
    }

    /// <summary>The unrotated rectangle, centred on <see cref="Center"/>.</summary>
    public Rect LocalRect => new(Center.X - Size.Width / 2, Center.Y - Size.Height / 2, Size.Width, Size.Height);

    public Matrix RotationMatrix
    {
        get
        {
            var m = Matrix.Identity;
            m.RotateAt(Rotation, Center.X, Center.Y);
            return m;
        }
    }

    /// <summary>The layer's own top-left, top-right, bottom-right and bottom-left corners, in canvas space.</summary>
    public Point[] Corners
    {
        get
        {
            var r = LocalRect;
            Point[] corners = [r.TopLeft, r.TopRight, r.BottomRight, r.BottomLeft];
            RotationMatrix.Transform(corners);
            return corners;
        }
    }

    /// <summary>Axis-aligned bounding box of the rotated rectangle.</summary>
    public Rect Bounds
    {
        get
        {
            var c = Corners;
            return new Rect(
                new Point(c.Min(p => p.X), c.Min(p => p.Y)),
                new Point(c.Max(p => p.X), c.Max(p => p.Y)));
        }
    }

    /// <summary>Everything the layer draws on, including parts that stick out of its rectangle.</summary>
    public virtual Rect Extent => Bounds;

    /// <summary>True if the point is on a visible part, so layers can be picked through a hole in another.</summary>
    public abstract bool Contains(Point canvasPoint);

    /// <summary>Scales the layer about its centre, keeping its proportions.</summary>
    public virtual Layer ScaledBy(double factor) => this with { Size = Scaled(factor) };

    protected Size Scaled(double factor)
    {
        if (!double.IsFinite(factor)) return Size;

        // Never shrink below the minimum, but leave layers that are already smaller alone.
        var smallest = Math.Min(1, MinSide / Math.Min(Size.Width, Size.Height));
        factor = Math.Max(factor, smallest);
        return new Size(Size.Width * factor, Size.Height * factor);
    }

    public virtual Layer WithWidth(double width) => ScaledBy(width / Size.Width);

    public virtual Layer WithHeight(double height) => ScaledBy(height / Size.Height);

    /// <summary>Drags one corner towards <paramref name="pointer"/>, keeping proportions; the opposite corner stays put.</summary>
    public Layer ResizedFromCorner(int corner, Point pointer)
    {
        var corners = Corners;
        var anchor = corners[(corner + 2) % 4];
        var diagonal = corners[corner] - anchor;
        var scaled = ScaledBy((pointer - anchor) * diagonal / diagonal.LengthSquared);
        return scaled with { Center = anchor + diagonal * (scaled.Size.Width / Size.Width) / 2 };
    }

    /// <summary>Brings an angle into the range (-180, 180].</summary>
    public static double NormalizeAngle(double degrees)
    {
        var a = degrees % 360;
        if (a > 180) a -= 360;
        if (a <= -180) a += 360;
        return a;
    }
}
