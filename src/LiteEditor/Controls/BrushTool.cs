using System.Collections.Immutable;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LiteEditor.Imaging;
using LiteEditor.Models;

namespace LiteEditor.Controls;

/// <summary>What the brush does. Erase takes paint away from a mask layer as Paint puts it on.</summary>
public enum BrushMode { Paint, Smudge, Clone, Spray, Erase }

/// <summary>
/// A round brush with an edge that fades as much as asked. It paints a colour, smudges colours along
/// the stroke, paints copies of another spot, or sprays specks of colour like a spray can, which
/// keeps spraying while it is held still. It works on what can be seen, and puts the result on
/// the selected mask layer (a new one if none is selected) as one patch per stroke, so the photos
/// underneath never change. Each stroke is one undo step.
/// </summary>
public sealed class BrushTool(CanvasDocument document, BrushMode mode) : EditorTool(document), IColorTool
{
    public const double MinSize = 2, MaxSize = 500;

    // Enough for a full-size photo canvas, and a limit on memory for very large ones.
    private const double MaxPixels = 16_000_000;

    // Remembered until the app closes.
    private static double? _size;
    private static double _strength = 0.6;
    private static double _fade = 0.5;
    private static Color _color = Colors.Black;
    private static bool _gradient;
    private static Color _color2 = Colors.DeepSkyBlue;

    // For painting a gradient: how far along the stroke each painted pixel's nearest pass was, the
    // pixels painted so far, and how long the stroke is.
    private float[] _along = [];
    private readonly List<int> _painted = [];
    private double _travelled;

    private BrushMode _mode = mode;
    private Work? _work;
    private bool _stroking;
    private Point _lastDab;
    private Int32Rect _dirty = Int32Rect.Empty;
    private Int32Rect _shown = Int32Rect.Empty;

    // What the smudge carries along: one colour per pixel of the brush, as premultiplied BGRA.
    private float[] _carried = [];
    private bool[] _carrying = [];
    private int _carriedSide;

    // Where clone copies from, in canvas pixels, and how far that is from where it paints once a stroke has begun.
    private Point? _source;
    private Vector? _offset;

    // A spray can keeps spraying where it is held.
    private DispatcherTimer? _sprayTimer;
    private readonly Random _random = new();

    public BrushMode Mode
    {
        get => _mode;
        set
        {
            _mode = value;
            Message = null;
            RaiseChanged();
            WarmUp(); // erasing needs what lies under the mask, which is best rendered before the pen comes down
        }
    }

    // The mode to go back to from erasing.
    private BrushMode _beforeErasing = BrushMode.Paint;

    /// <summary>Swaps between erasing and the mode used before it.</summary>
    public void ToggleErasing()
    {
        if (Mode == BrushMode.Erase) Mode = _beforeErasing;
        else
        {
            _beforeErasing = Mode;
            Mode = BrushMode.Erase;
        }
    }

    /// <summary>Brush diameter in canvas pixels. Until it is chosen, it suits the size of the canvas.</summary>
    public double Size
    {
        get => _size ?? Math.Clamp(Math.Round(Math.Min(Document.State.Width, Document.State.Height) / 20.0), 8, 200);
        set
        {
            _size = Math.Clamp(Math.Round(value), MinSize, MaxSize);
            RaiseChanged();
        }
    }

    /// <summary>For smudging, 0 to 1: how far colours are carried along. For spraying: how thickly.</summary>
    public double Strength
    {
        get => _strength;
        set
        {
            _strength = Math.Clamp(value, 0, 1);
            RaiseChanged();
        }
    }

    /// <summary>
    /// 0 to 1: how much of the brush fades out towards its edge. At 0 the edge is sharp, at 1 the
    /// brush fades all the way from its middle.
    /// </summary>
    public double Fade
    {
        get => _fade;
        set
        {
            _fade = Math.Clamp(value, 0, 1);
            RaiseChanged();
        }
    }

    /// <summary>With a pen that tells how hard it presses: pressing lightly paints thinner, up to <see cref="Size"/> when pressed firmly.</summary>
    public bool PressureSize
    {
        get => _pressureSize;
        set
        {
            _pressureSize = value;
            RaiseChanged();
        }
    }

    private static bool _pressureSize = true;

    /// <summary>
    /// The part of the brush size a pen pressure gives, from 0 to 1. Full size comes a little before
    /// the hardest press, so it can be reached without effort, and light presses still show.
    /// </summary>
    internal static double PressureScale(float pressure) =>
        0.1 + 0.9 * Math.Pow(Math.Clamp(pressure / 0.8, 0, 1), 0.6);

    // The brush's radius at each point, in the work's pixels, following the pen's pressure.
    private double ScaleFor(float? pressure)
    {
        if (!PressureSize || pressure is not { } p) return 1;
        // Smoothed a little, as pens report pressure in small jumps.
        _pressure = _pressure is { } before ? before + (p - before) * 0.5f : p;
        return PressureScale(_pressure.Value);
    }

    private float? _pressure;

    /// <summary>The colour to paint with, opacity included.</summary>
    public Color Color
    {
        get => _color;
        set
        {
            _color = value;
            RaiseChanged();
        }
    }

    /// <summary>If true, each painted stroke blends from <see cref="Color"/> where it starts to <see cref="Color2"/> where it ends.</summary>
    public bool Gradient
    {
        get => _gradient;
        set
        {
            _gradient = value;
            RaiseChanged();
        }
    }

    /// <summary>The colour painted strokes end in, with <see cref="Gradient"/>.</summary>
    public Color Color2
    {
        get => _color2;
        set
        {
            _color2 = value;
            RaiseChanged();
        }
    }

    private bool PaintsGradient => Mode == BrushMode.Paint && Gradient && Color2 != Color;

    public bool UsesColor => Mode is BrushMode.Paint or BrushMode.Spray;

    public bool HasSource => _source != null;

    /// <summary>Something the user should know, or null.</summary>
    public string? Message { get; private set; }

    /// <summary>
    /// The canvas as it is shown, up to and including the mask layer, in the mask's own coordinates.
    /// It is changed as the brush moves, and kept for the next stroke while nothing else changes.
    /// </summary>
    private sealed class Work
    {
        public required CanvasState State;
        public required Guid MaskId;
        public required DrawingLayer NewMask; // added with the first stroke when no mask was selected
        public required bool IsNew;
        public required Matrix CanvasToPixels;
        public required Rect Area; // in drawing coordinates
        public required double Resolution;
        public required int Width, Height;
        public required uint[] Pixels, Before;
        public required byte[] Cover;
        public required WriteableBitmap Display;

        /// <summary>
        /// Clear instead of the canvas: paint and spray only add colour, so like the pen they draw
        /// over the picture and need nothing from it. Only smudge and clone work on what is shown.
        /// </summary>
        public required bool Clear;

        /// <summary>For erasing: the canvas as it is under the mask, which shows where paint is taken away.</summary>
        public BitmapSource? Below;
    }

    private bool NeedsCanvas => Mode is BrushMode.Smudge or BrushMode.Clone;

    /// <summary>
    /// The mask layer erasing works on: the selected one, or else the topmost that can be seen, as
    /// that is where the brush paints. Null if there is none.
    /// </summary>
    private DrawingLayer? EraseTarget() =>
        Document.SelectedLayer is DrawingLayer { IsMask: true } selected ? selected
            : Document.State.Layers.OfType<DrawingLayer>().LastOrDefault(l => l is { IsMask: true, Hidden: false });

    // Painting runs on another thread, one step after another in the order they were asked for, so
    // that the pen is never held up: points keep coming in while earlier ones are still being painted.
    // Everything a stroke paints with (the canvas pixels, _dirty, _shown, _lastDab and the rest
    // below) is only touched by those steps, or under _paintLock.
    private readonly object _paintLock = new();
    private Task _painting = Task.CompletedTask;
    private double _radius; // fixed for a stroke, so that painting need not read the document
    private Int32Rect _unapplied = Int32Rect.Empty; // finished strokes whose patches are not in the mask yet
    private bool _uploading;

    /// <summary>Runs a painting step after the ones before it, on another thread.</summary>
    private Task Paint(Work canvas, Action<Work> step)
    {
        var task = _painting.ContinueWith(_ =>
        {
            lock (_paintLock) step(canvas);
        }, TaskScheduler.Default);
        _painting = task;
        StartUploading();
        return task;
    }

    public override bool PointerDown(Point screen, Matrix toScreen, ModifierKeys modifiers, int clickCount)
    {
        var p = ToPixels(screen, toScreen);
        if (Mode == BrushMode.Clone && modifiers.HasFlag(ModifierKeys.Alt))
        {
            (_source, _offset, Message) = (p, null, null);
            RaiseChanged();
            return false;
        }
        if (Mode == BrushMode.Clone && _source == null)
        {
            Message = "First Alt-click the spot to copy from.";
            RaiseChanged();
            return false;
        }
        if (!Document.State.Bounds.Contains(p)) return false;
        if (Mode == BrushMode.Erase)
        {
            if (EraseTarget() == null)
            {
                Message = "Nothing to erase: brush paint goes on a mask layer, and there is none.";
                RaiseChanged();
                return false;
            }
            // Erasing works on the mask as it is, so the strokes before must be in it first.
            if (_pending.Count > 0) Flush();
        }

        Message = null;
        var canvas = _work = Prepare();
        if (Mode == BrushMode.Clone) _offset ??= _source - p;
        _stroking = true;
        _radius = Radius(canvas);
        _pressure = null;
        var scale = ScaleFor(DownPressure);
        var start = canvas.CanvasToPixels.Transform(p);
        var mode = Mode;
        // Paint and erasing are shown as they are painted the way the pen shows its line: drawn, not as pixels.
        _vectorPreview = mode is BrushMode.Paint or BrushMode.Erase;
        _path = _vectorPreview ? [p] : null;
        _scales = _vectorPreview ? [scale] : null;
        _pressed = null;
        Paint(canvas, c =>
        {
            _carriedSide = 0;
            _lastDab = start;
            _lastRadius = _dabRadius = _radius * scale;
            _painted.Clear();
            _travelled = 0;
            if (_along.Length != c.Pixels.Length) _along = new float[c.Pixels.Length];
            if (mode is BrushMode.Paint or BrushMode.Erase) PaintAlong(c, start, start, _lastRadius, _lastRadius);
            else if (mode == BrushMode.Spray) Spray(c, start, 1);
            else Dab(c, start);
        });
        if (mode == BrushMode.Spray) StartSpraying();
        RaiseChanged();
        return true;
    }

    public override void PointerMove(Point screen, Matrix toScreen, ModifierKeys modifiers) =>
        PointerMoves([screen], null, toScreen, modifiers);

    public override void PointerMoves(IReadOnlyList<Point> screen, Matrix toScreen, ModifierKeys modifiers) =>
        PointerMoves(screen, null, toScreen, modifiers);

    /// <summary>Hands every position to the painting thread and returns at once.</summary>
    public override void PointerMoves(IReadOnlyList<Point> screen, IReadOnlyList<float>? pressures, Matrix toScreen, ModifierKeys modifiers)
    {
        if (!_stroking || _work is not { } canvas || screen.Count == 0) return;
        var points = new Point[screen.Count];
        var scales = new double[screen.Count];
        for (var i = 0; i < points.Length; i++)
        {
            points[i] = canvas.CanvasToPixels.Transform(ToPixels(screen[i], toScreen));
            scales[i] = ScaleFor(pressures != null && i < pressures.Count ? pressures[i] : null);
        }
        var radius = _radius;
        Paint(canvas, c =>
        {
            for (var i = 0; i < points.Length; i++) MoveTo(c, points[i], radius * scales[i]);
        });
        if (_path is { } path)
        {
            for (var i = 0; i < screen.Count; i++)
            {
                path.Add(ToPixels(screen[i], toScreen));
                _scales?.Add(scales[i]);
            }
            RaiseChanged();
        }
    }

    // Paint mode: the stroke so far in canvas pixels, shown like a pen line while the pixels are worked out.
    private List<Point>? _path;
    private List<double>? _scales; // the part of the brush size at each point of _path
    private PressedPreview? _pressed; // the preview of a stroke whose size follows the pen, built as it goes
    private bool _vectorPreview;

    private bool VariesInSize => _scales is { } s && s.Exists(v => v != 1);

    /// <summary>The paint stroke so far as it will look.</summary>
    private Drawing CurrentPreview(List<Point> path)
    {
        // Erasing shows what lies under the mask, as strongly as the paint is taken away.
        var (color, fill) = Mode == BrushMode.Erase && _work is { } canvas ? (Colors.Black, BelowBrush(canvas)) : (Color, null);
        if (!VariesInSize) return PaintPreview(path, color, Size, Fade, fill);
        _pressed ??= new PressedPreview(Size, Fade);
        return _pressed.Update(path, _scales!, color, fill);
    }

    /// <summary>
    /// A paint stroke whose size changes along it, as <see cref="PaintPreview"/> draws one of even
    /// size. Each band is the brush's path filled as a whole: a circle at every point and the outline
    /// between neighbouring ones, which is exactly what painting covers. Filled at once, the pieces'
    /// overlaps show no more than the rest. Finished stretches are kept, so each frame only builds
    /// the newest part.
    /// </summary>
    internal sealed class PressedPreview(double size, double fade)
    {
        private const int Stretch = 64; // points in each kept piece
        private readonly (double Step, double Alpha)[] _bands = Bands(size, fade);
        private readonly List<Geometry>[] _kept = Enumerable.Range(0, Bands(size, fade).Length).Select(_ => new List<Geometry>()).ToArray();
        private int _keptUpTo; // the kept pieces cover points up to this one

        /// <param name="fill">If given, filled with this instead of <paramref name="color"/>.</param>
        public Drawing Update(IReadOnlyList<Point> path, IReadOnlyList<double> scales, Color color, Brush? fill = null)
        {
            var radius = Math.Max(0.5, size / 2);
            while (path.Count - 1 - _keptUpTo > Stretch)
            {
                for (var b = 0; b < _bands.Length; b++) _kept[b].Add(Piece(path, scales, _keptUpTo, _keptUpTo + Stretch, radius, fade, _bands[b].Step));
                _keptUpTo += Stretch;
            }

            var group = new DrawingGroup { Opacity = color.A / 255.0 };
            using (var dc = group.Open())
                for (var b = 0; b < _bands.Length; b++)
                {
                    var shape = new GeometryGroup { FillRule = FillRule.Nonzero };
                    foreach (var kept in _kept[b]) shape.Children.Add(kept);
                    shape.Children.Add(Piece(path, scales, _keptUpTo, path.Count - 1, radius, fade, _bands[b].Step));
                    shape.Freeze();
                    dc.DrawGeometry(BandBrush(color, fill, _bands[b].Alpha), null, shape);
                }
            group.Freeze();
            return group;
        }

        /// <summary>
        /// How far out a band reaches where the brush has <paramref name="radius"/>: its fading edge is
        /// as wide as painting makes it there, a part of the radius but at least one pixel.
        /// </summary>
        private static double BandRadius(double radius, double fade, double step)
        {
            var edge = Math.Min(radius, Math.Max(fade * radius, 1));
            return Math.Max(0.25, radius - edge * step);
        }

        /// <summary>Circles at points <paramref name="from"/> to <paramref name="to"/> and the outline between each pair.</summary>
        private static Geometry Piece(IReadOnlyList<Point> path, IReadOnlyList<double> scales, int from, int to, double radius, double fade, double step)
        {
            var shape = new StreamGeometry { FillRule = FillRule.Nonzero };
            using (var c = shape.Open())
                for (var i = from; i <= to; i++)
                {
                    var (p, r) = (path[i], BandRadius(Math.Max(0.5, radius * scales[i]), fade, step));
                    c.BeginFigure(p + new Vector(r, 0), true, true);
                    c.ArcTo(p - new Vector(r, 0), new Size(r, r), 0, false, SweepDirection.Clockwise, false, false);
                    c.ArcTo(p + new Vector(r, 0), new Size(r, r), 0, false, SweepDirection.Clockwise, false, false);
                    if (i == from) continue;
                    var (q, s) = (path[i - 1], BandRadius(Math.Max(0.5, radius * scales[i - 1]), fade, step));
                    var along = p - q;
                    if (along.Length < 1e-6) continue;
                    var across = new Vector(-along.Y, along.X) / along.Length;
                    c.BeginFigure(q + across * s, true, true);
                    c.LineTo(p + across * r, false, false);
                    c.LineTo(p - across * r, false, false);
                    c.LineTo(q - across * s, false, false);
                }
            shape.Freeze();
            return shape;
        }
    }

    /// <summary>
    /// The bands a soft edge is drawn as, from the outside in: how far in across the fading edge each
    /// starts, from 0 at the brush's rim to 1 where it covers fully, and how opaque it is, so that
    /// together they cover as <see cref="Weight"/> asks.
    /// </summary>
    private static (double Step, double Alpha)[] Bands(double size, double fade)
    {
        const int bands = 8;
        var radius = Math.Max(0.5, size / 2);
        var edge = Math.Clamp(Math.Max(fade, 1 / radius), 1e-6, 1);
        var covered = 0.0;
        var result = new List<(double, double)>();
        for (var j = 0; j <= bands; j++)
        {
            var step = (double)j / bands;
            var target = j == bands ? 1 : Weight(1 - edge * (j + 0.5) / bands, fade, radius);
            if (target <= covered) continue;
            var alpha = covered >= 1 ? 0 : 1 - (1 - target) / (1 - covered);
            covered = target;
            result.Add((step, Math.Clamp(alpha, 0, 1)));
        }
        return [.. result];
    }

    /// <summary>
    /// The paint stroke as it will look, drawn rather than painted pixel by pixel, so that showing
    /// it costs no more than a pen line. The soft edge is a few lines inside each other, each a little
    /// narrower and as see-through as <see cref="Weight"/> asks there; together they fade like the brush.
    /// </summary>
    /// <summary>One band's colour, or <paramref name="fill"/> if given, as opaque as the band is.</summary>
    [ThreadStatic] private static Brush? _bandFill;
    [ThreadStatic] private static Dictionary<double, Brush>? _bandBrushesStore;
    private static Dictionary<double, Brush> _bandBrushes { get => _bandBrushesStore ??= []; set => _bandBrushesStore = value; }

    private static Brush BandBrush(Color color, Brush? fill, double alpha)
    {
        Brush brush;
        if (fill != null)
        {
            // The same few bands every frame: made once for each, so the picture under them is not copied again.
            if (!ReferenceEquals(_bandFill, fill)) (_bandFill, _bandBrushes) = (fill, []);
            if (_bandBrushes.TryGetValue(alpha, out var made)) return made;
            brush = fill.CloneCurrentValue();
            brush.Opacity = alpha;
            brush.Freeze();
            return _bandBrushes[alpha] = brush;
        }
        else brush = new SolidColorBrush(Color.FromArgb((byte)Math.Round(255 * alpha), color.R, color.G, color.B));
        brush.Freeze();
        return brush;
    }

    /// <param name="fill">If given, the stroke shows this instead of <paramref name="color"/>.</param>
    internal static Drawing PaintPreview(IReadOnlyList<Point> path, Color color, double size, double fade, Brush? fill = null)
    {
        var line = new StreamGeometry();
        using (var c = line.Open())
        {
            c.BeginFigure(path[0], false, false);
            // A single dab still needs a line to show its round ends.
            c.LineTo(path.Count > 1 ? path[1] : path[0] + new Vector(0.01, 0), true, true);
            for (var i = 2; i < path.Count; i++) c.LineTo(path[i], true, true);
        }
        line.Freeze();

        var radius = Math.Max(0.5, size / 2);
        var group = new DrawingGroup { Opacity = color.A / 255.0 };
        var edge = Math.Clamp(Math.Max(fade, 1 / radius), 1e-6, 1);
        using (var dc = group.Open())
            // The bands lie where the brush fades; inside that it covers fully.
            foreach (var (step, alpha) in Bands(size, fade))
            {
                var outer = 1 - edge * step;
                var pen = new Pen(BandBrush(color, fill, alpha), 2 * radius * outer)
                {
                    StartLineCap = PenLineCap.Round,
                    EndLineCap = PenLineCap.Round,
                    LineJoin = PenLineJoin.Round,
                };
                pen.Freeze();
                dc.DrawGeometry(null, pen, line);
            }
        group.Freeze();
        return group;
    }

    // On the painting thread: the brush's radius where it was last, and for the next dab or puff.
    private double _lastRadius, _dabRadius;

    /// <summary>Returns false when the brush has not moved far enough to do anything.</summary>
    /// <param name="radius">The brush's radius at <paramref name="p"/>, which pen pressure can change.</param>
    private bool MoveTo(Work canvas, Point p, double radius)
    {
        _dabRadius = radius;
        if (Mode is BrushMode.Paint or BrushMode.Erase)
        {
            if ((p - _lastDab).Length < 0.5) return false;
            PaintAlong(canvas, _lastDab, p, _lastRadius, radius);
            (_lastDab, _lastRadius) = (p, radius);
            return true;
        }
        if (Mode == BrushMode.Spray)
        {
            // Moving quickly leaves a thin trail of specks, as a real spray can does.
            var r = radius;
            var gap = p - _lastDab;
            var passes = (int)(gap.Length / r);
            for (var k = 1; k <= passes; k++) Spray(canvas, _lastDab + gap * k / passes, 0.3);
            _lastDab = p;
            return true;
        }
        var spacing = Math.Max(1, radius / 4);
        var travel = p - _lastDab;
        var steps = (int)(travel.Length / spacing);
        if (steps == 0) return false;
        travel *= spacing / travel.Length;
        for (var i = 0; i < steps; i++)
        {
            _lastDab += travel;
            Dab(canvas, _lastDab);
        }
        return true;
    }

    public override void PointerUp(bool cancelled)
    {
        if (!_stroking || _work is not { } canvas) return;
        _stroking = false;
        _sprayTimer?.Stop();

        // Finished on the painting thread after the stroke's last points. The patch is then made on
        // yet another thread, so that the next stroke can be painted while it is compressed.
        if (Mode == BrushMode.Erase)
        {
            FinishErasing(canvas, cancelled);
            return;
        }
        var gradient = PaintsGradient && !cancelled;
        var color = Color;
        Func<int, Color>? paint = !UsesColor ? null : gradient ? GradientAt : _ => color;
        PatchInput? input = null;
        var finished = Paint(canvas, c => input = Finish(c, cancelled, gradient, paint));
        var preview = _path is { } path && !cancelled ? CurrentPreview(path) : null;
        (_path, _scales, _pressed) = (null, null, null);
        if (!cancelled)
        {
            var job = finished.ContinueWith(done =>
            {
                if (input == null) return null;
                var patch = MakePatch(input);
                _ = patch?.Image; // made now, rather than when it is first drawn
                return patch;
            }, TaskScheduler.Default);
            _pending.Enqueue(new Pending(canvas, job, preview));
            var dispatcher = Dispatcher.CurrentDispatcher;
            // Put in the mask once input is quiet, so that the redraw it causes never holds up the pen;
            // until then the stroke is shown from here.
            job.ContinueWith(_ => dispatcher.BeginInvoke(DispatcherPriority.Background, ApplyFinished), TaskScheduler.Default);
        }
        RaiseChanged();
    }

    /// <summary>
    /// Ends a stroke of the eraser. How much it takes away at each pixel is copied on the painting
    /// thread; on another, every fill and brush stroke of the mask under it loses that much, and the
    /// result goes into the mask in turn with the other strokes, as one undo step.
    /// </summary>
    private void FinishErasing(Work canvas, bool cancelled)
    {
        var mask = Document.State.Layers.Find(l => l.Id == canvas.MaskId) as DrawingLayer;
        var fills = mask?.Fills;
        (byte[] Cover, Int32Rect Dirty)? taken = null;
        var finished = Paint(canvas, c =>
        {
            var dirty = _dirty;
            _dirty = Int32Rect.Empty;
            if (dirty.IsEmpty) return;
            var cover = new byte[dirty.Width * dirty.Height];
            for (var y = 0; y < dirty.Height; y++)
            {
                var row = (dirty.Y + y) * c.Width + dirty.X;
                c.Cover.AsSpan(row, dirty.Width).CopyTo(cover.AsSpan(y * dirty.Width));
                c.Cover.AsSpan(row, dirty.Width).Clear();
            }
            if (!cancelled) taken = (cover, dirty);
        });
        var preview = _path is { } path && !cancelled ? CurrentPreview(path) : null;
        (_path, _scales, _pressed) = (null, null, null);
        if (!cancelled && mask != null && fills != null)
        {
            var (area, resolution) = (canvas.Area, canvas.Resolution);
            var erased = finished.ContinueWith(_ => taken is { } t ? Erased(fills, t.Cover, t.Dirty, area, resolution) : fills, TaskScheduler.Default);
            var job = erased.ContinueWith(_ => (ImagePatch?)null, TaskScheduler.Default);
            _pending.Enqueue(new Pending(canvas, job, preview, erased, fills));
            var dispatcher = Dispatcher.CurrentDispatcher;
            job.ContinueWith(_ => dispatcher.BeginInvoke(DispatcherPriority.Background, ApplyFinished), TaskScheduler.Default);
        }
        RaiseChanged();
    }

    /// <summary>
    /// The mask's fills and brush strokes with paint taken away where the eraser went: as much as
    /// <paramref name="cover"/> says, from 0 for none to 255 for all. Fills with nothing left go.
    /// </summary>
    /// <param name="cover">For the pixels of <paramref name="dirty"/>, row by row.</param>
    /// <param name="area">Where the work's pixels lie, in the mask's coordinates.</param>
    internal static ImmutableList<AreaItem> Erased(ImmutableList<AreaItem> fills, byte[] cover, Int32Rect dirty, Rect area, double resolution)
    {
        var result = fills;
        for (var n = fills.Count - 1; n >= 0; n--)
        {
            var fill = fills[n];
            var (w, h) = (fill.PixelWidth, fill.PixelHeight);
            // Where the fill lies among the work's pixels.
            var left = (fill.Area.X - area.X) * resolution;
            var top = (fill.Area.Y - area.Y) * resolution;
            var (scaleX, scaleY) = (fill.Area.Width / w * resolution, fill.Area.Height / h * resolution);
            if (left + w * scaleX <= dirty.X || top + h * scaleY <= dirty.Y || left >= dirty.X + dirty.Width || top >= dirty.Y + dirty.Height) continue;

            uint[]? pixels = null;
            for (var fy = 0; fy < h; fy++)
            {
                var y = (int)Math.Floor(top + (fy + 0.5) * scaleY) - dirty.Y;
                if (y < 0 || y >= dirty.Height) continue;
                for (var fx = 0; fx < w; fx++)
                {
                    var x = (int)Math.Floor(left + (fx + 0.5) * scaleX) - dirty.X;
                    if (x < 0 || x >= dirty.Width) continue;
                    var taken = cover[y * dirty.Width + x];
                    if (taken == 0) continue;
                    if (pixels == null)
                    {
                        pixels = new uint[w * h];
                        fill.Image.CopyPixels(pixels, w * 4, 0);
                    }
                    var p = pixels[fy * w + fx];
                    if (p == 0) continue;
                    // Premultiplied, so every channel goes down together.
                    var keep = 255u - taken;
                    uint Channel(int shift) => ((p >> shift & 255) * keep + 127) / 255;
                    pixels[fy * w + fx] = Channel(24) << 24 | Channel(16) << 16 | Channel(8) << 8 | Channel(0);
                }
            }
            if (pixels == null) continue;
            if (Array.TrueForAll(pixels, p => p >> 24 == 0))
            {
                result = result.RemoveAt(n);
                continue;
            }
            var patch = ImagePatch.FromPixels(pixels, w, h, fill.Area);
            _ = patch.Image; // made now, rather than when it is first drawn
            result = result.SetItem(n, patch);
        }
        return result;
    }

    /// <summary>
    /// Ends a stroke on the painting thread: undoes it, or keeps it as what the canvas now shows for
    /// the next stroke. Returns a copy of what it changed, or null.
    /// </summary>
    private PatchInput? Finish(Work canvas, bool cancelled, bool gradient, Func<int, Color>? paint)
    {
        var dirty = _dirty;
        _dirty = Int32Rect.Empty;
        if (dirty.IsEmpty) return null;

        if (gradient) BlendGradient(canvas);
        var input = cancelled ? null : PatchInput.From(canvas, dirty, paint);
        _painted.Clear();
        for (var y = dirty.Y; y < dirty.Y + dirty.Height; y++)
        {
            var row = y * canvas.Width + dirty.X;
            canvas.Cover.AsSpan(row, dirty.Width).Clear();
            if (cancelled) Array.Copy(canvas.Before, row, canvas.Pixels, row, dirty.Width);
            else Array.Copy(canvas.Pixels, row, canvas.Before, row, dirty.Width);
        }
        _shown = Union(_shown, dirty);
        // Still shown from the canvas above until its patch is part of the mask.
        if (input != null) _unapplied = Union(_unapplied, dirty);
        return input;
    }

    /// <summary>Copies what has been painted to the screen, once for each frame, while painting goes on.</summary>
    private void StartUploading()
    {
        if (_uploading) return;
        _uploading = true;
        CompositionTarget.Rendering += Upload;
    }

    private void Upload(object? sender, EventArgs e)
    {
        var shown = false;
        if (_work is { } canvas)
            lock (_paintLock)
            {
                // Paint is drawn as lines, so its pixels need not be copied to the screen.
                if (_vectorPreview) _shown = Int32Rect.Empty;
                else shown = Show(canvas);
            }
        if (shown) RaiseChanged();
        if (_stroking || !_painting.IsCompleted || shown) return;
        CompositionTarget.Rendering -= Upload;
        _uploading = false;
    }

    /// <summary>A finished stroke whose patch is still being made.</summary>
    /// <param name="Erased">For a stroke of the eraser: the mask's fills once it has taken paint away from <paramref name="ErasedFrom"/>.</param>
    private sealed record Pending(Work Canvas, Task<ImagePatch?> Job, Drawing? Preview,
        Task<ImmutableList<AreaItem>>? Erased = null, ImmutableList<AreaItem>? ErasedFrom = null);

    private readonly Queue<Pending> _pending = new();

    /// <summary>Adds the patches that are ready to the mask layer, in the order they were painted.</summary>
    private void ApplyFinished()
    {
        var applied = false;
        while (_pending.TryPeek(out var next) && next.Job.IsCompleted)
        {
            _pending.Dequeue();
            Apply(next);
            applied = true;
        }
        if (!applied) return;
        if (_pending.Count == 0) AllApplied(now: false);
        RaiseChanged();
    }

    /// <summary>
    /// Once every finished stroke is part of the mask, the canvas above stops showing them. A clear
    /// sheet is cleared where they were, as the pen's line goes once it is part of the drawing.
    /// </summary>
    private void AllApplied(bool now)
    {
        Int32Rect area;
        lock (_paintLock)
        {
            area = _unapplied;
            _unapplied = Int32Rect.Empty;
        }
        if (area.IsEmpty || _work is not { Clear: true } sheet) return;
        if (now)
            lock (_paintLock) ClearSheet(sheet, area);
        else
            Paint(sheet, c => ClearSheet(c, area));
    }

    /// <summary>Clears what finished strokes left on a clear sheet, but not the stroke being painted.</summary>
    private void ClearSheet(Work sheet, Int32Rect area)
    {
        for (var y = area.Y; y < area.Y + area.Height; y++)
            for (int x = area.X, i = y * sheet.Width + x; x < area.X + area.Width; x++, i++)
                if (sheet.Cover[i] == 0) sheet.Pixels[i] = sheet.Before[i] = 0;
        _shown = Union(_shown, area);
    }

    /// <summary>
    /// Waits for all painting and for every stroke still being made into a patch, and adds them to
    /// the mask layer.
    /// </summary>
    public override void Flush()
    {
        if (_painting.IsCompleted && _pending.Count == 0) return;
        _painting.Wait();
        if (_work is { } canvas)
            lock (_paintLock) Show(canvas);
        while (_pending.TryDequeue(out var next)) Apply(next);
        AllApplied(now: true);
        if (_work is { } shown)
            lock (_paintLock) Show(shown);
        RaiseChanged();
    }

    private void Apply(Pending finished)
    {
        if (finished.Erased is { } erased)
        {
            finished.Job.Wait();
            // Only onto the mask it was worked out from: it cannot have changed while the eraser was down.
            if (Document.State.Layers.Find(l => l.Id == finished.Canvas.MaskId) is DrawingLayer erasedMask
                && ReferenceEquals(erasedMask.Fills, finished.ErasedFrom) && erased.Result != erasedMask.Fills)
                Document.Apply(Document.WithLayer(erasedMask with { Fills = erased.Result }));
            // The canvas still holds the paint that was taken away, so it is made again for the next stroke.
            return;
        }
        if (finished.Job.Result is not { } patch) return;
        var canvas = finished.Canvas;
        var state = Document.State;
        var mask = canvas.IsNew ? canvas.NewMask : state.Layers.Find(l => l.Id == canvas.MaskId) as DrawingLayer;
        if (mask == null) return;
        var changed = mask.WithFill(patch) with { Hidden = false };
        Document.Apply(canvas.IsNew ? state with { Layers = state.Layers.Add(changed) } : Document.WithLayer(changed));
        Document.Select(changed);
        canvas.IsNew = false;
        // The canvas being painted already shows this stroke, so it stays in use.
        if (ReferenceEquals(canvas.State, state)) canvas.State = Document.State;
    }

    public override void OnDocumentEdited() => WarmUp();

    // Picking up the brush gets the canvas ready while the pen is brought to it, not when it touches down.
    public override void OnStarted() => WarmUp();

    private bool _warming, _closed;

    /// <summary>
    /// Gets the canvas ready while nothing else is going on, so that the first stroke after a change
    /// starts at once instead of waiting for the whole canvas to be rendered.
    /// </summary>
    private void WarmUp()
    {
        if (_warming || _closed) return;
        _warming = true;
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
        {
            _warming = false;
            if (_closed || _stroking || _pending.Count > 0 || !_painting.IsCompleted) return;
            _work = Prepare();
        });
    }

    /// <summary>The canvas to work on, rendered again only when something has changed since the last stroke.</summary>
    private Work Prepare()
    {
        var state = Document.State;
        var erasing = Mode == BrushMode.Erase;
        var selected = erasing ? EraseTarget() : Document.SelectedLayer is DrawingLayer { IsMask: true } m ? m : null;
        var clear = !NeedsCanvas;
        if (_work is { } kept && ReferenceEquals(kept.State, state) && kept.Clear == clear && (selected == null ? kept.IsNew : kept.MaskId == selected.Id)
            && (!erasing || kept.Below != null))
            return kept;

        var mask = selected ?? Document.NewMask();
        var index = selected == null ? state.Layers.Count : state.Layers.IndexOf(selected) + 1;
        var shown = state with { Layers = state.Layers.GetRange(0, index).ConvertAll(l => l.Id == mask.Id ? l with { Hidden = false } : l) };

        var canvasToDrawing = mask.DrawingToCanvas;
        canvasToDrawing.Invert();
        var c = state.Bounds;
        Point[] corners = [c.TopLeft, c.TopRight, c.BottomRight, c.BottomLeft];
        canvasToDrawing.Transform(corners);
        var area = new Rect(new Point(corners.Min(p => p.X), corners.Min(p => p.Y)), new Point(corners.Max(p => p.X), corners.Max(p => p.Y)));
        var resolution = Math.Min(mask.Scale, Math.Sqrt(MaxPixels / (area.Width * area.Height)));
        var width = Math.Max(1, (int)Math.Ceiling(area.Width * resolution));
        var height = Math.Max(1, (int)Math.Ceiling(area.Height * resolution));
        var toPixels = canvasToDrawing;
        toPixels.Translate(-area.X, -area.Y);
        toPixels.Scale(resolution, resolution);

        // A clear sheet stays clear between strokes, so it only has to follow the mask when the
        // document changes; nothing is rendered. Not while strokes still use it.
        // Erasing shows what lies under the mask where it takes paint away.
        BitmapSource? below = null;
        if (erasing && selected != null)
        {
            // With the mask's pen lines, which this eraser leaves, so they stay in view while it works.
            var under = state.Layers.GetRange(0, index - 1);
            if (selected.Strokes.Count > 0) under = under.Add(selected with { Fills = [], Hidden = false });
            // Erasing changes only the mask, so what lies under it is usually as it was last stroke.
            if (_below is { } cached && cached.ToPixels == toPixels && cached.Width == width && cached.Height == height
                && cached.Layers.Count == under.Count && cached.Layers.Zip(under).All(p => ReferenceEquals(p.First, p.Second)
                    || p.First is DrawingLayer a && p.Second is DrawingLayer b && a == b) // the mask's lines, made afresh each time
                && cached.Size == state.Bounds)
                below = cached.Image;
            else
            {
                below = BitmapSource.Create(width, height, 96, 96, PixelFormats.Pbgra32, null,
                    CanvasRenderer.RenderPixels(state with { Layers = under }, toPixels, width, height), width * 4);
                below.Freeze();
                _below = (under, toPixels, width, height, state.Bounds, below);
            }
        }

        if (clear && _work is { Clear: true } sheet && sheet.Width == width && sheet.Height == height
            && sheet.CanvasToPixels == toPixels && _painting.IsCompleted && _pending.Count == 0)
        {
            (sheet.State, sheet.MaskId, sheet.NewMask, sheet.IsNew, sheet.Below) = (state, mask.Id, mask, selected == null, below);
            return sheet;
        }

        var pixels = clear ? new uint[width * height] : CanvasRenderer.RenderPixels(shown, toPixels, width, height);
        var display = new WriteableBitmap(width, height, 96, 96, PixelFormats.Pbgra32, null);
        if (!clear) display.WritePixels(new Int32Rect(0, 0, width, height), pixels, width * 4, 0);
        return new Work
        {
            State = state, MaskId = mask.Id, NewMask = mask, IsNew = selected == null,
            CanvasToPixels = toPixels, Area = area, Resolution = resolution, Width = width, Height = height,
            Pixels = pixels, Before = (uint[])pixels.Clone(), Cover = new byte[pixels.Length], Display = display,
            Clear = clear, Below = below,
        };
    }

    // What lay under the mask when erasing last, kept while those layers stay as they are.
    private (ImmutableList<Layer> Layers, Matrix ToPixels, int Width, int Height, Rect Size, BitmapSource Image)? _below;
    private (BitmapSource Image, Matrix ToPixels, Brush Brush)? _belowBrush;

    /// <summary>For erasing: a brush that paints what lies under the mask, in canvas coordinates.</summary>
    private Brush? BelowBrush(Work canvas)
    {
        if (canvas.Below is not { } below) return null;
        if (_belowBrush is { } b && b.Image == below && b.ToPixels == canvas.CanvasToPixels) return b.Brush;
        var brush = MakeBelowBrush(canvas, below);
        _belowBrush = (below, canvas.CanvasToPixels, brush);
        return brush;
    }

    private static Brush MakeBelowBrush(Work canvas, BitmapSource below)
    {
        var toCanvas = canvas.CanvasToPixels;
        toCanvas.Invert();
        var brush = new ImageBrush(below)
        {
            ViewportUnits = BrushMappingMode.Absolute,
            Viewport = new Rect(toCanvas.Transform(new Point()), toCanvas.Transform(new Point(canvas.Width, canvas.Height))),
            Stretch = Stretch.Fill,
        };
        RenderOptions.SetCachingHint(brush, CachingHint.Cache); // keeps the picture on the graphics card between frames
        brush.Freeze();
        return brush;
    }

    private double Radius(Work canvas) => Math.Max(0.5, Size / 2 * canvas.Resolution * Document.State.Layers.Find(l => l.Id == canvas.MaskId) switch
    {
        DrawingLayer d => d.Scale,
        _ => 1,
    });

    /// <summary>
    /// Full strength in the middle of the brush, fading out smoothly over the outer part that
    /// <paramref name="fade"/> asks for, and at least over one pixel, so that even a sharp edge is smooth.
    /// </summary>
    /// <param name="distance">From the middle, as a part of the radius.</param>
    internal static double Weight(double distance, double fade, double radius)
    {
        var edge = Math.Clamp(Math.Max(fade, 1 / radius), 1e-6, 1);
        if (distance <= 1 - edge) return 1;
        if (distance >= 1) return 0;
        var u = (1 - distance) / edge;
        return u * u * (3 - 2 * u);
    }

    private void Dab(Work canvas, Point center)
    {
        var r = _dabRadius;
        int left = Math.Max(0, (int)Math.Floor(center.X - r)), right = Math.Min(canvas.Width - 1, (int)Math.Ceiling(center.X + r));
        int top = Math.Max(0, (int)Math.Floor(center.Y - r)), bottom = Math.Min(canvas.Height - 1, (int)Math.Ceiling(center.Y + r));
        if (left > right || top > bottom) return;

        // Smudge: what the brush carries, by position within the brush.
        var reach = (int)Math.Ceiling(r) + 1;
        var side = 2 * reach + 1;
        if (_carriedSide != side)
        {
            (_carried, _carrying, _carriedSide) = (new float[side * side * 4], new bool[side * side], side);
        }
        var (cx, cy) = ((int)Math.Round(center.X), (int)Math.Round(center.Y));
        var strength = (float)Strength;
        var fade = Fade;


        // Clone: where to copy from, in whole pixels so that copies stay sharp.
        var offset = _offset is { } o ? canvas.CanvasToPixels.Transform(o) : new Vector();
        var (ox, oy) = ((int)Math.Round(offset.X), (int)Math.Round(offset.Y));

        Span<float> d = stackalloc float[4], b = stackalloc float[4];
        for (var y = top; y <= bottom; y++)
            for (var x = left; x <= right; x++)
            {
                var distance = Math.Sqrt((x + 0.5 - center.X) * (x + 0.5 - center.X) + (y + 0.5 - center.Y) * (y + 0.5 - center.Y)) / r;
                if (distance >= 1) continue;
                var w = (float)Weight(distance, fade, r);
                if (w <= 0) continue;
                var i = y * canvas.Width + x;

                Unpack(canvas.Pixels[i], d);
                if (Mode == BrushMode.Smudge)
                {
                    var k = (y - cy + reach) * side + (x - cx + reach);
                    if (k < 0 || k >= _carrying.Length) continue;
                    var carried = _carried.AsSpan(k * 4, 4);
                    if (!_carrying[k])
                    {
                        d.CopyTo(carried);
                        _carrying[k] = true;
                    }
                    for (var ch = 0; ch < 4; ch++) carried[ch] = carried[ch] * strength + d[ch] * (1 - strength);
                    carried.CopyTo(b);
                }
                else
                {
                    var (sx, sy) = (x + ox, y + oy);
                    if (sx < 0 || sy < 0 || sx >= canvas.Width || sy >= canvas.Height) continue;
                    Unpack(canvas.Before[sy * canvas.Width + sx], b);
                }

                for (var ch = 0; ch < 4; ch++) d[ch] += (b[ch] - d[ch]) * w;
                canvas.Pixels[i] = Pack(d);
                canvas.Cover[i] = Math.Max(canvas.Cover[i], (byte)Math.Round(w * 255));
            }

        var dab = new Int32Rect(left, top, right - left + 1, bottom - top + 1);
        _dirty = Union(_dirty, dab);
        _shown = Union(_shown, dab);
    }

    /// <summary>
    /// Paints the brush moved in a straight line from <paramref name="from"/> to <paramref name="to"/>.
    /// Each pixel is painted by how near it comes to the middle of the brush, so the edge of a stroke
    /// is as smooth as the edge of the brush. However often the brush passes over a pixel in one
    /// stroke, it gets no more paint than its nearest pass gave it, so a stroke is even throughout.
    /// </summary>
    /// <param name="fromRadius">The brush's radius at <paramref name="from"/>; it changes evenly to <paramref name="toRadius"/>.</param>
    private void PaintAlong(Work canvas, Point from, Point to, double fromRadius, double toRadius)
    {
        var r = Math.Max(fromRadius, toRadius);
        int left = Math.Max(0, (int)Math.Floor(Math.Min(from.X, to.X) - r)), right = Math.Min(canvas.Width - 1, (int)Math.Ceiling(Math.Max(from.X, to.X) + r));
        int top = Math.Max(0, (int)Math.Floor(Math.Min(from.Y, to.Y) - r)), bottom = Math.Min(canvas.Height - 1, (int)Math.Ceiling(Math.Max(from.Y, to.Y) + r));
        if (left > right || top > bottom) return;

        // The colour as premultiplied BGRA at full opacity, and how opaque it is.
        Span<float> paint = [Color.B, Color.G, Color.R, 255];
        Span<float> d = stackalloc float[4];
        var opacity = Color.A / 255f;
        var fade = Fade;
        var line = to - from;
        var length2 = line.LengthSquared;
        var gradient = PaintsGradient;
        var erasing = Mode == BrushMode.Erase; // only how much is taken away is kept, in Cover
        for (var y = top; y <= bottom; y++)
            for (var x = left; x <= right; x++)
            {
                var p = new Point(x + 0.5, y + 0.5);
                var t = length2 == 0 ? 0 : Math.Clamp(Vector.Multiply(p - from, line) / length2, 0, 1);
                var here = fromRadius + (toRadius - fromRadius) * t;
                var distance = (p - (from + t * line)).Length / here;
                if (fromRadius != toRadius)
                {
                    // Where the brush grows or shrinks, a round end can reach further than the part between.
                    var (df, dt) = ((p - from).Length / fromRadius, (p - to).Length / toRadius);
                    if (df < distance) (distance, here) = (df, fromRadius);
                    if (dt < distance) (distance, here) = (dt, toRadius);
                }
                if (distance >= 1) continue;
                var i = y * canvas.Width + x;
                var cover = (byte)Math.Round(Weight(distance, fade, here) * 255);
                if (cover <= canvas.Cover[i]) continue;
                if (gradient)
                {
                    // Shown in the first colour for now, and blended when the stroke ends.
                    if (canvas.Cover[i] == 0) _painted.Add(i);
                    _along[i] = (float)(_travelled + t * Math.Sqrt(length2));
                }
                canvas.Cover[i] = cover;
                if (erasing) continue;
                Unpack(canvas.Before[i], d);
                var a = cover / 255f * opacity;
                for (var ch = 0; ch < 4; ch++) d[ch] += (paint[ch] - d[ch]) * a;
                canvas.Pixels[i] = Pack(d);
            }
        _travelled += Math.Sqrt(length2);

        var area = new Int32Rect(left, top, right - left + 1, bottom - top + 1);
        _dirty = Union(_dirty, area);
        _shown = Union(_shown, area);
    }

    /// <summary>
    /// Blends a finished gradient stroke from the first colour to the second, now that its length is known.
    /// </summary>
    private void BlendGradient(Work canvas)
    {
        Span<float> c = stackalloc float[4], d = stackalloc float[4];
        foreach (var i in _painted)
        {
            var color = GradientAt(i);
            (c[0], c[1], c[2], c[3]) = (color.B, color.G, color.R, 255);
            Unpack(canvas.Before[i], d);
            var a = canvas.Cover[i] / 255f * color.A / 255f;
            for (var ch = 0; ch < 4; ch++) d[ch] += (c[ch] - d[ch]) * a;
            canvas.Pixels[i] = Pack(d);
        }
        _shown = Union(_shown, _dirty);
    }

    private Color GradientAt(int pixel) => PenStroke.Blend(Color, Color2, _travelled == 0 ? 0 : Math.Clamp(_along[pixel] / _travelled, 0, 1));

    private void StartSpraying()
    {
        _sprayTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(30), DispatcherPriority.Input, (_, _) =>
        {
            if (!_stroking || _work is not { } work || Mode != BrushMode.Spray)
            {
                _sprayTimer?.Stop();
                return;
            }
            Paint(work, c => Spray(c, _lastDab, 1));
        }, Dispatcher.CurrentDispatcher);
        _sprayTimer.Start();
    }

    /// <summary>
    /// One puff of the spray can: little round specks, scattered at random within the brush and more
    /// of them towards the middle the more it fades. Specks only add colour, up to full strength.
    /// </summary>
    /// <param name="amount">The part of a full puff: less as the can is swept along.</param>
    private void Spray(Work canvas, Point center, double amount)
    {
        var r = _dabRadius;
        var speck = Math.Max(0.6, r * 0.035);
        var count = (int)Math.Ceiling(amount * (6 + 90 * Strength) * Math.Min(1, r / 6));
        Span<float> paint = [Color.B, Color.G, Color.R, 255];
        Span<float> d = stackalloc float[4];
        var opacity = Color.A / 255f;
        for (var n = 0; n < count; n++)
        {
            var angle = _random.NextDouble() * 2 * Math.PI;
            var distance = r * Math.Pow(_random.NextDouble(), 0.5 + Fade);
            var at = center + new Vector(Math.Cos(angle), Math.Sin(angle)) * distance;
            int left = Math.Max(0, (int)Math.Floor(at.X - speck)), right = Math.Min(canvas.Width - 1, (int)Math.Ceiling(at.X + speck));
            int top = Math.Max(0, (int)Math.Floor(at.Y - speck)), bottom = Math.Min(canvas.Height - 1, (int)Math.Ceiling(at.Y + speck));
            if (left > right || top > bottom) continue;
            for (var y = top; y <= bottom; y++)
                for (var x = left; x <= right; x++)
                {
                    var away = (new Point(x + 0.5, y + 0.5) - at).Length / speck;
                    if (away >= 1) continue;
                    var i = y * canvas.Width + x;
                    var cover = (byte)Math.Round(Weight(away, 0.5, speck) * 255);
                    if (cover <= canvas.Cover[i]) continue;
                    canvas.Cover[i] = cover;
                    Unpack(canvas.Before[i], d);
                    var a = cover / 255f * opacity;
                    for (var ch = 0; ch < 4; ch++) d[ch] += (paint[ch] - d[ch]) * a;
                    canvas.Pixels[i] = Pack(d);
                }
            var area = new Int32Rect(left, top, right - left + 1, bottom - top + 1);
            _dirty = Union(_dirty, area);
            _shown = Union(_shown, area);
        }
    }

    /// <summary>Copies what changed to the screen. Call under <see cref="_paintLock"/>, on the UI thread.</summary>
    private bool Show(Work canvas)
    {
        if (_shown.IsEmpty) return false;
        canvas.Display.WritePixels(_shown, canvas.Pixels, canvas.Width * 4, _shown.X, _shown.Y);
        _shown = Int32Rect.Empty;
        return true;
    }

    /// <summary>
    /// What the stroke changed, as an image that gives exactly the new pixels when laid over the
    /// old ones. Its edge fades out as far as the colours allow, so it blends in. Paint is kept as
    /// the paint alone, so it stays the same whatever is underneath. Null if nothing changed.
    /// </summary>
    private static ImagePatch? MakePatch(PatchInput input)
    {
        var (width, height) = (input.Width, input.Height);
        var patch = new uint[width * height];
        var changed = false;
        Span<float> n = stackalloc float[4], o = stackalloc float[4];
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var i = y * width + x;
                var cover = input.Cover[i];
                if (cover == 0) continue;
                if (input.Paint is { } paint)
                {
                    var c = paint[i];
                    var a = cover / 255f * c.A / 255f;
                    if (a <= 0) continue;
                    changed = true;
                    patch[i] = Pack([c.B * a, c.G * a, c.R * a, 255 * a]);
                    continue;
                }
                var (now, old) = (input.Now[i], input.Old[i]);
                changed |= now != old;
                if (now >> 24 != 255 || old >> 24 != 255)
                {
                    patch[i] = now; // over transparency: just the new pixel
                    continue;
                }

                // The least opacity with which some colour over the old one gives the new one.
                Unpack(now, n);
                Unpack(old, o);
                var alpha = cover / 255f;
                for (var ch = 0; ch < 3; ch++)
                {
                    if (n[ch] > o[ch]) alpha = Math.Max(alpha, (n[ch] - o[ch]) / (255 - o[ch]));
                    else if (n[ch] < o[ch]) alpha = Math.Max(alpha, (o[ch] - n[ch]) / o[ch]);
                }
                for (var ch = 0; ch < 3; ch++) n[ch] = Math.Clamp(n[ch] - o[ch] * (1 - alpha), 0, alpha * 255);
                n[3] = alpha * 255;
                patch[i] = Pack(n);
            }
        return changed ? ImagePatch.FromPixels(patch, width, height, input.Area) : null;
    }

    /// <summary>
    /// A copy of what a stroke changed, all that <see cref="MakePatch"/> needs, so that it can work on
    /// another thread while the canvas is painted on again.
    /// </summary>
    private sealed class PatchInput
    {
        public required int Width, Height;
        public required byte[] Cover;
        public required uint[] Now, Old;
        public required Color[]? Paint; // the paint at each pixel, or null when the brush moves colours
        public required Rect Area; // in drawing coordinates

        public static PatchInput From(Work canvas, Int32Rect dirty, Func<int, Color>? paint)
        {
            var (width, height) = (dirty.Width, dirty.Height);
            var input = new PatchInput
            {
                Width = width, Height = height,
                Cover = new byte[width * height], Now = new uint[width * height], Old = new uint[width * height],
                Paint = paint == null ? null : new Color[width * height],
                Area = new Rect(
                    canvas.Area.X + dirty.X / canvas.Resolution, canvas.Area.Y + dirty.Y / canvas.Resolution,
                    width / canvas.Resolution, height / canvas.Resolution),
            };
            for (var y = 0; y < height; y++)
            {
                var row = (dirty.Y + y) * canvas.Width + dirty.X;
                Array.Copy(canvas.Cover, row, input.Cover, y * width, width);
                Array.Copy(canvas.Pixels, row, input.Now, y * width, width);
                Array.Copy(canvas.Before, row, input.Old, y * width, width);
                if (input.Paint == null) continue;
                for (var x = 0; x < width; x++)
                    if (canvas.Cover[row + x] != 0) input.Paint[y * width + x] = paint!(row + x);
            }
            return input;
        }
    }

    private static void Unpack(uint p, Span<float> c)
    {
        c[0] = p & 255;
        c[1] = p >> 8 & 255;
        c[2] = p >> 16 & 255;
        c[3] = p >> 24;
    }

    private static uint Pack(ReadOnlySpan<float> c)
    {
        static uint Byte(float v) => (uint)Math.Clamp((int)MathF.Round(v), 0, 255);
        var a = Byte(c[3]);
        // Premultiplied colours never exceed their opacity.
        return a << 24 | Math.Min(Byte(c[2]), a) << 16 | Math.Min(Byte(c[1]), a) << 8 | Math.Min(Byte(c[0]), a);
    }

    private static Int32Rect Union(Int32Rect a, Int32Rect b)
    {
        if (a.IsEmpty) return b;
        if (b.IsEmpty) return a;
        int left = Math.Min(a.X, b.X), top = Math.Min(a.Y, b.Y);
        return new Int32Rect(left, top, Math.Max(a.X + a.Width, b.X + b.Width) - left, Math.Max(a.Y + a.Height, b.Y + b.Height) - top);
    }

    public override void Close(bool apply)
    {
        // Never left spraying on its own.
        if (_stroking) PointerUp(cancelled: !apply);
        _sprayTimer?.Stop();
        Flush();
        _closed = true;
        if (_uploading) CompositionTarget.Rendering -= Upload;
        _uploading = false;
    }

    public override void Draw(DrawingContext dc, Matrix toScreen)
    {
        // The stroke in progress, and finished strokes until their patches are part of the mask layer.
        if (_work is not { } canvas) return;
        if (_vectorPreview)
        {
            var bounds = Document.State.Bounds;
            dc.PushClip(new RectangleGeometry(new Rect(toScreen.Transform(bounds.TopLeft), toScreen.Transform(bounds.BottomRight))));
            dc.PushTransform(new MatrixTransform(toScreen));
            foreach (var p in _pending)
                if (p.Preview != null) dc.DrawDrawing(p.Preview);
            if (_path is { } path) dc.DrawDrawing(CurrentPreview(path));
            dc.Pop();
            dc.Pop();
            return;
        }
        Int32Rect area;
        lock (_paintLock) area = Union(_dirty, _unapplied);
        if (area.IsEmpty) return;
        var m = canvas.CanvasToPixels;
        m.Invert();
        m.Append(toScreen);
        dc.PushTransform(new MatrixTransform(m));
        dc.PushClip(new RectangleGeometry(new Rect(area.X, area.Y, area.Width, area.Height)));
        dc.DrawImage(canvas.Display, new Rect(0, 0, canvas.Width, canvas.Height));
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

    public override void DrawPointer(DrawingContext dc, Point screen, Matrix toScreen)
    {
        var radius = Math.Max(2, Size / 2 * toScreen.M11);
        dc.DrawEllipse(null, Dark, screen, radius, radius);
        dc.DrawEllipse(null, Light, screen, radius, radius);

        if (Mode != BrushMode.Clone || _source is not { } source) return;
        var at = _offset is { } o ? screen + toScreen.Transform(o) : toScreen.Transform(source);
        foreach (var pen in new[] { Dark, Light })
        {
            dc.DrawEllipse(null, pen, at, radius, radius);
            dc.DrawLine(pen, at - new Vector(7, 0), at + new Vector(7, 0));
            dc.DrawLine(pen, at - new Vector(0, 7), at + new Vector(0, 7));
        }
    }

    public override Cursor CursorAt(Point screen, Matrix toScreen) => Cursors.Cross;
}

