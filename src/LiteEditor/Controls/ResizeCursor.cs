using System.Windows;
using System.Windows.Input;

namespace LiteEditor.Controls;

internal static class ResizeCursor
{
    /// <summary>The double arrow that best matches a direction on screen.</summary>
    public static Cursor For(Vector direction)
    {
        var eighth = (int)Math.Round(Math.Atan2(direction.Y, direction.X) / (Math.PI / 4));
        return (((eighth % 4) + 4) % 4) switch
        {
            0 => Cursors.SizeWE,
            1 => Cursors.SizeNWSE,
            2 => Cursors.SizeNS,
            _ => Cursors.SizeNESW,
        };
    }
}
