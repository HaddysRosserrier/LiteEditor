using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;

namespace LiteEditor.Controls;

/// <summary>Side panel for the pen.</summary>
public partial class PenPanel : UserControl
{
    private EditorSurface? _surface;
    private PenTool? _tool;
    private bool _showing;

    public PenPanel()
    {
        InitializeComponent();
        DependencyPropertyDescriptor.FromProperty(ColorButton.ColorProperty, typeof(ColorButton))
            .AddValueChanged(ColorBox, (_, _) =>
            {
                if (_tool != null && !_showing) _tool.Color = ColorBox.Color;
            });
        DependencyPropertyDescriptor.FromProperty(ColorButton.ColorProperty, typeof(ColorButton))
            .AddValueChanged(Color2Box, (_, _) =>
            {
                if (_tool != null && !_showing) _tool.Color2 = Color2Box.Color;
            });
    }

    internal void Show(EditorSurface surface, PenTool tool)
    {
        Release();
        (_surface, _tool) = (surface, tool);
        tool.Changed += Tool_Changed;
        Update();
    }

    internal void Release()
    {
        if (_tool != null) _tool.Changed -= Tool_Changed;
        _tool = null;
    }

    private void Tool_Changed(object? sender, EventArgs e) => Update();

    // The slider is even in steps of size, so that thin lines are as easy to pick as thick ones.
    private static double ToSlider(double width) => Math.Log(width) / Math.Log(PenTool.MaxWidth) * 100;
    private static double ToWidth(double slider) => Math.Round(Math.Pow(PenTool.MaxWidth, slider / 100));

    private void Update()
    {
        if (_tool is not { } tool) return;
        _showing = true;
        ColorBox.Color = tool.Color;
        Color2Box.Color = tool.Color2;
        GradientBox.IsChecked = tool.Gradient;
        Color2Box.IsEnabled = tool.Gradient;
        if (ToWidth(SizeSlider.Value) != tool.Width) SizeSlider.Value = ToSlider(tool.Width);
        SizeText.Text = $"{tool.Width} px";
        DrawButton.IsChecked = !tool.Erasing;
        EraseButton.IsChecked = tool.Erasing;
        _showing = false;
    }

    private void Size_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_tool != null && !_showing) _tool.Width = ToWidth(SizeSlider.Value);
    }

    private void Mode_Click(object sender, RoutedEventArgs e)
    {
        if (_tool != null) _tool.Erasing = sender == EraseButton;
        _surface?.Focus();
    }

    private void Gradient_Click(object sender, RoutedEventArgs e)
    {
        if (_tool != null) _tool.Gradient = GradientBox.IsChecked == true;
        _surface?.Focus();
    }

    private void Color_Committed(object? sender, EventArgs e) => _surface?.Focus();

    private void Palette_Picked(object? sender, System.Windows.Media.Color e) => _surface?.Focus();

    private void Done_Click(object sender, RoutedEventArgs e) => _surface?.CloseTool(apply: true);
}
