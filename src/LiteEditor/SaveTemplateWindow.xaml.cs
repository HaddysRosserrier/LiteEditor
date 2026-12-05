using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using LiteEditor.Models;

namespace LiteEditor;

/// <summary>Asks what to call a template and shows what it will contain.</summary>
public partial class SaveTemplateWindow : Window
{
    private readonly PresetLibrary _presets;

    public SaveTemplateWindow(PresetLibrary presets, CanvasState state)
    {
        _presets = presets;
        InitializeComponent();
        SourceInitialized += (_, _) => App.UseDarkTitleBar(this);

        var guides = state.Guides.Count switch { 0 => "no guides", 1 => "1 guide", var n => $"{n} guides" };
        var transparent = state.Background.A == 0;
        ContentsText.Text = $"{state.Width} × {state.Height} px, {guides}, {(transparent ? "transparent background" : "background")}";
        BackgroundSwatch.Background = new SolidColorBrush(state.Background);
        BackgroundSwatch.Visibility = transparent ? Visibility.Collapsed : Visibility.Visible;

        NameBox.MaxLength = PresetLibrary.MaxNameLength;
        CheckName();
    }

    public string TemplateName => NameBox.Text.Trim();

    private void Name_TextChanged(object sender, TextChangedEventArgs e) => CheckName();

    private void CheckName()
    {
        var problem = PresetLibrary.FindNameProblem(NameBox.Text);
        var existing = problem == null ? _presets.FindTemplate(NameBox.Text) : null;
        NoteText.Text = problem
            ?? (existing != null ? $"This replaces your template {existing}." : "It will appear in the size list and under New.");
        SaveButton.Content = existing != null ? "Replace" : "Save";
        SaveButton.IsEnabled = problem == null;
    }

    private void Save_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}
