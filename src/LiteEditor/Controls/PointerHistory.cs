using System.Runtime.InteropServices;
using System.Windows;

namespace LiteEditor.Controls;

/// <summary>
/// Every position the pointer passed through, as Windows recorded it. Windows sends a program only
/// one mouse move for all the movement since it last asked, so while a program is busy drawing, a
/// quick curve would arrive as a few straight pieces. Windows keeps the last 64 positions at the
/// rate the mouse or pen reports them; this hands out the ones that have not been taken yet.
/// </summary>
internal sealed class PointerHistory
{
    private const int Size = 64;
    private const uint UseDisplayPoints = 1;

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseMovePoint
    {
        public int X, Y;
        public uint Time;
        public IntPtr ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X, Y;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int GetMouseMovePointsEx(uint size, ref MouseMovePoint point, [Out] MouseMovePoint[] buffer, int count, uint resolution);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out NativePoint point);

    private readonly MouseMovePoint[] _buffer = new MouseMovePoint[Size];
    private MouseMovePoint? _last;

    /// <summary>Forgets what was taken, so that only positions from now on are handed out.</summary>
    public void Start()
    {
        _last = null;
        Take();
    }

    /// <summary>
    /// The positions since the last call, oldest first, in screen pixels; or null if Windows could
    /// not give them, in which case the position of the mouse event will do.
    /// </summary>
    public List<Point>? Take()
    {
        if (!GetCursorPos(out var cursor)) return null;
        // Windows looks the position up in its record by its lower 16 bits.
        var now = new MouseMovePoint { X = cursor.X & 0xFFFF, Y = cursor.Y & 0xFFFF };
        int count;
        try
        {
            count = GetMouseMovePointsEx((uint)Marshal.SizeOf<MouseMovePoint>(), ref now, _buffer, Size, UseDisplayPoints);
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }
        if (count <= 0) return null;

        // Newest first, back to the last one already taken.
        var taken = new List<Point>();
        for (var i = 0; i < count; i++)
        {
            var p = _buffer[i];
            if (_last is { } last && p.X == last.X && p.Y == last.Y && p.Time == last.Time) break;
            taken.Add(new Point(Signed(p.X), Signed(p.Y)));
            if (_last == null) break; // the first time, only where the pointer is now
        }
        _last = _buffer[0];
        taken.Reverse();
        return taken;
    }

    // Screens left of or above the main one have negative positions, which come back as large numbers.
    private static int Signed(int v) => v > 32767 ? v - 65536 : v;
}
