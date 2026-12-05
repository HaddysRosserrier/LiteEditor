using System.Windows;

namespace LiteEditor.Models;

/// <summary>A line to align photos with: x = Position when vertical, y = Position otherwise.</summary>
public readonly record struct Guide(bool Vertical, double Position);

/// <summary>
/// Finds positions worth aligning to: canvas edges and centre, the edges and centres of other
/// photos, and guides. Edges align with edges and centres with centres; guides attract both.
/// </summary>
public sealed class Snapping
{
    private readonly record struct Target(double Position, bool ForEdges, bool ForCenters);

    private readonly List<Target> _x = [];
    private readonly List<Target> _y = [];
    private readonly double _reach;

    /// <param name="reach">How close, in canvas pixels, something has to be before it snaps.</param>
    public Snapping(CanvasState state, Layer? moving, bool useGuides, double reach)
    {
        _reach = reach;
        Add(state.Bounds);
        foreach (var layer in state.Layers)
            if (layer.Id != moving?.Id && !layer.Hidden && !layer.IsPinned) Add(layer.Bounds);
        if (useGuides)
            foreach (var guide in state.Guides)
                (guide.Vertical ? _x : _y).Add(new Target(guide.Position, true, true));
    }

    private void Add(Rect r)
    {
        _x.AddRange([new(r.Left, true, false), new(r.Right, true, false), new((r.Left + r.Right) / 2, false, true)]);
        _y.AddRange([new(r.Top, true, false), new(r.Bottom, true, false), new((r.Top + r.Bottom) / 2, false, true)]);
    }

    /// <summary>Aligns a photo that is being moved. Returns it with the lines it now touches.</summary>
    public (Layer Layer, double? X, double? Y) Move(Layer layer, bool allowX = true, bool allowY = true)
    {
        var b = layer.Bounds;
        var x = allowX ? ClosestForSpan(_x, b.Left, b.Right) : null;
        var y = allowY ? ClosestForSpan(_y, b.Top, b.Bottom) : null;
        return (layer with { Center = layer.Center + new Vector(x?.Shift ?? 0, y?.Shift ?? 0) }, x?.Line, y?.Line);
    }

    /// <summary>Aligns the corner being dragged with the nearest line, keeping the photo's proportions.</summary>
    public (Layer Layer, double? X, double? Y) Resize(Layer original, int corner, Point pointer)
    {
        var resized = original.ResizedFromCorner(corner, pointer);
        if (original.QuarterTurns == null) return (resized, null, null);

        var at = resized.Corners[corner];
        var anchor = resized.Corners[(corner + 2) % 4];
        var diagonal = at - anchor;
        var x = Closest(_x, at.X, t => t.ForEdges);
        var y = Closest(_y, at.Y, t => t.ForEdges);
        if (x == null && y == null) return (resized, null, null);

        var byX = y == null || (x != null && Math.Abs(x.Value - at.X) <= Math.Abs(y.Value - at.Y));
        var stretch = byX ? (x!.Value - anchor.X) / diagonal.X : (y!.Value - anchor.Y) / diagonal.Y;
        var snapped = original.ResizedFromCorner(corner, anchor + diagonal * stretch);
        return (snapped, byX ? x : null, byX ? null : y);
    }

    /// <summary>Aligns the side or corner of a box that is being dragged.</summary>
    public (Layer Layer, double? X, double? Y) ResizeBox(BoxLayer original, int sideX, int sideY, Point pointer)
    {
        if (original.QuarterTurns == null) return (original.ResizedFrom(sideX, sideY, pointer), null, null);

        // The canvas direction in which the dragged side or corner lies.
        var side = original.RotationMatrix.Transform(new Vector(sideX, sideY));
        var x = Math.Abs(side.X) > 0.5 ? Closest(_x, pointer.X, t => t.ForEdges) : null;
        var y = Math.Abs(side.Y) > 0.5 ? Closest(_y, pointer.Y, t => t.ForEdges) : null;
        var resized = original.ResizedFrom(sideX, sideY, new Point(x ?? Math.Round(pointer.X), y ?? Math.Round(pointer.Y)));

        // The text may need more room, and then the edge is not where it was dragged to.
        var b = resized.Bounds;
        if (x is { } wantedX && Math.Abs((side.X > 0 ? b.Right : b.Left) - wantedX) > 1e-6) x = null;
        if (y is { } wantedY && Math.Abs((side.Y > 0 ? b.Bottom : b.Top) - wantedY) > 1e-6) y = null;
        return (resized, x, y);
    }

    /// <summary>Aligns a guide with a nearby edge or centre, or else with a whole pixel.</summary>
    public double Position(double position, bool vertical) =>
        Closest(vertical ? _x : _y, position, _ => true) ?? Math.Round(position);

    private (double Shift, double Line)? ClosestForSpan(List<Target> targets, double start, double end)
    {
        (double Shift, double Line)? best = null;
        foreach (var (position, candidates) in new (double, Func<Target, bool>)[]
                 {
                     (start, t => t.ForEdges), (end, t => t.ForEdges), ((start + end) / 2, t => t.ForCenters),
                 })
        {
            if (Closest(targets, position, candidates) is { } line
                && (best == null || Math.Abs(line - position) < Math.Abs(best.Value.Shift) - 1e-6))
                best = (line - position, line);
        }
        return best;
    }

    private double? Closest(List<Target> targets, double position, Func<Target, bool> candidate)
    {
        double? best = null;
        foreach (var t in targets)
            if (candidate(t) && Math.Abs(t.Position - position) <= _reach
                && (best == null || Math.Abs(t.Position - position) < Math.Abs(best.Value - position)))
                best = t.Position;
        return best;
    }
}
