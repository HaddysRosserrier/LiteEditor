using System.Collections.Immutable;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LiteEditor.Imaging;
using LiteEditor.Models;

namespace LiteEditor.Controls;

/// <summary>
/// Selects areas by colour and cuts them out of a photo. The selection can be refined with a brush
/// and made larger, smaller or inverted. Each cut is an ordinary undo step, and the tool stays open
/// between them. Selecting runs in the background because photos can be large.
/// </summary>
public sealed class WandTool : PhotoTool
{
    public const int MaxTolerance = 150;
    public const int MaxSoftness = 10;
    public const double MinBrushSize = BrushTool.MinSize, MaxBrushSize = BrushTool.MaxSize;
    public const int MaxGrowBy = 50;

    private const string OutOfMemory = "There is not enough memory to do this with such a large photo.";

    // Remembered until the app closes.
    private static int _tolerance = 32;
    private static bool _connected = true;
    private static bool _followGradients = true;
    private static int _softness = 1;
    private static double? _brushSize; // in canvas pixels, like the smudge brush
    private static int _growBy = 3;

    // Screen pixels of sideways drag per step of tolerance.
    private const double DragPerStep = 2;

    private static readonly Pen OutlinePen = new(new SolidColorBrush(Color.FromRgb(0x4C, 0xA3, 0xFF)), 1.5);
    private static readonly Pen BrushPen = new(Brushes.White, 1.5);
    private static readonly Pen BrushShadow = new(new SolidColorBrush(Color.FromArgb(0x90, 0, 0, 0)), 3);
    private static readonly Color[] Tint = [Color.FromArgb(0, 0, 0, 0), Color.FromArgb(0xA0, 0xFF, 0x2D, 0x95)];
    private static readonly Brush TintBrush = new SolidColorBrush(Tint[1]);

    private Task<MagicWand> _wand;
    private PhotoCutout? _cutout;
    private ImmutableList<SelectionStep> _steps = [];
    private byte[]? _selection;
    private BitmapSource? _overlay;
    private Task _work = Task.CompletedTask;
    private bool _outdated;
    private bool _closed;
    private (Point Start, int Tolerance)? _drag;
    private bool _stroking;
    private bool _brushing;

    static WandTool()
    {
        OutlinePen.Freeze();
        BrushPen.Freeze();
        BrushShadow.Freeze();
        TintBrush.Freeze();
    }

    public WandTool(CanvasDocument document, PhotoLayer layer) : base(document, layer)
    {
        _cutout = layer.Cutout;
        _wand = Task.Run(() => new MagicWand(layer.Source, layer.Area, layer.Mask));
    }

    public bool HasSelection => _selection != null;

    /// <summary>True while there are clicks, strokes or other steps that Undo can take back.</summary>
    public bool HasSteps => _steps.Count > 0;

    /// <summary>Painting the selection with a brush, rather than clicking colours.</summary>
    public bool Brushing
    {
        get => _brushing;
        set
        {
            if (_brushing == value || _stroking) return;
            _brushing = value;
            RaiseChanged();
        }
    }

    /// <summary>Diameter of the brush in canvas pixels.</summary>
    public double BrushSize
    {
        get => _brushSize ??= Math.Clamp(Math.Round(Math.Min(Document.State.Width, Document.State.Height) / 20.0), 8, 200);
        set
        {
            _brushSize = Math.Clamp(Math.Round(value), MinBrushSize, MaxBrushSize);
            RaiseChanged();
        }
    }

    /// <summary>How many photo pixels Grow and Shrink move the edge.</summary>
    public int GrowBy
    {
        get => _growBy;
        set => _growBy = Math.Clamp(value, 1, MaxGrowBy);
    }

    public bool IsBusy => !_work.IsCompleted;

    /// <summary>Something the user should know about the last action, or null.</summary>
    public string? Message { get; private set; }

    public int Tolerance
    {
        get => _tolerance;
        set
        {
            _tolerance = value;
            UpdateLastClick();
        }
    }

    public bool Connected
    {
        get => _connected;
        set
        {
            _connected = value;
            UpdateLastClick();
        }
    }

    public bool FollowGradients
    {
        get => _followGradients;
        set
        {
            _followGradients = value;
            UpdateLastClick();
        }
    }

    public override string? Tip => _drag != null ? $"Tolerance: {_tolerance}" : null;

    public int Softness
    {
        get => _softness;
        set => _softness = value;
    }

    /// <summary>Completes when everything asked of the tool so far is done.</summary>
    internal async Task WhenIdleAsync()
    {
        while (!_work.IsCompleted) await _work;
    }

    // ---- Selecting ----

    /// <summary>Changing a setting adjusts the latest click, so the right value can be found by eye.</summary>
    private void UpdateLastClick()
    {
        if (_steps.Count == 0 || _steps[^1] is not WandClick click) return;
        SetSteps(_steps.SetItem(_steps.Count - 1, click with
        {
            Tolerance = _tolerance, Connected = _connected, FollowGradients = _followGradients,
        }));
    }

    /// <summary>Takes back the latest click or other step. Returns false if there is none.</summary>
    public bool UndoClick()
    {
        if (_steps.Count == 0 || _stroking) return false;
        SetSteps(_steps.RemoveAt(_steps.Count - 1));
        return true;
    }

    public void ClearSelection() => SetSteps([]);

    /// <summary>Moves the edge of the selection outwards by <see cref="GrowBy"/> pixels.</summary>
    public void Grow() => AddStep(new GrowStep(_growBy));

    /// <summary>Moves the edge of the selection inwards by <see cref="GrowBy"/> pixels.</summary>
    public void Shrink() => AddStep(new GrowStep(-_growBy));

    /// <summary>Selects everything that is not selected, and nothing that is.</summary>
    public void Invert() => AddStep(new InvertStep());

    private void AddStep(SelectionStep step)
    {
        if (_stroking) return;
        // Growing twice in a row is one step, so that it can be taken back in one go.
        if (step is GrowStep grow && _steps.Count > 0 && _steps[^1] is GrowStep last && Math.Sign(last.Pixels) == Math.Sign(grow.Pixels))
            SetSteps(_steps.SetItem(_steps.Count - 1, new GrowStep(Math.Clamp(last.Pixels + grow.Pixels, -GrowStep.Max, GrowStep.Max))));
        else
            SetSteps(_steps.Add(step));
    }

    private void SetSteps(ImmutableList<SelectionStep> steps)
    {
        (_steps, _outdated, Message) = (steps, true, null);
        SelectIfOutdated();
        RaiseChanged();
    }

    private void SelectIfOutdated()
    {
        if (_outdated && !_closed && _work.IsCompleted) _work = SelectAsync();
    }

    private async Task SelectAsync()
    {
        // While this runs more clicks may arrive, and only the latest state is worth showing.
        while (_outdated && !_closed)
        {
            _outdated = false;
            var (steps, pendingWand) = (_steps, _wand);
            byte[]? selection = null;
            BitmapSource? overlay = null;
            try
            {
                var wand = await pendingWand;
                await Task.Run(() =>
                {
                    var found = wand.Select(steps);
                    if (found.AsSpan().Contains((byte)1)) (selection, overlay) = (found, CreateOverlay(found, wand.Width));
                });
            }
            catch (OutOfMemoryException)
            {
                Message = OutOfMemory;
            }
            if (_outdated || _closed) continue;

            (_selection, _overlay) = (selection, overlay);
            if (selection == null && steps.Count > 0) Message ??= "Nothing is selected.";
        }
        // Report from a later turn, when IsBusy already says that this has finished.
        _ = NotifyWhenDoneAsync();
    }

    private async Task NotifyWhenDoneAsync()
    {
        await Task.Yield();
        if (!_closed) RaiseChanged();
    }

    private static BitmapSource CreateOverlay(byte[] selection, int width)
    {
        var overlay = BitmapSource.Create(width, selection.Length / width, 96, 96,
            PixelFormats.Indexed8, new BitmapPalette(Tint), selection, width);
        overlay.Freeze();
        return overlay;
    }

    // ---- Cutting ----

    /// <summary>Removes the selected area, or everything but the selected area.</summary>
    public async Task CutAsync(bool keepSelection)
    {
        await WhenIdleAsync();
        if (_closed || _selection is not { } selection || Layer is not { } layer) return;

        var before = _cutout;
        var softness = _softness;
        PhotoMask? mask = null;
        Message = null;
        _work = CutInBackgroundAsync();
        RaiseChanged();
        await _work;

        // Not if the photo was changed some other way in the meantime.
        if (mask != null && !_closed && _cutout == before && Layer is { } current)
            Document.SetCutout(current, current.Area, mask);

        // Clicks made during the cut had to wait for it.
        SelectIfOutdated();
        if (!_closed) RaiseChanged();

        async Task CutInBackgroundAsync()
        {
            try
            {
                var wand = await _wand;
                mask = await Task.Run(() => wand.Cut(selection, keepSelection, softness));
                if (mask == null) Message = "That would remove the whole photo. To do that, delete the photo instead.";
            }
            catch (OutOfMemoryException)
            {
                Message = OutOfMemory;
            }
        }
    }

    /// <summary>Brings back everything that was cut out. The crop stays.</summary>
    public void Restore()
    {
        if (Layer is { Mask: not null } layer) Document.SetCutout(layer, layer.Area, null);
    }

    public override void OnDocumentEdited()
    {
        if (Layer is not { } layer || layer.Cutout == _cutout) return;

        // After a cut, or an undo of one, the old selection no longer fits the photo.
        _cutout = layer.Cutout;
        var previous = _wand;
        _wand = Task.Run(async () => (await previous).With(layer.Area, layer.Mask));
        (_selection, _overlay) = (null, null);
        SetSteps([]);
    }

    public override void Close(bool apply)
    {
        _closed = true;
        (_selection, _overlay) = (null, null);
    }

    // ---- Drawing and mouse ----

    public override void Draw(DrawingContext dc, PhotoLayer layer, Matrix toScreen)
    {
        var area = new Rect(layer.Area.X, layer.Area.Y, layer.Area.Width, layer.Area.Height);
        dc.PushTransform(new MatrixTransform(toScreen));
        dc.DrawImage(layer.Image, area);
        if (_overlay != null)
        {
            dc.PushClip(new RectangleGeometry(area));
            dc.DrawImage(_overlay, new Rect(0, 0, _overlay.PixelWidth, _overlay.PixelHeight));
            dc.Pop();
        }
        if (_stroking && _steps[^1] is BrushStroke stroke)
        {
            // Shown at once, while the selection itself catches up in the background.
            var line = new StreamGeometry();
            using (var g = line.Open())
            {
                g.BeginFigure(stroke.Points[0], false, false);
                g.PolyLineTo(stroke.Points.Length > 1 ? stroke.Points[1..] : [stroke.Points[0]], true, false);
            }
            var pen = new Pen(Brushes.Black, stroke.Radius * 2) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
            dc.PushClip(new RectangleGeometry(area));
            dc.PushClip(line.GetWidenedPathGeometry(pen));
            dc.DrawImage(layer.Image, area);
            if (!stroke.Erase) dc.DrawRectangle(TintBrush, null, area);
            dc.Pop();
            dc.Pop();
        }
        dc.Pop();

        var corners = Outline(area, toScreen);
        for (var i = 0; i < 4; i++) dc.DrawLine(OutlinePen, corners[i], corners[(i + 1) % 4]);
    }

    /// <summary>Radius of the brush in photo pixels.</summary>
    private double BrushRadius(PhotoLayer layer)
    {
        var m = layer.PixelsToCanvas;
        return BrushSize / 2 / Math.Max(1e-9, new Vector(m.M11, m.M12).Length);
    }

    public override bool PointerDown(Point screen, Matrix toScreen, ModifierKeys modifiers, int clickCount)
    {
        if (Layer is not { } layer) return false;
        var p = ToPixels(screen, toScreen);
        if (_brushing)
        {
            // Alt paints out of the selection, like Alt-click takes away.
            _stroking = true;
            SetSteps(_steps.Add(new BrushStroke([p], BrushRadius(layer), modifiers.HasFlag(ModifierKeys.Alt))));
            return true;
        }

        var (x, y) = ((int)Math.Floor(p.X), (int)Math.Floor(p.Y));
        var a = layer.Area;
        if (x < a.X || y < a.Y || x >= a.X + a.Width || y >= a.Y + a.Height) return false;

        var mode = modifiers.HasFlag(ModifierKeys.Alt) ? WandMode.Subtract
            : modifiers.HasFlag(ModifierKeys.Shift) ? WandMode.Add : WandMode.Replace;
        SetSteps(_steps.Add(new WandClick(x, y, mode, _tolerance, _connected, _followGradients)));

        // Dragging sideways from here changes the tolerance of this click.
        _drag = (screen, _tolerance);
        return true;
    }

    public override void PointerMove(Point screen, Matrix toScreen, ModifierKeys modifiers)
    {
        if (_stroking && _steps[^1] is BrushStroke stroke)
        {
            // Points closer together than this add nothing that can be seen.
            var p = ToPixels(screen, toScreen);
            if ((p - stroke.Points[^1]).Length >= Math.Max(0.5, stroke.Radius / 4))
                SetSteps(_steps.SetItem(_steps.Count - 1, stroke with { Points = stroke.Points.Add(p) }));
            return;
        }
        if (_drag is not { } drag) return;
        var tolerance = Math.Clamp(drag.Tolerance + (int)Math.Round((screen.X - drag.Start.X) / DragPerStep), 0, MaxTolerance);
        if (tolerance != _tolerance) Tolerance = tolerance;
    }

    public override void PointerUp(bool cancelled)
    {
        if (_stroking)
        {
            _stroking = false;
            if (cancelled) SetSteps(_steps.RemoveAt(_steps.Count - 1));
            else RaiseChanged();
            return;
        }
        if (_drag is not { } drag) return;
        _drag = null;
        if (cancelled && drag.Tolerance != _tolerance) Tolerance = drag.Tolerance;
        else RaiseChanged();
    }

    public override void DrawPointer(DrawingContext dc, Point screen, Matrix toScreen)
    {
        if (!_brushing || Layer is not { } layer) return;
        var radius = BrushRadius(layer) * new Vector(toScreen.M11, toScreen.M12).Length;
        dc.DrawEllipse(null, BrushShadow, screen, radius, radius);
        dc.DrawEllipse(null, BrushPen, screen, radius, radius);
    }

    public override Cursor CursorAt(Point screen, Matrix toScreen) =>
        _brushing ? Cursors.Cross
        : Layer is { } l && new Rect(l.Area.X, l.Area.Y, l.Area.Width, l.Area.Height).Contains(ToPixels(screen, toScreen))
            ? Cursors.Cross : Cursors.Arrow;
}
