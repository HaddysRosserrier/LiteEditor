using System.IO;
using System.Windows;
using System.Windows.Controls;
using LiteEditor.Imaging;
using LiteEditor.Models;
using Microsoft.Win32;

namespace LiteEditor;

/// <summary>Asks for format, quality, resolution and file name.</summary>
public partial class ExportWindow : Window
{
    // Remembered until the app closes, so exporting several canvases the same way is quick.
    private static ExportFormat _lastFormat = ExportFormat.Png;
    private static int _lastQuality = 100;

    private readonly CanvasState _state;
    private readonly string _name;
    private readonly double _fullDetailScale;

    public ExportWindow(CanvasState state, string name)
    {
        (_state, _name) = (state, name);
        _fullDetailScale = CanvasRenderer.FullDetailScale(state, out var limited);

        InitializeComponent();
        SourceInitialized += (_, _) => App.UseDarkTitleBar(this);

        var shrunk = _fullDetailScale > 1;
        FullDetailTitle.Text = $"Full photo detail: {Describe(_fullDetailScale)}";
        FullDetailText.Text = !shrunk ? "Every photo is already at its original resolution or larger."
            : limited ? "The largest size that is practical. The most shrunken photos lose some detail."
            : "Enlarges the image so that shrunken photos keep all their original detail.";
        var (w, h) = CanvasRenderer.OutputSize(state, _fullDetailScale);
        if (shrunk && (long)w * h > 50_000_000) FullDetailText.Text += " Expect a very large file and a slow save.";
        CanvasSizeTitle.Text = $"Canvas size: {Describe(1)}";
        CanvasSizeText.Text = "Photos shown smaller than their original size lose some detail.";
        CanvasSizeRadio.Visibility = shrunk ? Visibility.Visible : Visibility.Collapsed;

        FormatBox.ItemsSource = ExportFormatInfo.All;
        FormatBox.SelectedItem = ExportFormatInfo.For(_lastFormat);
        QualitySlider.Value = _lastQuality;
        FullDetailRadio.IsChecked = true;
        UpdateChoices();
    }

    public ExportOptions Options =>
        new(Format.Format, CanvasSizeRadio.IsChecked == true ? 1 : _fullDetailScale, (int)QualitySlider.Value);

    public string Path { get; private set; } = "";

    private ExportFormatInfo Format => (ExportFormatInfo)FormatBox.SelectedItem;

    private string Describe(double scale)
    {
        var (w, h) = CanvasRenderer.OutputSize(_state, scale);
        return $"{w} × {h} px";
    }

    private void Format_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateChoices();
    private void Quality_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e) => UpdateChoices();
    private void Resolution_Checked(object sender, RoutedEventArgs e) => UpdateChoices();

    private void UpdateChoices()
    {
        if (FormatBox?.SelectedItem == null || SaveButton == null) return;

        FormatText.Text = Format.Description
            + (Format.Transparency ? "" : " Transparent areas become white.");
        QualityPanel.Visibility = Format.Format == ExportFormat.Jpeg ? Visibility.Visible : Visibility.Collapsed;
        QualityText.Text = $"{QualitySlider.Value:0}";

        var (w, h) = CanvasRenderer.OutputSize(_state, Options.Scale);
        var tooLarge = Math.Max(w, h) > Format.MaxSide;
        ProblemText.Text = $"{Format.Name} files can be at most {Format.MaxSide} pixels on each side. Choose another format.";
        ProblemText.Visibility = tooLarge ? Visibility.Visible : Visibility.Collapsed;
        SaveButton.IsEnabled = !tooLarge;
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        var extensions = Format.Extensions;
        var dialog = new SaveFileDialog
        {
            Title = "Export",
            FileName = _name + extensions[0],
            DefaultExt = extensions[0],
            Filter = $"{Format.Name}|{string.Join(";", extensions.Select(x => "*" + x))}",
        };
        if (dialog.ShowDialog(this) != true) return;

        // If another extension was typed, add the right one so the name matches the contents.
        var path = dialog.FileName;
        if (!extensions.Contains(System.IO.Path.GetExtension(path), StringComparer.OrdinalIgnoreCase))
        {
            path += extensions[0];
            if (File.Exists(path) && MessageBox.Show(this, $"{System.IO.Path.GetFileName(path)} already exists. Replace it?",
                    "Export", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        }

        Path = path;
        (_lastFormat, _lastQuality) = (Format.Format, (int)QualitySlider.Value);
        DialogResult = true;
    }
}
