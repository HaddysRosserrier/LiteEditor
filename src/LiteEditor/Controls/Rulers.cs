using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace LiteEditor.Controls;

/// <summary>Draws the pixel rulers along the top and left of the editor.</summary>
internal static class Rulers
{
    public const double Thickness = 24;

    private const double MinLabelSpacing = 60;
    private const double MinTickSpacing = 5;

    private static readonly Brush Back = Brush(0xFF, 0x1C, 0x1C, 0x1C);
    private static readonly Brush Line = Brush(0xFF, 0x3D, 0x3D, 0x3D);
    private static readonly Brush Tick = Brush(0xFF, 0x7A, 0x7A, 0x7A);
    private static readonly Brush Label = Brush(0xFF, 0xB4, 0xB4, 0xB4);
    private static readonly Brush Span = Brush(0x60, 0x4C, 0xA3, 0xFF);
    private static readonly Brush Marker = Brush(0xFF, 0xFF, 0xFF, 0xFF);
    private static readonly Typeface Font = new("Segoe UI");

    /// <param name="selection">Canvas area to highlight on both rulers, usually the selected photo.</param>
    public static void Draw(DrawingContext dc, Size size, double zoom, Vector pan, Rect? selection, double dpi)
    {
        dc.DrawRectangle(Back, null, new Rect(0, 0, size.Width, Thickness));
        dc.DrawRectangle(Back, null, new Rect(0, 0, Thickness, size.Height));

        dc.PushClip(new RectangleGeometry(new Rect(Thickness, 0, Math.Max(0, size.Width - Thickness), Thickness)));
        DrawScale(dc, size.Width, zoom, pan.X, selection is { } s ? (s.Left, s.Right) : null, dpi);
        dc.Pop();

        // The left ruler is the top one turned a quarter, so its labels read upwards.
        dc.PushClip(new RectangleGeometry(new Rect(0, Thickness, Thickness, Math.Max(0, size.Height - Thickness))));
        dc.PushTransform(new MatrixTransform(0, 1, 1, 0, 0, 0));
        DrawScale(dc, size.Height, zoom, pan.Y, selection is { } v ? (v.Top, v.Bottom) : null, dpi, mirrored: true);
        dc.Pop();
        dc.Pop();

        dc.DrawRectangle(Line, null, new Rect(0, Thickness - 1 / dpi, size.Width, 1 / dpi));
        dc.DrawRectangle(Line, null, new Rect(Thickness - 1 / dpi, 0, 1 / dpi, size.Height));
    }

    /// <summary>Marks the pointer position on both rulers.</summary>
    public static void DrawMarker(DrawingContext dc, Point pointer, double dpi)
    {
        if (pointer.X >= Thickness) dc.DrawRectangle(Marker, null, new Rect(Snap(pointer.X, dpi), 0, 1 / dpi, Thickness));
        if (pointer.Y >= Thickness) dc.DrawRectangle(Marker, null, new Rect(0, Snap(pointer.Y, dpi), Thickness, 1 / dpi));
    }

    /// <summary>A small label beside the pointer, such as the position of a guide being dragged.</summary>
    public static void DrawTip(DrawingContext dc, Point pointer, string text, double dpi)
    {
        var label = Text(text, 12, Brushes.White, dpi);
        var box = new Rect(pointer.X + 14, pointer.Y + 14, label.Width + 12, label.Height + 6);
        dc.DrawRoundedRectangle(Back, null, box, 3, 3);
        dc.DrawText(label, new Point(box.X + 6, box.Y + 3));
    }

    /// <summary>Canvas pixels between labels, and how many parts to divide that into.</summary>
    internal static (double Step, int Parts) ChooseScale(double zoom)
    {
        var wanted = Math.Max(1, MinLabelSpacing / zoom);
        var power = Math.Pow(10, Math.Floor(Math.Log10(wanted) + 1e-9));
        var (lead, divisions) = (wanted / power) switch
        {
            <= 1.000001 => (1, new[] { 10, 5, 2 }),
            <= 2.000001 => (2, new[] { 10, 4, 2 }),
            <= 5.000001 => (5, new[] { 10, 5 }),
            _ => (10, new[] { 10, 5, 2 }),
        };
        var step = lead * power;
        var parts = divisions.FirstOrDefault(p => step / p >= 0.999999 && step / p * zoom >= MinTickSpacing, 1);
        return (step, parts);
    }

    private static void DrawScale(DrawingContext dc, double length, double zoom, double pan,
        (double Start, double End)? span, double dpi, bool mirrored = false)
    {
        if (span is var (start, end))
        {
            var from = Math.Clamp(start * zoom + pan, 0, length);
            var to = Math.Clamp(end * zoom + pan, 0, length);
            if (to > from) dc.DrawRectangle(Span, null, new Rect(from, 0, to - from, Thickness));
        }

        var (step, parts) = ChooseScale(zoom);
        var first = (long)Math.Floor((Thickness - pan) / zoom / step) - 1;
        var last = (long)Math.Ceiling((length - pan) / zoom / step);
        for (var i = first; i <= last; i++)
        {
            for (var part = 0; part < parts; part++)
            {
                var x = Snap((i + part / (double)parts) * step * zoom + pan, dpi);
                var height = part == 0 ? Thickness : part * 2 == parts ? 8 : 5;
                dc.DrawRectangle(part == 0 ? Line : Tick, null, new Rect(x, Thickness - height, 1 / dpi, height));
            }

            var label = Text((i * step).ToString("0", CultureInfo.InvariantCulture), 10, Label, dpi);
            var at = i * step * zoom + pan + 4;
            if (mirrored)
            {
                // Undo the mirroring that the quarter-turn mapping causes, or the digits would be backwards.
                dc.PushTransform(new MatrixTransform(-1, 0, 0, 1, 2 * at + label.Width, 0));
                dc.DrawText(label, new Point(at, 1));
                dc.Pop();
            }
            else
            {
                dc.DrawText(label, new Point(at, 1));
            }
        }
    }

    private static FormattedText Text(string text, double size, Brush brush, double dpi) =>
        new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Font, size, brush, dpi);

    private static double Snap(double value, double dpi) => Math.Round(value * dpi) / dpi;

    private static Brush Brush(byte a, byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        brush.Freeze();
        return brush;
    }
}
