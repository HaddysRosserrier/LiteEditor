using System.Windows;
using System.Windows.Controls;

namespace LiteEditor.Controls;

/// <summary>Side panel for the magic wand.</summary>
public partial class WandPanel : UserControl
{
    private EditorSurface? _surface;
    private WandTool? _tool;

    public WandPanel()
    {
        InitializeComponent();
        ToleranceSlider.Maximum = WandTool.MaxTolerance;
        SoftnessSlider.Maximum = WandTool.MaxSoftness;
    }

    internal void Show(EditorSurface surface, WandTool tool)
    {
        Release();
        _surface = surface;
        ToleranceSlider.Value = tool.Tolerance;
        SoftnessSlider.Value = tool.Softness;
        ConnectedBox.IsChecked = tool.Connected;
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
        ToleranceText.Text = tool.Tolerance.ToString();
        SoftnessText.Text = tool.Softness == 0 ? "Off" : $"{tool.Softness} px";
        RemoveButton.IsEnabled = KeepButton.IsEnabled = tool.HasSelection;
        ClearButton.IsEnabled = tool.HasClicks;
        RestoreButton.IsEnabled = tool.Layer?.Mask != null;
        MessageText.Text = tool.Message ?? (tool.IsBusy ? "Working…" : "");
    }

    private void Setting_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_tool is not { } tool) return;
        if (sender == ToleranceSlider) tool.Tolerance = (int)ToleranceSlider.Value;
        else tool.Softness = (int)SoftnessSlider.Value;
        Update();
    }

    private void Connected_Click(object sender, RoutedEventArgs e) => Do(() =>
    {
        if (_tool != null) _tool.Connected = ConnectedBox.IsChecked == true;
    });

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
