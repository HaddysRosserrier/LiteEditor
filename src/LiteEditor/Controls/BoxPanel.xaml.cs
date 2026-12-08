using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using LiteEditor.Models;

namespace LiteEditor.Controls;

/// <summary>Side panel section for text, boxes and speech boxes.</summary>
public partial class BoxPanel : UserControl
{
    private sealed record ShapeOption(string Name, BoxShape Shape)
    {
        public override string ToString() => Name;
    }

    private static readonly ShapeOption[] Shapes =
    [
        new("None", BoxShape.None),
        new("Box", BoxShape.Box),
        new("Rounded", BoxShape.Rounded),
        new("Oval", BoxShape.Oval),
        new("Speech", BoxShape.Speech),
        new("Speech oval", BoxShape.SpeechOval),
        new("Thought", BoxShape.Thought),
        new("Shout", BoxShape.Shout),
        new("Shout box", BoxShape.ShoutBox),
    ];

    private sealed record WarpOption(string Name, TextWarp Warp)
    {
        public override string ToString() => Name;
    }

    private static readonly WarpOption[] Warps =
    [
        new("Straight", TextWarp.None),
        new("Arch", TextWarp.Arch),
        new("Wave", TextWarp.Wave),
        new("Bulge", TextWarp.Bulge),
        new("Slant", TextWarp.Slant),
    ];

    public BoxPanel()
    {
        InitializeComponent();
        ShapeBox.ItemsSource = Shapes;
        WarpBox.ItemsSource = Warps;

        // Listing the installed fonts takes a moment, so wait until they are needed.
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible && FontBox.ItemsSource == null)
                FontBox.ItemsSource = Fonts.SystemFontFamilies.Select(f => f.Source).Order(StringComparer.CurrentCultureIgnoreCase).ToList();
        };
    }

    /// <summary>Raised after a choice, so that the canvas can take the keyboard back.</summary>
    public event EventHandler? Done;

    private IEnumerable<ColorButton> ColorButtons => [TextColorButton, TextColor2Button, FillButton, OutlineButton, TextOutlineButton, ShadowButton];

    public bool IsPickerOpen => ColorButtons.Any(b => b.IsOpen);

    public void ClosePickers()
    {
        foreach (var button in ColorButtons) button.Close();
    }

    /// <summary>Starts typing, replacing the current text if nothing else is clicked first.</summary>
    public void EditText() => Dispatcher.BeginInvoke(() =>
    {
        // Later, because the panel may only just be appearing.
        TextField.Focus();
        TextField.SelectAll();
    }, DispatcherPriority.Input);

    private void Text_LostFocus(object sender, RoutedEventArgs e) => (DataContext as CanvasDocument)?.FinishText();

    private void Color_Committed(object? sender, EventArgs e)
    {
        (DataContext as CanvasDocument)?.Commit();
        Done?.Invoke(this, EventArgs.Empty);
    }

    private void Choice_Made(object? sender, EventArgs e) => Done?.Invoke(this, EventArgs.Empty);
}
