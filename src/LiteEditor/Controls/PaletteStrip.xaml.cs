using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using LiteEditor.Models;

namespace LiteEditor.Controls;

/// <summary>
/// The user's own colours as a row of swatches: click one to use it, right-click to remove it, and
/// "+" to add the current colour.
/// </summary>
public partial class PaletteStrip : UserControl
{
    public static readonly DependencyProperty ColorProperty = DependencyProperty.Register(
        nameof(Color), typeof(Color), typeof(PaletteStrip),
        new FrameworkPropertyMetadata(Colors.Black, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
            (d, _) => ((PaletteStrip)d).Build()));

    private ColorPalette? _palette;

    public PaletteStrip()
    {
        InitializeComponent();
        // The palette outlives this control, so it is only listened to while the control is shown.
        Loaded += (_, _) => Watch(ColorPalette.Current);
        Unloaded += (_, _) => Watch(null);
        Build();
    }

    /// <summary>The colour in use: it is marked when it is in the palette, and "+" adds it.</summary>
    public Color Color
    {
        get => (Color)GetValue(ColorProperty);
        set => SetValue(ColorProperty, value);
    }

    /// <summary>Raised after a colour from the palette has been chosen.</summary>
    public event EventHandler<Color>? Picked;

    private ColorPalette Palette => _palette ?? ColorPalette.Current;

    private void Watch(ColorPalette? palette)
    {
        if (_palette != null) _palette.Changed -= Palette_Changed;
        _palette = palette;
        if (palette != null) palette.Changed += Palette_Changed;
        Build();
    }

    private void Palette_Changed(object? sender, EventArgs e) => Build();

    private void Build()
    {
        Swatches.Children.Clear();
        var style = (Style)FindResource("PaletteSwatch");
        var colors = Palette.Colors;
        for (var i = 0; i < colors.Count; i++)
        {
            var (color, index) = (colors[i], i);
            var key = i < 9 ? $"{i + 1}" : i == 9 ? "0" : null;
            var code = ColorPalette.Code(color);
            var current = color == Color;
            var swatch = new Button
            {
                Style = style,
                Background = new SolidColorBrush(color),
                BorderBrush = current ? Brushes.White : (Brush)FindResource("LineBrush"),
                BorderThickness = new Thickness(current ? 2 : 1),
                ToolTip = $"{code}{(key != null ? $" (key {key} while drawing)" : "")}. Click to use it, right-click to remove it.",
            };
            AutomationProperties.SetName(swatch, $"Palette colour {code}");
            swatch.Click += (_, _) =>
            {
                SetCurrentValue(ColorProperty, color);
                Picked?.Invoke(this, color);
            };
            swatch.MouseRightButtonUp += (_, e) =>
            {
                Palette.Remove(index);
                e.Handled = true;
            };
            Swatches.Children.Add(swatch);
        }

        var has = colors.Contains(Color);
        var add = new Button
        {
            Style = style,
            Tag = "Add",
            Background = Brushes.Transparent,
            Content = "+",
            IsEnabled = !Palette.IsFull && !has,
            ToolTip = Palette.IsFull ? $"The palette holds {ColorPalette.MaxColors} colours. Right-click one to remove it."
                : has ? "This colour is already in the palette." : "Add the current colour to the palette",
        };
        ToolTipService.SetShowOnDisabled(add, true);
        AutomationProperties.SetName(add, "Add the current colour to the palette");
        add.Click += (_, _) => Palette.Add(Color);
        Swatches.Children.Add(add);
    }
}
