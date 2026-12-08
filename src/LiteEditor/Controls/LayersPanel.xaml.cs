using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using LiteEditor.Models;

namespace LiteEditor.Controls;

/// <summary>One line in the list of layers.</summary>
public sealed record LayerRow(Guid Id, string Name, string Icon, string Tip, bool Hidden, bool Selected, bool IsMask);

/// <summary>
/// The layers of the canvas, front first. Click one to select it, and its eye to hide or show it,
/// for instance to compare a canvas with and without a mask layer. Drag one up or down to put it
/// in front of or behind the others.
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

        List.MouseMove += (_, e) =>
        {
            if (_pressed == null) return;
            if (e.LeftButton != MouseButtonState.Pressed) { Cancel(); return; }
            DragTo(e.GetPosition(List));
            if (_dragging) ScrollNear(e);
        };
        List.MouseLeftButtonUp += (_, e) =>
        {
            if (_pressed == null) return;
            DropRow();
            List.ReleaseMouseCapture();
            e.Handled = true;
        };
        List.LostMouseCapture += (_, _) => Cancel();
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
        var selectionChanged = rows.FirstOrDefault(r => r.Selected)?.Id != _rows.FirstOrDefault(r => r.Selected)?.Id;
        _rows = rows;
        List.ItemsSource = rows;
        EmptyText.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        // A layer selected on the canvas may be out of sight in a long list. Once the rows are laid out.
        if (selectionChanged && rows.FindIndex(r => r.Selected) is var index and >= 0)
            Dispatcher.BeginInvoke(() => RowAt(index)?.BringIntoView(), DispatcherPriority.Loaded);
    }

    private static LayerRow ToRow(Layer layer, Guid? selected)
    {
        var (icon, kind) = layer switch
        {
            PhotoLayer => ("", "Photo"),
            BoxLayer { Shape: BoxShape.None } => ("", "Text"),
            BoxLayer { HasTail: true } speech => ("", speech.Kind),
            BoxLayer plain => ("", plain.Kind),
            DrawingLayer { IsMask: true } => ("", "Mask layer: only changes when selected"),
            _ => ("", "Drawing"),
        };
        // A text box is easier to find by what it says.
        var name = layer is BoxLayer { HasText: true } box ? box.Text.Split('\n')[0].Trim() : layer.Name;
        if (name.Length == 0) name = layer.Name;
        var tip = kind + "\nDrag up or down to put it in front of or behind other layers";
        return new LayerRow(layer.Id, name, icon, tip, layer.Hidden, layer.Id == selected, layer is DrawingLayer { IsMask: true });
    }

    private Layer? LayerOf(object sender) =>
        (sender as FrameworkElement)?.DataContext is LayerRow row ? _document?.State.Layers.Find(l => l.Id == row.Id) : null;

    private void Row_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (LayerOf(sender) is { } layer)
        {
            _document!.Select(layer);
            // The list, not the row: selecting rebuilds the rows.
            Press(layer.Id, e.GetPosition(List));
            List.CaptureMouse();
        }
        e.Handled = true;
        Done?.Invoke(this, EventArgs.Empty);
    }

    // ---- Dragging a layer to another place in the order ----

    /// <summary>How far the pointer moves before a press becomes a drag, so a click never moves anything.</summary>
    private const double DragDistance = 4;

    private Guid? _pressed;
    private Point _pressAt;
    private bool _dragging;
    private int? _gap;

    /// <summary>Where a drop would put the layer, as a gap between rows (0 above the first), or null for nowhere.</summary>
    internal int? Gap => _gap;

    internal void Press(Guid id, Point at)
    {
        _pressed = id;
        _pressAt = at;
        _dragging = false;
    }

    internal void DragTo(Point at)
    {
        if (_pressed is not { } id) return;
        if (!_dragging && Math.Abs(at.Y - _pressAt.Y) < DragDistance) return;
        _dragging = true;
        List.Cursor = Cursors.SizeNS;

        // Leaving the list sideways is the way to change your mind.
        var away = at.X < -24 || at.X > List.ActualWidth + 24;
        var gap = GapAt(at.Y);
        ShowGap(!away && Destination(_rows.Count, IndexOf(id), gap) != null ? gap : null);
    }

    internal void DropRow()
    {
        var (id, gap) = (_pressed, _gap);
        Cancel();
        if (id is { } i && gap is { } g && Destination(_rows.Count, IndexOf(i), g) is { } to)
            _document?.MoveLayer(i, to);
    }

    private void Cancel()
    {
        _pressed = null;
        _dragging = false;
        List.Cursor = null;
        ShowGap(null);
    }

    /// <summary>
    /// Where among the layers (0 at the back) the row at <paramref name="from"/> in the list (0 at the
    /// top, which is the front) goes when dropped in <paramref name="gap"/>, or null if it stays put.
    /// </summary>
    internal static int? Destination(int count, int from, int gap)
    {
        if (from < 0 || gap < 0 || gap > count || gap == from || gap == from + 1) return null;
        return count - 1 - (gap > from ? gap - 1 : gap);
    }

    private int IndexOf(Guid id)
    {
        for (var i = 0; i < _rows.Count; i++)
            if (_rows[i].Id == id) return i;
        return -1;
    }

    private FrameworkElement? RowAt(int index) => List.ItemContainerGenerator.ContainerFromIndex(index) as FrameworkElement;

    private double TopOf(FrameworkElement row) => row.TranslatePoint(new Point(), List).Y;

    /// <summary>The gap nearest a height in the list: below every row whose middle is above it.</summary>
    private int GapAt(double y)
    {
        var gap = 0;
        for (var i = 0; i < _rows.Count; i++)
            if (RowAt(i) is { } row && y > TopOf(row) + row.ActualHeight / 2) gap = i + 1;
        return gap;
    }

    private void ShowGap(int? gap)
    {
        _gap = gap;
        double? y = gap switch
        {
            null => null,
            var g when g < _rows.Count && RowAt(g.Value) is { } below => TopOf(below),
            var g when g > 0 && RowAt(g.Value - 1) is { } above => TopOf(above) + above.ActualHeight,
            _ => null,
        };
        DropLine.Visibility = y == null ? Visibility.Collapsed : Visibility.Visible;
        if (y == null) return;
        Canvas.SetTop(DropLine, y.Value - DropLine.Height / 2);
        DropLine.Width = List.ActualWidth;
    }

    /// <summary>Scrolls the list when dragging near its top or bottom, to reach rows out of sight.</summary>
    private void ScrollNear(MouseEventArgs e)
    {
        var y = e.GetPosition(ListScroller).Y;
        if (y < 24) ListScroller.LineUp();
        else if (y > ListScroller.ActualHeight - 24) ListScroller.LineDown();
    }

    private void Eye_Click(object sender, RoutedEventArgs e)
    {
        if (LayerOf(sender) is { } layer) _document!.ToggleHidden(layer);
        Done?.Invoke(this, EventArgs.Empty);
    }

    private void AddMask_Click(object sender, RoutedEventArgs e) => AddMaskRequested?.Invoke(this, EventArgs.Empty);

    private void MergeDown_Click(object sender, RoutedEventArgs e)
    {
        _document?.MergeDown();
        Done?.Invoke(this, EventArgs.Empty);
    }
}
