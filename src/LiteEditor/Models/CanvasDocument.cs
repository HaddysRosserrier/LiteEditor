using System.Collections.Immutable;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Media;
using LiteEditor.Imaging;

namespace LiteEditor.Models;

/// <summary>One open canvas: its state, selection, undo history and view position.</summary>
public sealed class CanvasDocument : INotifyPropertyChanged
{
    private const int MaxUndo = 100;

    private readonly LinkedList<CanvasState> _undo = new();
    private readonly Stack<CanvasState> _redo = new();
    private CanvasState _committed;
    private CanvasState _saved;
    private Guid? _selectedId;

    // The layer whose visibility the latest undo step switched, and nothing else.
    private Guid? _visibilityStep;

    public CanvasDocument(string name, CanvasState state)
    {
        Name = name;
        State = _committed = _saved = state;
    }

    /// <summary>Opens a photo directly: the canvas takes the photo's exact pixel size.</summary>
    public static CanvasDocument FromPhoto(LoadedPhoto photo)
    {
        var (w, h) = (photo.Source.PixelWidth, photo.Source.PixelHeight);
        var layer = new PhotoLayer(photo.Name, photo.Source, new Point(w / 2.0, h / 2.0), new Size(w, h))
            { Original = photo.Original };
        return new CanvasDocument(photo.Name, new CanvasState(w, h, Colors.Transparent, [layer]));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Name { get; private set; }

    /// <summary>The .lite file this canvas is saved in, or null if it has never been saved.</summary>
    public string? FilePath { get; set; }

    /// <summary>The current state, including any uncommitted preview (such as a drag in progress).</summary>
    public CanvasState State { get; private set; }

    // View position, kept per canvas so switching tabs does not lose it.
    public double Zoom { get; set; } = 1;
    public Vector Pan { get; set; }
    public bool AutoFit { get; set; } = true;

    // ---- Selection ----

    public Layer? SelectedLayer => State.Layers.Find(l => l.Id == _selectedId);

    /// <summary>What commands act on: the selected layer, or the only one there is besides mask layers.</summary>
    public Layer? Target
    {
        get
        {
            if (SelectedLayer is { } selected) return selected;
            var movable = State.Layers.Where(l => !l.IsPinned).Take(2).ToList();
            return movable.Count == 1 ? movable[0] : null;
        }
    }

    public PhotoLayer? TargetPhoto => Target as PhotoLayer;
    public BoxLayer? TargetBox => Target as BoxLayer;

    public void Select(Layer? layer)
    {
        if (_selectedId == layer?.Id) return;
        _selectedId = layer?.Id;
        NotifyAll();
    }

    // ---- History ----

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;

    /// <summary>True when closing this canvas would lose work. A canvas that was never filled does not count.</summary>
    public bool HasUnsavedWork =>
        !ReferenceEquals(_committed, _saved) && (_committed.Layers.Count > 0 || FilePath != null);

    /// <summary>Shows a state without recording it. Follow with <see cref="Commit"/> or <see cref="Revert"/>.</summary>
    public void Preview(CanvasState state)
    {
        State = state;
        NotifyAll();
    }

    /// <summary>Records the current state as one undo step, if anything changed.</summary>
    public void Commit()
    {
        if (State == _committed)
        {
            State = _committed;
            return;
        }
        _undo.AddLast(_committed);
        if (_undo.Count > MaxUndo) _undo.RemoveFirst();
        _redo.Clear();
        _committed = State;
        _visibilityStep = null;
        NotifyAll();
    }

    public void Revert() => Preview(_committed);

    /// <summary>
    /// Swaps the recorded state for one that looks the same but was worked out afterwards, such as
    /// erasing baked into pixels, without an undo step of its own. Does nothing, and returns false, if
    /// anything has changed since <paramref name="from"/>.
    /// </summary>
    public bool Refine(CanvasState from, CanvasState to)
    {
        if (!ReferenceEquals(State, from) || !ReferenceEquals(_committed, from)) return false;
        if (ReferenceEquals(_saved, from)) _saved = to;
        State = _committed = to;
        NotifyAll();
        return true;
    }

    public void Apply(CanvasState state)
    {
        State = state;
        Commit();
    }

    public void Undo()
    {
        if (!CanUndo) return;
        _visibilityStep = null;
        _redo.Push(_committed);
        _committed = _undo.Last!.Value;
        _undo.RemoveLast();
        Preview(_committed);
    }

    public void Redo()
    {
        if (!CanRedo) return;
        _visibilityStep = null;
        _undo.AddLast(_committed);
        _committed = _redo.Pop();
        Preview(_committed);
    }

    public void MarkSaved(CanvasState saved, string path)
    {
        (_saved, FilePath, Name) = (saved, Path.GetFullPath(path), Path.GetFileNameWithoutExtension(path));
        NotifyAll();
    }

    /// <summary>
    /// An export also counts as saving, so editing a single photo does not end with a needless
    /// question. Once a canvas has its own file, though, only saving that file will do.
    /// </summary>
    public void MarkExported(CanvasState exported)
    {
        if (FilePath != null) return;
        _saved = exported;
        NotifyAll();
    }

    // ---- Adding photos ----

    /// <summary>
    /// Adds photos, shrinking their display size to fit (the original pixels are kept).
    /// One photo is centred at <paramref name="at"/>; several are laid out in a grid.
    /// </summary>
    public void AddPhotos(IReadOnlyList<LoadedPhoto> photos, Point? at = null)
    {
        if (photos.Count == 0) return;

        var layers = State.Layers;
        if (photos.Count == 1)
        {
            var share = layers.Count == 0 ? 1.0 : 0.5;
            var nudge = layers.Count == 0 ? 0 : 32 * ((layers.Count - 1) % 8);
            var center = at ?? new Point(State.Width / 2.0 + nudge, State.Height / 2.0 + nudge);
            layers = layers.Add(Place(photos[0], center, State.Width * share, State.Height * share));
        }
        else
        {
            var columns = (int)Math.Ceiling(Math.Sqrt(photos.Count));
            var rows = (int)Math.Ceiling(photos.Count / (double)columns);
            var (cellW, cellH) = (State.Width / (double)columns, State.Height / (double)rows);
            for (var i = 0; i < photos.Count; i++)
            {
                var center = new Point((i % columns + 0.5) * cellW, (i / columns + 0.5) * cellH);
                layers = layers.Add(Place(photos[i], center, cellW, cellH));
            }
        }

        _selectedId = layers[^1].Id;
        Apply(State with { Layers = layers });
    }

    private static PhotoLayer Place(LoadedPhoto photo, Point center, double maxWidth, double maxHeight)
    {
        double w = photo.Source.PixelWidth, h = photo.Source.PixelHeight;
        var scale = Math.Min(1, Math.Min(maxWidth / w, maxHeight / h));
        return (PhotoLayer)AlignToPixels(new PhotoLayer(photo.Name, photo.Source, center, new Size(w * scale, h * scale))
            { Original = photo.Original });
    }

    /// <summary>Moves a layer by under a pixel so its top-left corner sits exactly on the pixel grid.</summary>
    private static Layer AlignToPixels(Layer layer)
    {
        var b = layer.Bounds;
        return layer with { Center = layer.Center + new Vector(Math.Round(b.X) - b.X, Math.Round(b.Y) - b.Y) };
    }

    /// <summary>Adds a text box, box or speech box in the middle of the canvas and selects it.</summary>
    /// <param name="dashed">A dashed outline, as for a whisper.</param>
    /// <param name="style">Changes to make to it before it is added, such as a word art style.</param>
    public void AddBox(BoxShape shape, bool dashed = false, Func<BoxLayer, BoxLayer>? style = null)
    {
        var side = Math.Min(State.Width, State.Height);
        var nudge = 24 * (State.Layers.Count(l => l is BoxLayer) % 8);
        var center = new Point(State.Width / 2.0 + nudge, State.Height / 2.0 + nudge);
        var kind = new BoxLayer("", default, default) { Shape = shape, Dashed = dashed }.Kind;
        var box = new BoxLayer(kind, center, new Size(Math.Max(40, Math.Round(State.Width * 0.35)), Math.Max(20, Math.Round(side * 0.22))))
        {
            Shape = shape,
            Dashed = dashed,
            // The circles of a thought need a little more room than a pointed tail.
            Tail = shape == BoxShape.Thought ? new Vector(-0.3, 1.05) : new Vector(-0.25, 0.85),
            Text = shape == BoxShape.Box ? "" : "Text",
            FontSize = Math.Max(8, Math.Round(side / (shape == BoxShape.None ? 12.0 : 18.0))),
            Fill = shape == BoxShape.None ? Colors.Transparent : Colors.White,
            OutlineWidth = Math.Max(1, Math.Round(side / 270.0)),
        };
        if (style != null) box = style(box);
        box = (BoxLayer)AlignToPixels(box.FitToText() with { Center = center });
        _selectedId = box.Id;
        Apply(State with { Layers = State.Layers.Add(box) });
    }

    /// <summary>
    /// Adds an empty mask layer on top and selects it. Whatever is drawn and filled on it leaves
    /// the layers underneath as they are.
    /// </summary>
    public DrawingLayer AddMask()
    {
        var mask = NewMask();
        _selectedId = mask.Id;
        Apply(State with { Layers = State.Layers.Add(mask) });
        return mask;
    }

    /// <summary>An empty mask layer for this canvas with the next free name, not yet added.</summary>
    public DrawingLayer NewMask()
    {
        var number = 1;
        while (State.Layers.Any(l => l.Name == $"Mask {number}")) number++;
        return DrawingLayer.CreateMask($"Mask {number}", State.Width, State.Height);
    }

    /// <summary>Pastes a copied photo or box with its size and rotation, offset so it does not hide the original.</summary>
    public void PasteLayer(Layer layer, int pasteCount)
    {
        var copy = layer with { Id = Guid.NewGuid(), Hidden = false };
        if (copy.IsPinned)
        {
            // A mask layer lines up with what it was drawn over, so it goes back in the same place.
            _selectedId = copy.Id;
            Apply(State with { Layers = State.Layers.Add(copy) });
            return;
        }
        var b = copy.Bounds;
        if (b.Width > State.Width + 0.5 || b.Height > State.Height + 0.5)
            copy = copy.ScaledBy(Math.Min(State.Width / b.Width, State.Height / b.Height));

        var center = copy.Center + new Vector(24, 24) * pasteCount;
        if (!State.Bounds.Contains(center)) center = new Point(State.Width / 2.0, State.Height / 2.0);

        copy = AlignToPixels(copy with { Center = center });
        _selectedId = copy.Id;
        Apply(State with { Layers = State.Layers.Add(copy) });
    }

    // ---- Editing the target ----

    /// <summary>The current state with one layer replaced by its updated version.</summary>
    public CanvasState WithLayer(Layer layer)
    {
        var index = State.Layers.FindIndex(l => l.Id == layer.Id);
        return index < 0 ? State : State with { Layers = State.Layers.SetItem(index, layer) };
    }

    private void UpdateTarget(Func<Layer, Layer> change)
    {
        if (Target is { IsPinned: false } t) Apply(WithLayer(change(t)));
    }

    /// <summary>
    /// Shows or hides a layer. Switching the same layer on and off again, to compare, stays one
    /// undo step, and switching it back to how it was takes that step away.
    /// </summary>
    public void SetHidden(Layer layer, bool hidden)
    {
        if (State.Layers.Find(l => l.Id == layer.Id) is not { } current || current.Hidden == hidden) return;
        var changed = WithLayer(current with { Hidden = hidden });

        if (_visibilityStep == layer.Id && ReferenceEquals(State, _committed) && _undo.Last is { Value: var before })
        {
            if (before.Layers.Find(l => l.Id == layer.Id)?.Hidden == hidden)
            {
                _undo.RemoveLast();
                _visibilityStep = null;
                Preview(_committed = before);
            }
            else
            {
                Preview(_committed = changed);
            }
            return;
        }

        Apply(changed);
        _visibilityStep = layer.Id;
    }

    public void ToggleHidden(Layer layer) => SetHidden(layer, !layer.Hidden);

    /// <summary>
    /// Turns the target by 90°. When it is the only photo and fills the canvas, the canvas turns
    /// with it, so rotating an opened photo does not crop it.
    /// </summary>
    /// <summary>
    /// Mirrors the target left to right, or top to bottom. A photo that fills the canvas takes
    /// everything on it along, so that what was drawn over it stays in place.
    /// </summary>
    public void Mirror(bool vertically)
    {
        if (Target is not { IsPinned: false } t) return;
        if (!FillsCanvas(t))
        {
            Apply(WithLayer(t.Mirror(vertically)));
            return;
        }

        var (w, h) = (State.Width, State.Height);
        Point Flip(Point p) => vertically ? new Point(p.X, h - p.Y) : new Point(w - p.X, p.Y);
        Apply(State with
        {
            Layers = State.Layers.ConvertAll(l => l.Mirror(vertically) with { Center = Flip(l.Center) }),
            Guides = State.Guides.ConvertAll(g => g.Vertical == vertically ? g : g with { Position = (g.Vertical ? w : h) - g.Position }),
        });
    }

    /// <summary>The layer under the target, if the two can be merged: both are shown.</summary>
    private Layer? MergeableBelow()
    {
        if (Target is not { Hidden: false } t) return null;
        var index = State.Layers.FindIndex(l => l.Id == t.Id);
        return index > 0 && State.Layers[index - 1] is { Hidden: false } below ? below : null;
    }

    public bool CanMergeDown => MergeableBelow() != null;

    /// <summary>
    /// Flattens the target into the layer under it, as one photo with the name of the one below.
    /// Lines, smudges and the like then move with what they were drawn on, but text, boxes and
    /// lines can no longer be changed on their own.
    /// </summary>
    public void MergeDown()
    {
        if (MergeableBelow() is not { } below || Target is not { } t) return;
        if (CanvasRenderer.Merge(below.Name, [below, t]) is not { } merged)
        {
            // Two empty mask layers: nothing to keep but one of them.
            Apply(State with { Layers = State.Layers.RemoveAll(l => l.Id == t.Id) });
            return;
        }
        var index = State.Layers.FindIndex(l => l.Id == below.Id);
        _selectedId = merged.Id;
        Apply(State with { Layers = State.Layers.RemoveAll(l => l.Id == t.Id).SetItem(index, merged) });
    }

    public void RotateQuarter(bool clockwise)
    {
        if (Target is not { IsPinned: false } t) return;
        Layer Turned(Layer l) => l with { Rotation = Layer.NormalizeAngle(l.Rotation + (clockwise ? 90 : -90)) };

        if (FillsCanvas(t))
        {
            // Mask layers turn along, so that they stay over what was drawn on.
            var (w, h) = (State.Width, State.Height);
            Point Turn(Point p) => clockwise ? new Point(h - p.Y, p.X) : new Point(p.Y, w - p.X);
            Apply(State with
            {
                Width = h,
                Height = w,
                Layers = State.Layers.ConvertAll(l => Turned(l) with { Center = Turn(l.Center) }),
                Guides = State.Guides.ConvertAll(g => new Guide(!g.Vertical,
                    g.Vertical == clockwise ? g.Position : (g.Vertical ? w : h) - g.Position)),
            });
        }
        else
        {
            Apply(WithLayer(Turned(t)));
        }
    }

    /// <summary>
    /// True for a photo that was opened directly: the canvas is simply that photo, perhaps with
    /// mask layers over it.
    /// </summary>
    private bool FillsCanvas(Layer layer)
    {
        var b = layer.Bounds;
        return layer is PhotoLayer && State.Layers.All(l => l.Id == layer.Id || l.IsPinned) && layer.QuarterTurns != null
            && Math.Abs(b.X) < 0.5 && Math.Abs(b.Y) < 0.5
            && Math.Abs(b.Width - State.Width) < 0.5 && Math.Abs(b.Height - State.Height) < 0.5;
    }

    /// <summary>
    /// Changes what is shown of a photo. Like turning, cropping a photo that fills the canvas takes
    /// the canvas with it.
    /// </summary>
    public void SetCutout(PhotoLayer layer, Int32Rect area, PhotoMask? mask)
    {
        var changed = layer.WithCutout(area, mask);
        if (area == layer.Area || !FillsCanvas(layer))
        {
            Apply(WithLayer(changed));
            return;
        }

        var b = changed.Bounds;
        Apply(State with
        {
            Width = Math.Max(1, (int)Math.Round(b.Width)),
            Height = Math.Max(1, (int)Math.Round(b.Height)),
            Layers = State.Layers.ConvertAll(l => l.Id == layer.Id ? changed : l)
                .ConvertAll(l => l with { Center = l.Center - (Vector)b.TopLeft }),
            Guides = Moved(State.Guides, b.Left, b.Top),
        });
    }

    private static ImmutableList<Guide> Moved(ImmutableList<Guide> guides, double left, double top) =>
        guides.ConvertAll(g => g with { Position = g.Position - (g.Vertical ? left : top) });

    /// <summary>Needs a real selection, so a stray arrow key cannot shift a photo that was just opened.</summary>
    public void MoveSelected(Vector delta)
    {
        if (SelectedLayer is { IsPinned: false } s) Apply(WithLayer(s with { Center = s.Center + delta }));
    }

    public void DeleteTarget()
    {
        if (Target is { } t) Apply(State with { Layers = State.Layers.RemoveAll(l => l.Id == t.Id) });
    }

    /// <summary>Moves the target one step towards the front (+1) or the back (-1).</summary>
    public void Reorder(int step)
    {
        if (Target is { } t) MoveLayer(t.Id, State.Layers.FindIndex(l => l.Id == t.Id) + step);
    }

    /// <summary>Puts a layer at a place in the order, 0 being the back, as one step that can be undone.</summary>
    public void MoveLayer(Guid id, int index)
    {
        var from = State.Layers.FindIndex(l => l.Id == id);
        if (from < 0) return;
        var to = Math.Clamp(index, 0, State.Layers.Count - 1);
        if (to != from) Apply(State with { Layers = State.Layers.RemoveAt(from).Insert(to, State.Layers[from]) });
    }

    // ---- Editing the canvas ----

    /// <summary>Grows or shrinks the canvas so everything on it is fully visible with no spare border.</summary>
    public void FitCanvasToContents()
    {
        var all = State.Layers.Select(l => l.Extent).Aggregate(Rect.Empty, Rect.Union);
        if (all.IsEmpty) return;

        // Tolerate rounding noise so a photo that fits exactly does not gain a stray row of pixels.
        var left = Math.Floor(all.Left + 1e-3);
        var top = Math.Floor(all.Top + 1e-3);
        var width = Math.Max(1, Math.Ceiling(all.Right - 1e-3) - left);
        var height = Math.Max(1, Math.Ceiling(all.Bottom - 1e-3) - top);

        // A directly opened photo may already be larger than the usual limit.
        var limit = Math.Max(CanvasState.MaxSide, Math.Max(State.Width, State.Height));

        Apply(State with
        {
            Width = (int)Math.Min(width, limit),
            Height = (int)Math.Min(height, limit),
            Layers = State.Layers.ConvertAll(l => l with { Center = l.Center - new Vector(left, top) }),
            Guides = Moved(State.Guides, left, top),
        });
    }

    public void ClearGuides()
    {
        if (HasGuides) Apply(State with { Guides = [] });
    }

    /// <summary>Changes the canvas to match a preset, as one undo step.</summary>
    public void ApplyPreset(CanvasPreset preset) => Apply(preset.ApplyTo(State));

    private void ResizeCanvas(int width, int height) => Apply(State with { Width = width, Height = height });

    private static int ClampCanvasSide(int value) => Math.Clamp(value, 1, CanvasState.MaxSide);

    // ---- Properties for the side panel ----

    public bool HasTarget => Target != null;
    public bool HasTargetPhoto => TargetPhoto != null;
    public bool HasTargetBox => TargetBox != null;
    public bool HasMovableTarget => Target is { IsPinned: false };
    public bool HasTargetMask => Target is { IsPinned: true };
    public bool HasLayers => State.Layers.Count > 0;
    public bool HasGuides => State.Guides.Count > 0;
    public string Title => HasUnsavedWork ? Name + " •" : Name;

    public int CanvasWidth
    {
        get => State.Width;
        set { if (value != State.Width) ResizeCanvas(ClampCanvasSide(value), State.Height); }
    }

    public int CanvasHeight
    {
        get => State.Height;
        set { if (value != State.Height) ResizeCanvas(State.Width, ClampCanvasSide(value)); }
    }

    public Color Background
    {
        get => State.Background;
        set => Apply(State with { Background = value });
    }

    public string TargetHeading => Target switch
    {
        BoxLayer b => b.Kind,
        DrawingLayer { IsMask: true } => "Mask layer",
        DrawingLayer => "Drawing",
        _ => "Photo",
    };

    public string PhotoInfo => TargetPhoto is { } t
        ? $"{t.Name}\nOriginal size: {t.Source.PixelWidth} × {t.Source.PixelHeight} px"
            + (t.Area == t.WholeArea ? "" : $"\nCropped to: {t.Area.Width} × {t.Area.Height} px")
        : "";

    public double LayerX
    {
        get => Round(Target?.Bounds.X);
        set { if (IsEdit(value, LayerX)) UpdateTarget(t => t with { Center = t.Center + new Vector(value - t.Bounds.X, 0) }); }
    }

    public double LayerY
    {
        get => Round(Target?.Bounds.Y);
        set { if (IsEdit(value, LayerY)) UpdateTarget(t => t with { Center = t.Center + new Vector(0, value - t.Bounds.Y) }); }
    }

    public double LayerWidth
    {
        get => Round(Target?.Size.Width);
        set { if (IsEdit(value, LayerWidth)) UpdateTarget(t => t.WithWidth(ClampLayerSide(value))); }
    }

    public double LayerHeight
    {
        get => Round(Target?.Size.Height);
        set { if (IsEdit(value, LayerHeight)) UpdateTarget(t => t.WithHeight(ClampLayerSide(value))); }
    }

    public double LayerRotation
    {
        get => Round(Target?.Rotation);
        set { if (IsEdit(value, LayerRotation)) UpdateTarget(t => t with { Rotation = Layer.NormalizeAngle(value) }); }
    }

    /// <summary>Shown at once while a slider is dragged; <see cref="FinishAdjusting"/> makes one undo step of it.</summary>
    public int PhotoBrightness
    {
        get => TargetPhoto?.Brightness ?? 0;
        set => AdjustPhoto(p => p with { Brightness = PhotoLayer.ClampAdjustment(value) });
    }

    /// <summary>Shown at once while a slider is dragged; <see cref="FinishAdjusting"/> makes one undo step of it.</summary>
    public int PhotoContrast
    {
        get => TargetPhoto?.Contrast ?? 0;
        set => AdjustPhoto(p => p with { Contrast = PhotoLayer.ClampAdjustment(value) });
    }

    private void AdjustPhoto(Func<PhotoLayer, PhotoLayer> change)
    {
        if (TargetPhoto is not { } photo) return;
        var changed = change(photo);
        if (changed.Brightness != photo.Brightness || changed.Contrast != photo.Contrast) Preview(WithLayer(changed));
    }

    public void FinishAdjusting() => Commit();

    public void ResetAdjustments()
    {
        if (TargetPhoto is { IsAdjusted: true } photo) Apply(WithLayer(photo with { Brightness = 0, Contrast = 0 }));
    }

    // ---- Properties for the box panel ----

    private void UpdateBox(Func<BoxLayer, BoxLayer> change, bool commit = true)
    {
        if (TargetBox is not { } box) return;
        var changed = change(box);
        if (changed == box) return;
        Preview(WithLayer(changed.FitToText()));
        if (commit) Commit();
    }

    /// <summary>Changes as the user types. <see cref="FinishText"/> makes one undo step of it.</summary>
    public string BoxText
    {
        get => TargetBox?.Text ?? "";
        set => UpdateBox(b => b with { Text = value }, commit: false);
    }

    /// <summary>Records typed text, and removes a text box that was left empty because it cannot be seen.</summary>
    public void FinishText()
    {
        if (TargetBox is { Shape: BoxShape.None, HasText: false } box)
            Apply(State with { Layers = State.Layers.RemoveAll(l => l.Id == box.Id) });
        else
            Commit();
    }

    public string? BoxFont
    {
        get => TargetBox?.Font;
        set { if (value != null) UpdateBox(b => b with { Font = value }); }
    }

    public double BoxFontSize
    {
        get => Round(TargetBox?.FontSize);
        set
        {
            if (IsEdit(value, BoxFontSize))
                UpdateBox(b => b with { FontSize = Math.Clamp(value, BoxLayer.MinFontSize, BoxLayer.MaxFontSize) });
        }
    }

    public bool BoxBold
    {
        get => TargetBox?.Bold == true;
        set => UpdateBox(b => b with { Bold = value });
    }

    public bool BoxItalic
    {
        get => TargetBox?.Italic == true;
        set => UpdateBox(b => b with { Italic = value });
    }

    // Three options of which one is on, so being switched off needs no action.
    public bool BoxAlignLeft { get => IsAligned(TextAlignment.Left); set { if (value) Align(TextAlignment.Left); } }
    public bool BoxAlignCenter { get => IsAligned(TextAlignment.Center); set { if (value) Align(TextAlignment.Center); } }
    public bool BoxAlignRight { get => IsAligned(TextAlignment.Right); set { if (value) Align(TextAlignment.Right); } }

    private bool IsAligned(TextAlignment alignment) => TargetBox?.Alignment == alignment;
    private void Align(TextAlignment alignment) => UpdateBox(b => b with { Alignment = alignment });

    public BoxShape BoxShape
    {
        get => TargetBox?.Shape ?? BoxShape.None;
        set => UpdateBox(b => b.Shape == value ? b : b.WithShape(value));
    }

    public bool BoxHasShape => BoxShape != BoxShape.None;

    public bool BoxDashed
    {
        get => TargetBox?.Dashed == true;
        set => UpdateBox(b => b with { Dashed = value });
    }

    public bool BoxCurvedTail
    {
        get => TargetBox?.CurvedTail == true;
        set => UpdateBox(b => b with { CurvedTail = value });
    }

    public bool BoxCanCurveTail => TargetBox?.CanCurveTail == true;

    // Colours change while a slider is dragged, and the colour button commits them when it is done.
    public Color BoxTextOutline
    {
        get => TargetBox?.TextOutline ?? Colors.Black;
        set => UpdateBox(b => b with { TextOutline = value }, commit: false);
    }

    public double BoxTextOutlineWidth
    {
        get => Round(TargetBox?.TextOutlineWidth);
        set
        {
            if (IsEdit(value, BoxTextOutlineWidth))
                UpdateBox(b => b with { TextOutlineWidth = Math.Clamp(value, 0, BoxLayer.MaxOutlineWidth) });
        }
    }

    public Color BoxShadowColor
    {
        get => TargetBox?.ShadowColor ?? Colors.Black;
        set => UpdateBox(b => b with { ShadowColor = value }, commit: false);
    }

    public double BoxShadowDistance
    {
        get => Round(TargetBox?.ShadowDistance);
        set
        {
            if (IsEdit(value, BoxShadowDistance))
                UpdateBox(b => b with { ShadowDistance = Math.Clamp(value, 0, BoxLayer.MaxOutlineWidth) });
        }
    }

    public TextWarp BoxWarp
    {
        get => TargetBox?.Warp ?? TextWarp.None;
        set => UpdateBox(b => b with { Warp = value });
    }

    public bool BoxIsWarped => BoxWarp != TextWarp.None;

    /// <summary>How much the letters bend, in percent from -100 to 100.</summary>
    public double BoxWarpAmount
    {
        get => Math.Round((TargetBox?.WarpAmount ?? 0.5) * 100);
        set
        {
            if (IsEdit(value, BoxWarpAmount))
                UpdateBox(b => b with { WarpAmount = Math.Clamp(value, -100, 100) / 100 });
        }
    }

    public bool BoxTextGradient
    {
        get => TargetBox?.TextGradient == true;
        set => UpdateBox(b => b with { TextGradient = value });
    }

    public Color BoxTextColor2
    {
        get => TargetBox?.TextColor2 ?? Colors.Orange;
        set => UpdateBox(b => b with { TextColor2 = value }, commit: false);
    }

    // Colours change while a slider is dragged, and the colour button commits them when it is done.
    public Color BoxTextColor
    {
        get => TargetBox?.TextColor ?? Colors.Black;
        set => UpdateBox(b => b with { TextColor = value }, commit: false);
    }

    public Color BoxFill
    {
        get => TargetBox?.Fill ?? Colors.White;
        set => UpdateBox(b => b with { Fill = value }, commit: false);
    }

    public Color BoxOutline
    {
        get => TargetBox?.Outline ?? Colors.Black;
        set => UpdateBox(b => b with { Outline = value }, commit: false);
    }

    public double BoxOutlineWidth
    {
        get => Round(TargetBox?.OutlineWidth);
        set
        {
            if (IsEdit(value, BoxOutlineWidth))
                UpdateBox(b => b with { OutlineWidth = Math.Clamp(value, 0, BoxLayer.MaxOutlineWidth) });
        }
    }

    // Adding zero turns "-0" into "0".
    private static double Round(double? value) => Math.Round(value ?? 0, 1) + 0.0;

    // Tabbing through a box must not replace the exact value with the rounded one on display.
    private static bool IsEdit(double value, double shown) =>
        double.IsFinite(value) && Math.Abs(value) <= 1_000_000 && value != shown;

    private static double ClampLayerSide(double value) => Math.Clamp(value, Layer.MinSide, 4.0 * CanvasState.MaxSide);

    private void NotifyAll() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
}
