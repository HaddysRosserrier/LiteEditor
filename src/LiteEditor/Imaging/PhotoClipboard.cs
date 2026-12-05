using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LiteEditor.Models;

namespace LiteEditor.Imaging;

/// <summary>
/// Copy and paste. Within the app a copied photo or box keeps all its properties;
/// other programs receive it as an ordinary image.
/// </summary>
public static class PhotoClipboard
{
    private static Layer? _copied;
    private static string? _token;
    private static int _pasteCount;

    public static void Copy(Layer layer)
    {
        var token = Guid.NewGuid().ToString();
        Clipboard.SetDataObject(new CopiedPhoto(layer, token), copy: false);
        (_copied, _token, _pasteCount) = (layer, token, 0);
    }

    /// <summary>Hands a copied photo over to Windows so it can still be pasted after the app closes.</summary>
    public static void KeepAfterExit()
    {
        if (_token != null && Clipboard.ContainsData(CopiedPhoto.TokenFormat)) Clipboard.Flush();
    }

    /// <summary>
    /// Returns a <see cref="Layer"/> copied in this app, a string[] of file paths,
    /// a <see cref="LoadedPhoto"/> from another program, or null if there is nothing usable.
    /// </summary>
    public static object? Read(out int pasteCount)
    {
        pasteCount = 0;
        var data = Clipboard.GetDataObject();
        if (data == null) return null;

        if (_copied != null && data.GetDataPresent(CopiedPhoto.TokenFormat)
            && data.GetData(CopiedPhoto.TokenFormat) is MemoryStream stream
            && Encoding.ASCII.GetString(stream.ToArray()).TrimEnd('\0') == _token)
        {
            pasteCount = ++_pasteCount;
            return _copied;
        }

        if (data.GetData(DataFormats.FileDrop) is string[] files) return files;

        return ReadImage(data) is { } image ? new LoadedPhoto("Pasted photo", image) : null;
    }

    /// <summary>Reads image data from the clipboard or from a drag and drop.</summary>
    public static BitmapSource? ReadImage(IDataObject data)
    {
        // PNG first: it is the only common clipboard format with reliable transparency.
        foreach (var format in new[] { "PNG", "image/png" })
        {
            if (!data.GetDataPresent(format) || data.GetData(format) is not Stream png) continue;
            using var buffer = new MemoryStream();
            png.CopyTo(buffer);
            try { return PhotoLoader.Decode(buffer.ToArray()); }
            catch (Exception ex) when (ex is NotSupportedException or FileFormatException) { }
        }

        if (!data.GetDataPresent(DataFormats.Bitmap) || data.GetData(DataFormats.Bitmap) is not BitmapSource bitmap)
            return null;

        // Plain bitmaps often carry an alpha channel full of zeros, so drop it.
        var opaque = new FormatConvertedBitmap(bitmap, PixelFormats.Bgr32, null, 0);
        return PhotoLoader.Materialize(new FormatConvertedBitmap(opaque, PixelFormats.Pbgra32, null, 0));
    }

    /// <summary>Clipboard content that is only rendered if another program asks for it, so copying is instant.</summary>
    internal sealed class CopiedPhoto(Layer layer, string token) : IDataObject
    {
        public const string TokenFormat = "LiteEditor.Photo";

        private static readonly string[] Formats = [TokenFormat, "PNG", DataFormats.Bitmap];
        private BitmapSource? _rendered;

        private BitmapSource Rendered => _rendered ??= CanvasRenderer.RenderLayer(layer);

        public object? GetData(string format, bool autoConvert)
        {
            // A raw stream, because .NET 9 no longer has the serializer behind other custom types.
            if (format == TokenFormat) return new MemoryStream(Encoding.ASCII.GetBytes(token));
            if (format == "PNG") return ToPng();
            if (format == DataFormats.Bitmap) return OnWhite();
            return null;
        }

        private MemoryStream ToPng()
        {
            var stream = new MemoryStream();
            PhotoExporter.Encode(Rendered, new ExportOptions(ExportFormat.Png), stream);
            stream.Position = 0;
            return stream;
        }

        private BitmapSource OnWhite()
        {
            var (w, h) = (Rendered.PixelWidth, Rendered.PixelHeight);
            var flat = new PhotoLayer("", Rendered, new Point(w / 2.0, h / 2.0), new Size(w, h));
            return CanvasRenderer.Render(new CanvasState(w, h, Colors.White, [flat]), 1);
        }

        public object? GetData(string format) => GetData(format, true);
        public object? GetData(Type format) => null;
        public bool GetDataPresent(string format, bool autoConvert) => Formats.Contains(format);
        public bool GetDataPresent(string format) => Formats.Contains(format);
        public bool GetDataPresent(Type format) => false;
        public string[] GetFormats(bool autoConvert) => Formats;
        public string[] GetFormats() => Formats;
        public void SetData(object data) => throw new NotSupportedException();
        public void SetData(string format, object data) => throw new NotSupportedException();
        public void SetData(string format, object data, bool autoConvert) => throw new NotSupportedException();
        public void SetData(Type format, object data) => throw new NotSupportedException();
    }
}
