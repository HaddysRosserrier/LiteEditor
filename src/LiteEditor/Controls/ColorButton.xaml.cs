using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace LiteEditor.Controls;

/// <summary>
/// Shows a colour and opens a small picker: any colour from a colour area and hue strip, a
/// palette, the user's own colours, a colour code, picking from the canvas, and an opacity.
/// </summary>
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

    // Kept apart from the colour, so that the hue is not lost while the colour is grey, white or black.
    private double _hue, _saturation, _value;
    private bool _fromSpectrum;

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
            button.Click += (_, _) => Pick(KeepOpacity(Color, color));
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

    /// <summary>Raised whenever the picker closes, changed or not.</summary>
    public event EventHandler? PickerClosed;

    public bool IsOpen => Picker.IsOpen;

    /// <summary>
    /// Raised when the user asks to pick a colour from the canvas. Whoever shows the canvas calls the
    /// action with the colour that was clicked.
    /// </summary>
    public static event EventHandler<Action<Color>>? PickFromCanvasRequested;

    /// <summary>A newly chosen colour with the opacity already set, except that an invisible colour becomes solid.</summary>
    public static Color KeepOpacity(Color current, Color chosen) =>
        Color.FromArgb(current.A == 0 ? (byte)255 : current.A, chosen.R, chosen.G, chosen.B);

    /// <summary>The colour button whose picker is open, if any. It has the keyboard to itself.</summary>
    public static ColorButton? Opened { get; private set; }

    public void Open() => OpenButton.IsChecked = true;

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
        MyColors.Color = Color;

        // Leave the code alone while it is being typed.
        if (!HexBox.IsKeyboardFocused) HexBox.Text = $"#{Color.R:X2}{Color.G:X2}{Color.B:X2}";
        var percent = (int)Math.Round(Color.A / 2.55);
        OpacitySlider.Value = percent;
        OpacityText.Text = $"{percent}%";
        if (!_fromSpectrum) (_hue, _saturation, _value) = ToHsv(Color, _hue);
        ShowSpectrum();
        _showing = false;
    }

    private void ShowSpectrum()
    {
        HueLayer.Background = new SolidColorBrush(FromHsv(_hue, 1, 1));
        var (x, y) = (_saturation * Area.ActualWidth, (1 - _value) * Area.ActualHeight);
        foreach (var thumb in new FrameworkElement[] { AreaThumb, AreaThumbInner })
        {
            Canvas.SetLeft(thumb, x - thumb.Width / 2);
            Canvas.SetTop(thumb, y - thumb.Height / 2);
        }
        Canvas.SetLeft(HueThumb, _hue / 360 * HueBar.ActualWidth - HueThumb.Width / 2);
    }

    private void Area_SizeChanged(object sender, SizeChangedEventArgs e) => ShowSpectrum();

    private void Spectrum_MouseDown(object sender, MouseButtonEventArgs e)
    {
        var area = (UIElement)sender;
        area.CaptureMouse();
        PickFromSpectrum(area, e.GetPosition(area));
        e.Handled = true;
    }

    private void Spectrum_MouseMove(object sender, MouseEventArgs e)
    {
        var area = (UIElement)sender;
        if (area.IsMouseCaptured) PickFromSpectrum(area, e.GetPosition(area));
    }

    private void Spectrum_MouseUp(object sender, MouseButtonEventArgs e) => ((UIElement)sender).ReleaseMouseCapture();

    private void PickFromSpectrum(UIElement area, Point p)
    {
        if (area == Area)
        {
            _saturation = Math.Clamp(p.X / Area.ActualWidth, 0, 1);
            _value = 1 - Math.Clamp(p.Y / Area.ActualHeight, 0, 1);
        }
        else
        {
            _hue = Math.Clamp(p.X / HueBar.ActualWidth, 0, 1) * 359.9;
        }
        _fromSpectrum = true;
        Pick(KeepOpacity(Color, FromHsv(_hue, _saturation, _value)));
        _fromSpectrum = false;
        ShowSpectrum(); // also when the colour stays the same, such as a new hue for grey
    }

    internal static (double Hue, double Saturation, double Value) ToHsv(Color c, double hue)
    {
        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
        var max = Math.Max(r, Math.Max(g, b));
        var range = max - Math.Min(r, Math.Min(g, b));
        if (range > 0)
        {
            hue = max == r ? 60 * ((g - b) / range % 6) : max == g ? 60 * ((b - r) / range + 2) : 60 * ((r - g) / range + 4);
            if (hue < 0) hue += 360;
        }
        return (hue, max == 0 ? 0 : range / max, max);
    }

    internal static Color FromHsv(double hue, double saturation, double value)
    {
        var chroma = value * saturation;
        var x = chroma * (1 - Math.Abs(hue / 60 % 2 - 1));
        var (r, g, b) = (int)(hue / 60) switch
        {
            0 => (chroma, x, 0.0),
            1 => (x, chroma, 0.0),
            2 => (0.0, chroma, x),
            3 => (0.0, x, chroma),
            4 => (x, 0.0, chroma),
            _ => (chroma, 0.0, x),
        };
        var m = value - chroma;
        byte Byte(double v) => (byte)Math.Round((v + m) * 255);
        return Color.FromRgb(Byte(r), Byte(g), Byte(b));
    }

    /// <summary>A colour of the user's own is used as it was saved, opacity and all.</summary>
    private void MyColors_Picked(object? sender, Color color) => Pick(color);

    private void Eyedropper_Click(object sender, RoutedEventArgs e)
    {
        Close();
        PickFromCanvasRequested?.Invoke(this, picked =>
        {
            Pick(KeepOpacity(Color, picked));
            if (!_changed) return;
            _changed = false;
            Committed?.Invoke(this, EventArgs.Empty);
        });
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
        PickerClosed?.Invoke(this, EventArgs.Empty);
        if (!_changed) return;
        _changed = false;
        Committed?.Invoke(this, EventArgs.Empty);
    }
}
