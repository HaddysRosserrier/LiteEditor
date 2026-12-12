using System.Collections.Immutable;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using LiteEditor.Models;

namespace LiteEditor.Controls;

/// <summary>
/// Draws freehand lines into the selected drawing or mask layer, or else into a new drawing, which
/// can be moved, scaled and turned like a photo afterwards. Each line is one undo step.
/// </summary>
public sealed class PenTool(CanvasDocument document) : EditorTool(document), IColorTool
{
    public const double MinWidth = 1, MaxWidth = 200;

    // How close the eraser has to come to a line, in screen pixels.
    private const double EraserReach = 6;

    // Remembered until the app closes.
    private static Color _color = Colors.Black;
    private static double? _width;
    private static bool _gradient;
    private static Color _color2 = Colors.DeepSkyBlue;

    private List<Point>? _line;
    private bool _erasingNow;
    private Guid? _erasingIn;
    private Point _erasedAt;
    private double _zoom = 1;
    private bool _erasing;

    public Color Color
    {
        get => _color;
        set
        {
            _color = value;
            RaiseChanged();
        }
    }

    /// <summary>If true, each line blends from <see cref="Color"/> where it starts to <see cref="Color2"/> where it ends.</summary>
    public bool Gradient
    {
        get => _gradient;
        set
        {
            _gradient = value;
            RaiseChanged();
        }
    }

    /// <summary>The colour lines end in, with <see cref="Gradient"/>.</summary>
    public Color Color2
    {
        get => _color2;
        set
        {
            _color2 = value;
            RaiseChanged();
        }
    }

    private Color? EndColor => Gradient ? Color2 : null;

    /// <summary>Line width in canvas pixels. Until it is chosen, it suits the size of the canvas.</summary>
    public double Width
    {
        get => _width ?? Math.Clamp(Math.Round(Math.Min(Document.State.Width, Document.State.Height) / 200.0), 2, 40);
        set
        {
            _width = Math.Clamp(Math.Round(value), MinWidth, MaxWidth);
            RaiseChanged();
        }
    }

    /// <summary>
    /// Erasing removes whole lines, and filled areas, from the selected drawing or mask layer. With
    /// none selected, it works on all drawings that can be seen, but never on mask layers.
    /// </summary>
    public bool Erasing
    {
        get => _erasing;
        set
        {
            _erasing = value;
            RaiseChanged();
        }
    }

    public override bool PointerDown(Point screen, Matrix toScreen, ModifierKeys modifiers, int clickCount)
    {
        _zoom = toScreen.M11;
        var p = ToPixels(screen, toScreen);
        if (Erasing)
        {
            _erasingNow = true;
            // Decided once, because erasing a whole drawing leaves nothing selected.
            _erasingIn = Document.SelectedLayer is DrawingLayer d ? d.Id : null;
            EraseAt(p);
            return true;
        }
        _line = [p];
        RaiseChanged();
        return true;
    }

    public override void PointerMove(Point screen, Matrix toScreen, ModifierKeys modifiers)
    {
        var p = ToPixels(screen, toScreen);
        if (_erasingNow)
        {
            EraseAlong([p]);
            return;
        }
        if (_line is not { } line) return;

        if (modifiers.HasFlag(ModifierKeys.Shift)) _line = [line[0], p]; // straight
        else if ((p - line[^1]).Length * _zoom >= 1.5) line.Add(p);
        else return;
        RaiseChanged();
    }

    /// <summary>Adds every position, then redraws once.</summary>
    public override void PointerMoves(IReadOnlyList<Point> screen, Matrix toScreen, ModifierKeys modifiers)
    {
        if (_erasingNow)
        {
            EraseAlong([.. screen.Select(point => ToPixels(point, toScreen))]);
            return;
        }
        if (_line == null || modifiers.HasFlag(ModifierKeys.Shift))
        {
            base.PointerMoves(screen, toScreen, modifiers);
            return;
        }
        var line = _line;
        var count = line.Count;
        foreach (var point in screen)
        {
            var p = ToPixels(point, toScreen);
            if ((p - line[^1]).Length * _zoom >= 1.5) line.Add(p);
        }
        if (line.Count != count) RaiseChanged();
    }

    public override void PointerUp(bool cancelled)
    {
        if (_erasingNow)
        {
            _erasingNow = false;
            if (cancelled) Document.Revert();
            else Document.Commit();
            return;
        }
        if (_line is not { } line) return;
        _line = null;
        if (!cancelled) AddLine(Simplify(line, 0.3 / _zoom));
        RaiseChanged();
    }

    private void AddLine(List<Point> points)
    {
        if (Document.SelectedLayer is DrawingLayer drawing)
        {
            // Drawing on a hidden layer shows it again, or the line would vanish.
            Document.Apply(Document.WithLayer(drawing.WithStroke(points, Color, Width, EndColor) with { Hidden = false }));
            return;
        }
        drawing = DrawingLayer.Create("Drawing", points, Color, Width, EndColor);
        Document.Apply(Document.State with { Layers = Document.State.Layers.Add(drawing) });
        Document.Select(drawing);
    }

    private void EraseAt(Point p)
    {
        _erasedAt = p;
        var layers = Document.State.Layers;
        var changed = Erased(layers, p);
        if (changed != layers) Document.Preview(Document.State with { Layers = changed });
    }

    /// <summary>
    /// Erases along the way to each point in turn, then shows the result once: showing every step
    /// would refresh the whole window many times over, and a long swipe over many lines would lag.
    /// </summary>
    private void EraseAlong(IReadOnlyList<Point> points)
    {
        var layers = Document.State.Layers;
        var changed = layers;
        var step = EraserReach / _zoom;
        foreach (var p in points)
        {
            // Every step along the way, so a quick swipe cannot jump over a line.
            var travel = p - _erasedAt;
            var steps = Math.Max(1, (int)Math.Ceiling(travel.Length / step));
            for (var i = 1; i <= steps; i++) changed = Erased(changed, _erasedAt + travel * i / steps);
            _erasedAt = p;
        }
        if (changed != layers) Document.Preview(Document.State with { Layers = changed });
    }

    private ImmutableList<Layer> Erased(ImmutableList<Layer> layers, Point p)
    {
        var changed = layers;
        for (var i = layers.Count - 1; i >= 0; i--)
        {
            if (layers[i] is not DrawingLayer { Hidden: false } drawing) continue;
            if (_erasingIn == null ? drawing.IsMask : drawing.Id != _erasingIn) continue;
            var erased = drawing.Erased(p, EraserReach / _zoom);
            if (erased == drawing) continue;
            changed = erased == null ? changed.RemoveAt(i) : changed.SetItem(i, erased);
        }
        return changed;
    }

    /// <summary>Leaves out points that hardly change the line's course, so files stay small.</summary>
    internal static List<Point> Simplify(List<Point> points, double tolerance)
    {
        if (points.Count < 3) return points;
        var keep = new bool[points.Count];
        keep[0] = keep[^1] = true;
        var todo = new Stack<(int From, int To)>();
        todo.Push((0, points.Count - 1));
        while (todo.TryPop(out var span))
        {
            var (worst, index) = (0.0, -1);
            for (var i = span.From + 1; i < span.To; i++)
            {
                var distance = PenStroke.DistanceToSegment(points[i], points[span.From], points[span.To]);
                if (distance > worst) (worst, index) = (distance, i);
            }
            if (worst <= tolerance) continue;
            keep[index] = true;
            todo.Push((span.From, index));
            todo.Push((index, span.To));
        }
        return [.. points.Where((_, i) => keep[i])];
    }

    public override void Draw(DrawingContext dc, Matrix toScreen)
    {
        // The line being drawn. Once it is finished, it becomes part of the drawing.
        if (_line is not { } line) return;
        var state = Document.State;
        dc.PushClip(new RectangleGeometry(new Rect(toScreen.Transform(new Point()), toScreen.Transform(new Point(state.Width, state.Height)))));
        dc.PushTransform(new MatrixTransform(toScreen));
        dc.DrawDrawing(new PenStroke([.. line], Color, Width, EndColor).Drawing);
        dc.Pop();
        dc.Pop();
    }

    public override Cursor CursorAt(Point screen, Matrix toScreen) => Erasing ? Cursors.Cross : Cursors.Pen;
}
