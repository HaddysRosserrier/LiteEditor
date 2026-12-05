using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using LiteEditor.Models;

namespace LiteEditor.Controls;

/// <summary>
/// The user's own colours as a row of swatches: click one to use it, its × to remove it, right-click
/// to replace it with the current colour, and "+" to add the current colour.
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

    /// <summary>
    /// The colour box this strip belongs to, if any. When the current colour is already in the palette,
    /// "+" opens it to choose a new colour, which is added when it closes.
    /// </summary>
    public ColorButton? Picker
    {
        get => _picker;
        set
        {
            _picker = value;
            Build();
        }
    }

    private ColorButton? _picker;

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
        var badge = (Style)FindResource("RemoveBadge");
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
                ToolTip = $"{code}{(key != null ? $" (key {key} while drawing)" : "")}. Click to use it. " +
                          "Right-click to replace it with the current colour, or × to remove it.",
                ContextMenu = MenuFor(index, color),
            };
            AutomationProperties.SetName(swatch, $"Palette colour {code}");
            swatch.Click += (_, _) =>
            {
                SetCurrentValue(ColorProperty, color);
                Picked?.Invoke(this, color);
            };

            var remove = new Button { Style = badge, ToolTip = "Remove from the palette" };
            AutomationProperties.SetName(remove, $"Remove {code} from the palette");
            remove.Click += (_, _) => Palette.Remove(index);

            var cell = new Grid { Margin = new Thickness(0, 0, 4, 4), Children = { swatch, remove } };
            cell.MouseEnter += (_, _) => remove.Visibility = Visibility.Visible;
            cell.MouseLeave += (_, _) => remove.Visibility = Visibility.Collapsed;
            Swatches.Children.Add(cell);
        }

        var has = colors.Contains(Color);
        var add = new Button
        {
            Style = style,
            Tag = "Add",
            Background = Brushes.Transparent,
            Content = "+",
            IsEnabled = !Palette.IsFull && (!has || Picker != null),
            Margin = new Thickness(0, 0, 4, 4),
            ToolTip = Palette.IsFull ? $"The palette holds {ColorPalette.MaxColors} colours. Remove one with its ×, or right-click one to replace it."
                : !has ? "Add the current colour to the palette"
                : Picker != null ? "Choose a new colour to add to the palette"
                : "This colour is already in the palette. Choose a new colour above, then click + to add it.",
        };
        ToolTipService.SetShowOnDisabled(add, true);
        AutomationProperties.SetName(add, "Add a colour to the palette");
        add.Click += (_, _) => Add();
        Swatches.Children.Add(add);
    }

    private void Add()
    {
        if (Palette.Add(Color) || Picker is not { } picker || Palette.IsFull) return;

        // The current colour is already in the palette, so choose another one to add.
        var before = picker.Color;
        void Closed(object? sender, EventArgs e)
        {
            picker.PickerClosed -= Closed;
            if (picker.Color != before) Palette.Add(picker.Color);
        }
        picker.PickerClosed += Closed;
        picker.Open();
    }

    private ContextMenu MenuFor(int index, Color color)
    {
        var menu = new ContextMenu { Placement = PlacementMode.Bottom };

        // Shows the colour it would become.
        var replace = new MenuItem
        {
            Header = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children =
                {
                    new Border
                    {
                        Width = 12, Height = 12, CornerRadius = new CornerRadius(2), Margin = new Thickness(0, 0, 8, 0),
                        Background = new SolidColorBrush(Color), BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1),
                    },
                    new TextBlock { Text = "Replace with the current colour" },
                },
            },
            // Not if it would be the same, or appear twice.
            IsEnabled = !Palette.Colors.Contains(Color),
        };
        replace.Click += (_, _) => Palette.Replace(index, Color);

        var remove = new MenuItem { Header = new TextBlock { Text = "Remove" } };
        remove.Click += (_, _) => Palette.Remove(index);

        menu.Items.Add(replace);
        menu.Items.Add(remove);
        return menu;
    }
}
