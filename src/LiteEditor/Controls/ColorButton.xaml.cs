using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace LiteEditor.Controls;

/// <summary>Shows a colour and opens a small picker: a palette, a colour code and an opacity.</summary>
public partial class ColorButton : UserControl
{
    private static readonly string[] Colours =
    [
        "#000000", "#404040", "#707070", "#9A9A9A", "#C0C0C0", "#DDDDDD", "#F2F2F2", "#FFFFFF",
        "#E53935", "#FB8C00", "#FDD835", "#43A047", "#00ACC1", "#1E88E5", "#5E35B1", "#D81B60",
        "#FFCDD2", "#FFE0B2", "#FFF59D", "#C8E6C9", "#B2EBF2", "#BBDEFB", "#D1C4E9", "#F8BBD0",
        "#8E1B1B", "#9C4A00", "#8A6D00", "#1B5E20", "#005B66", "#0D3C75", "#311B6B", "#7A0F3C",
    ];

    public static readonly DependencyProperty ColorProperty = DependencyProperty.Register(
        nameof(Color), typeof(Color), typeof(ColorButton),
        new FrameworkPropertyMetadata(Colors.Black, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
            (d, _) => ((ColorButton)d).ShowColor()));

    private bool _showing;
    private bool _changed;

    public ColorButton()
    {
        InitializeComponent();
        foreach (var code in Colours)
        {
            var color = (Color)ColorConverter.ConvertFromString(code);
            var button = new Button
            {
                Style = (Style)FindResource("Swatch"),
                Background = new SolidColorBrush(color),
                Width = 22,
                Height = 22,
                Margin = new Thickness(0, 0, 4, 4),
                ToolTip = code,
            };
            AutomationProperties.SetName(button, code);
            // A colour that was invisible becomes solid; otherwise the chosen opacity stays.
            button.Click += (_, _) => Pick(Color.FromArgb(Color.A == 0 ? (byte)255 : Color.A, color.R, color.G, color.B));
            Palette.Children.Add(button);
        }
        ShowColor();
    }

    public Color Color
    {
        get => (Color)GetValue(ColorProperty);
        set => SetValue(ColorProperty, value);
    }

    /// <summary>Raised when the picker closes after the colour has been changed.</summary>
    public event EventHandler? Committed;

    public bool IsOpen => Picker.IsOpen;

    /// <summary>The colour button whose picker is open, if any. It has the keyboard to itself.</summary>
    public static ColorButton? Opened { get; private set; }

    public void Close() => OpenButton.IsChecked = false;

    private void Pick(Color color)
    {
        if (color == Color) return;
        _changed = true;
        SetCurrentValue(ColorProperty, color);
    }

    private void ShowColor()
    {
        _showing = true;
        Swatch.Background = new SolidColorBrush(Color);

        // Leave the code alone while it is being typed.
        if (!HexBox.IsKeyboardFocused) HexBox.Text = $"#{Color.R:X2}{Color.G:X2}{Color.B:X2}";
        var percent = (int)Math.Round(Color.A / 2.55);
        OpacitySlider.Value = percent;
        OpacityText.Text = $"{percent}%";
        _showing = false;
    }

    private void Hex_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_showing) return;
        var code = HexBox.Text.Trim().TrimStart('#');
        if (code.Length != 6 || !uint.TryParse(code, System.Globalization.NumberStyles.HexNumber, null, out var rgb)) return;
        Pick(Color.FromArgb(Color.A == 0 ? (byte)255 : Color.A, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
    }

    private void Opacity_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_showing) Pick(Color.FromArgb((byte)Math.Round(OpacitySlider.Value * 2.55), Color.R, Color.G, Color.B));
    }

    private void Picker_Opened(object? sender, EventArgs e) => Opened = this;

    private void Picker_Closed(object? sender, EventArgs e)
    {
        if (Opened == this) Opened = null;
        OpenButton.IsChecked = false;
        if (!_changed) return;
        _changed = false;
        Committed?.Invoke(this, EventArgs.Empty);
    }
}
