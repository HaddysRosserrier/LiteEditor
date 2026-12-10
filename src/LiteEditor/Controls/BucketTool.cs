using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using LiteEditor.Models;

namespace LiteEditor.Controls;

/// <summary>
/// Fills whatever is clicked with colour. See <see cref="Bucket"/>. With <see cref="Gradient"/>, a
/// drag across an area fills it with colours running from where the drag starts to where it ends.
/// </summary>
public sealed class BucketTool(CanvasDocument document) : EditorTool(document), IColorTool
{
    // How close to a pen line a click counts as on it, in screen pixels.
    private const double LineReach = 4;

    // Remembered until the app closes.
    private static Color _color = Color.FromRgb(0x1E, 0x88, 0xE5);
    private static int _tolerance = 32;
    private static bool _gradient;
    private static Color _color2 = Colors.White;

    // The drag that sets a gradient's direction, in canvas pixels.
    private Point? _from;
    private Point _to;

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

    /// <summary>If true, a drag fills with colours running from <see cref="Color"/> to <see cref="Color2"/>.</summary>
    public bool Gradient
    {
        get => _gradient;
        set
        {
            _gradient = value;
            Message = null;
            RaiseChanged();
        }
    }

    /// <summary>The colour a gradient ends in.</summary>
    public Color Color2
    {
        get => _color2;
        set
        {
            _color2 = value;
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
        if (Gradient)
        {
            _from = _to = ToPixels(screen, toScreen);
            _zoom = toScreen.M11;
            RaiseChanged();
            return true;
        }
        _work = FillAsync(ToPixels(screen, toScreen), LineReach / toScreen.M11);
        RaiseChanged();
        return false;
    }

    private double _zoom = 1;

    public override void PointerMove(Point screen, Matrix toScreen, ModifierKeys modifiers)
    {
        if (_from is not { } from) return;
        _to = ToPixels(screen, toScreen);
        // Shift keeps the direction level, upright or at 45 degrees.
        if (modifiers.HasFlag(ModifierKeys.Shift))
        {
            var v = _to - from;
            var angle = Math.Round(Math.Atan2(v.Y, v.X) / (Math.PI / 4)) * (Math.PI / 4);
            _to = from + new Vector(Math.Cos(angle), Math.Sin(angle)) * v.Length;
        }
        RaiseChanged();
    }

    public override void PointerUp(bool cancelled)
    {
        if (_from is not { } from) return;
        _from = null;
        if (!cancelled)
        {
            if ((_to - from).Length * _zoom < 4) Message = "Drag across the area, from where the first colour goes to where the second one goes.";
            else _work = FillGradientAsync(from, _to);
        }
        RaiseChanged();
    }

    private async Task FillGradientAsync(Point from, Point to)
    {
        Message = await Bucket.FillGradientAsync(Document, from, to, Color, Color2, Tolerance);
        _ = NotifyWhenDoneAsync();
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

    private static readonly Pen Dark = Frozen(new Pen(new SolidColorBrush(Color.FromArgb(160, 0, 0, 0)), 4) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round });
    private static readonly Pen Light = Frozen(new Pen(Brushes.White, 1.5) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round });

    private static Pen Frozen(Pen pen)
    {
        pen.Freeze();
        return pen;
    }

    /// <summary>While dragging: the gradient's line, with a dot of each colour at its ends.</summary>
    public override void Draw(DrawingContext dc, Matrix toScreen)
    {
        if (_from is not { } from) return;
        var (a, b) = (toScreen.Transform(from), toScreen.Transform(_to));
        dc.DrawLine(Dark, a, b);
        dc.DrawLine(Light, a, b);
        foreach (var (at, color) in new[] { (a, Color), (b, Color2) })
        {
            dc.DrawEllipse(new SolidColorBrush(color), Dark, at, 6, 6);
            dc.DrawEllipse(null, Light, at, 6, 6);
        }
    }

    public override Cursor CursorAt(Point screen, Matrix toScreen) => IsBusy ? Cursors.Wait : Cursors.Cross;
}
