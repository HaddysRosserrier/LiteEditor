using System.Collections.Immutable;
using System.Windows;
using System.Windows.Media;

namespace LiteEditor.Models;

/// <summary>
/// Everything that makes up a canvas. Immutable, so undo is just a list of earlier states and
/// an export can run in the background while editing continues.
/// Layers are ordered back to front.
/// </summary>
public sealed record CanvasState(int Width, int Height, Color Background, ImmutableList<Layer> Layers)
{
    public const int MaxSide = 16000;

    public ImmutableList<Guide> Guides { get; init; } = [];

    public Rect Bounds => new(0, 0, Width, Height);

    public static CanvasState Blank(int width, int height) => new(width, height, Colors.White, []);
}
