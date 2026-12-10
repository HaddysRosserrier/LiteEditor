using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;

namespace LiteEditor.Controls;

/// <summary>Side panel for the fill bucket.</summary>
public partial class BucketPanel : UserControl
{
    private EditorSurface? _surface;
    private BucketTool? _tool;
    private bool _showing;

    public BucketPanel()
    {
        InitializeComponent();
        ToleranceSlider.Maximum = WandTool.MaxTolerance;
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

    internal void Show(EditorSurface surface, BucketTool tool)
    {
        Release();
        (_surface, _tool) = (surface, tool);
        _showing = true;
        ColorBox.Color = tool.Color;
        ToleranceSlider.Value = tool.Tolerance;
        _showing = false;
        tool.Changed += Tool_Changed;
        Update();
    }

    internal void Release()
    {
        if (_tool != null) _tool.Changed -= Tool_Changed;
        _tool = null;
    }

    private void Tool_Changed(object? sender, EventArgs e) => Update();

    private void Update()
    {
        if (_tool is not { } tool) return;
        _showing = true;
        ColorBox.Color = tool.Color; // it can also be picked from the canvas
        Color2Box.Color = tool.Color2;
        GradientBox.IsChecked = tool.Gradient;
        Color2Box.IsEnabled = tool.Gradient;
        _showing = false;
        IntroText.Text = tool.Gradient
            ? "Drag across an area, from where the first colour goes to where the second one goes, to fill it with a gradient: an area closed in by pen lines, a filled area, or part of a photo, a box or the background. Shift keeps the direction straight."
            : ClickHelp;
        ToleranceText.Text = tool.Tolerance.ToString();
        MessageText.Text = tool.Message ?? (tool.IsBusy ? "Working…" : "");
    }

    private const string ClickHelp = "Click to fill: the background, a box, a pen line, a shape closed in by pen lines, or an area of similar colour in a photo. Alt-click, or I, takes a colour from the canvas.";

    private void Gradient_Click(object sender, RoutedEventArgs e)
    {
        if (_tool != null) _tool.Gradient = GradientBox.IsChecked == true;
        _surface?.Focus();
    }

    private void Tolerance_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_tool == null || _showing) return;
        _tool.Tolerance = (int)ToleranceSlider.Value;
        Update();
    }

    private void Color_Committed(object? sender, EventArgs e) => _surface?.Focus();

    private void Palette_Picked(object? sender, System.Windows.Media.Color e) => _surface?.Focus();

    private void Done_Click(object sender, RoutedEventArgs e) => _surface?.CloseTool(apply: true);
}
