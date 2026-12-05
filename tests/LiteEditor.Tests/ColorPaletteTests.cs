using System.IO;
using System.Windows.Media;
using LiteEditor.Models;

namespace LiteEditor.Tests;

/// <summary>The user's own colours.</summary>
public sealed class ColorPaletteTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "LiteEditorPalette-" + Guid.NewGuid().ToString("N"));

    private string File => Path.Combine(_folder, "palette.json");

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public void It_starts_with_a_few_colours_and_holds_at_most_ten()
    {
        var palette = new ColorPalette(File);
        Assert.Equal(5, palette.Colors.Count);
        Assert.Equal(Colors.Black, palette.Colors[0]);

        Assert.False(palette.Add(Colors.Black)); // already there
        for (byte i = 0; i < 5; i++) Assert.True(palette.Add(Color.FromRgb(i, 100, 200)));
        Assert.True(palette.IsFull);
        Assert.Equal(ColorPalette.MaxColors, palette.Colors.Count);
        Assert.False(palette.Add(Colors.Orange));
        Assert.Equal(ColorPalette.MaxColors, palette.Colors.Count);

        palette.Remove(0);
        Assert.False(palette.IsFull);
        Assert.True(palette.Add(Colors.Orange));
        Assert.Equal(Colors.Orange, palette.Colors[^1]);
    }

    [Fact]
    public void Colours_are_kept_with_their_opacity_for_next_time()
    {
        var palette = new ColorPalette(File);
        var changes = 0;
        palette.Changed += (_, _) => changes++;
        palette.Remove(4);
        palette.Remove(3);
        Assert.True(palette.Add(Color.FromArgb(128, 10, 20, 30)));
        Assert.Equal(3, changes);

        var again = new ColorPalette(File);
        Assert.Equal(palette.Colors, again.Colors);
        Assert.Equal(Color.FromArgb(128, 10, 20, 30), again.Colors[^1]);
        Assert.Contains("#800A141E", System.IO.File.ReadAllText(File));

        // Removing every colour is remembered too.
        while (again.Colors.Count > 0) again.Remove(0);
        Assert.Empty(new ColorPalette(File).Colors);
    }

    [Fact]
    public void A_damaged_file_gives_the_starting_colours_and_bad_entries_are_skipped()
    {
        Directory.CreateDirectory(_folder);
        System.IO.File.WriteAllText(File, "{ not json");
        Assert.Equal(5, new ColorPalette(File).Colors.Count);

        System.IO.File.WriteAllText(File, """["#FF0000", "nonsense", "#ff0000", null, "#12345678", "#00FF00", "#0000FF", "#111111", "#222222", "#333333", "#444444", "#555555", "#666666", "#777777"]""");
        var palette = new ColorPalette(File);
        Assert.Equal(ColorPalette.MaxColors, palette.Colors.Count);
        Assert.Equal(Colors.Red, palette.Colors[0]);
        Assert.Equal(Color.FromArgb(0x12, 0x34, 0x56, 0x78), palette.Colors[1]);
    }

    [Fact]
    public void A_colour_can_be_replaced_in_its_place_and_removed_and_both_are_kept()
    {
        var palette = new ColorPalette(File);
        var changes = 0;
        palette.Changed += (_, _) => changes++;

        Assert.True(palette.Replace(1, Colors.Orange));
        Assert.Equal([Colors.Black, Colors.Orange], palette.Colors.Take(2));
        Assert.Equal(5, palette.Colors.Count);

        // Not twice in the palette, and not past the end.
        Assert.False(palette.Replace(0, Colors.Orange));
        Assert.False(palette.Replace(1, Colors.Orange));
        Assert.False(palette.Replace(5, Colors.Pink));
        Assert.Equal(1, changes);

        palette.Remove(0);
        Assert.Equal(Colors.Orange, palette.Colors[0]);
        Assert.Equal(2, changes);

        var reopened = new ColorPalette(File);
        Assert.Equal(palette.Colors, reopened.Colors);
    }

    [Fact]
    public void Removing_every_colour_is_kept_too()
    {
        var palette = new ColorPalette(File);
        while (palette.Colors.Count > 0) palette.Remove(0);
        Assert.Empty(new ColorPalette(File).Colors);
    }

    [Fact]
    public void Without_a_file_nothing_is_written()
    {
        var palette = new ColorPalette(null);
        Assert.True(palette.Add(Colors.Orange));
        Assert.False(Directory.Exists(_folder));
    }
}
