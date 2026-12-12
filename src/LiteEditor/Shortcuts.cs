using System.IO;
using System.Text.Json;
using System.Windows.Input;

namespace LiteEditor;

/// <summary>What a single letter key does.</summary>
public enum Shortcut { Pen, Erase, Brush, Fill, Smudge, Clone, Wand, Crop, Text, Box, Speech, Mask, Hide, Rotate, PickColor, Mirror, Spray }

/// <summary>
/// The letter keys that pick tools and add things, all in one place. To change one, change it in
/// <see cref="Defaults"/>, or give it another letter in shortcuts.json in the settings folder,
/// such as <c>{ "Pen": "P" }</c>. A letter that another shortcut had is swapped with it, so no two
/// shortcuts ever share a key. Tooltips and hints show whatever the keys are.
/// </summary>
public sealed class Shortcuts
{
    private static readonly (Shortcut Shortcut, Key Key)[] Defaults =
    [
        (Shortcut.Pen, Key.A),
        (Shortcut.Erase, Key.S),
        (Shortcut.Brush, Key.D),
        (Shortcut.Fill, Key.F),
        (Shortcut.Smudge, Key.Q),
        (Shortcut.Clone, Key.W),
        (Shortcut.Spray, Key.G),
        (Shortcut.Wand, Key.E),
        (Shortcut.Speech, Key.V),
        (Shortcut.Text, Key.T),
        (Shortcut.Box, Key.B),
        (Shortcut.Crop, Key.C),
        (Shortcut.Mask, Key.M),
        (Shortcut.Hide, Key.H),
        (Shortcut.Rotate, Key.R), // Shift turns the other way
        (Shortcut.PickColor, Key.I),
        (Shortcut.Mirror, Key.X), // Shift mirrors top to bottom
    ];

    private readonly Dictionary<Shortcut, Key> _keys = Defaults.ToDictionary(d => d.Shortcut, d => d.Key);

    /// <param name="path">A file of changes to the defaults, or null for the defaults alone.</param>
    public Shortcuts(string? path)
    {
        if (path == null) return;

        // A missing or unreadable file leaves the defaults, and must not stop the app from starting.
        try
        {
            if (!File.Exists(path)) return;
            var changes = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path)) ?? [];
            foreach (var (name, letter) in changes)
            {
                if (!Enum.TryParse<Shortcut>(name, ignoreCase: true, out var shortcut)
                    || letter is not { Length: 1 } || !char.IsAsciiLetter(letter[0])) continue;
                Assign(shortcut, Key.A + (char.ToUpperInvariant(letter[0]) - 'A'));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
    }

    /// <summary>The shortcuts the app uses. The main window gives it a file.</summary>
    public static Shortcuts Current { get; set; } = new(null);

    public Key this[Shortcut shortcut] => _keys[shortcut];

    /// <summary>The shortcut for a key pressed without Ctrl, Alt or Shift, if it has one.</summary>
    public Shortcut? Find(Key key)
    {
        foreach (var (shortcut, k) in _keys)
            if (k == key) return shortcut;
        return null;
    }

    /// <summary>The key as it is written on the keyboard, such as "A".</summary>
    public string Label(Shortcut shortcut) => _keys[shortcut].ToString();

    private void Assign(Shortcut shortcut, Key key)
    {
        if (Find(key) is { } other && other != shortcut) _keys[other] = _keys[shortcut];
        _keys[shortcut] = key;
    }
}

/// <summary>Tooltips and hints that mention a shortcut, for use in XAML as <c>{x:Static local:Tips.Pen}</c>.</summary>
public static class Tips
{
    private static string K(Shortcut s) => Shortcuts.Current.Label(s);

    public static string Text => $"Add a text box ({K(Shortcut.Text)})";
    public static string Box => $"Add a box ({K(Shortcut.Box)})";
    public static string Speech => $"Add a speech box ({K(Shortcut.Speech)})";
    public static string Pen => $"Pen: draw freehand ({K(Shortcut.Pen)}), or erase lines ({K(Shortcut.Erase)})";
    public static string Fill => $"Fill bucket ({K(Shortcut.Fill)})";
    public static string Brush => $"Brush: paint with a soft or sharp edge ({K(Shortcut.Brush)})";
    public static string Smudge => $"Smudge: smear colours ({K(Shortcut.Smudge)})";
    public static string Clone => $"Clone: paint copies of another spot ({K(Shortcut.Clone)})";
    public static string Spray => $"Spray: specks of colour, like a spray can ({K(Shortcut.Spray)})";
    public static string RotateLeft => $"Rotate left 90° (Shift+{K(Shortcut.Rotate)})";
    public static string RotateRight => $"Rotate right 90° ({K(Shortcut.Rotate)})";
    public static string Crop => $"Crop photo ({K(Shortcut.Crop)})";
    public static string MirrorH => $"Mirror left to right ({K(Shortcut.Mirror)})";
    public static string MirrorV => $"Mirror top to bottom (Shift+{K(Shortcut.Mirror)})";
    public static string WordArt => "Word art: text with an outline and a shadow, to stand out";
    public static string MergeDown =>
        "Merge down (Ctrl+M): flatten the selected layer into the one under it, so that they move together. " +
        "Text, boxes and lines in them can no longer be changed on their own afterwards.";
    public static string Wand => $"Magic wand: cut out areas by colour ({K(Shortcut.Wand)})";
    public static string AddMask => $"Add a mask layer: draw and fill on it without changing anything underneath ({K(Shortcut.Mask)})";
    public static string Hide => $"Hide ({K(Shortcut.Hide)})";
    public static string Show => $"Show ({K(Shortcut.Hide)})";
    public static string PenDraw => $"Draw lines ({K(Shortcut.Pen)})";
    public static string PenErase => $"Rub out pen lines the eraser passes over. {K(Shortcut.Erase)} or the pen's eraser end swaps between drawing and erasing, in the brush too";
    public static string WandClick => $"Click a colour to select it ({K(Shortcut.Brush)} switches)";
    public static string WandBrush => $"Paint the selection by hand ({K(Shortcut.Brush)} switches)";
    public static string BrushPaint => $"Paint with a colour ({K(Shortcut.Brush)})";
    public static string BrushSmudge => $"Smear colours along the stroke ({K(Shortcut.Smudge)})";
    public static string BrushClone => $"Paint copies of another spot ({K(Shortcut.Clone)})";
    public static string BrushSpray => $"Spray specks of colour; hold still to spray more ({K(Shortcut.Spray)})";

    public static string PenHelp =>
        $"Draw on the canvas. Hold Shift for a straight line, and Alt-click (or press {K(Shortcut.PickColor)}) to take a colour from the canvas. " +
        "Lines go into the drawing or mask layer selected under Layers. Otherwise everything you draw before pressing Done becomes a new drawing, " +
        "which you can then move, resize and rotate. To fill a closed shape, use the fill bucket.";

    public static string BrushHelp =>
        $"Paint on the canvas. Alt-click (or press {K(Shortcut.PickColor)}) takes a colour from the canvas, and 1 to 0 pick colours from the palette. " +
        "Lower hardness softens the edge of the brush.";

    public static string MaskHelp =>
        $"Draw on it with the pen ({K(Shortcut.Pen)}), the brush ({K(Shortcut.Brush)}) and the bucket ({K(Shortcut.Fill)}), while it is selected. " +
        $"The layers underneath never change. Click its eye below, or press {K(Shortcut.Hide)}, to compare with and without it.";
}
