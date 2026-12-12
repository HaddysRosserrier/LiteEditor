using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LiteEditor.Imaging;
using LiteEditor.Models;

namespace LiteEditor.Controls;

/// <summary>Chooses which rectangle of a photo to show. Nothing changes until the tool is closed.</summary>
public sealed class CropTool : PhotoTool
{
    private const double HandleReach = 11;
    private const double MinScreenSide = 12;

    private static readonly Brush Shade = Frozen(new SolidColorBrush(Color.FromArgb(0xA0, 0, 0, 0)));
    private static readonly Pen FramePen = Frozen(new Pen(Brushes.White, 1.5));
    private static readonly Pen ThirdsPen = Frozen(new Pen(new SolidColorBrush(Color.FromArgb(0x80, 0xFF, 0xFF, 0xFF)), 1));
    private static readonly Pen HandlePen = Frozen(new Pen(new SolidColorBrush(Color.FromRgb(0x4C, 0xA3, 0xFF)), 1.5));

    private readonly Int32Rect _whole;
    private readonly PhotoMask? _mask;
    private readonly BitmapSource _wholeImage;
    private readonly Int32Rect _original;

    private enum Drag { None, Draw, Move, Resize }

    private Drag _drag;
    private int _handleX, _handleY; // -1, 0 or 1: which side of the frame is being dragged
    private Point _start;
    private Int32Rect _startArea;
    private double? _ratio;

    public CropTool(CanvasDocument document, PhotoLayer layer) : base(document, layer)
    {
        (_whole, _mask, _original) = (layer.WholeArea, layer.Mask, layer.Area);
        _wholeImage = layer.Area == _whole ? layer.Image : PhotoAdjustment.Adjusted(new PhotoCutout(layer.Source, _whole, _mask, layer.Paints).Image, layer.Brightness, layer.Contrast);
        Area = _original;
    }

    /// <summary>The chosen crop, in photo pixels.</summary>
    public Int32Rect Area { get; private set; }

    public bool CanTrim => _mask != null;

    /// <summary>Width divided by height to hold to, or null for any shape.</summary>
    public double? Ratio
    {
        get => _ratio;
        set
        {
            _ratio = value;
            if (value is not { } ratio) return;

            // The largest frame of that shape inside the current one, around the same centre.
            var width = Math.Min(Area.Width, Area.Height * ratio);
            var height = width / ratio;
            SetArea(new Rect(Area.X + (Area.Width - width) / 2, Area.Y + (Area.Height - height) / 2, width, height));
        }
    }

    public double WholeRatio => _whole.Width / (double)_whole.Height;

    public void ShowWhole()
    {
        _ratio = null;
        SetArea(ToRect(_whole));
    }

    /// <summary>Shrinks the frame to the parts that have not been cut away.</summary>
    public void Trim()
    {
        if (_mask == null) return;
        _ratio = null;
        SetArea(ToRect(_mask.FindVisibleBounds(Area)));
    }

    public override string? Tip => _drag == Drag.None ? null : $"{Area.Width} × {Area.Height} px";

    public override void Close(bool apply)
    {
        if (apply && Area != _original && Layer is { } layer) Document.SetCutout(layer, Area, layer.Mask);
    }

    // ---- Drawing ----

    public override void Draw(DrawingContext dc, PhotoLayer layer, Matrix toScreen)
    {
        var (whole, frame) = (ToRect(_whole), ToRect(Area));
        dc.PushTransform(new MatrixTransform(toScreen));
        dc.DrawImage(_wholeImage, whole);
        dc.DrawGeometry(Shade, null, new CombinedGeometry(GeometryCombineMode.Exclude,
            new RectangleGeometry(whole), new RectangleGeometry(frame)));
        dc.Pop();

        var c = Outline(frame, toScreen);
        for (var i = 1; i <= 2; i++)
        {
            dc.DrawLine(ThirdsPen, Between(c[0], c[1], i / 3.0), Between(c[3], c[2], i / 3.0));
            dc.DrawLine(ThirdsPen, Between(c[0], c[3], i / 3.0), Between(c[1], c[2], i / 3.0));
        }
        for (var i = 0; i < 4; i++) dc.DrawLine(FramePen, c[i], c[(i + 1) % 4]);
        for (var i = 0; i < 4; i++)
        {
            dc.DrawEllipse(Brushes.White, HandlePen, c[i], 5, 5);
            dc.DrawEllipse(Brushes.White, HandlePen, Between(c[i], c[(i + 1) % 4], 0.5), 3.5, 3.5);
        }
    }

    private static Point Between(Point a, Point b, double share) => a + (b - a) * share;

    // ---- Mouse ----

    public override bool PointerDown(Point screen, Matrix toScreen, ModifierKeys modifiers, int clickCount)
    {
        var p = ToPixels(screen, toScreen);
        (_start, _startArea) = (Clamped(p), Area);
        (_handleX, _handleY) = HandleAt(p, toScreen);

        if (_handleX != 0 || _handleY != 0) _drag = Drag.Resize;
        else if (Area != _whole && ToRect(Area).Contains(p)) _drag = Drag.Move;
        else if (ToRect(_whole).Contains(p)) _drag = Drag.Draw;
        else return false;
        return true;
    }

    public override void PointerMove(Point screen, Matrix toScreen, ModifierKeys modifiers)
    {
        var p = ToPixels(screen, toScreen);
        var ratio = _ratio ?? (modifiers.HasFlag(ModifierKeys.Shift) ? _startArea.Width / (double)_startArea.Height : null);
        var min = MinScreenSide / Math.Sqrt(Math.Abs(toScreen.Determinant));

        switch (_drag)
        {
            case Drag.Move:
                var offset = p - _start;
                SetArea(new Rect(
                    Math.Clamp(_startArea.X + offset.X, 0, _whole.Width - _startArea.Width),
                    Math.Clamp(_startArea.Y + offset.Y, 0, _whole.Height - _startArea.Height),
                    _startArea.Width, _startArea.Height));
                break;
            case Drag.Draw:
                // A click without a real drag leaves the frame as it was.
                var size = Clamped(p) - _start;
                if (Math.Abs(size.X) < min && Math.Abs(size.Y) < min) SetArea(ToRect(_startArea));
                else SetArea(FromAnchor(_start, size.X < 0 ? -1 : 1, size.Y < 0 ? -1 : 1, p, ratio, min));
                break;
            case Drag.Resize:
                SetArea(Resized(p, ratio, min));
                break;
        }
    }

    public override void PointerUp(bool cancelled)
    {
        _drag = Drag.None;
        if (cancelled) SetArea(ToRect(_startArea));
    }

    private Rect Resized(Point p, double? ratio, double min)
    {
        var start = ToRect(_startArea);
        var anchor = new Point(_handleX < 0 ? start.Right : start.Left, _handleY < 0 ? start.Bottom : start.Top);
        if (_handleX != 0 && _handleY != 0) return FromAnchor(anchor, _handleX, _handleY, p, ratio, min);

        // One side: with a fixed shape the other direction grows evenly around the middle.
        if (_handleX != 0)
        {
            var width = Math.Clamp((p.X - anchor.X) * _handleX, Math.Min(min, start.Width), Room(anchor.X, _handleX, _whole.Width));
            var (y, height) = (start.Y, start.Height);
            if (ratio is { } r)
            {
                var middle = start.Y + start.Height / 2;
                height = Math.Min(width / r, 2 * Math.Min(middle, _whole.Height - middle));
                (width, y) = (height * r, middle - height / 2);
            }
            return new Rect(_handleX > 0 ? anchor.X : anchor.X - width, y, width, height);
        }
        else
        {
            var height = Math.Clamp((p.Y - anchor.Y) * _handleY, Math.Min(min, start.Height), Room(anchor.Y, _handleY, _whole.Height));
            var (x, width) = (start.X, start.Width);
            if (ratio is { } r)
            {
                var middle = start.X + start.Width / 2;
                width = Math.Min(height * r, 2 * Math.Min(middle, _whole.Width - middle));
                (height, x) = (width / r, middle - width / 2);
            }
            return new Rect(x, _handleY > 0 ? anchor.Y : anchor.Y - height, width, height);
        }
    }

    /// <summary>A frame that grows from a fixed corner towards the pointer without leaving the photo.</summary>
    private Rect FromAnchor(Point anchor, int directionX, int directionY, Point p, double? ratio, double min)
    {
        var (roomX, roomY) = (Room(anchor.X, directionX, _whole.Width), Room(anchor.Y, directionY, _whole.Height));
        var width = Math.Clamp((p.X - anchor.X) * directionX, Math.Min(min, roomX), roomX);
        var height = Math.Clamp((p.Y - anchor.Y) * directionY, Math.Min(min, roomY), roomY);
        if (ratio is { } r)
        {
            width = Math.Min(Math.Max(width, height * r), Math.Min(roomX, roomY * r));
            height = width / r;
        }
        return new Rect(directionX > 0 ? anchor.X : anchor.X - width, directionY > 0 ? anchor.Y : anchor.Y - height, width, height);
    }

    private static double Room(double from, int direction, double side) => direction > 0 ? side - from : from;

    private Point Clamped(Point p) => new(Math.Clamp(p.X, 0, _whole.Width), Math.Clamp(p.Y, 0, _whole.Height));

    /// <summary>Rounds to whole photo pixels, so that cropping never resamples anything.</summary>
    private void SetArea(Rect r)
    {
        var left = Math.Clamp((int)Math.Round(r.Left), 0, _whole.Width - 1);
        var top = Math.Clamp((int)Math.Round(r.Top), 0, _whole.Height - 1);
        var right = Math.Clamp((int)Math.Round(r.Right), left + 1, _whole.Width);
        var bottom = Math.Clamp((int)Math.Round(r.Bottom), top + 1, _whole.Height);
        Area = new Int32Rect(left, top, right - left, bottom - top);
        RaiseChanged();
    }

    private (int X, int Y) HandleAt(Point p, Matrix toScreen)
    {
        var reachX = HandleReach / new Vector(toScreen.M11, toScreen.M12).Length;
        var reachY = HandleReach / new Vector(toScreen.M21, toScreen.M22).Length;
        var frame = ToRect(Area);
        if (!Rect.Inflate(frame, reachX, reachY).Contains(p)) return (0, 0);
        return (Side(p.X, frame.Left, frame.Right, reachX), Side(p.Y, frame.Top, frame.Bottom, reachY));

        // When the frame is tiny both sides are within reach, and the nearer one wins.
        static int Side(double at, double low, double high, double reach)
        {
            var (toLow, toHigh) = (Math.Abs(at - low), Math.Abs(at - high));
            return Math.Min(toLow, toHigh) > reach ? 0 : toLow < toHigh ? -1 : 1;
        }
    }

    public override Cursor CursorAt(Point screen, Matrix toScreen)
    {
        var p = ToPixels(screen, toScreen);
        var (x, y) = HandleAt(p, toScreen);
        if (x == 0 && y == 0)
            return Area != _whole && ToRect(Area).Contains(p) ? Cursors.SizeAll
                : ToRect(_whole).Contains(p) ? Cursors.Cross : Cursors.Arrow;

        // Follow the direction the side really moves on screen, as the photo may be rotated.
        return ResizeCursor.For(toScreen.Transform(new Vector(x, y)));
    }

    private static Rect ToRect(Int32Rect r) => new(r.X, r.Y, r.Width, r.Height);

    private static T Frozen<T>(T item) where T : Freezable
    {
        item.Freeze();
        return item;
    }
}
