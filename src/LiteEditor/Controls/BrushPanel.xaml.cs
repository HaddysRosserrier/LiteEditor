using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace LiteEditor.Controls;

/// <summary>Side panel for the brush: paint, smudge and clone.</summary>
public partial class BrushPanel : UserControl
{
    private EditorSurface? _surface;
    private BrushTool? _tool;
    private bool _showing;

    public BrushPanel()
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

    internal void Show(EditorSurface surface, BrushTool tool)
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

    // Even in steps of size, so that small brushes are as easy to pick as large ones.
    internal static double ToSlider(double size) =>
        Math.Log(size / BrushTool.MinSize) / Math.Log(BrushTool.MaxSize / BrushTool.MinSize) * 100;

    internal static double ToSize(double slider) =>
        Math.Round(BrushTool.MinSize * Math.Pow(BrushTool.MaxSize / BrushTool.MinSize, slider / 100));

    private void Update()
    {
        if (_tool is not { } tool) return;
        _showing = true;
        PaintButton.IsChecked = tool.Mode == BrushMode.Paint;
        SmudgeButton.IsChecked = tool.Mode == BrushMode.Smudge;
        CloneButton.IsChecked = tool.Mode == BrushMode.Clone;
        SprayButton.IsChecked = tool.Mode == BrushMode.Spray;
        EraseButton.IsChecked = tool.Mode == BrushMode.Erase;
        ColorBox.Color = tool.Color; // it can also come from the canvas or the palette keys
        Color2Box.Color = tool.Color2;
        GradientBox.IsChecked = tool.Gradient;
        Color2Box.IsEnabled = tool.Gradient;
        if (ToSize(SizeSlider.Value) != tool.Size) SizeSlider.Value = ToSlider(tool.Size);
        SizeText.Text = $"{tool.Size} px";
        PressureSizeBox.IsChecked = tool.PressureSize;
        // The tool keeps how much of the edge fades; people expect it the other way round, as hardness.
        var hardness = 100 - Math.Round(tool.Fade * 100);
        HardnessSlider.Value = hardness;
        HardnessText.Text = $"{hardness}%";
        StrengthSlider.Value = Math.Round(tool.Strength * 100);
        StrengthText.Text = $"{Math.Round(tool.Strength * 100)}%";
        _showing = false;

        ColorPanel.Visibility = tool.UsesColor ? Visibility.Visible : Visibility.Collapsed;
        GradientPanel.Visibility = tool.Mode == BrushMode.Paint ? Visibility.Visible : Visibility.Collapsed;
        StrengthPanel.Visibility = tool.Mode is BrushMode.Smudge or BrushMode.Spray ? Visibility.Visible : Visibility.Collapsed;
        StrengthLabel.Text = tool.Mode == BrushMode.Spray ? "Density" : "Strength";
        StrengthSlider.ToolTip = tool.Mode == BrushMode.Spray ? "How thickly the specks come out" : "How far colours are carried along";
        MessageText.Text = tool.Message ?? tool.Mode switch
        {
            BrushMode.Clone => tool.HasSource ? "Copying from the marked spot." : "Alt-click the spot to copy from.",
            _ => "",
        };
        HelpText.Text = tool.Mode switch
        {
            BrushMode.Paint => Tips.BrushHelp,
            BrushMode.Smudge => "Drag over the canvas to smear colours, like a finger in wet paint.",
            BrushMode.Spray => "Hold the button down to spray specks of colour; the longer you hold still, the thicker it gets. Lower hardness gathers more specks in the middle.",
            BrushMode.Erase => "Drag over paint on the mask to take it away. Hardness softens the edge and pen pressure the size, as when painting. With no mask selected, the top visible mask is erased.",
            _ => "Alt-click a spot to copy from, then paint where it should go. The copy follows the brush; Alt-click again for a new spot.",
        };
    }

    private void Mode_Click(object sender, RoutedEventArgs e)
    {
        if (_tool != null) _tool.Mode = sender == EraseButton ? BrushMode.Erase : sender == SprayButton ? BrushMode.Spray : sender == CloneButton ? BrushMode.Clone : sender == SmudgeButton ? BrushMode.Smudge : BrushMode.Paint;
        _surface?.Focus();
    }

    private void Gradient_Click(object sender, RoutedEventArgs e)
    {
        if (_tool != null) _tool.Gradient = GradientBox.IsChecked == true;
        _surface?.Focus();
    }

    private void PressureSize_Click(object sender, RoutedEventArgs e)
    {
        if (_tool != null) _tool.PressureSize = PressureSizeBox.IsChecked == true;
        _surface?.Focus();
    }

    private void Size_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_tool != null && !_showing) _tool.Size = ToSize(SizeSlider.Value);
    }

    private void Hardness_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_tool != null && !_showing) _tool.Fade = (100 - HardnessSlider.Value) / 100;
    }

    private void Strength_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_tool != null && !_showing) _tool.Strength = StrengthSlider.Value / 100;
    }

    private void Color_Committed(object? sender, EventArgs e) => _surface?.Focus();

    private void Palette_Picked(object? sender, Color e) => _surface?.Focus();

    private void Done_Click(object sender, RoutedEventArgs e) => _surface?.CloseTool(apply: true);
}
