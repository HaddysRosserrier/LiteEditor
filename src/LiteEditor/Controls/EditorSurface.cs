using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LiteEditor.Imaging;
using LiteEditor.Models;

namespace LiteEditor.Controls;

/// <summary>
/// Shows the active canvas and handles the mouse: select, move, resize, rotate, zoom and pan.
/// Screen points are relative to this control; canvas points are in canvas pixels.
/// </summary>
public sealed class EditorSurface : FrameworkElement
{
    private const double FitMargin = 56;
    private const double HandleRadius = 5;
    private const double HandleHitRadius = 11;
    private const double RotateHandleDistance = 30;
    private const double GuideHitRadius = 4;
    private const double SnapReach = 7;

    private static readonly Brush WorkspaceBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x26, 0x26, 0x26)));
    private static readonly Brush AccentBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x4C, 0xA3, 0xFF)));
    private static readonly Brush TailBrush = Frozen(new SolidColorBrush(Color.FromRgb(0xFF, 0x9F, 0x1A)));
    private static readonly Pen OutlinePen = Frozen(new Pen(AccentBrush, 1.5));
    private static readonly Pen CanvasEdgePen = Frozen(new Pen(new SolidColorBrush(Color.FromRgb(0x55, 0x55, 0x55)), 1));
    private static readonly Pen GuidePen = Frozen(new Pen(new SolidColorBrush(Color.FromRgb(0x00, 0xC2, 0xD1)), 1));
    private static readonly Pen SnapPen = Frozen(new Pen(new SolidColorBrush(Color.FromRgb(0xFF, 0x3D, 0x9A)), 1));
    private static readonly Brush Checkerboard = CreateCheckerboard();

    public static readonly DependencyProperty DocumentProperty = DependencyProperty.Register(
        nameof(Document), typeof(CanvasDocument), typeof(EditorSurface),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, OnDocumentChanged));

    public static readonly DependencyProperty ShowRulersProperty = DependencyProperty.Register(
        nameof(ShowRulers), typeof(bool), typeof(EditorSurface),
        new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.AffectsRender));

    private enum DragMode { None, Move, Resize, Rotate, Tail, Pan, Guide, Tool }

    // Handles 0 to 3 are the corners, clockwise from the top left. Boxes also have 4 to 7, the
    // middles of the sides, clockwise from the top.
    private static readonly (int X, int Y)[] HandleSides = [(-1, -1), (1, -1), (1, 1), (-1, 1), (0, -1), (1, 0), (0, 1), (-1, 0)];

    // The rulers and pointer marker are separate layers, so moving the mouse does not redraw the photos.
    private readonly DrawingVisual _rulers = new();
    // The layers, each in a visual of its own that is drawn again only when that layer changes, so
    // that a change to one layer, such as a finished stroke, does not redraw all the others. Zooming
    // and panning only move them. Over them: the canvas edge, guides and selection.
    private readonly ContainerVisual _scene = new();
    private readonly DrawingVisual _overlay = new();
    private readonly Dictionary<Guid, (Layer Layer, DrawingVisual Visual)> _layerVisuals = [];

    // What the tool draws, such as a stroke being painted, so that it can change without redrawing everything under it.
    private readonly DrawingVisual _tool = new();
    private readonly DrawingVisual _marker = new();

    private readonly DispatcherTimer _sharpenTimer;
    private DragMode _drag;
    private Layer? _dragLayer;
    private Point _dragStart;
    private Vector _panStart;
    private int _handle;
    private bool _guideVertical;
    private CanvasState? _stateWithoutGuide;
    private double? _snapX, _snapY;
    private Point? _pointer;
    private Action<Color>? _picking;

    public EditorSurface()
    {
        Focusable = true;
        ClipToBounds = true;
        FocusVisualStyle = null;
        AddVisualChild(_scene);
        AddVisualChild(_overlay);
        AddVisualChild(_tool);
        AddVisualChild(_rulers);
        AddVisualChild(_marker);
        SetScaling(BitmapScalingMode.HighQuality);

        // A pen on the canvas draws the moment it touches down. See PenInput.
        _ = new PenInput(this);

        // Large photos are drawn with fast scaling while things move, then sharply once they stop.
        _sharpenTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        _sharpenTimer.Tick += (_, _) =>
        {
            _sharpenTimer.Stop();
            SetScaling(BitmapScalingMode.HighQuality);
        };
    }

    public CanvasDocument? Document
    {
        get => (CanvasDocument?)GetValue(DocumentProperty);
        set => SetValue(DocumentProperty, value);
    }

    /// <summary>Shows the rulers and guides. Photos only snap to guides that can be seen.</summary>
    public bool ShowRulers
    {
        get => (bool)GetValue(ShowRulersProperty);
        set => SetValue(ShowRulersProperty, value);
    }

    protected override int VisualChildrenCount => 5;

    protected override Visual GetVisualChild(int index) => index switch { 0 => _scene, 1 => _overlay, 2 => _tool, 3 => _rulers, _ => _marker };

    private bool RulersVisible => ShowRulers && Document != null;

    /// <summary>Raised when the user double-clicks while no canvas is open.</summary>
    public event EventHandler? NewCanvasRequested;

    /// <summary>Raised when the user double-clicks a box to change its text.</summary>
    public event EventHandler? EditTextRequested;

    /// <summary>Raised when the zoom level may have changed.</summary>
    public event EventHandler? ViewChanged;

    public bool IsDragging => _drag != DragMode.None;

    /// <summary>The tool that has taken over the mouse, or null for normal selecting and moving.</summary>
    public EditorTool? Tool { get; private set; }

    public event EventHandler? ToolChanged;

    public void StartTool(EditorTool tool)
    {
        CloseTool(apply: true);
        Tool = tool;
        tool.Changed += OnToolChanged;
        tool.OnStarted();
        InvalidateVisual();
        ToolChanged?.Invoke(this, EventArgs.Empty);
    }

    public void CloseTool(bool apply)
    {
        if (Tool is not { } tool) return;
        if (_drag == DragMode.Tool) EndDrag(commit: apply, null);

        // Cleared first, because applying changes the document and that must not close it again.
        Tool = null;
        tool.Changed -= OnToolChanged;
        tool.Close(apply);
        InvalidateVisual();
        ToolChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnToolChanged(object? sender, EventArgs e) => DrawTool();

    private void DrawTool()
    {
        using var dc = _tool.RenderOpen();
        if (Document != null && Tool is { IsValid: true } tool) tool.Draw(dc, ToolMatrix(tool));
    }

    // ---- Picking colours ----

    /// <summary>True while the next click on the canvas picks a colour.</summary>
    public bool IsPickingColor => _picking != null;

    public event EventHandler? PickingChanged;

    /// <summary>
    /// Takes the next click on the canvas as a colour to pick, without closing a tool or changing
    /// the selection. Esc, through <see cref="CancelPicking"/>, gives up.
    /// </summary>
    public void PickColor(Action<Color> picked)
    {
        _picking = picked;
        Focus();
        if (_pointer is { } p) Cursor = CursorAt(p);
        DrawMarker();
        PickingChanged?.Invoke(this, EventArgs.Empty);
    }

    public void CancelPicking() => EndPicking(null);

    private void EndPicking(Color? color)
    {
        if (_picking is not { } picked) return;
        _picking = null;
        if (_pointer is { } p) Cursor = CursorAt(p);
        DrawMarker();
        PickingChanged?.Invoke(this, EventArgs.Empty);
        if (color is { } c) picked(c);
    }

    /// <summary>The colour shown at a screen point, or null where nothing is drawn or outside the canvas.</summary>
    public Color? ColorAt(Point screen) =>
        Document is { } d && CanvasRenderer.ColorAt(d.State, ToCanvas(screen)) is { A: > 0 } c ? c : null;

    private Matrix ToolMatrix(EditorTool tool) =>
        tool.ToScreen(Document is { } d ? new Matrix(d.Zoom, 0, 0, d.Zoom, d.Pan.X, d.Pan.Y) : Matrix.Identity);

    /// <summary>Screen pixels per canvas pixel, where 1 means 100%.</summary>
    public double DisplayZoom => (Document?.Zoom ?? 1) * DpiScale;

    private double DpiScale => VisualTreeHelper.GetDpi(this).DpiScaleX;

    public Point ToCanvas(Point screen) =>
        Document is { } d ? (Point)((screen - (Point)d.Pan) / d.Zoom) : screen;

    public Point ToScreen(Point canvas) =>
        Document is { } d ? (Point)((Vector)canvas * d.Zoom + d.Pan) : canvas;

    private static void OnDocumentChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        var surface = (EditorSurface)sender;
        surface.CancelPicking();
        surface.CloseTool(apply: true);
        surface.EndDrag(commit: false, e.OldValue as CanvasDocument);
        if (e.OldValue is CanvasDocument old) PropertyChangedEventManager.RemoveHandler(old, surface.OnDocumentEdited, "");
        if (e.NewValue is CanvasDocument now) PropertyChangedEventManager.AddHandler(now, surface.OnDocumentEdited, "");
    }

    private void OnDocumentEdited(object? sender, PropertyChangedEventArgs e)
    {
        if (Tool is { IsValid: false }) CloseTool(apply: false);
        Tool?.OnDocumentEdited();
        InvalidateVisual();
    }

    // ---- Zoom and pan ----

    public void FitToWindow()
    {
        if (Document is not { } d) return;
        d.AutoFit = true;
        InvalidateVisual();
    }

    public void ZoomToActualSize() => ZoomTo(1 / DpiScale, new Point(ActualWidth / 2, ActualHeight / 2));

    public void ZoomBy(double factor, Point? about = null) =>
        ZoomTo((Document?.Zoom ?? 1) * factor, about ?? new Point(ActualWidth / 2, ActualHeight / 2));

    private void ZoomTo(double zoom, Point about)
    {
        if (Document is not { } d) return;
        var fixedPoint = ToCanvas(about);
        d.AutoFit = false;
        d.Zoom = Math.Clamp(zoom, 0.01, 32);
        d.Pan = about - (Point)((Vector)fixedPoint * d.Zoom);
        DrawFastForNow();
        InvalidateVisual();
    }

    private void ApplyAutoFit(CanvasDocument d)
    {
        var (w, h) = (d.State.Width, d.State.Height);
        var ruler = RulersVisible ? Rulers.Thickness : 0;
        var zoom = Math.Min((ActualWidth - ruler - 2 * FitMargin) / w, (ActualHeight - ruler - 2 * FitMargin) / h);
        d.Zoom = Math.Clamp(zoom, 0.005, 1 / DpiScale);
        d.Pan = new Vector(
            Math.Round((ActualWidth + ruler - w * d.Zoom) / 2),
            Math.Round((ActualHeight + ruler - h * d.Zoom) / 2));
    }

    private void SetScaling(BitmapScalingMode mode)
    {
        RenderOptions.SetBitmapScalingMode(this, mode);
        RenderOptions.SetBitmapScalingMode(_scene, mode);
    }

    private void DrawFastForNow()
    {
        SetScaling(BitmapScalingMode.Linear);
        _sharpenTimer.Stop();
        _sharpenTimer.Start();
    }

    // ---- Drawing ----

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(WorkspaceBrush, null, new Rect(RenderSize));
        if (Document is not { } d)
        {
            _scene.Children.Clear();
            _layerVisuals.Clear();
            using (_overlay.RenderOpen()) { }
            DrawTool();
            DrawRulers();
            return;
        }
        if (d.AutoFit) ApplyAutoFit(d);

        var canvas = new Rect(ToScreen(new Point(0, 0)), ToScreen(new Point(d.State.Width, d.State.Height)));
        if (d.State.Background.A < 255) dc.DrawRectangle(Checkerboard, null, canvas);
        dc.DrawRectangle(new SolidColorBrush(d.State.Background), null, canvas);

        UpdateScene(d);
        using (var over = _overlay.RenderOpen())
        {
            over.DrawRectangle(null, CanvasEdgePen, Rect.Inflate(canvas, 0.5, 0.5));
            if (ShowRulers)
                foreach (var guide in d.State.Guides) DrawLine(over, GuidePen, guide);
            if (_snapX is { } x) DrawLine(over, SnapPen, new Guide(true, x));
            if (_snapY is { } y) DrawLine(over, SnapPen, new Guide(false, y));
            if (Tool is not { IsValid: true } && Framed(d) is { } selected) DrawSelection(over, selected);
        }
        DrawTool();
        DrawRulers();

        Dispatcher.BeginInvoke(() => ViewChanged?.Invoke(this, EventArgs.Empty));
    }

    /// <summary>Puts the layers in place, drawing again only those that changed.</summary>
    private void UpdateScene(CanvasDocument d)
    {
        _scene.Transform = new MatrixTransform(d.Zoom, 0, 0, d.Zoom, d.Pan.X, d.Pan.Y);
        _scene.Clip = new RectangleGeometry(new Rect(0, 0, d.State.Width, d.State.Height));

        var toolLayer = Tool?.OwnLayer;
        var shown = new List<Visual>();
        var kept = new HashSet<Guid>();
        foreach (var layer in d.State.Layers)
        {
            if (layer == toolLayer || layer.Hidden) continue;
            kept.Add(layer.Id);
            if (!_layerVisuals.TryGetValue(layer.Id, out var cached) || !ReferenceEquals(cached.Layer, layer))
            {
                var visual = cached.Visual ?? new DrawingVisual();
                using (var dc = visual.RenderOpen()) DrawLayer(dc, layer);
                cached = (layer, visual);
                _layerVisuals[layer.Id] = cached;
            }
            shown.Add(cached.Visual);
        }
        foreach (var gone in _layerVisuals.Keys.Where(id => !kept.Contains(id)).ToList()) _layerVisuals.Remove(gone);

        var children = _scene.Children;
        if (children.Count == shown.Count && shown.Select((v, i) => ReferenceEquals(children[i], v)).All(same => same)) return;
        children.Clear();
        foreach (var visual in shown) children.Add(visual);
    }

    private static void DrawLayer(DrawingContext dc, Layer layer)
    {
        if (layer is IDrawnLayer drawn)
        {
            drawn.Draw(dc);
            return;
        }
        var photo = (PhotoLayer)layer;
        dc.PushTransform(new MatrixTransform(photo.PixelsToCanvas));
        dc.DrawImage(photo.Image, CanvasRenderer.ShownArea(photo));
        dc.Pop();
    }

    private void DrawLine(DrawingContext dc, Pen pen, Guide guide)
    {
        // Centred on a whole screen pixel, so the line stays one pixel wide and sharp.
        var at = ToScreen(new Point(guide.Position, guide.Position));
        var dpi = DpiScale;
        double Sharp(double v) => (Math.Round(v * dpi) + 0.5) / dpi;
        if (guide.Vertical) dc.DrawLine(pen, new Point(Sharp(at.X), 0), new Point(Sharp(at.X), ActualHeight));
        else dc.DrawLine(pen, new Point(0, Sharp(at.Y)), new Point(ActualWidth, Sharp(at.Y)));
    }

    private void DrawRulers()
    {
        using (var dc = _rulers.RenderOpen())
        {
            if (RulersVisible && Document is { } d)
                Rulers.Draw(dc, RenderSize, d.Zoom, d.Pan, Framed(d)?.Bounds, DpiScale);
        }
        DrawMarker();
    }

    private void DrawMarker()
    {
        using var dc = _marker.RenderOpen();
        if (_pointer is not { } pointer) return;
        if (RulersVisible) Rulers.DrawMarker(dc, pointer, DpiScale);
        if (Tool is { IsValid: true } tool && !(RulersVisible && (pointer.X < Rulers.Thickness || pointer.Y < Rulers.Thickness)))
            tool.DrawPointer(dc, pointer, ToolMatrix(tool));
        if (Tool?.Tip is { } tip) Rulers.DrawTip(dc, pointer, tip, DpiScale);
        if (_picking != null && ColorAt(pointer) is { } color) DrawPickedColor(dc, pointer, color);
        if (_drag != DragMode.Guide) return;

        var removing = IsOverRuler(pointer, _guideVertical);
        var position = Document!.State.Guides.Count > 0 ? Document.State.Guides[^1].Position : 0;
        Rulers.DrawTip(dc, pointer, removing ? "Remove guide" : $"{(_guideVertical ? "X" : "Y")}: {position:0.#}", DpiScale);
    }

    /// <summary>A swatch of the colour under the pointer, with its code.</summary>
    private void DrawPickedColor(DrawingContext dc, Point pointer, Color color)
    {
        var center = pointer + new Vector(26, -22);
        dc.DrawEllipse(null, new Pen(Brushes.Black, 3), center, 14, 14);
        dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(color.R, color.G, color.B)), new Pen(Brushes.White, 2), center, 14, 14);
        Rulers.DrawTip(dc, pointer, $"#{color.R:X2}{color.G:X2}{color.B:X2}", DpiScale);
    }

    /// <summary>The selected layer, if it has a frame to grab: not when it is hidden or a mask layer.</summary>
    private static Layer? Framed(CanvasDocument d) => d.SelectedLayer is { Hidden: false, IsPinned: false } s ? s : null;

    private void DrawSelection(DrawingContext dc, Layer layer)
    {
        var corners = ScreenCorners(layer);
        for (var i = 0; i < 4; i++) dc.DrawLine(OutlinePen, corners[i], corners[(i + 1) % 4]);

        var rotate = RotateHandle(layer);
        dc.DrawLine(OutlinePen, Middle(corners[0], corners[1]), rotate);
        dc.DrawEllipse(AccentBrush, new Pen(Brushes.White, 1.5), rotate, HandleRadius + 1, HandleRadius + 1);

        var handles = Handles(layer);
        for (var i = 0; i < handles.Length; i++)
        {
            var radius = i < 4 ? HandleRadius : HandleRadius - 1.5;
            dc.DrawEllipse(Brushes.White, OutlinePen, handles[i], radius, radius);
        }
        if (layer is BoxLayer { HasTail: true } box)
            dc.DrawEllipse(TailBrush, new Pen(Brushes.White, 1.5), ToScreen(box.TailTip), HandleRadius + 1, HandleRadius + 1);
    }

    private Point[] ScreenCorners(Layer layer) => Array.ConvertAll(layer.Corners, ToScreen);

    internal Point[] Handles(Layer layer)
    {
        var c = ScreenCorners(layer);
        return layer is BoxLayer
            ? [.. c, Middle(c[0], c[1]), Middle(c[1], c[2]), Middle(c[2], c[3]), Middle(c[3], c[0])]
            : c;
    }

    internal Point RotateHandle(Layer layer)
    {
        var angle = layer.Rotation * Math.PI / 180;
        var up = new Vector(Math.Sin(angle), -Math.Cos(angle));
        var corners = ScreenCorners(layer);
        return Middle(corners[0], corners[1]) + up * RotateHandleDistance;
    }

    private static Point Middle(Point a, Point b) => a + (b - a) / 2;

    // ---- Mouse ----

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        Focus();
        var point = e.GetPosition(this);
        if (e.ChangedButton == MouseButton.Middle
            || (e.ChangedButton == MouseButton.Left && Keyboard.IsKeyDown(Key.Space)))
            BeginPan(point);
        else if (e.ChangedButton == MouseButton.Left)
            PointerDown(point, e.ClickCount, Keyboard.Modifiers);
        else
            return;

        if (_drag != DragMode.None) CaptureMouse();
        e.Handled = true;
    }

    // ---- Pen ----
    // A pen on the canvas comes straight from Windows through PenInput, without the mouse.

    /// <param name="pressure">From 0 to 1, or null when the pen does not tell.</param>
    /// <param name="eraserEnd">The pen's eraser touched down: the pen or brush erases until it lifts.</param>
    internal void PenDown(Point point, int clickCount, float? pressure = null, bool eraserEnd = false)
    {
        Focus();
        _pointer = point;
        _erasingWithEnd = eraserEnd && Tool switch
        {
            PenTool { Erasing: false } pen => Swap(() => pen.Erasing = true, () => pen.Erasing = false),
            BrushTool { Mode: not BrushMode.Erase } brush => Swap(brush.ToggleErasing, brush.ToggleErasing),
            _ => false,
        };
        if (Keyboard.IsKeyDown(Key.Space)) BeginPan(point);
        else PointerDown(point, clickCount, Keyboard.Modifiers, pressure);
        DrawMarker();
    }

    /// <param name="pressures">For each point, from 0 to 1, or null when the pen does not tell.</param>
    internal void PenMoves(IReadOnlyList<Point> points, IReadOnlyList<float>? pressures = null)
    {
        if (points.Count == 0) return;
        _pointer = points[^1];
        if (_drag == DragMode.Tool) QueueMoves(points, pressures);
        else
        {
            if (_drag != DragMode.None)
                foreach (var p in points)
                    PointerMove(p, Keyboard.Modifiers.HasFlag(ModifierKeys.Shift), !Keyboard.Modifiers.HasFlag(ModifierKeys.Control));
            DrawMarker();
        }
    }

    internal void PenUp(bool cancelled)
    {
        EndDrag(commit: !cancelled, Document);
        if (_erasingWithEnd)
        {
            _erasingWithEnd = false;
            _undoEraserEnd?.Invoke();
        }
        // Like the pen's own pointer, the brush outline goes once the stroke is drawn. A pen that
        // hovers brings it back as it moves.
        _pointer = null;
        DrawMarker();
    }

    // Set while the pen's eraser end is down, with what puts the tool back afterwards.
    private bool _erasingWithEnd;
    private Action? _undoEraserEnd;

    private bool Swap(Action now, Action after)
    {
        now();
        _undoEraserEnd = after;
        return true;
    }

    /// <summary>A pen is over the window, so drawing tools show no pointer; the mouse moving brings it back.</summary>
    internal bool PenIsNear { get; private set; }

    internal void PenNear()
    {
        if (PenIsNear) return;
        PenIsNear = true;
        if (_pointer is { } p) Cursor = CursorAt(p);
    }

    internal void PenLeft()
    {
        PenIsNear = false;
        if (_pointer is { } p) Cursor = CursorAt(p);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var point = e.GetPosition(this);
        _pointer = point;
        if (_drag == DragMode.None) Cursor = CursorAt(point);
        else if (_drag == DragMode.Tool)
        {
            // Every position the pointer went through, not just where it is now.
            // The record can run ahead of this event, which then brings nothing new.
            if (_history.Take() is { } passed) QueueMoves(passed.ConvertAll(PointFromScreen));
            else QueueMoves([point]);
            return; // the marker is drawn once for each frame, with the moves
        }
        else PointerMove(point, Keyboard.Modifiers.HasFlag(ModifierKeys.Shift), !Keyboard.Modifiers.HasFlag(ModifierKeys.Control));
        DrawMarker();
    }

    private readonly PointerHistory _history = new();

    // Moves for the tool, collected as they come and handed over together once for each frame,
    // so that taking in the next move never waits for the work the last ones caused.
    private readonly List<Point> _moves = [];
    private readonly List<float> _pressures = []; // one for each move, NaN where there is none
    private bool _movesQueued;

    private void QueueMoves(IReadOnlyList<Point> points, IReadOnlyList<float>? pressures = null)
    {
        _moves.AddRange(points);
        for (var i = 0; i < points.Count; i++) _pressures.Add(pressures != null && i < pressures.Count ? pressures[i] : float.NaN);
        if (_movesQueued) return;
        _movesQueued = true;
        CompositionTarget.Rendering += HandOverMoves;
    }

    private void HandOverMoves(object? sender, EventArgs e) => HandOverMoves();

    /// <summary>Gives the tool every move collected since the last frame.</summary>
    private void HandOverMoves()
    {
        if (_movesQueued) CompositionTarget.Rendering -= HandOverMoves;
        _movesQueued = false;
        if (_moves.Count == 0) return;
        Point[] moves = [.. _moves];
        float[]? pressures = _pressures.Exists(float.IsFinite) ? [.. _pressures] : null;
        _moves.Clear();
        _pressures.Clear();
        if (_drag == DragMode.Tool && Tool is { IsValid: true } tool)
        {
            // Photos under the stroke are scaled quickly while it is drawn, and sharply again once it stops.
            DrawFastForNow();
            tool.PointerMoves(moves, pressures, ToolMatrix(tool), Keyboard.Modifiers & ModifierKeys.Shift);
        }
        DrawMarker();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        _pointer = null;
        DrawMarker();
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        if (_drag == DragMode.None) return;
        EndDrag(commit: true, Document);
        e.Handled = true;
    }

    protected override void OnLostMouseCapture(MouseEventArgs e) => EndDrag(commit: true, Document);

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        if (_drag != DragMode.None) return;
        ZoomBy(Math.Pow(1.15, e.Delta / 120.0), e.GetPosition(this));
        e.Handled = true;
    }

    private void BeginPan(Point point)
    {
        if (Document is not { } d || _drag != DragMode.None) return;
        (_drag, _dragStart, _panStart) = (DragMode.Pan, point, d.Pan);
        Cursor = Cursors.ScrollAll;
    }

    internal void PointerDown(Point point, int clickCount, ModifierKeys modifiers = ModifierKeys.None, float? pressure = null)
    {
        if (Tool is { } pressed) pressed.DownPressure = pressure;
        if (_drag != DragMode.None) return;
        _dragStart = point;
        var onRuler = RulersVisible && (point.X < Rulers.Thickness || point.Y < Rulers.Thickness);

        // Colours are picked from the document, which must have every finished stroke in it.
        if (_picking != null || modifiers.HasFlag(ModifierKeys.Alt)) Tool?.Flush();

        if (_picking != null)
        {
            // Clicking where nothing is drawn keeps picking.
            if (!onRuler && ColorAt(point) is { } picked) EndPicking(picked);
            return;
        }

        // Alt-click with the pen, the bucket or the paint brush takes its colour from the canvas.
        if (Tool is IColorTool { UsesColor: true } colorTool && modifiers.HasFlag(ModifierKeys.Alt))
        {
            if (!onRuler && ColorAt(point) is { } picked) colorTool.Color = ColorButton.KeepOpacity(colorTool.Color, picked);
            return;
        }

        if (Tool is { } tool)
        {
            _history.Start();
            var overRuler = onRuler;
            if (!overRuler && tool.IsValid && tool.PointerDown(point, ToolMatrix(tool), modifiers, clickCount)) _drag = DragMode.Tool;
            return;
        }

        if (Document is { } d)
        {
            if (RulersVisible && (point.X < Rulers.Thickness || point.Y < Rulers.Thickness))
            {
                // Dragging out of the top ruler makes a horizontal guide, out of the left one a vertical guide.
                if (point.X < Rulers.Thickness && point.Y < Rulers.Thickness) return;
                (_drag, _guideVertical, _stateWithoutGuide) = (DragMode.Guide, point.X < Rulers.Thickness, d.State);
                return;
            }

            if (Framed(d) is { } selected)
            {
                if ((point - RotateHandle(selected)).Length <= HandleHitRadius)
                {
                    (_drag, _dragLayer) = (DragMode.Rotate, selected);
                    return;
                }
                if (IsOnTail(selected, point))
                {
                    (_drag, _dragLayer) = (DragMode.Tail, selected);
                    return;
                }
                if (HandleAt(selected, point) is { } handle)
                {
                    (_drag, _dragLayer, _handle) = (DragMode.Resize, selected, handle);
                    return;
                }
            }

            if (GuideAt(point) is { } guide)
            {
                (_drag, _guideVertical) = (DragMode.Guide, guide.Vertical);
                _stateWithoutGuide = d.State with { Guides = d.State.Guides.Remove(guide) };
                return;
            }

            if (LayerAt(point) is { } layer)
            {
                d.Select(layer);
                if (clickCount == 2 && layer is BoxLayer)
                {
                    EditTextRequested?.Invoke(this, EventArgs.Empty);
                    return;
                }
                (_drag, _dragLayer) = (DragMode.Move, layer);
                return;
            }

            d.Select(null);
        }
        else if (clickCount == 2) NewCanvasRequested?.Invoke(this, EventArgs.Empty);
    }

    internal void PointerMove(Point point, bool shift, bool snap = false)
    {
        if (Document is not { } d) return;

        if (_drag == DragMode.Pan)
        {
            d.AutoFit = false;
            d.Pan = _panStart + (point - _dragStart);
            InvalidateVisual();
            return;
        }

        if (_drag == DragMode.Tool)
        {
            if (Tool is { IsValid: true } tool) tool.PointerMove(point, ToolMatrix(tool), shift ? ModifierKeys.Shift : ModifierKeys.None);
            return;
        }

        if (_drag == DragMode.Guide && _stateWithoutGuide is { } rest)
        {
            if (IsOverRuler(point, _guideVertical))
            {
                d.Preview(rest);
                return;
            }
            var p = ToCanvas(point);
            var position = _guideVertical ? p.X : p.Y;
            position = snap
                ? new Snapping(rest, null, useGuides: false, SnapReach / d.Zoom).Position(position, _guideVertical)
                : Math.Round(position);
            d.Preview(rest with { Guides = rest.Guides.Add(new Guide(_guideVertical, position)) });
            return;
        }

        if (_dragLayer is not { } layer) return;
        var snapping = snap ? new Snapping(d.State, layer, ShowRulers, SnapReach / d.Zoom) : null;
        var changed = layer;
        (_snapX, _snapY) = (null, null);
        switch (_drag)
        {
            case DragMode.Move:
                // Not until the mouse has really moved, or just clicking a photo could shift it.
                var travel = point - _dragStart;
                if (travel.Length < 2 && d.SelectedLayer == layer) return;
                if (shift) travel = Math.Abs(travel.X) > Math.Abs(travel.Y) ? new Vector(travel.X, 0) : new Vector(0, travel.Y);
                changed = Moved(layer, travel / d.Zoom);
                if (snapping != null)
                    (changed, _snapX, _snapY) = snapping.Move(changed, !shift || travel.X != 0, !shift || travel.Y != 0);
                break;
            case DragMode.Resize when layer is BoxLayer box && (!shift || _handle >= 4):
                // A box changes shape freely. With Shift a corner scales it like a photo, text included.
                var (sideX, sideY) = HandleSides[_handle];
                if (snapping != null) (changed, _snapX, _snapY) = snapping.ResizeBox(box, sideX, sideY, ToCanvas(point));
                else changed = box.ResizedFrom(sideX, sideY, ToCanvas(point));
                break;
            case DragMode.Resize when snapping != null:
                (changed, _snapX, _snapY) = snapping.Resize(layer, _handle, ToCanvas(point));
                break;
            case DragMode.Resize:
                changed = layer.ResizedFromCorner(_handle, ToCanvas(point));
                break;
            case DragMode.Tail:
                changed = ((BoxLayer)layer).WithTailTip(ToCanvas(point));
                break;
            case DragMode.Rotate:
                changed = Rotated(layer, ToCanvas(point), shift);
                break;
        }
        if (changed == layer && d.SelectedLayer == layer) return;

        DrawFastForNow();
        d.Preview(d.WithLayer(changed));
    }

    internal void PointerUp() => EndDrag(commit: true, Document);

    /// <summary>Abandons the current drag and puts the photo back.</summary>
    public void CancelDrag() => EndDrag(commit: false, Document);

    private void EndDrag(bool commit, CanvasDocument? document)
    {
        if (_drag == DragMode.None) return;
        // The last moves of a stroke still belong to it; a cancelled one does not need them.
        if (commit) HandOverMoves();
        else
        {
            _moves.Clear();
            _pressures.Clear();
        }
        var wasTool = _drag == DragMode.Tool;
        var wasEdit = _drag != DragMode.Pan && !wasTool;
        (_drag, _dragLayer, _stateWithoutGuide) = (DragMode.None, null, null);
        (_snapX, _snapY) = (null, null);
        ReleaseMouseCapture();
        if (wasTool) Tool?.PointerUp(cancelled: !commit);
        InvalidateVisual();

        if (!wasEdit || document == null) return;
        if (commit) document.Commit();
        else document.Revert();
    }

    // Whole pixels keep photos aligned to the pixel grid, and so sharp.
    private static Layer Moved(Layer layer, Vector delta) =>
        layer with { Center = layer.Center + new Vector(Math.Round(delta.X), Math.Round(delta.Y)) };

    private static Layer Rotated(Layer layer, Point pointer, bool snap)
    {
        var v = pointer - layer.Center;
        if (v.Length < 1) return layer;
        var angle = Math.Atan2(v.X, -v.Y) * 180 / Math.PI;

        var nearestQuarter = Math.Round(angle / 90) * 90;
        if (snap) angle = Math.Round(angle / 15) * 15;
        else if (Math.Abs(angle - nearestQuarter) < 1.5) angle = nearestQuarter;
        else angle = Math.Round(angle, 1);

        return layer with { Rotation = Layer.NormalizeAngle(angle) };
    }

    private bool IsOverRuler(Point point, bool vertical) => (vertical ? point.X : point.Y) < Rulers.Thickness;

    private Guide? GuideAt(Point point)
    {
        if (!RulersVisible || Document is not { } d) return null;
        foreach (var guide in d.State.Guides)
        {
            var at = ToScreen(new Point(guide.Position, guide.Position));
            if (Math.Abs(guide.Vertical ? at.X - point.X : at.Y - point.Y) <= GuideHitRadius) return guide;
        }
        return null;
    }

    private int? HandleAt(Layer layer, Point point)
    {
        var handles = Handles(layer);
        for (var i = 0; i < handles.Length; i++)
            if ((point - handles[i]).Length <= HandleHitRadius) return i;
        return null;
    }

    private bool IsOnTail(Layer layer, Point point) =>
        layer is BoxLayer { HasTail: true } box && (point - ToScreen(box.TailTip)).Length <= HandleHitRadius;

    private Layer? LayerAt(Point point)
    {
        if (Document is not { } d) return null;
        var p = ToCanvas(point);

        // Outside the canvas photos are clipped, so only the selected one (with its outline) can be grabbed.
        if (!d.State.Bounds.Contains(p)) return Framed(d) is { } s && s.Contains(p) ? s : null;
        return d.State.Layers.FindLast(l => !l.Hidden && l.Contains(p));
    }

    private Cursor CursorAt(Point point)
    {
        if (Document is not { } d) return Cursors.Arrow;
        if (_picking != null) return Cursors.Cross;
        if (Tool is { } tool)
            return !tool.IsValid || (RulersVisible && (point.X < Rulers.Thickness || point.Y < Rulers.Thickness)) ? Cursors.Arrow
                : PenIsNear && tool is PenTool or BrushTool ? Cursors.None
                : tool.CursorAt(point, ToolMatrix(tool));
        if (RulersVisible && point.X < Rulers.Thickness) return point.Y < Rulers.Thickness ? Cursors.Arrow : Cursors.SizeWE;
        if (RulersVisible && point.Y < Rulers.Thickness) return Cursors.SizeNS;
        if (Framed(d) is { } selected)
        {
            if ((point - RotateHandle(selected)).Length <= HandleHitRadius) return Cursors.Hand;
            if (IsOnTail(selected, point)) return Cursors.Hand;
            if (HandleAt(selected, point) is { } handle)
                return ResizeCursor.For(selected.RotationMatrix.Transform(new Vector(HandleSides[handle].X, HandleSides[handle].Y)));
        }
        if (GuideAt(point) is { } guide) return guide.Vertical ? Cursors.SizeWE : Cursors.SizeNS;
        return LayerAt(point) != null ? Cursors.SizeAll : Cursors.Arrow;
    }

    // ---- Brushes ----

    private static Brush CreateCheckerboard()
    {
        var light = new SolidColorBrush(Color.FromRgb(0xE8, 0xE8, 0xE8));
        var squares = new GeometryGroup
        {
            Children = { new RectangleGeometry(new Rect(0, 0, 8, 8)), new RectangleGeometry(new Rect(8, 8, 8, 8)) },
        };
        var tile = new DrawingGroup
        {
            Children =
            {
                new GeometryDrawing(Brushes.White, null, new RectangleGeometry(new Rect(0, 0, 16, 16))),
                new GeometryDrawing(light, null, squares),
            },
        };
        return Frozen(new DrawingBrush(tile)
        {
            TileMode = TileMode.Tile,
            Viewport = new Rect(0, 0, 16, 16),
            ViewportUnits = BrushMappingMode.Absolute,
        });
    }

    private static T Frozen<T>(T item) where T : Freezable
    {
        item.Freeze();
        return item;
    }
}
