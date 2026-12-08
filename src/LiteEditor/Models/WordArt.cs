using System.Windows.Media;

namespace LiteEditor.Models;

/// <summary>
/// Ready-made looks for text that has to stand out: a fill, an outline and a shadow that contrast
/// with each other, and letters that bend and blend from one colour to another. Each is just settings of a text box, which can be changed afterwards.
/// </summary>
public static class WordArt
{
    public sealed record Style(string Name, Func<BoxLayer, BoxLayer> Apply);

    // Outlines and shadows are in proportion to the text, so that every size looks the same. Only
    // fonts that come with every Windows.
    public static readonly Style[] Styles =
    [
        new("Comic", b => b with
        {
            Font = "Impact",
            TextColor = Color.FromRgb(0xFF, 0xD6, 0x00),
            TextOutline = Colors.Black,
            TextOutlineWidth = Math.Round(b.FontSize * 0.07, 1),
            ShadowColor = Color.FromArgb(200, 0, 0, 0),
            ShadowDistance = Math.Round(b.FontSize * 0.1, 1),
        }),
        new("Outline", b => b with
        {
            Bold = true,
            TextColor = Colors.White,
            TextOutline = Colors.Black,
            TextOutlineWidth = Math.Round(b.FontSize * 0.06, 1),
        }),
        new("Shadow", b => b with
        {
            Bold = true,
            TextColor = Colors.White,
            ShadowColor = Color.FromArgb(190, 0, 0, 0),
            ShadowDistance = Math.Round(b.FontSize * 0.08, 1),
        }),
        new("Pop", b => b with
        {
            Bold = true,
            TextColor = Color.FromRgb(0xE5, 0x39, 0x35),
            TextOutline = Colors.White,
            TextOutlineWidth = Math.Round(b.FontSize * 0.06, 1),
            ShadowColor = Color.FromArgb(220, 0x21, 0x21, 0x21),
            ShadowDistance = Math.Round(b.FontSize * 0.12, 1),
        }),
        new("Sunset arch", b => b with
        {
            Font = "Impact",
            TextColor = Color.FromRgb(0xFF, 0xD6, 0x00),
            TextGradient = true,
            TextColor2 = Color.FromRgb(0xE5, 0x39, 0x35),
            TextOutline = Color.FromRgb(0x3A, 0x0C, 0x5E),
            TextOutlineWidth = Math.Round(b.FontSize * 0.06, 1),
            Warp = TextWarp.Arch,
            WarpAmount = 0.5,
        }),
    ];
}
