using System.Collections.Immutable;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LiteEditor.Imaging;

namespace LiteEditor.Models;

/// <summary>
/// A photo placed on a canvas. The source pixels are never modified: moving, scaling and
/// rotating only change the placement, so repeated edits do not degrade the photo. Cropping and
/// cutting out are kept separately in <see cref="Cutout"/>.
/// </summary>
/// <param name="Source">The whole photo. Use <see cref="Image"/> to show it.</param>
/// <param name="Center">The centre of the part that is shown.</param>
/// <param name="Size">The size of the part that is shown.</param>
public sealed record PhotoLayer(string Name, BitmapSource Source, Point Center, Size Size, double Rotation = 0)
    : Layer(Name, Center, Size, Rotation)
{
    /// <summary>The photo file this came from, if there is one, so saving a canvas can store it unchanged.</summary>
    public byte[]? Original { get; init; }

    /// <summary>The part of the photo that is shown, or null for all of it.</summary>
    public PhotoCutout? Cutout { get; init; }

    /// <summary>Lighter or darker, from -100 to 100; 0 leaves the photo as it is.</summary>
    public int Brightness { get; init; }

    /// <summary>More or less difference between light and dark, from -100 to 100; 0 leaves the photo as it is.</summary>
    public int Contrast { get; init; }

    public bool IsAdjusted => Brightness != 0 || Contrast != 0;

    public static int ClampAdjustment(int value) => Math.Clamp(value, -100, 100);

    /// <summary>The photo as shown, with its crop, cut-out, brightness and contrast applied.</summary>
    public BitmapSource Image
    {
        get
        {
            var image = Cutout?.Image ?? Source;
            return IsAdjusted ? PhotoAdjustment.Adjusted(image, Brightness, Contrast) : image;
        }
    }

    public Int32Rect WholeArea => new(0, 0, Source.PixelWidth, Source.PixelHeight);

    /// <summary>The crop, in photo pixels.</summary>
    public Int32Rect Area => Cutout?.Area ?? WholeArea;

    public PhotoMask? Mask => Cutout?.Mask;

    public ImmutableList<PhotoPaint> Paints => Cutout?.Paints ?? [];

    /// <summary>Converts photo pixels to canvas positions, including pixels outside the crop.</summary>
    public Matrix PixelsToCanvas
    {
        get
        {
            var m = Matrix.Identity;
            m.Translate(-(Area.X + Area.Width / 2.0), -(Area.Y + Area.Height / 2.0));
            m.Scale(Size.Width / Area.Width, Size.Height / Area.Height);
            ApplyMirror(ref m);
            m.Rotate(Rotation);
            m.Translate(Center.X, Center.Y);
            return m;
        }
    }

    /// <summary>Changes the crop and mask. The pixels that stay visible do not move or change size.</summary>
    public PhotoLayer WithCutout(Int32Rect area, PhotoMask? mask)
    {
        var cutout = area == WholeArea && mask == null && Paints.IsEmpty ? null : new PhotoCutout(Source, area, mask, Paints);
        if (area == Area) return this with { Cutout = cutout };
        return this with
        {
            Cutout = cutout,
            Center = PixelsToCanvas.Transform(new Point(area.X + area.Width / 2.0, area.Y + area.Height / 2.0)),
            Size = new Size(area.Width * (Size.Width / Area.Width), area.Height * (Size.Height / Area.Height)),
        };
    }

    public PhotoLayer WithPaint(PhotoPaint paint) =>
        this with { Cutout = new PhotoCutout(Source, Area, Mask, Paints.Add(paint)) };

    public override bool Contains(Point canvasPoint)
    {
        var m = RotationMatrix;
        m.Invert();
        if (!LocalRect.Contains(m.Transform(canvasPoint))) return false;
        if (Mask == null) return true;

        var pixels = PixelsToCanvas;
        pixels.Invert();
        var p = pixels.Transform(canvasPoint);
        return Mask.IsVisible((int)Math.Floor(p.X), (int)Math.Floor(p.Y));
    }
}
