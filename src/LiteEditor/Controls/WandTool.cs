using System.Collections.Immutable;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LiteEditor.Imaging;
using LiteEditor.Models;

namespace LiteEditor.Controls;

/// <summary>
/// Selects areas by colour and cuts them out of a photo. Each cut is an ordinary undo step, and the
/// tool stays open between them. Selecting runs in the background because photos can be large.
/// </summary>
public sealed class WandTool : PhotoTool
{
    public const int MaxTolerance = 150;
    public const int MaxSoftness = 10;

    private const string OutOfMemory = "There is not enough memory to do this with such a large photo.";

    // Remembered until the app closes.
    private static int _tolerance = 32;
    private static bool _connected = true;
    private static int _softness = 1;

    private static readonly Pen OutlinePen = new(new SolidColorBrush(Color.FromRgb(0x4C, 0xA3, 0xFF)), 1.5);
    private static readonly Color[] Tint = [Color.FromArgb(0, 0, 0, 0), Color.FromArgb(0xA0, 0xFF, 0x2D, 0x95)];

    private Task<MagicWand> _wand;
    private PhotoCutout? _cutout;
    private ImmutableList<WandClick> _clicks = [];
    private byte[]? _selection;
    private BitmapSource? _overlay;
    private Task _work = Task.CompletedTask;
    private bool _outdated;
    private bool _closed;

    static WandTool()
    {
        OutlinePen.Freeze();
    }

    public WandTool(CanvasDocument document, PhotoLayer layer) : base(document, layer)
    {
        _cutout = layer.Cutout;
        _wand = Task.Run(() => new MagicWand(layer.Source, layer.Area, layer.Mask));
    }

    public bool HasSelection => _selection != null;

    /// <summary>True while there are clicks that Undo can take back.</summary>
    public bool HasClicks => _clicks.Count > 0;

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
        if (_clicks.Count == 0) return;
        SetClicks(_clicks.SetItem(_clicks.Count - 1, _clicks[^1] with { Tolerance = _tolerance, Connected = _connected }));
    }

    /// <summary>Takes back the latest click. Returns false if there is none.</summary>
    public bool UndoClick()
    {
        if (_clicks.Count == 0) return false;
        SetClicks(_clicks.RemoveAt(_clicks.Count - 1));
        return true;
    }

    public void ClearSelection() => SetClicks([]);

    private void SetClicks(ImmutableList<WandClick> clicks)
    {
        (_clicks, _outdated, Message) = (clicks, true, null);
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
            var (clicks, pendingWand) = (_clicks, _wand);
            byte[]? selection = null;
            BitmapSource? overlay = null;
            try
            {
                var wand = await pendingWand;
                await Task.Run(() =>
                {
                    var found = wand.Select(clicks);
                    if (found.AsSpan().Contains((byte)1)) (selection, overlay) = (found, CreateOverlay(found, wand.Width));
                });
            }
            catch (OutOfMemoryException)
            {
                Message = OutOfMemory;
            }
            if (_outdated || _closed) continue;

            (_selection, _overlay) = (selection, overlay);
            if (selection == null && clicks.Count > 0) Message ??= "Nothing is selected.";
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
        SetClicks([]);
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
        dc.Pop();

        var corners = Outline(area, toScreen);
        for (var i = 0; i < 4; i++) dc.DrawLine(OutlinePen, corners[i], corners[(i + 1) % 4]);
    }

    public override bool PointerDown(Point screen, Matrix toScreen, ModifierKeys modifiers, int clickCount)
    {
        if (Layer is not { } layer) return false;
        var p = ToPixels(screen, toScreen);
        var (x, y) = ((int)Math.Floor(p.X), (int)Math.Floor(p.Y));
        var a = layer.Area;
        if (x < a.X || y < a.Y || x >= a.X + a.Width || y >= a.Y + a.Height) return false;

        var mode = modifiers.HasFlag(ModifierKeys.Alt) ? WandMode.Subtract
            : modifiers.HasFlag(ModifierKeys.Shift) ? WandMode.Add : WandMode.Replace;
        SetClicks(_clicks.Add(new WandClick(x, y, mode, _tolerance, _connected)));
        return false;
    }

    public override Cursor CursorAt(Point screen, Matrix toScreen) =>
        Layer is { } l && new Rect(l.Area.X, l.Area.Y, l.Area.Width, l.Area.Height).Contains(ToPixels(screen, toScreen))
            ? Cursors.Cross : Cursors.Arrow;
}
