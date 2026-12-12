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
        if (message is not (WM_POINTERDOWN or WM_POINTERUPDATE or WM_POINTERUP or WM_POINTERCAPTURECHANGED)) return IntPtr.Zero;
        var id = (uint)((long)wParam & 0xFFFF);
        var flags = (int)(((long)wParam >> 16) & 0xFFFF);
        try
        {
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
                    _surface.PenDown(at, ClickCount(down.Time, at));
                    handled = true;
                    break;

                case WM_POINTERUPDATE when _pen == id:
                    handled = true;
                    if ((flags & InContact) == 0) break;
                    _surface.PenMoves(Positions(id));
                    break;

                case WM_POINTERUP when _pen == id:
                    _surface.PenMoves(Positions(id));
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
