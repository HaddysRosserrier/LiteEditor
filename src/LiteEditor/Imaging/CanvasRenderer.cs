using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LiteEditor.Models;

namespace LiteEditor.Imaging;

/// <summary>Renders a canvas to a bitmap, always sampling from the original photo pixels.</summary>
public static class CanvasRenderer
{
    private const double MaxOutputSide = 16000;
    private const double MaxOutputPixels = 120_000_000;

    /// <summary>
    /// The output scale at which no photo loses resolution: 1 when every photo is shown at its
    /// original size or larger, more when photos were shrunk to fit. Limited to a size that
    /// fits comfortably in memory.
    /// </summary>
    public static double FullDetailScale(CanvasState state, out bool limited)
    {
        var wanted = 1.0;
        foreach (var l in state.Layers.OfType<PhotoLayer>())
            wanted = Math.Max(wanted, Math.Max(l.Area.Width / l.Size.Width, l.Area.Height / l.Size.Height));

        // Cropping can leave a rounding error, which must not count as a shrunken photo.
        if (wanted < 1 + 1e-9) wanted = 1;

        var cap = Math.Max(1, Math.Min(
            MaxOutputSide / Math.Max(state.Width, state.Height),
            Math.Sqrt(MaxOutputPixels / ((double)state.Width * state.Height))));

        limited = wanted > cap;
        return Math.Min(wanted, cap);
    }

    public static (int Width, int Height) OutputSize(CanvasState state, double scale) =>
        (Math.Max(1, (int)Math.Round(state.Width * scale)), Math.Max(1, (int)Math.Round(state.Height * scale)));

    /// <summary>Renders at <paramref name="scale"/> output pixels per canvas pixel. Works on any thread.</summary>
    public static BitmapSource Render(CanvasState state, double scale, bool opaque = false)
    {
        var (width, height) = OutputSize(state, scale);
        var visual = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);

        using (var dc = visual.RenderOpen())
        {
            var area = new Rect(0, 0, width, height);
            if (opaque) dc.DrawRectangle(Brushes.White, null, area);
            dc.DrawRectangle(new SolidColorBrush(state.Background), null, area);
            foreach (var layer in state.Layers)
                if (!layer.Hidden) DrawLayer(dc, layer, scale);
        }

        var target = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        target.Render(visual);
        target.Freeze();
        return target;
    }

    /// <summary>
    /// Renders just one layer, with its rotation, even when it is hidden: a photo at its original
    /// resolution, a box at canvas size.
    /// </summary>
    public static BitmapSource RenderLayer(Layer layer)
    {
        if (layer is PhotoLayer { QuarterTurns: { } turns } photo) return Turned(photo.Image, turns);

        layer = layer with { Hidden = false };
        var b = layer.Extent;
        if (b.IsEmpty) b = new Rect(0, 0, 1, 1); // an empty mask layer
        var state = new CanvasState(Math.Max(1, (int)Math.Ceiling(b.Width)), Math.Max(1, (int)Math.Ceiling(b.Height)), Colors.Transparent,
            [layer with { Center = layer.Center - (Vector)b.TopLeft }]);
        return Render(state, FullDetailScale(state, out _));
    }

    /// <summary>Draws a layer at <paramref name="scale"/> output pixels per canvas pixel, hidden or not.</summary>
    internal static void DrawLayer(DrawingContext dc, Layer layer, double scale)
    {
        if (layer is PhotoLayer photo)
        {
            DrawPhoto(dc, photo, scale);
            return;
        }
        dc.PushTransform(new ScaleTransform(scale, scale));
        ((IDrawnLayer)layer).Draw(dc);
        dc.Pop();
    }

    private static void DrawPhoto(DrawingContext dc, PhotoLayer layer, double scale)
    {
        if (layer.QuarterTurns is { } turns)
        {
            // Quarter turns only rearrange pixels. Snapping to whole output pixels then keeps
            // a photo at its original size exactly as it was, and gives clean edges otherwise.
            var b = layer.Bounds;
            var topLeft = new Point(Math.Round(b.Left * scale), Math.Round(b.Top * scale));
            var bottomRight = new Point(
                Math.Max(topLeft.X + 1, Math.Round(b.Right * scale)),
                Math.Max(topLeft.Y + 1, Math.Round(b.Bottom * scale)));
            dc.DrawImage(Turned(layer.Image, turns), new Rect(topLeft, bottomRight));
            return;
        }

        var m = layer.RotationMatrix;
        m.Scale(scale, scale);
        dc.PushTransform(new MatrixTransform(m));
        dc.DrawImage(layer.Image, layer.LocalRect);
        dc.Pop();
    }

    private static BitmapSource Turned(BitmapSource source, int quarterTurns) => quarterTurns == 0
        ? source
        : PhotoLoader.Materialize(new TransformedBitmap(source, new RotateTransform(quarterTurns * 90)));

    /// <summary>
    /// Runs rendering work off the UI thread. WPF attaches a dispatcher to any thread that renders,
    /// so this uses a thread of its own and shuts that dispatcher down afterwards.
    /// </summary>
    public static Task RunInBackground(Action work)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                work();
                done.SetResult();
            }
            catch (Exception ex)
            {
                done.SetException(ex);
            }
            finally
            {
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        }) { IsBackground = true, Name = "Render" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task;
    }
}
