using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using LiteEditor.Models;

namespace LiteEditor.Controls;

/// <summary>Fills whatever is clicked with colour. See <see cref="Bucket"/>.</summary>
public sealed class BucketTool(CanvasDocument document) : EditorTool(document), IColorTool
{
    // How close to a pen line a click counts as on it, in screen pixels.
    private const double LineReach = 4;

    // Remembered until the app closes.
    private static Color _color = Color.FromRgb(0x1E, 0x88, 0xE5);
    private static int _tolerance = 32;

    private Task _work = Task.CompletedTask;
    private bool _closed;

    public Color Color
    {
        get => _color;
        set
        {
            _color = value;
            RaiseChanged();
        }
    }

    public int Tolerance
    {
        get => _tolerance;
        set => _tolerance = value;
    }

    public bool IsBusy => !_work.IsCompleted;

    /// <summary>Something the user should know about the last fill, or null.</summary>
    public string? Message { get; private set; }

    /// <summary>Completes when the last fill is done.</summary>
    internal Task WhenIdleAsync() => _work;

    public override bool PointerDown(Point screen, Matrix toScreen, ModifierKeys modifiers, int clickCount)
    {
        if (IsBusy) return false;
        Message = null;
        _work = FillAsync(ToPixels(screen, toScreen), LineReach / toScreen.M11);
        RaiseChanged();
        return false;
    }

    private async Task FillAsync(Point p, double reach)
    {
        Message = await Bucket.FillAsync(Document, p, Color, Tolerance, reach);
        _ = NotifyWhenDoneAsync();
    }

    // From a later turn, when IsBusy already says that the fill has finished.
    private async Task NotifyWhenDoneAsync()
    {
        await Task.Yield();
        if (!_closed) RaiseChanged();
    }

    public override void Close(bool apply) => _closed = true;

    public override void Draw(DrawingContext dc, Matrix toScreen) { }

    public override Cursor CursorAt(Point screen, Matrix toScreen) => IsBusy ? Cursors.Wait : Cursors.Cross;
}
