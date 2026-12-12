using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace LiteEditor.Controls;

/// <summary>
/// Takes a pen on the canvas straight from Windows' pointer messages. Windows only turns a pen
/// touching down into a mouse click once it has made sure the pen is not tapping or being held
/// still for a right-click, which delays the start of every stroke; the pointer messages come at
/// once, with every position the pen reported. Some pen tablets tell Windows they are touch screens,
/// so touch is taken the same way, the first finger only. Elsewhere, and for the pen's barrel
/// button, the pen is left to work as the mouse.
/// </summary>
internal sealed class PenInput
{
    private const int WM_POINTERUPDATE = 0x0245, WM_POINTERDOWN = 0x0246, WM_POINTERUP = 0x0247, WM_POINTERCAPTURECHANGED = 0x024C;
    private const int PT_TOUCH = 2, PT_PEN = 3;
    private const int InContact = 0x0004, SecondButton = 0x0020, Primary = 0x2000;

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X, Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PointerInfo
    {
        public int PointerType;
        public uint PointerId;
        public uint FrameId;
        public int PointerFlags;
        public IntPtr SourceDevice;
        public IntPtr HwndTarget;
        public NativePoint PixelLocation;
        public NativePoint HimetricLocation;
        public NativePoint PixelLocationRaw;
        public NativePoint HimetricLocationRaw;
        public uint Time;
        public uint HistoryCount;
        public int InputData;
        public uint KeyStates;
        public ulong PerformanceCount;
        public int ButtonChangeType;
    }

    private const uint PEN_FLAG_INVERTED = 0x2, PEN_FLAG_ERASER = 0x4;

    [StructLayout(LayoutKind.Sequential)]
    private struct PenInfo
    {
        public PointerInfo Pointer;
        public uint Flags, Mask, Pressure, Rotation;
        public int TiltX, TiltY;
    }

    private const uint PEN_MASK_PRESSURE = 0x1;
    private const int WM_MOUSEMOVE = 0x0200;

    // Mouse messages Windows makes from a pen or touch carry this mark.
    private const long FromPenOrTouch = 0xFF515700, FromPenOrTouchMask = 0xFFFFFF00;

    [DllImport("user32.dll")]
    private static extern bool GetPointerPenInfo(uint pointerId, out PenInfo info);

    [DllImport("user32.dll")]
    private static extern bool GetPointerPenInfoHistory(uint pointerId, ref uint count, [Out] PenInfo[] history);

    [DllImport("user32.dll")]
    private static extern IntPtr GetMessageExtraInfo();

    [DllImport("user32.dll")]
    private static extern uint GetDoubleClickTime();

    [DllImport("user32.dll")]
    private static extern bool GetPointerType(uint pointerId, out int pointerType);

    [DllImport("user32.dll")]
    private static extern bool GetPointerInfo(uint pointerId, out PointerInfo info);

    [DllImport("user32.dll")]
    private static extern bool GetPointerInfoHistory(uint pointerId, ref uint count, [Out] PointerInfo[] history);

    private readonly EditorSurface _surface;
    private HwndSource? _source;
    private uint? _pen; // the pen drawing on the canvas, while it touches it
    private PointerInfo[] _history = new PointerInfo[16];

    // For telling a double tap, as a double-click.
    private uint _lastDownTime;
    private Point _lastDown;

    public PenInput(EditorSurface surface)
    {
        _surface = surface;
        surface.Loaded += (_, _) => Attach();
        surface.Unloaded += (_, _) => Detach();
    }

    private void Attach()
    {
        Detach();
        _source = PresentationSource.FromVisual(_surface) as HwndSource;
        _source?.AddHook(Hook);
    }

    private void Detach()
    {
        _source?.RemoveHook(Hook);
        _source = null;
    }

    private IntPtr Hook(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == WM_MOUSEMOVE)
        {
            // The mouse itself moved, not a pen standing in for it: show its pointer again.
            if (_surface.PenIsNear && (GetMessageExtraInfo().ToInt64() & FromPenOrTouchMask) != FromPenOrTouch) _surface.PenLeft();
            return IntPtr.Zero;
        }
        if (message is not (WM_POINTERDOWN or WM_POINTERUPDATE or WM_POINTERUP or WM_POINTERCAPTURECHANGED)) return IntPtr.Zero;
        var id = (uint)((long)wParam & 0xFFFF);
        var flags = (int)(((long)wParam >> 16) & 0xFFFF);
        try
        {
            // A pen over the window draws without a pointer of its own, like on paper.
            if (message == WM_POINTERUPDATE && _pen == null && GetPointerType(id, out var hovering) && hovering == PT_PEN)
                _surface.PenNear();

            switch (message)
            {
                case WM_POINTERDOWN when _pen == null:
                    // Some pen tablets tell Windows they are touch screens. For touch, only the first finger draws.
                    if (!GetPointerType(id, out var type) || (flags & SecondButton) != 0
                        || !(type == PT_PEN || (type == PT_TOUCH && (flags & Primary) != 0)))
                        return IntPtr.Zero;
                    if (!GetPointerInfo(id, out var down)) return IntPtr.Zero;
                    var at = ToSurface(down.PixelLocation);
                    if (!IsOnCanvas(at)) return IntPtr.Zero;
                    _pen = id;
                    _isPen = type == PT_PEN;
                    if (_isPen) _surface.PenNear();
                    var penInfo = _isPen && GetPointerPenInfo(id, out var pressed) ? pressed : (PenInfo?)null;
                    // The pen turned over, or its eraser button held: the tool's eraser for this stroke.
                    var eraserEnd = penInfo is { } info && (info.Flags & (PEN_FLAG_INVERTED | PEN_FLAG_ERASER)) != 0;
                    _surface.PenDown(at, ClickCount(down.Time, at), penInfo is { } p ? PressureOf(p) : null, eraserEnd);
                    handled = true;
                    break;

                case WM_POINTERUPDATE when _pen == id:
                    handled = true;
                    if ((flags & InContact) == 0) break;
                    MovedTo(id);
                    break;

                case WM_POINTERUP when _pen == id:
                    MovedTo(id);
                    _pen = null;
                    _surface.PenUp(cancelled: false);
                    handled = true;
                    break;

                case WM_POINTERCAPTURECHANGED when _pen == id:
                    _pen = null;
                    _surface.PenUp(cancelled: false);
                    handled = true;
                    break;
            }
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            // Before Windows 8: the pen works as the mouse.
            Detach();
        }
        return IntPtr.Zero;
    }

    private bool _isPen; // the pointer drawing is a pen, which can tell how hard it presses
    private PenInfo[] _penHistory = new PenInfo[16];

    /// <summary>How hard the pen presses, from 0 to 1, or null if it does not tell. Windows gives 0 to 1024.</summary>
    private static float? PressureOf(in PenInfo pen) => (pen.Mask & PEN_MASK_PRESSURE) != 0 ? Math.Clamp(pen.Pressure / 1024f, 0, 1) : null;

    /// <summary>Hands the surface every position since the last message, with the pen's pressure at each.</summary>
    private void MovedTo(uint id)
    {
        if (_isPen && PenPositions(id) is { } pen) _surface.PenMoves(pen.Points, pen.Pressures);
        else _surface.PenMoves(Positions(id));
    }

    /// <summary>The pen's positions and pressures since the last message, oldest first; null if it does not tell its pressure.</summary>
    private (List<Point> Points, List<float> Pressures)? PenPositions(uint id)
    {
        if (!GetPointerPenInfo(id, out var now) || PressureOf(now) == null) return null;
        var count = Math.Max(1, now.Pointer.HistoryCount);
        if (_penHistory.Length < count) _penHistory = new PenInfo[count];
        var (points, pressures) = (new List<Point>(), new List<float>());
        if (count > 1 && GetPointerPenInfoHistory(id, ref count, _penHistory))
            for (var i = (int)count - 1; i >= 0; i--) // newest first
            {
                points.Add(ToSurface(_penHistory[i].Pointer.PixelLocation));
                pressures.Add(PressureOf(_penHistory[i]) ?? PressureOf(now)!.Value);
            }
        else
        {
            points.Add(ToSurface(now.Pointer.PixelLocation));
            pressures.Add(PressureOf(now)!.Value);
        }
        return (points, pressures);
    }

    /// <summary>Every position since the last message, oldest first.</summary>
    private List<Point> Positions(uint id)
    {
        var points = new List<Point>();
        if (!GetPointerInfo(id, out var now)) return points;
        var count = Math.Max(1, now.HistoryCount);
        if (_history.Length < count) _history = new PointerInfo[count];
        if (count > 1 && GetPointerInfoHistory(id, ref count, _history))
            for (var i = (int)count - 1; i >= 0; i--) points.Add(ToSurface(_history[i].PixelLocation)); // newest first
        else
            points.Add(ToSurface(now.PixelLocation));
        return points;
    }

    private Point ToSurface(NativePoint p) => _surface.PointFromScreen(new Point(p.X, p.Y));

    /// <summary>On the canvas itself, not on something lying over it.</summary>
    private bool IsOnCanvas(Point at)
    {
        if (at.X < 0 || at.Y < 0 || at.X >= _surface.ActualWidth || at.Y >= _surface.ActualHeight) return false;
        if (_source?.RootVisual is not UIElement root) return false;
        var hit = root.InputHitTest(_surface.TranslatePoint(at, root)) as DependencyObject;
        for (; hit != null; hit = VisualTreeHelper.GetParent(hit))
            if (hit == _surface) return true;
        return false;
    }

    private int ClickCount(uint time, Point at)
    {
        var twice = time - _lastDownTime <= GetDoubleClickTime()
            && (at - _lastDown).Length <= 6;
        (_lastDownTime, _lastDown) = twice ? (0u, at) : (time, at);
        return twice ? 2 : 1;
    }
}
