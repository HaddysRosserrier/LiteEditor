using System.IO;
using System.Windows.Input;

namespace LiteEditor.Tests;

/// <summary>The letter keys for tools, and changing them.</summary>
public sealed class ShortcutsTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "LiteEditorKeys-" + Guid.NewGuid().ToString("N"));

    private string File => Path.Combine(_folder, "shortcuts.json");

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    private Shortcuts With(string json)
    {
        Directory.CreateDirectory(_folder);
        System.IO.File.WriteAllText(File, json);
        return new Shortcuts(File);
    }

    [Fact]
    public void The_left_hand_keys_pick_the_drawing_tools()
    {
        var keys = new Shortcuts(null);
        Assert.Equal(Key.A, keys[Shortcut.Pen]);
        Assert.Equal(Key.S, keys[Shortcut.Erase]);
        Assert.Equal(Key.D, keys[Shortcut.Brush]);
        Assert.Equal(Key.F, keys[Shortcut.Fill]);
        Assert.Equal(Key.Q, keys[Shortcut.Smudge]);
        Assert.Equal(Key.W, keys[Shortcut.Clone]);
        Assert.Equal(Key.V, keys[Shortcut.Speech]);
        Assert.Equal(Shortcut.Wand, keys.Find(Key.E));
        Assert.Null(keys.Find(Key.P));
        Assert.Null(keys.Find(Key.D1)); // numbers are for the palette

        // Every shortcut has a key of its own.
        var all = Enum.GetValues<Shortcut>().Select(s => keys[s]).ToList();
        Assert.Equal(all.Count, all.Distinct().Count());
    }

    [Fact]
    public void A_key_can_be_moved_and_swaps_with_the_shortcut_that_had_it()
    {
        var keys = With("""{ "Pen": "p", "wand": "W" }""");
        Assert.Equal(Key.P, keys[Shortcut.Pen]);
        Assert.Equal(Key.W, keys[Shortcut.Wand]);
        Assert.Equal(Key.E, keys[Shortcut.Clone]); // it had W, and gets the wand's old key
        Assert.Equal("P", keys.Label(Shortcut.Pen));

        keys = With("""{ "Pen": "S" }""");
        Assert.Equal(Key.S, keys[Shortcut.Pen]);
        Assert.Equal(Key.A, keys[Shortcut.Erase]);
    }

    [Fact]
    public void Nonsense_is_ignored_and_a_damaged_file_gives_the_defaults()
    {
        var keys = With("""{ "Pen": "1", "Brush": "XY", "Nothing": "Z", "Fill": "" , "Box": "g" }""");
        Assert.Equal(Key.A, keys[Shortcut.Pen]);
        Assert.Equal(Key.D, keys[Shortcut.Brush]);
        Assert.Equal(Key.F, keys[Shortcut.Fill]);
        Assert.Equal(Key.G, keys[Shortcut.Box]);
        Assert.Null(keys.Find(Key.Z));

        Assert.Equal(Key.A, With("{ not json").Find(Key.A) is { } s ? keys[s] : Key.None);
        Assert.Equal(Key.A, new Shortcuts(Path.Combine(_folder, "missing.json"))[Shortcut.Pen]);
    }

    [Fact]
    public void Tooltips_show_the_keys()
    {
        Assert.Contains("(A)", Tips.Pen);
        Assert.Contains("(S)", Tips.Pen);
        Assert.Contains("(D)", Tips.Brush);
        Assert.Contains("(Shift+R)", Tips.RotateLeft);
        Assert.Contains("(D switches)", Tips.WandBrush);
    }
}
