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

    // Points of a sweep of the eraser kept in one piece: finished pieces are never worked out again,
    // so a long sweep costs no more each frame than a short one.
    private const int ErasePiece = 32;

    // Remembered until the app closes.
    private static Color _color = Colors.Black;
    private static double? _width, _eraserWidth;
    private static bool _gradient;
    private static Color _color2 = Colors.DeepSkyBlue;

    private List<Point>? _line;
    private bool _erasingNow;
    private Guid? _erasingIn;
    private ImmutableList<Layer> _erasedSoFar = []; // the layers with the finished pieces of the sweep
    private List<Point> _sweep = []; // the piece of the sweep being drawn
    private Dictionary<Guid, int> _erasuresBefore = []; // how many sweeps each drawing had before this one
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

    /// <summary>
    /// Line width in canvas pixels, or while erasing, the eraser's. Until it is chosen, it suits the
    /// size of the canvas.
    /// </summary>
    public double Width
    {
        get => Erasing
            ? _eraserWidth ?? Math.Clamp(Math.Round(Math.Min(Document.State.Width, Document.State.Height) / 40.0), 8, 120)
            : _width ?? Math.Clamp(Math.Round(Math.Min(Document.State.Width, Document.State.Height) / 200.0), 2, 40);
        set
        {
            var width = Math.Clamp(Math.Round(value), MinWidth, MaxWidth);
            if (Erasing) _eraserWidth = width;
            else _width = width;
            RaiseChanged();
        }
    }

    /// <summary>
    /// Erasing takes away what the eraser passes over, like drawing a line that clears instead of
    /// paints: of pen lines, in the selected drawing or mask layer. With none selected, or one with
    /// no pen lines, it works on every drawing and mask layer that can be seen. Brushed paint and
    /// fills have the brush's own eraser.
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
            // A layer with no pen lines, such as a mask just brushed on, would leave nothing to erase.
            _erasingIn = Document.SelectedLayer is DrawingLayer { Strokes.Count: > 0 } d ? d.Id : null;
            _erasedSoFar = Document.State.Layers;
            _erasuresBefore = _erasedSoFar.OfType<DrawingLayer>().ToDictionary(l => l.Id, l => l.Erasures.Count);
            _sweep = [p];
            ShowSweep();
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
            if (cancelled)
            {
                Document.Revert();
                return;
            }
            Document.Preview(Document.State with { Layers = Swept(_erasedSoFar, _sweep) });
            Document.Commit();
            Tidy(Document.State, _erasuresBefore);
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

    /// <summary>
    /// Follows the eraser through the points, then shows the result once: showing every step would
    /// refresh the whole window many times over.
    /// </summary>
    private void EraseAlong(IReadOnlyList<Point> points)
    {
        foreach (var p in points)
        {
            if ((p - _sweep[^1]).Length * _zoom < 1.5) continue;
            _sweep.Add(p);
            if (_sweep.Count < ErasePiece) continue;
            _erasedSoFar = Swept(_erasedSoFar, _sweep);
            _sweep = [p];
        }
        ShowSweep();
    }

    private void ShowSweep()
    {
        var layers = Swept(_erasedSoFar, _sweep);
        if (layers != Document.State.Layers) Document.Preview(Document.State with { Layers = layers });
    }

    // Tidying up after a sweep, worked out on another thread.
    private Task? _tidying;
    private Action? _applyTidied;

    /// <summary>
    /// After a sweep, on another thread: bakes the erasing into fills and brushed paint, and takes
    /// away lines erased completely, and drawings left empty. The result looks the same, so it then
    /// takes the sweep's place without an undo step of its own, unless something changed meanwhile.
    /// </summary>
    private void Tidy(CanvasState swept, Dictionary<Guid, int> erasuresBefore)
    {
        ImmutableList<Layer>? tidied = null;
        var task = Imaging.CanvasRenderer.RunInBackground(() =>
        {
            var layers = swept.Layers;
            for (var i = layers.Count - 1; i >= 0; i--)
            {
                if (layers[i] is not DrawingLayer drawing || !erasuresBefore.TryGetValue(drawing.Id, out var before)) continue;
                var done = drawing.Tidied(before);
                if (done != drawing) layers = done == null ? layers.RemoveAt(i) : layers.SetItem(i, done);
            }
            tidied = layers;
        });
        var applied = false;
        void Apply()
        {
            if (applied || task.Status != TaskStatus.RanToCompletion || tidied == null) return;
            applied = true;
            if (tidied != swept.Layers) Document.Refine(swept, swept with { Layers = tidied });
        }
        (_tidying, _applyTidied) = (task, Apply);
        var dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
        task.ContinueWith(_ => dispatcher.BeginInvoke(Apply), TaskScheduler.Default);
    }

    /// <summary>Finishes tidying up after the last sweep, before anything else reads the document.</summary>
    public override void Flush()
    {
        if (_tidying is not { } task) return;
        try { task.Wait(); } catch (AggregateException) { }
        _applyTidied?.Invoke();
        (_tidying, _applyTidied) = (null, null);
    }

    /// <summary>The layers with a piece of the sweep erased from those it works on.</summary>
    private ImmutableList<Layer> Swept(ImmutableList<Layer> layers, IReadOnlyList<Point> sweep)
    {
        var changed = layers;
        var width = Width;
        var reach = new Rect(sweep[0], sweep[0]);
        foreach (var p in sweep) reach.Union(p);
        reach.Inflate(width / 2, width / 2);
        for (var i = layers.Count - 1; i >= 0; i--)
        {
            if (layers[i] is not DrawingLayer { Hidden: false } drawing) continue;
            if (_erasingIn != null && drawing.Id != _erasingIn) continue;
            if (!drawing.Extent.IntersectsWith(reach)) continue;
            var erased = drawing.WithErasure(sweep, width);
            if (erased != drawing) changed = changed.SetItem(i, erased);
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

    private static readonly Pen Dark = Frozen(new Pen(new SolidColorBrush(Color.FromArgb(160, 0, 0, 0)), 3));
    private static readonly Pen Light = Frozen(new Pen(Brushes.White, 1.2));

    private static Pen Frozen(Pen pen)
    {
        pen.Freeze();
        return pen;
    }

    /// <summary>The eraser shows how much it takes, as the brush does.</summary>
    public override void DrawPointer(DrawingContext dc, Point screen, Matrix toScreen)
    {
        if (!Erasing) return;
        var radius = Math.Max(2, Width / 2 * toScreen.M11);
        dc.DrawEllipse(null, Dark, screen, radius, radius);
        dc.DrawEllipse(null, Light, screen, radius, radius);
    }

    public override Cursor CursorAt(Point screen, Matrix toScreen) => Erasing ? Cursors.Cross : Cursors.Pen;
}
