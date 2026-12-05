using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using LiteEditor.Models;

namespace LiteEditor.Controls;

/// <summary>One line in the list of layers.</summary>
public sealed record LayerRow(Guid Id, string Name, string Icon, string Tip, bool Hidden, bool Selected, bool IsMask);

/// <summary>
/// The layers of the canvas, front first. Click one to select it, and its eye to hide or show it,
/// for instance to compare a canvas with and without a mask layer.
/// </summary>
public partial class LayersPanel : UserControl
{
    private CanvasDocument? _document;
    private IReadOnlyList<LayerRow> _rows = [];

    public LayersPanel()
    {
        InitializeComponent();
        DataContextChanged += (_, e) =>
        {
            if (_document != null) PropertyChangedEventManager.RemoveHandler(_document, Document_Changed, "");
            _document = e.NewValue as CanvasDocument;
            if (_document != null) PropertyChangedEventManager.AddHandler(_document, Document_Changed, "");
            Update();
        };
    }

    /// <summary>Raised when the user asks for a new mask layer.</summary>
    public event EventHandler? AddMaskRequested;

    /// <summary>Raised after a click, so the keyboard can go back to the canvas.</summary>
    public event EventHandler? Done;

    private void Document_Changed(object? sender, PropertyChangedEventArgs e) => Update();

    internal IReadOnlyList<LayerRow> Rows => _rows;

    private void Update()
    {
        var rows = _document == null ? [] : _document.State.Layers.Reverse().Select(l => ToRow(l, _document.SelectedLayer?.Id)).ToList();

        // The document changes on every step of a drag, but the list hardly ever does.
        if (rows.SequenceEqual(_rows)) return;
        _rows = rows;
        List.ItemsSource = rows;
        EmptyText.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static LayerRow ToRow(Layer layer, Guid? selected)
    {
        var (icon, kind) = layer switch
        {
            PhotoLayer => ("", "Photo"),
            BoxLayer { Shape: BoxShape.None } => ("", "Text"),
            BoxLayer { HasTail: true } => ("", "Speech box"),
            BoxLayer => ("", "Box"),
            DrawingLayer { IsMask: true } => ("", "Mask layer: only changes when selected"),
            _ => ("", "Drawing"),
        };
        // A text box is easier to find by what it says.
        var name = layer is BoxLayer { HasText: true } box ? box.Text.Split('\n')[0].Trim() : layer.Name;
        if (name.Length == 0) name = layer.Name;
        return new LayerRow(layer.Id, name, icon, kind, layer.Hidden, layer.Id == selected, layer is DrawingLayer { IsMask: true });
    }

    private Layer? LayerOf(object sender) =>
        (sender as FrameworkElement)?.DataContext is LayerRow row ? _document?.State.Layers.Find(l => l.Id == row.Id) : null;

    private void Row_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (LayerOf(sender) is { } layer) _document!.Select(layer);
        e.Handled = true;
        Done?.Invoke(this, EventArgs.Empty);
    }

    private void Eye_Click(object sender, RoutedEventArgs e)
    {
        if (LayerOf(sender) is { } layer) _document!.ToggleHidden(layer);
        Done?.Invoke(this, EventArgs.Empty);
    }

    private void AddMask_Click(object sender, RoutedEventArgs e) => AddMaskRequested?.Invoke(this, EventArgs.Empty);
}
