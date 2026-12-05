using System.Windows;
using System.Windows.Controls;

namespace LiteEditor.Controls;

/// <summary>Side panel for the magic wand.</summary>
public partial class WandPanel : UserControl
{
    private EditorSurface? _surface;
    private WandTool? _tool;
    private bool _showing;

    public WandPanel()
    {
        InitializeComponent();
        ToleranceSlider.Maximum = WandTool.MaxTolerance;
        SoftnessSlider.Maximum = WandTool.MaxSoftness;
        GrowSlider.Maximum = WandTool.MaxGrowBy;
    }

    internal void Show(EditorSurface surface, WandTool tool)
    {
        Release();
        _surface = surface;
        _tool = tool;
        tool.Changed += Tool_Changed;
        Update();
    }

    /// <summary>Lets go of the tool, which can hold a lot of memory.</summary>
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
        // Also when they were changed on the canvas or with the keyboard.
        ToleranceSlider.Value = tool.Tolerance;
        SoftnessSlider.Value = tool.Softness;
        GrowSlider.Value = tool.GrowBy;
        if (BrushPanel.ToSize(BrushSizeSlider.Value) != tool.BrushSize) BrushSizeSlider.Value = BrushPanel.ToSlider(tool.BrushSize);
        ConnectedBox.IsChecked = tool.Connected;
        GradientsBox.IsChecked = tool.FollowGradients;
        WandButton.IsChecked = !tool.Brushing;
        BrushButton.IsChecked = tool.Brushing;
        _showing = false;

        WandSettings.Visibility = tool.Brushing ? Visibility.Collapsed : Visibility.Visible;
        BrushSettings.Visibility = tool.Brushing ? Visibility.Visible : Visibility.Collapsed;
        HintText.Text = tool.Brushing
            ? "Paint over what should be selected. Alt-paint takes away."
            : "Click a colour in the photo to select it. Shift-click adds more, Alt-click takes away. Drag sideways while clicking to change the tolerance.";
        ToleranceText.Text = tool.Tolerance.ToString();
        SoftnessText.Text = tool.Softness == 0 ? "Off" : $"{tool.Softness} px";
        GrowText.Text = $"{tool.GrowBy} px";
        BrushSizeText.Text = $"{tool.BrushSize} px";
        RemoveButton.IsEnabled = KeepButton.IsEnabled = GrowButton.IsEnabled = ShrinkButton.IsEnabled = tool.HasSelection;
        ClearButton.IsEnabled = tool.HasSteps;
        RestoreButton.IsEnabled = tool.Layer?.Mask != null;
        MessageText.Text = tool.Message ?? (tool.IsBusy ? "Working…" : "");
    }

    private void Setting_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_tool is not { } tool || _showing) return;
        if (sender == ToleranceSlider) tool.Tolerance = (int)ToleranceSlider.Value;
        else if (sender == SoftnessSlider) tool.Softness = (int)SoftnessSlider.Value;
        else if (sender == GrowSlider) tool.GrowBy = (int)GrowSlider.Value;
        else if (sender == BrushSizeSlider) tool.BrushSize = BrushPanel.ToSize(BrushSizeSlider.Value);
        Update();
    }

    private void Mode_Click(object sender, RoutedEventArgs e) => Do(() =>
    {
        if (_tool != null) _tool.Brushing = sender == BrushButton;
    });

    private void Connected_Click(object sender, RoutedEventArgs e) => Do(() =>
    {
        if (_tool != null) _tool.Connected = ConnectedBox.IsChecked == true;
    });

    private void Gradients_Click(object sender, RoutedEventArgs e) => Do(() =>
    {
        if (_tool != null) _tool.FollowGradients = GradientsBox.IsChecked == true;
    });

    private void Grow_Click(object sender, RoutedEventArgs e) => Do(() => _tool?.Grow());
    private void Shrink_Click(object sender, RoutedEventArgs e) => Do(() => _tool?.Shrink());
    private void Invert_Click(object sender, RoutedEventArgs e) => Do(() => _tool?.Invert());
    private void Remove_Click(object sender, RoutedEventArgs e) => Do(() => _ = _tool?.CutAsync(keepSelection: false));
    private void Keep_Click(object sender, RoutedEventArgs e) => Do(() => _ = _tool?.CutAsync(keepSelection: true));
    private void Clear_Click(object sender, RoutedEventArgs e) => Do(() => _tool?.ClearSelection());
    private void Restore_Click(object sender, RoutedEventArgs e) => Do(() => _tool?.Restore());
    private void Done_Click(object sender, RoutedEventArgs e) => Do(() => _surface?.CloseTool(apply: true));

    /// <summary>Gives the keyboard back to the canvas, so Delete, Esc and Space keep their meaning there.</summary>
    private void Do(Action action)
    {
        action();
        _surface?.Focus();
    }
}
