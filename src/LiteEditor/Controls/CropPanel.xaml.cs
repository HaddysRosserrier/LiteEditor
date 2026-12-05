using System.Windows;
using System.Windows.Controls;

namespace LiteEditor.Controls;

/// <summary>Side panel for the crop tool.</summary>
public partial class CropPanel : UserControl
{
    private sealed record Shape(string Name, Func<CropTool, double?> Ratio)
    {
        public override string ToString() => Name;
    }

    private static readonly Shape[] Shapes =
    [
        new("Any shape", _ => null),
        new("Same as the photo", t => t.WholeRatio),
        new("Square 1:1", _ => 1),
        new("4:3", _ => 4 / 3.0),
        new("3:2", _ => 3 / 2.0),
        new("16:9", _ => 16 / 9.0),
        new("3:4", _ => 3 / 4.0),
        new("2:3", _ => 2 / 3.0),
        new("4:5", _ => 4 / 5.0),
        new("9:16", _ => 9 / 16.0),
    ];

    private EditorSurface? _surface;
    private CropTool? _tool;

    public CropPanel()
    {
        InitializeComponent();
        RatioBox.ItemsSource = Shapes;
    }

    internal void Show(EditorSurface surface, CropTool tool)
    {
        Release();
        _surface = surface;
        RatioBox.SelectedIndex = 0;
        TrimButton.Visibility = tool.CanTrim ? Visibility.Visible : Visibility.Collapsed;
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
        SizeText.Text = $"{tool.Area.Width} × {tool.Area.Height} px";
        if (tool.Ratio == null) RatioBox.SelectedIndex = 0;
    }

    private void Ratio_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_tool is { } tool && RatioBox.SelectedItem is Shape shape && shape.Ratio(tool) != tool.Ratio)
            tool.Ratio = shape.Ratio(tool);
    }

    private void Ratio_DropDownClosed(object? sender, EventArgs e) => _surface?.Focus();

    private void Whole_Click(object sender, RoutedEventArgs e) => Do(() => _tool?.ShowWhole());
    private void Trim_Click(object sender, RoutedEventArgs e) => Do(() => _tool?.Trim());
    private void Apply_Click(object sender, RoutedEventArgs e) => Do(() => _surface?.CloseTool(apply: true));
    private void Cancel_Click(object sender, RoutedEventArgs e) => Do(() => _surface?.CloseTool(apply: false));

    /// <summary>Gives the keyboard back to the canvas, so Enter, Esc and Space keep their meaning there.</summary>
    private void Do(Action action)
    {
        action();
        _surface?.Focus();
    }
}
