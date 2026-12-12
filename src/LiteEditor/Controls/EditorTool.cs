using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using LiteEditor.Models;

namespace LiteEditor.Controls;

/// <summary>A tool with a colour, which can be picked from the canvas with Alt-click or I, or from the palette with 1 to 0.</summary>
public interface IColorTool
{
    Color Color { get; set; }

    /// <summary>False while the tool has no use for a colour, and Alt-click means something else.</summary>
    bool UsesColor => true;
}

/// <summary>Something that takes over the mouse. While it is active, the selection is not shown.</summary>
public abstract class EditorTool(CanvasDocument document)
{
    public CanvasDocument Document { get; } = document;

    /// <summary>Raised when the tool looks different, for the editor and the side panel.</summary>
    public event EventHandler? Changed;

    /// <summary>Text to show beside the pointer during a drag.</summary>
    public virtual string? Tip => null;

    /// <summary>False once the tool has nothing left to work on, and the editor then puts it away.</summary>
    public virtual bool IsValid => true;

    /// <summary>A layer that the tool draws itself, so the editor leaves it out.</summary>
    public virtual Layer? OwnLayer => null;

    /// <summary>
    /// Converts the tool's own coordinates to screen positions. The other methods receive this
    /// matrix as <c>toScreen</c>. Canvas coordinates unless a tool says otherwise.
    /// </summary>
    public virtual Matrix ToScreen(Matrix canvasToScreen) => canvasToScreen;

    public abstract void Draw(DrawingContext dc, Matrix toScreen);

    /// <summary>Returns true to start a drag.</summary>
    public abstract bool PointerDown(Point screen, Matrix toScreen, ModifierKeys modifiers, int clickCount);

    public virtual void PointerMove(Point screen, Matrix toScreen, ModifierKeys modifiers) { }

    /// <summary>
    /// Several positions at once, oldest first, such as everything a pen tablet reported since the
    /// last move. Tools that redraw a lot can override it to redraw once for all of them.
    /// </summary>
    public virtual void PointerMoves(IReadOnlyList<Point> screen, Matrix toScreen, ModifierKeys modifiers)
    {
        foreach (var point in screen) PointerMove(point, toScreen, modifiers);
    }

    /// <summary>
    /// How hard a pen pressed when it touched down, from 0 to 1, or null for the mouse or a pen that
    /// does not tell. Set before <see cref="PointerDown"/>.
    /// </summary>
    public float? DownPressure { get; set; }

    /// <summary>
    /// The same as <see cref="PointerMoves(IReadOnlyList{Point}, Matrix, ModifierKeys)"/>, with how hard
    /// a pen pressed at each point, from 0 to 1; null for the mouse. Tools that use pressure override it.
    /// </summary>
    public virtual void PointerMoves(IReadOnlyList<Point> screen, IReadOnlyList<float>? pressures, Matrix toScreen, ModifierKeys modifiers) =>
        PointerMoves(screen, toScreen, modifiers);

    public virtual void PointerUp(bool cancelled) { }

    public abstract Cursor CursorAt(Point screen, Matrix toScreen);

    /// <summary>Draws beside the pointer, such as the outline of a brush. Redrawn whenever the pointer moves.</summary>
    public virtual void DrawPointer(DrawingContext dc, Point screen, Matrix toScreen) { }

    /// <summary>Called once, when the tool is taken up.</summary>
    public virtual void OnStarted() { }

    /// <summary>Called after the document has changed for any reason, including undo.</summary>
    public virtual void OnDocumentEdited() { }

    /// <summary>
    /// Finishes anything the tool is still doing in the background and puts it into the document.
    /// Called before anything else reads or changes the document, such as undo or saving.
    /// </summary>
    public virtual void Flush() { }

    /// <summary>Called once, when the tool is put away.</summary>
    public virtual void Close(bool apply) { }

    protected void RaiseChanged() => Changed?.Invoke(this, EventArgs.Empty);

    protected static Point ToPixels(Point screen, Matrix toScreen)
    {
        toScreen.Invert();
        return toScreen.Transform(screen);
    }

    protected static Point[] Outline(Rect area, Matrix toScreen)
    {
        Point[] corners = [area.TopLeft, area.TopRight, area.BottomRight, area.BottomLeft];
        toScreen.Transform(corners);
        return corners;
    }
}

/// <summary>
/// A tool that works on one photo, in photo pixels. While it is active that photo is drawn by the
/// tool, on top of the others.
/// </summary>
public abstract class PhotoTool(CanvasDocument document, PhotoLayer layer) : EditorTool(document)
{
    private readonly Guid _layerId = layer.Id;

    /// <summary>The photo as it is now, or null once it is gone or no longer selected.</summary>
    public PhotoLayer? Layer => Document.SelectedLayer is PhotoLayer l && l.Id == _layerId ? l : null;

    public override bool IsValid => Layer != null;

    public override Layer? OwnLayer => Layer;

    /// <summary>Photo pixels to screen.</summary>
    public override Matrix ToScreen(Matrix canvasToScreen)
    {
        if (Layer is not { } layer) return canvasToScreen;
        var m = layer.PixelsToCanvas;
        m.Append(canvasToScreen);
        return m;
    }

    public sealed override void Draw(DrawingContext dc, Matrix toScreen)
    {
        if (Layer is { } layer) Draw(dc, layer, toScreen);
    }

    /// <param name="toScreen">Converts photo pixels to screen positions.</param>
    public abstract void Draw(DrawingContext dc, PhotoLayer layer, Matrix toScreen);
}
