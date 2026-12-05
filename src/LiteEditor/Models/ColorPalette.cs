using System.IO;
using System.Text.Json;
using System.Windows.Media;
using LiteEditor.Imaging;

namespace LiteEditor.Models;

/// <summary>
/// The user's own colours, at most <see cref="MaxColors"/>, for switching between them quickly.
/// Kept in a small JSON file, so they are there the next time the app starts.
/// </summary>
public sealed class ColorPalette
{
    public const int MaxColors = 10;

    private static readonly Color[] Defaults =
    [
        System.Windows.Media.Colors.Black, System.Windows.Media.Colors.White, Color.FromRgb(0xE5, 0x39, 0x35), Color.FromRgb(0xFD, 0xD8, 0x35), Color.FromRgb(0x1E, 0x88, 0xE5),
    ];

    private readonly string? _path;
    private readonly List<Color> _colors;

    /// <param name="path">Where the colours are kept, or null to keep them only while the app runs.</param>
    public ColorPalette(string? path)
    {
        _path = path;
        _colors = [.. Defaults];
        if (path == null) return;

        // An unreadable file must not stop the app from starting.
        try
        {
            if (!File.Exists(path)) return;
            var codes = JsonSerializer.Deserialize<string[]>(File.ReadAllText(path)) ?? [];
            _colors = [.. codes.Select(Parse).OfType<Color>().Distinct().Take(MaxColors)];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
    }

    /// <summary>The palette that the colour controls show. The main window gives it a file.</summary>
    public static ColorPalette Current { get; set; } = new(null);

    public IReadOnlyList<Color> Colors => _colors;

    public bool IsFull => _colors.Count >= MaxColors;

    public event EventHandler? Changed;

    /// <summary>Adds a colour at the end. Returns false if it is already there or the palette is full.</summary>
    public bool Add(Color color)
    {
        if (IsFull || _colors.Contains(color)) return false;
        _colors.Add(color);
        Save();
        return true;
    }

    /// <summary>
    /// Changes the colour at a place in the palette, keeping its place and number key. Returns false
    /// if nothing changed: the colour is already there, or somewhere else in the palette.
    /// </summary>
    public bool Replace(int index, Color color)
    {
        if (index < 0 || index >= _colors.Count || _colors.Contains(color)) return false;
        _colors[index] = color;
        Save();
        return true;
    }

    public void Remove(int index)
    {
        if (index < 0 || index >= _colors.Count) return;
        _colors.RemoveAt(index);
        Save();
    }

    private void Save()
    {
        Changed?.Invoke(this, EventArgs.Empty);
        if (_path == null) return;
        // Losing the palette is not worth interrupting anyone for.
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            AtomicFile.Write(_path, stream => JsonSerializer.Serialize(stream, _colors.Select(Code).ToArray()));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>#RRGGBB for solid colours, #AARRGGBB otherwise.</summary>
    public static string Code(Color c) => c.A == 255 ? $"#{c.R:X2}{c.G:X2}{c.B:X2}" : $"#{c.A:X2}{c.R:X2}{c.G:X2}{c.B:X2}";

    private static Color? Parse(string? code)
    {
        var hex = code?.Trim().TrimStart('#');
        if (hex is not { Length: 6 or 8 } || !uint.TryParse(hex, System.Globalization.NumberStyles.HexNumber, null, out var v)) return null;
        if (hex.Length == 6) v |= 0xFF000000;
        return Color.FromArgb((byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v);
    }
}
