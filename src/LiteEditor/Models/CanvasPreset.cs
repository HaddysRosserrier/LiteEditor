using System.Collections.Immutable;
using System.Windows.Media;

namespace LiteEditor.Models;

/// <summary>
/// A named starting point for a canvas. Built-in presets are only a size; templates saved by the
/// user also hold a background and guides. (Null for both in templates from before that was added.)
/// </summary>
public sealed record CanvasPreset(string Name, int Width, int Height, bool IsCustom = false)
{
    public Color? Background { get; init; }
    public ImmutableList<Guide>? Guides { get; init; }

    public static CanvasPreset FromCanvas(string name, CanvasState state) =>
        new(name, state.Width, state.Height, IsCustom: true) { Background = state.Background, Guides = state.Guides };

    /// <summary>Gives a canvas this size, background and guides. Photos stay where they are.</summary>
    public CanvasState ApplyTo(CanvasState state) => state with
    {
        Width = Width,
        Height = Height,
        Background = Background ?? state.Background,
        Guides = Guides ?? state.Guides,
    };

    public bool HasSizeOf(CanvasState state) => (Width, Height) == (state.Width, state.Height);

    /// <summary>True when a new canvas made from this preset would look just like this one, photos aside.</summary>
    public bool Describes(CanvasState state) => HasSizeOf(state)
        && (Background ?? Colors.White) == state.Background
        && SameGuides(Guides ?? [], state.Guides);

    /// <summary>Compares contents, because the generated equality would compare guide lists by reference.</summary>
    public bool IsSameAs(CanvasPreset other) =>
        (Name, Width, Height, IsCustom, Background) == (other.Name, other.Width, other.Height, other.IsCustom, other.Background)
        && Guides == null == (other.Guides == null)
        && SameGuides(Guides ?? [], other.Guides ?? []);

    // The order in which guides were added makes no difference.
    private static bool SameGuides(ImmutableList<Guide> a, ImmutableList<Guide> b) =>
        a.Count == b.Count && Sorted(a).SequenceEqual(Sorted(b));

    private static IEnumerable<Guide> Sorted(IEnumerable<Guide> guides) =>
        guides.OrderBy(g => g.Vertical).ThenBy(g => g.Position);

    public override string ToString() => $"{Name} ({Width} × {Height})";
}
