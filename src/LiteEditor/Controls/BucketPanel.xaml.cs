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
        _showing = false;
        ToleranceText.Text = tool.Tolerance.ToString();
        MessageText.Text = tool.Message ?? (tool.IsBusy ? "Working…" : "");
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
