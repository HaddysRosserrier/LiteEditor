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
    /// Renders the background and the visible layers through a transform, as premultiplied BGRA
    /// pixels. <paramref name="more"/> can draw on top, in pixel coordinates.
    /// </summary>
    internal static uint[] RenderPixels(CanvasState state, Matrix canvasToPixels, int width, int height, Action<DrawingContext>? more = null)
    {
        var visual = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
        using (var dc = visual.RenderOpen())
        {
            dc.PushTransform(new MatrixTransform(canvasToPixels));
            dc.DrawRectangle(new SolidColorBrush(state.Background), null, state.Bounds);
            foreach (var layer in state.Layers)
                if (!layer.Hidden) DrawLayer(dc, layer, 1);
            dc.Pop();
            more?.Invoke(dc);
        }
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var pixels = new uint[width * height];
        bitmap.CopyPixels(pixels, width * 4, 0);
        return pixels;
    }

    /// <summary>
    /// The colour shown at a point of the canvas, as it would be exported: everything that can be
    /// seen there, mixed together. Null outside the canvas. Renders only that one pixel, so it is
    /// quick enough to follow the mouse.
    /// </summary>
    public static Color? ColorAt(CanvasState state, Point canvasPoint)
    {
        if (!state.Bounds.Contains(canvasPoint)) return null;
        var visual = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
        using (var dc = visual.RenderOpen())
        {
            dc.PushTransform(new TranslateTransform(-Math.Floor(canvasPoint.X), -Math.Floor(canvasPoint.Y)));
            dc.DrawRectangle(new SolidColorBrush(state.Background), null, state.Bounds);
            foreach (var layer in state.Layers)
                if (!layer.Hidden) DrawLayer(dc, layer, 1);
        }
        var target = new RenderTargetBitmap(1, 1, 96, 96, PixelFormats.Pbgra32);
        target.Render(visual);
        var pixel = new uint[1];
        target.CopyPixels(pixel, 4, 0);

        // Stored premultiplied, so the colour is divided by its opacity again.
        var p = pixel[0];
        var a = p >> 24;
        if (a == 0) return Colors.Transparent;
        byte Channel(int shift) => (byte)Math.Min(255, ((p >> shift & 255) * 255 + a / 2) / a);
        return Color.FromArgb((byte)a, Channel(16), Channel(8), Channel(0));
    }

    /// <summary>
    /// Renders just one layer, with its rotation, even when it is hidden: a photo at its original
    /// resolution, a box at canvas size.
    /// </summary>
    public static BitmapSource RenderLayer(Layer layer)
    {
        if (layer is PhotoLayer { QuarterTurns: { } turns } photo) return Turned(photo.Image, turns, photo.MirroredX, photo.MirroredY);

        layer = layer with { Hidden = false };
        var b = layer.Extent;
        if (b.IsEmpty) b = new Rect(0, 0, 1, 1); // an empty mask layer
        var state = new CanvasState(Math.Max(1, (int)Math.Ceiling(b.Width)), Math.Max(1, (int)Math.Ceiling(b.Height)), Colors.Transparent,
            [layer with { Center = layer.Center - (Vector)b.TopLeft }]);
        return Render(state, FullDetailScale(state, out _));
    }

    /// <summary>
    /// Flattens layers, back to front, into one photo that covers everything they draw, at the
    /// resolution of the most detailed photo among them. Null if they draw nothing.
    /// </summary>
    public static PhotoLayer? Merge(string name, IReadOnlyList<Layer> layers)
    {
        var extent = layers.Select(l => l.Extent).Aggregate(Rect.Empty, Rect.Union);
        if (extent.IsEmpty) return null;

        // Whole canvas pixels, so that a photo shown at its own size stays exactly as sharp.
        var left = Math.Floor(extent.Left + 1e-3);
        var top = Math.Floor(extent.Top + 1e-3);
        var width = Math.Max(1, (int)Math.Ceiling(extent.Right - 1e-3 - left));
        var height = Math.Max(1, (int)Math.Ceiling(extent.Bottom - 1e-3 - top));
        var state = new CanvasState(width, height, Colors.Transparent,
            [.. layers.Select(l => l with { Center = l.Center - new Vector(left, top), Hidden = false })]);

        var image = PhotoLoader.Materialize(Render(state, FullDetailScale(state, out _)));
        return new PhotoLayer(name, image, new Point(left + width / 2.0, top + height / 2.0), new Size(width, height));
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
            dc.DrawImage(Turned(layer.Image, turns, layer.MirroredX, layer.MirroredY), new Rect(topLeft, bottomRight));
            return;
        }

        var m = layer.PixelsToCanvas;
        m.Scale(scale, scale);
        dc.PushTransform(new MatrixTransform(m));
        dc.DrawImage(layer.Image, ShownArea(layer));
        dc.Pop();
    }

    /// <summary>Where <see cref="PhotoLayer.Image"/> goes, in the photo pixels of <see cref="PhotoLayer.PixelsToCanvas"/>.</summary>
    public static Rect ShownArea(PhotoLayer layer) => new(layer.Area.X, layer.Area.Y, layer.Area.Width, layer.Area.Height);

    private static BitmapSource Turned(BitmapSource source, int quarterTurns, bool mirroredX = false, bool mirroredY = false)
    {
        if (quarterTurns == 0 && !mirroredX && !mirroredY) return source;
        var transform = new TransformGroup();
        if (mirroredX || mirroredY) transform.Children.Add(new ScaleTransform(mirroredX ? -1 : 1, mirroredY ? -1 : 1));
        transform.Children.Add(new RotateTransform(quarterTurns * 90));
        return PhotoLoader.Materialize(new TransformedBitmap(source, transform));
    }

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
