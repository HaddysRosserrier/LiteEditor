using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using LiteEditor.Controls;
using LiteEditor.Imaging;
using LiteEditor.Models;
using Microsoft.Win32;

namespace LiteEditor;

public partial class MainWindow : Window
{
    private readonly SemaphoreSlim _writeLock = new(1);
    private int _writesPending;
    private bool _closeConfirmed;

    public MainWindow()
    {
        InitializeComponent();
        DataContext = Workspace;
        PresetBox.ItemsSource = Presets.All;
        Workspace.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(Workspace.Active)) return;
            UpdateView();
            // Once it has been laid out, because a new tab does not have its full width yet.
            Dispatcher.BeginInvoke(() => { if (Active != null) Tabs.ScrollIntoView(Active); }, DispatcherPriority.Loaded);
        };
        SourceInitialized += (_, _) =>
        {
            App.UseDarkTitleBar(this);
            App.DrawWithPenAtOnce(this);
        };
        ColorButton.PickFromCanvasRequested += (_, picked) => PickColor(picked);
        Surface.PickingChanged += (_, _) =>
        {
            if (Surface.IsPickingColor) Workspace.Status = PickingHint;
            else if (Workspace.Status == PickingHint) Workspace.Status = "";
        };
        Loaded += (_, _) =>
        {
            Surface.Focus();
            UpdateView();
        };
    }

    private const string PickingHint = "Click the canvas to pick a colour. Esc cancels.";

    internal Workspace Workspace { get; } = new();

    /// <summary>The next click on the canvas picks a colour for whatever asked.</summary>
    private void PickColor(Action<Color> picked)
    {
        if (Active == null) return;
        Surface.PickColor(picked);
    }

    internal PresetLibrary Presets { get; } = new(Path.Combine(App.DataFolder, "sizes.json"));

    /// <summary>The letter keys for tools. Set before anything shows them.</summary>
    internal Shortcuts Keys { get; } = Shortcuts.Current = new(Path.Combine(App.DataFolder, "shortcuts.json"));

    /// <summary>The user's own colours, shown by every colour control.</summary>
    internal ColorPalette Palette { get; } = ColorPalette.Current = new(Path.Combine(App.DataFolder, "palette.json"));

    private CanvasDocument? Active => Workspace.Active;

    // ---- Opening and adding photos ----

    private void New_Click(object sender, RoutedEventArgs e) => NewCanvas();
    private void Surface_NewCanvasRequested(object? sender, EventArgs e) => NewCanvas();

    private void NewCanvas() => NewCanvas(null);

    private void NewCanvas(CanvasPreset? preset)
    {
        Workspace.NewCanvas(preset);
        Workspace.Status = "";
    }

    private void NewFrom_Click(object sender, RoutedEventArgs e) => CreateNewMenu().IsOpen = true;

    internal ContextMenu CreateNewMenu()
    {
        var menu = new ContextMenu { PlacementTarget = NewFromButton, Placement = PlacementMode.Bottom };
        foreach (var preset in Presets.All)
        {
            if (preset.IsCustom && menu.Items.Count > 0 && menu.Items[^1] is MenuItem { Tag: CanvasPreset { IsCustom: false } })
                menu.Items.Add(new Separator());

            // A TextBlock, because plain text would treat an underscore in the name as a shortcut key.
            var item = new MenuItem { Header = new TextBlock { Text = preset.ToString() }, Tag = preset };
            item.Click += (_, _) => NewCanvas(preset);
            menu.Items.Add(item);
        }
        return menu;
    }

    /// <summary>Without a canvas, the empty tab strip is part of "anywhere" to double-click.</summary>
    private void TabStrip_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2 && Active == null) NewCanvas();
    }

    private async void Open_Click(object sender, RoutedEventArgs e)
    {
        var filter = $"Photos and canvases|{PhotoLoader.Patterns};*{CanvasFile.Extension}|{CanvasFile.Filter}|All files|*.*";
        if (PickFiles("Open", filter) is { } files) await OpenFilesAsync(files);
    }

    private async void AddPhotos_Click(object sender, RoutedEventArgs e)
    {
        if (Active is { } document
            && PickFiles("Add photos to this canvas", $"Photos|{PhotoLoader.Patterns}|All files|*.*") is { } files)
            await AddPhotosAsync(document, files);
    }

    private string[]? PickFiles(string title, string filter)
    {
        var dialog = new OpenFileDialog { Title = title, Filter = filter, Multiselect = true };
        return dialog.ShowDialog(this) == true ? dialog.FileNames : null;
    }

    /// <summary>Opens saved canvases, and photos directly on a canvas of their own size.</summary>
    internal async Task OpenFilesAsync(string[] files)
    {
        // Collected first, because the files are loaded on another thread.
        var alreadyOpen = Workspace.Documents.Where(d => d.FilePath != null)
            .ToDictionary(d => d.FilePath!, StringComparer.OrdinalIgnoreCase);
        var documents = await LoadAsync(files, file =>
            !CanvasFile.IsCanvasFile(file) ? CanvasDocument.FromPhoto(PhotoLoader.Load(file))
            : alreadyOpen.GetValueOrDefault(Path.GetFullPath(file)) ?? CanvasFile.Load(file));

        foreach (var document in documents)
        {
            // A canvas that is already open is brought to the front, not opened twice.
            var open = document.FilePath == null ? null : Workspace.FindByPath(document.FilePath);
            if (open != null) Workspace.Active = open;
            else Workspace.Open(document);
        }
    }

    /// <summary>Adds photos to a canvas. Saved canvases among the files open in their own tabs.</summary>
    internal async Task AddPhotosAsync(CanvasDocument document, string[] files, Point? at = null)
    {
        var canvases = files.Where(CanvasFile.IsCanvasFile).ToArray();
        document.AddPhotos(await LoadAsync(files.Except(canvases).ToArray(), PhotoLoader.Load), at);
        if (canvases.Length > 0) await OpenFilesAsync(canvases);
    }

    private async Task<List<T>> LoadAsync<T>(string[] files, Func<string, T> load)
    {
        var loaded = new List<T>();
        if (files.Length == 0) return loaded;

        Workspace.Status = files.Length == 1 ? $"Opening {Path.GetFileName(files[0])}…" : $"Opening {files.Length} files…";
        var problems = new List<string>();
        foreach (var file in files)
        {
            try
            {
                loaded.Add(await Task.Run(() => load(file)));
            }
            catch (Exception ex)
            {
                var reason = ex is NotSupportedException or FileFormatException
                    ? "it is damaged, or not an image type this computer can read"
                    : ex.Message;
                problems.Add($"{Path.GetFileName(file)}: {reason}");
            }
        }

        Workspace.Status = "";
        if (problems.Count > 0) ShowProblem("Some files could not be opened.\n\n" + string.Join("\n", problems));
        return loaded;
    }

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        var usable = e.Data.GetDataPresent(DataFormats.FileDrop) || e.Data.GetDataPresent(DataFormats.Bitmap);
        e.Effects = usable ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    /// <summary>Dropping on a canvas adds to it; dropping anywhere else opens the photos directly.</summary>
    private async void Window_Drop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        FinishEditing();
        var document = Active;
        var at = Surface.ToCanvas(e.GetPosition(Surface));
        var onCanvas = document != null && document.State.Bounds.Contains(at);

        if (e.Data.GetData(DataFormats.FileDrop) is string[] files)
        {
            if (onCanvas) await AddPhotosAsync(document!, files, at);
            else await OpenFilesAsync(files);
        }
        else if (PhotoClipboard.ReadImage(e.Data) is { } image)
        {
            var photo = new LoadedPhoto("Dropped photo", image);
            if (onCanvas) document!.AddPhotos([photo], at);
            else Workspace.OpenPhoto(photo);
        }
    }

    // ---- Copy and paste ----

    private void Copy_Click(object sender, RoutedEventArgs e) => Copy();
    private async void Paste_Click(object sender, RoutedEventArgs e) => await PasteAsync();

    internal bool Copy()
    {
        if (Active is not { HasLayers: true } document) return false;
        try
        {
            if (document.Target is { } photo)
            {
                PhotoClipboard.Copy(photo);
                Workspace.Status = photo switch
                {
                    BoxLayer => "Box copied.",
                    DrawingLayer { IsMask: true } => "Mask layer copied.",
                    DrawingLayer => "Drawing copied.",
                    _ => "Photo copied.",
                };
            }
            else
            {
                PhotoClipboard.Copy(Flatten(document));
                Workspace.Status = "Whole canvas copied.";
            }
            return true;
        }
        catch (Exception ex) when (ex is COMException or OutOfMemoryException)
        {
            Workspace.Status = "Could not copy: " + ex.Message;
            return false;
        }
    }

    private static PhotoLayer Flatten(CanvasDocument document)
    {
        var state = document.State;
        var image = CanvasRenderer.Render(state, CanvasRenderer.FullDetailScale(state, out _));
        return new PhotoLayer(document.Name, image,
            new Point(state.Width / 2.0, state.Height / 2.0), new Size(state.Width, state.Height));
    }

    internal async Task PasteAsync()
    {
        object? content;
        int pasteCount;
        try
        {
            content = PhotoClipboard.Read(out pasteCount);
        }
        catch (Exception ex) when (ex is COMException or OutOfMemoryException or NotSupportedException)
        {
            Workspace.Status = "Could not paste: " + ex.Message;
            return;
        }

        Workspace.Status = "";
        switch (content)
        {
            case Layer layer when Active is { } document:
                document.PasteLayer(layer, pasteCount);
                break;
            case Layer layer:
                Workspace.OpenPhoto(new LoadedPhoto(layer.Name, CanvasRenderer.RenderLayer(layer)));
                break;
            case string[] files when Active is { } document:
                await AddPhotosAsync(document, files);
                break;
            case string[] files:
                await OpenFilesAsync(files);
                break;
            case LoadedPhoto photo when Active is { } document:
                document.AddPhotos([photo]);
                break;
            case LoadedPhoto photo:
                Workspace.OpenPhoto(photo);
                break;
            default:
                Workspace.Status = "There is no photo on the clipboard.";
                break;
        }
    }

    // ---- Editing ----

    private void Undo_Click(object sender, RoutedEventArgs e) => Undo();
    private void Redo_Click(object sender, RoutedEventArgs e) => Active?.Redo();
    private void RotateLeft_Click(object sender, RoutedEventArgs e) => Active?.RotateQuarter(clockwise: false);
    private void RotateRight_Click(object sender, RoutedEventArgs e) => Active?.RotateQuarter(clockwise: true);
    private void MirrorH_Click(object sender, RoutedEventArgs e) => Active?.Mirror(vertically: false);
    private void MirrorV_Click(object sender, RoutedEventArgs e) => Active?.Mirror(vertically: true);

    private void WordArt_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = WordArtButton, Placement = PlacementMode.Bottom };
        var plain = new MenuItem { Header = new TextBlock { Text = "Plain text" } };
        plain.Click += (_, _) => AddBox(BoxShape.None);
        menu.Items.Add(plain);
        menu.Items.Add(new Separator());
        foreach (var style in WordArt.Styles)
        {
            var item = new MenuItem { Header = new Image { Source = WordArtPreview(style), Height = 30, Stretch = Stretch.Uniform } };
            AutomationProperties.SetName(item, $"{style.Name} word art");
            item.Click += (_, _) => AddBox(BoxShape.None, style: style.Apply);
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    /// <summary>The name of a word art style, written in that style, the way the canvas draws it.</summary>
    private static DrawingImage WordArtPreview(WordArt.Style style)
    {
        var text = style.Apply(new BoxLayer("", new Point(), new Size(200, 40)) { Text = style.Name, FontSize = 26, Shape = BoxShape.None }).FitToText();
        var drawing = new DrawingGroup();
        using (var dc = drawing.Open()) text.Draw(dc);
        var image = new DrawingImage(drawing);
        image.Freeze();
        return image;
    }
    private void Forward_Click(object sender, RoutedEventArgs e) => Active?.Reorder(1);
    private void Backward_Click(object sender, RoutedEventArgs e) => Active?.Reorder(-1);
    private void Delete_Click(object sender, RoutedEventArgs e) => Active?.DeleteTarget();
    /// <summary>After picking something in the side panel, shortcut keys should work on the canvas again.</summary>
    private void PanelChoice_Done(object? sender, EventArgs e) => Surface.Focus();

    private void Text_Click(object sender, RoutedEventArgs e) => AddBox(BoxShape.None);
    private void Box_Click(object sender, RoutedEventArgs e) => AddBox(BoxShape.Box);
    private void Speech_Click(object sender, RoutedEventArgs e) => AddBox(BoxShape.Speech);

    private void SpeechMore_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = SpeechMoreButton, Placement = PlacementMode.Bottom };
        foreach (var (name, shape, dashed) in new[]
        {
            ("Speech", BoxShape.Speech, false),
            ("Speech oval", BoxShape.SpeechOval, false),
            ("Thought", BoxShape.Thought, false),
            ("Shout", BoxShape.Shout, false),
            ("Shout box", BoxShape.ShoutBox, false),
            ("Whisper", BoxShape.Speech, true),
        })
        {
            var item = new MenuItem
            {
                Header = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Children =
                    {
                        new Image { Source = BubblePreview(shape, dashed), Width = 30, Height = 22, Margin = new Thickness(0, 0, 10, 0) },
                        new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center },
                    },
                },
            };
            item.Click += (_, _) => AddBox(shape, dashed);
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    /// <summary>A small picture of a kind of speech bubble, drawn the way the canvas draws it.</summary>
    private static DrawingImage BubblePreview(BoxShape shape, bool dashed)
    {
        var bubble = new BoxLayer("", new Point(15, 9), new Size(26, 15))
        {
            Shape = shape,
            Dashed = dashed,
            Fill = Colors.Transparent,
            Outline = Color.FromRgb(0xED, 0xED, 0xED),
            OutlineWidth = 1.3,
            Tail = shape == BoxShape.Thought ? new Vector(-0.3, 1.05) : new Vector(-0.25, 0.85),
        };
        var drawing = new DrawingGroup();
        using (var dc = drawing.Open()) bubble.Draw(dc);
        var image = new DrawingImage(drawing);
        image.Freeze();
        return image;
    }
    private void Surface_EditTextRequested(object? sender, EventArgs e) => BoxPanel.EditText();

    internal void AddBox(BoxShape shape, bool dashed = false, Func<BoxLayer, BoxLayer>? style = null)
    {
        if (Active is not { } document) return;
        Surface.CloseTool(apply: true);
        document.AddBox(shape, dashed, style);
        // A plain box is often used without text, so there the keyboard stays with the canvas.
        if (shape != BoxShape.Box) BoxPanel.EditText();
    }

    private void Pen_Click(object sender, RoutedEventArgs e) => TogglePen(erasing: false);
    private void Bucket_Click(object sender, RoutedEventArgs e) => ToggleBucket();

    /// <summary>Picks up the pen to draw or to erase, switches it to the other, or puts it away if it is already doing that.</summary>
    internal void TogglePen(bool erasing)
    {
        if (Surface.Tool is PenTool pen)
        {
            if (pen.Erasing == erasing) Surface.CloseTool(apply: true);
            else pen.Erasing = erasing;
            return;
        }
        ToggleCanvasTool<PenTool>(d => new PenTool(d) { Erasing = erasing });
    }

    /// <summary>
    /// Swaps the open tool between drawing and its eraser: the brush's for the brush, the pen's for the
    /// pen. With neither open, picks up the pen's eraser.
    /// </summary>
    internal void ToggleEraser()
    {
        switch (Surface.Tool)
        {
            case BrushTool brush:
                brush.ToggleErasing();
                break;
            case PenTool pen:
                pen.Erasing = !pen.Erasing;
                break;
            default:
                TogglePen(erasing: true);
                break;
        }
    }

    private void Brush_Click(object sender, RoutedEventArgs e) => ToggleBrush(BrushMode.Paint);
    private void Smudge_Click(object sender, RoutedEventArgs e) => ToggleBrush(BrushMode.Smudge);
    private void Clone_Click(object sender, RoutedEventArgs e) => ToggleBrush(BrushMode.Clone);
    private void Spray_Click(object sender, RoutedEventArgs e) => ToggleBrush(BrushMode.Spray);

    /// <summary>Opens the brush in a mode, switches it to that mode, or puts it away if it is already in it.</summary>
    internal void ToggleBrush(BrushMode mode)
    {
        if (Surface.Tool is BrushTool open)
        {
            if (open.Mode == mode) Surface.CloseTool(apply: true);
            else open.Mode = mode;
            return;
        }
        Surface.CloseTool(apply: true);
        if (Active is not { } document) return;
        var tool = new BrushTool(document, mode);
        tool.Changed += (_, _) => UpdateToolButtons();
        Surface.StartTool(tool);
    }

    private void LayersPanel_AddMaskRequested(object? sender, EventArgs e) => AddMask();

    /// <summary>The layers take as much room as they need, but leave at least half of it to the settings.</summary>
    private void SidePanel_SizeChanged(object sender, SizeChangedEventArgs e) => LayersPanel.MaxHeight = Math.Max(140, e.NewSize.Height * 0.45);

    /// <summary>Adds a mask layer and picks up the pen to draw on it.</summary>
    internal void AddMask()
    {
        if (Active is not { } document) return;
        Surface.CloseTool(apply: true);
        document.AddMask();
        Surface.StartTool(new PenTool(document));
    }

    /// <summary>Hides or shows the selected layer, or the one the pen or bucket is working on.</summary>
    private void ToggleHidden()
    {
        if (Active is { SelectedLayer: { } layer } document) document.ToggleHidden(layer);
    }
    internal void ToggleBucket() => ToggleCanvasTool<BucketTool>(d => new BucketTool(d));

    private void ToggleCanvasTool<T>(Func<CanvasDocument, T> create) where T : EditorTool
    {
        var wasOpen = Surface.Tool is T;
        Surface.CloseTool(apply: true);
        if (!wasOpen && Active is { } document) Surface.StartTool(create(document));
    }

    private void Crop_Click(object sender, RoutedEventArgs e) => ToggleCrop();
    private void Wand_Click(object sender, RoutedEventArgs e) => ToggleWand();

    private void Undo()
    {
        // While selecting with the wand, undo takes back clicks before it takes back edits.
        if (Surface.Tool is WandTool wand && wand.UndoClick()) return;
        Active?.Undo();
    }

    internal void ToggleCrop()
    {
        if (Surface.Tool is CropTool) Surface.CloseTool(apply: true);
        else StartTool((document, photo) => new CropTool(document, photo));
    }

    internal void ToggleWand()
    {
        if (Surface.Tool is WandTool) Surface.CloseTool(apply: true);
        else StartTool((document, photo) => new WandTool(document, photo));
    }

    private void StartTool(Func<CanvasDocument, PhotoLayer, EditorTool> create)
    {
        // Finish the other tool first, because it can still change the photo.
        Surface.CloseTool(apply: true);
        if (Active is not { TargetPhoto: { } photo } document) return;
        document.Select(photo);
        Surface.StartTool(create(document, photo));
    }

    /// <summary>Applies a crop or text that is still being worked on, before something else happens.</summary>
    private void FinishEditing()
    {
        if (BoxPanel.IsKeyboardFocusWithin) Surface.Focus();
        if (Surface.Tool is CropTool) Surface.CloseTool(apply: true);
    }

    private void Surface_ToolChanged(object? sender, EventArgs e)
    {
        CropPanel.Release();
        WandPanel.Release();
        PenPanel.Release();
        BucketPanel.Release();
        BrushPanel.Release();
        if (Surface.Tool is BrushTool brush) BrushPanel.Show(Surface, brush);
        if (Surface.Tool is CropTool crop) CropPanel.Show(Surface, crop);
        if (Surface.Tool is WandTool wand) WandPanel.Show(Surface, wand);
        if (Surface.Tool is PenTool pen) PenPanel.Show(Surface, pen);
        if (Surface.Tool is BucketTool bucket) BucketPanel.Show(Surface, bucket);

        // The wand leaves hundreds of megabytes behind with a large photo. Left alone, .NET can hold
        // on to that for a long time, so ask for it back once everything has been redrawn.
        if (Surface.Tool == null && WandPanel.IsVisible)
            Dispatcher.BeginInvoke(() => GC.Collect(2, GCCollectionMode.Aggressive, true, true), DispatcherPriority.ApplicationIdle);

        static Visibility If(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;
        CropPanel.Visibility = If(Surface.Tool is CropTool);
        WandPanel.Visibility = If(Surface.Tool is WandTool);
        PenPanel.Visibility = If(Surface.Tool is PenTool);
        BucketPanel.Visibility = If(Surface.Tool is BucketTool);
        BrushPanel.Visibility = If(Surface.Tool is BrushTool);
        MainPanel.Visibility = If(Surface.Tool == null);
        // Picking another layer would end a crop or a selection with the wand.
        LayersPanel.Visibility = If(Surface.Tool is not PhotoTool);

        UpdateToolButtons();
    }

    /// <summary>Highlights the button of the tool that is open.</summary>
    private void UpdateToolButtons()
    {
        var (active, idle) = ((Brush)FindResource("HoverBrush"), Brushes.Transparent);
        CropButton.Background = Surface.Tool is CropTool ? active : idle;
        WandButton.Background = Surface.Tool is WandTool ? active : idle;
        PenButton.Background = Surface.Tool is PenTool ? active : idle;
        BucketButton.Background = Surface.Tool is BucketTool ? active : idle;
        BrushButton.Background = Surface.Tool is BrushTool { Mode: BrushMode.Paint } ? active : idle;
        SmudgeButton.Background = Surface.Tool is BrushTool { Mode: BrushMode.Smudge } ? active : idle;
        CloneButton.Background = Surface.Tool is BrushTool { Mode: BrushMode.Clone } ? active : idle;
        SprayButton.Background = Surface.Tool is BrushTool { Mode: BrushMode.Spray } ? active : idle;
    }

    private void FitCanvas_Click(object sender, RoutedEventArgs e) => Active?.FitCanvasToContents();

    private void Background_Click(object sender, RoutedEventArgs e)
    {
        if (Active is { } document)
            document.Background = ((Button)sender).Background is SolidColorBrush brush ? brush.Color : Colors.Transparent;
    }

    private void ClearGuides_Click(object sender, RoutedEventArgs e) => Active?.ClearGuides();

    // ---- Sizes and templates ----

    private void PresetBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (PresetBox.SelectedItem is not CanvasPreset preset || Active is not { } document) return;

        // Also raised when the list is only catching up with the canvas, and then there is nothing to change.
        var matches = preset.Background == null ? preset.HasSizeOf(document.State) : preset.Describes(document.State);
        if (!matches) document.ApplyPreset(preset);
        UpdateTemplateControls();
    }

    /// <summary>Saves the canvas as a template, or removes the template if the canvas still matches it.</summary>
    private void Template_Click(object sender, RoutedEventArgs e)
    {
        if (Active is not { } document) return;
        var state = document.State;
        if (FindTemplateProblem(state) is { } problem)
        {
            Workspace.Status = problem;
            return;
        }

        try
        {
            if (FindPreset(state) is { IsCustom: true } template && template.Describes(state))
            {
                if (MessageBox.Show(this, $"Remove the template “{template.Name}”? Canvases made from it are not changed.",
                        "LiteEditor", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
                Presets.Remove(template);
                Workspace.Status = $"Removed the template “{template.Name}”.";
            }
            else
            {
                var dialog = new SaveTemplateWindow(Presets, state) { Owner = this };
                if (dialog.ShowDialog() != true) return;
                Presets.Save(dialog.TemplateName, state);
                Workspace.Status = $"Saved the template “{dialog.TemplateName}”.";
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowProblem("Your templates could not be changed.\n\n" + ex.Message);
        }
        UpdateTemplateControls();
    }

    private void UpdateTemplateControls()
    {
        if (Active is not { } document) return;
        var preset = FindPreset(document.State);
        PresetBox.SelectedItem = preset;

        // Only dimmed, never disabled: clicking it is also what commits a number that is still being typed.
        var isTemplate = preset is { IsCustom: true } && preset.Describes(document.State);
        var problem = FindTemplateProblem(document.State);
        TemplateIcon.Text = isTemplate ? "\uE74D" : "\uE74E";
        TemplateIcon.Opacity = problem == null ? 1 : 0.35;
        TemplateButton.ToolTip = problem
            ?? (isTemplate ? "Remove this template" : "Save this size, background and guides as a template");
        AutomationProperties.SetName(TemplateButton, isTemplate ? "Remove template" : "Save as template");
    }

    /// <summary>Prefers the preset that is already selected, in case two templates are identical.</summary>
    private CanvasPreset? FindPreset(CanvasState state) =>
        PresetBox.SelectedItem is CanvasPreset { IsCustom: true } selected && selected.Describes(state)
            ? selected : Presets.Find(state);

    private string? FindTemplateProblem(CanvasState state) =>
        Math.Max(state.Width, state.Height) > CanvasState.MaxSide
            ? $"Canvases over {CanvasState.MaxSide} px cannot be saved as a template."
        : Presets.Find(state) is { IsCustom: false } builtIn && builtIn.Describes(state)
            ? "This is a built-in size. Change the size, background or guides to save your own template."
        : null;

    // ---- Saving and exporting ----

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        if (Active is { } document) await SaveAsync(document);
    }

    /// <summary>Saves a canvas, asking for a name the first time. Returns false if it was not saved.</summary>
    private async Task<bool> SaveAsync(CanvasDocument document, bool askForName = false)
    {
        var path = document.FilePath;
        if (path == null || askForName)
        {
            var dialog = new SaveFileDialog
            {
                Title = "Save canvas",
                FileName = document.Name + CanvasFile.Extension,
                DefaultExt = CanvasFile.Extension,
                Filter = CanvasFile.Filter,
            };
            if (dialog.ShowDialog(this) != true) return false;

            path = dialog.FileName;
            if (!CanvasFile.IsCanvasFile(path))
            {
                path += CanvasFile.Extension;
                if (File.Exists(path) && MessageBox.Show(this, $"{Path.GetFileName(path)} already exists. Replace it?",
                        "LiteEditor", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No)
                        != MessageBoxResult.Yes) return false;
            }
            if (Workspace.FindByPath(path) is { } other && other != document)
            {
                ShowProblem($"{Path.GetFileName(path)} is open in another tab. Close it first, or choose another name.");
                return false;
            }
        }
        return await SaveToAsync(document, path);
    }

    internal async Task<bool> SaveToAsync(CanvasDocument document, string path)
    {
        var state = document.State;
        var saved = await WriteAsync(path, () => CanvasFile.Save(state, path));
        if (!saved) return false;
        document.MarkSaved(state, path);
        Workspace.Status = $"Saved {path}";
        return true;
    }

    private async void Export_Click(object sender, RoutedEventArgs e) => await ExportAsync();

    private async Task ExportAsync()
    {
        if (Active is not { HasLayers: true } document) return;

        var state = document.State;
        var dialog = new ExportWindow(state, document.Name) { Owner = this };
        if (dialog.ShowDialog() != true) return;

        var (options, path) = (dialog.Options, dialog.Path);
        if (!await WriteAsync(path, () => PhotoExporter.Export(state, options, path))) return;

        document.MarkExported(state);
        var (w, h) = CanvasRenderer.OutputSize(state, options.Scale);
        Workspace.Status = $"Exported {path} ({w} × {h} px, {new FileInfo(path).Length / 1048576.0:0.0} MB)";
    }

    /// <summary>Writes a file in the background. One at a time, so an older save can never overwrite a newer one.</summary>
    private async Task<bool> WriteAsync(string path, Action write)
    {
        _writesPending++;
        await _writeLock.WaitAsync();
        try
        {
            Workspace.Status = $"Saving {Path.GetFileName(path)}…";
            await CanvasRenderer.RunInBackground(write);
            return true;
        }
        catch (Exception ex)
        {
            Workspace.Status = "";
            ShowProblem($"{Path.GetFileName(path)} could not be saved.\n\n{ex.Message}");
            return false;
        }
        finally
        {
            _writeLock.Release();
            _writesPending--;
        }
    }

    // ---- Closing ----

    private async void CloseTab_Click(object sender, RoutedEventArgs e) =>
        await CloseCanvasAsync((CanvasDocument)((FrameworkElement)sender).DataContext);

    private async Task CloseCanvasAsync(CanvasDocument document)
    {
        FinishEditing();
        if (await MayCloseAsync(document)) Workspace.Close(document);
    }

    /// <summary>Offers to save unsaved work. Returns false if the canvas should stay open.</summary>
    private async Task<bool> MayCloseAsync(CanvasDocument document)
    {
        if (!document.HasUnsavedWork) return true;

        Workspace.Active = document;
        var answer = MessageBox.Show(this, $"Save “{document.Name}” before closing?", "LiteEditor",
            MessageBoxButton.YesNoCancel, MessageBoxImage.Warning, MessageBoxResult.Yes);
        if (answer == MessageBoxResult.No) return true;

        // Checked again because the canvas can be edited while a large file is being written.
        return answer == MessageBoxResult.Yes && await SaveAsync(document) && !document.HasUnsavedWork;
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        Surface.Tool?.Flush();
        FinishEditing();
        if (_writesPending > 0)
        {
            Workspace.Status = "Still saving. Close again when it has finished.";
            e.Cancel = true;
            return;
        }

        if (!_closeConfirmed && Workspace.Documents.Any(d => d.HasUnsavedWork))
        {
            // Saving takes a while, so stay open for now and close once every canvas is dealt with.
            e.Cancel = true;
            Dispatcher.BeginInvoke(SaveAllAndCloseAsync);
            return;
        }

        try { PhotoClipboard.KeepAfterExit(); }
        catch (Exception ex) when (ex is COMException or OutOfMemoryException) { }
    }

    private async Task SaveAllAndCloseAsync()
    {
        foreach (var document in Workspace.Documents.ToList())
            if (!await MayCloseAsync(document)) return;
        _closeConfirmed = true;
        Close();
    }

    private void ShowProblem(string message) =>
        MessageBox.Show(this, message, "LiteEditor", MessageBoxButton.OK, MessageBoxImage.Warning);

    // ---- View ----

    private void ZoomIn_Click(object sender, RoutedEventArgs e) => Surface.ZoomBy(1.25);
    private void ZoomOut_Click(object sender, RoutedEventArgs e) => Surface.ZoomBy(0.8);
    private void ActualSize_Click(object sender, RoutedEventArgs e) => Surface.ZoomToActualSize();
    private void FitView_Click(object sender, RoutedEventArgs e) => Surface.FitToWindow();
    private void Rulers_Click(object sender, RoutedEventArgs e) => ToggleRulers();
    private void FullScreen_Click(object sender, RoutedEventArgs e) => ToggleFullScreen();
    // A slider shows each step at once; letting go of it, or of the arrow keys, makes one undo step.
    private void Adjustment_Done(object sender, RoutedEventArgs e) => Active?.FinishAdjusting();

    private void Adjustment_Reset(object sender, RoutedEventArgs e) => Active?.ResetAdjustments();

    // How the window was before going full screen, to go back to.
    private (WindowState State, WindowStyle Style, ResizeMode Resize)? _beforeFullScreen;

    internal bool IsFullScreen => _beforeFullScreen != null;

    // The side panel's width, and in full screen.
    private const double PanelWidth = 248, CompactPanelWidth = 224;

    /// <summary>Fills the whole screen, over the taskbar and without a title bar, or goes back.</summary>
    internal void ToggleFullScreen()
    {
        if (_beforeFullScreen is { } before)
        {
            _beforeFullScreen = null;
            (WindowStyle, ResizeMode) = (before.Style, before.Resize);
            WindowState = before.State;
        }
        else
        {
            _beforeFullScreen = (WindowState, WindowStyle, ResizeMode);
            // Not maximized first: Windows only covers the taskbar when it maximizes a window that has no border.
            WindowState = WindowState.Normal;
            (WindowStyle, ResizeMode) = (WindowStyle.None, ResizeMode.NoResize);
            WindowState = WindowState.Maximized;
        }
        FullScreenIcon.Text = IsFullScreen ? "" : "";
        FullScreenButton.ToolTip = IsFullScreen ? "Leave full screen (F11)" : "Full screen (F11)";
        // Full screen is for drawing: the canvas, the tools, their settings and the layers, without the
        // tabs, the status bar or the descriptions, in a narrower panel.
        var shown = IsFullScreen ? Visibility.Collapsed : Visibility.Visible;
        TabStrip.Visibility = shown;
        StatusBar.Visibility = shown;
        Compact.SetIsOn(SideBorder, IsFullScreen);
        SideBorder.Width = IsFullScreen ? CompactPanelWidth : PanelWidth;
        LeaveFullScreenButton.Visibility = IsFullScreen ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ToggleRulers()
    {
        Surface.ShowRulers = !Surface.ShowRulers;
        UpdateView();
    }

    private void Surface_ViewChanged(object? sender, EventArgs e) => UpdateView();

    private void UpdateView()
    {
        Title = Active is { } document ? $"{document.Name} – LiteEditor" : "LiteEditor";
        ZoomText.Content = $"{Surface.DisplayZoom:0%}";
        UpdateTemplateControls();

        EmptyHint.Visibility = Active is { HasLayers: true } ? Visibility.Collapsed : Visibility.Visible;
        EmptyTitle.Text = Active == null ? "Double-click anywhere for a new canvas" : "Empty canvas";
        EmptyText.Text = Active == null
            ? "Or drop photos and saved canvases here to open them."
            : "Drop photos here, paste with Ctrl+V, or use Add photos.";

        // The hint sits on the canvas itself, so it has to stand out from any background colour.
        var onLight = Active is { } d && (d.State.Background.A < 128 || d.State.Background.G >= 128);
        EmptyTitle.Foreground = onLight ? Brushes.Black : Brushes.White;
        EmptyText.Foreground = EmptyTitle.Foreground;
        EmptyHint.Opacity = 0.75;

        // The canvas is centred in the space beside the rulers.
        var ruler = Active != null && Surface.ShowRulers ? Rulers.Thickness : 0;
        EmptyHint.Margin = new Thickness(ruler, ruler, 0, 0);

        RulersButton.Opacity = Surface.ShowRulers ? 1 : 0.5;
    }

    /// <summary>
    /// Switches to the canvas whose tab was pressed. The tabs never take the keyboard away from the
    /// canvas, and a list item that cannot take the keyboard does not select itself when clicked.
    /// </summary>
    private void Tabs_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        for (var o = e.OriginalSource as DependencyObject; o != null && o != Tabs; o = VisualTreeHelper.GetParent(o))
        {
            if (o is ButtonBase) return; // the tab's close button
            if (o is ListBoxItem { DataContext: CanvasDocument document })
            {
                Workspace.Active = document;
                return;
            }
        }
    }

    private void Tabs_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        var scroller = (ScrollViewer)sender;
        scroller.ScrollToHorizontalOffset(scroller.HorizontalOffset - e.Delta / 2.0);
        e.Handled = true;
    }

    // ---- Keyboard ----

    /// <summary>Moving focus to the canvas commits a half-typed number before a button acts.</summary>
    private void Toolbar_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        Surface.Focus();
        if (!CropButton.IsMouseOver) FinishEditing();
    }

    /// <summary>Alt is used for clicking with the wand, so stop it from opening the window menu.</summary>
    private void Window_PreviewKeyUp(object sender, KeyEventArgs e)
    {
        if (Surface.Tool is WandTool or IColorTool or BrushTool && IsAlt(e)) e.Handled = true;
    }

    private static bool IsAlt(KeyEventArgs e) => e.Key == Key.System && e.SystemKey is Key.LeftAlt or Key.RightAlt;

    /// <summary>
    /// Anything clicked outside the canvas may read or change the document, so a tool that is still
    /// finishing a stroke in the background puts it in first. On the canvas the next stroke need not wait.
    /// </summary>
    protected override void OnPreviewMouseDown(MouseButtonEventArgs e)
    {
        if (!Surface.IsMouseOver) Surface.Tool?.Flush();
        base.OnPreviewMouseDown(e);
    }

    private async void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Surface.IsDragging)
        {
            if (e.Key == Key.Escape) Surface.CancelDrag();
            e.Handled = true;
            return;
        }
        // Keys can undo, save, delete and more, so a stroke still being finished goes in first.
        Surface.Tool?.Flush();

        if (Surface.IsPickingColor && e.Key == Key.Escape)
        {
            Surface.CancelPicking();
            e.Handled = true;
            return;
        }

        // An open colour picker has the keyboard to itself.
        if (ColorButton.Opened is { } picker)
        {
            if (e.Key is not (Key.Escape or Key.Enter)) return;
            picker.Close();
            Surface.Focus();
            e.Handled = true;
            return;
        }

        var modifiers = Keyboard.Modifiers;
        if (e.OriginalSource is TextBox box)
        {
            if (e.Key == Key.Enter && box.AcceptsReturn) return;
            if (e.Key == Key.Escape && !box.AcceptsReturn) box.GetBindingExpression(TextBox.TextProperty)?.UpdateTarget();
            if (e.Key is Key.Enter or Key.Escape)
            {
                Surface.Focus();
                e.Handled = true;
                return;
            }

            // Editing keys belong to the text box; only file and tab shortcuts pass through.
            if (modifiers is not (ModifierKeys.Control or (ModifierKeys.Control | ModifierKeys.Shift))
                || e.Key is not (Key.N or Key.O or Key.S or Key.E or Key.W or Key.Tab)) return;
            Surface.Focus();
        }
        else if (modifiers == ModifierKeys.None && !Surface.IsKeyboardFocused
            && e.Key is Key.Left or Key.Right or Key.Up or Key.Down)
        {
            return; // Arrow keys still work in drop-down lists and on sliders.
        }

        // Letters typed in a drop-down list jump to an item that starts with them.
        if (e.OriginalSource is ComboBox or ComboBoxItem && modifiers is ModifierKeys.None or ModifierKeys.Shift) return;

        if (Surface.Tool is WandTool or IColorTool or BrushTool && IsAlt(e))
        {
            e.Handled = true;
            return;
        }

        // Enter and Space on a focused button press that button.
        if (e.OriginalSource is ButtonBase && e.Key is Key.Enter or Key.Space) return;

        if (FindToolCommand(e.Key, modifiers) is { } toolCommand)
        {
            e.Handled = true;
            await toolCommand();
            return;
        }

        if (FindCommand(e.Key, modifiers) is not { } command) return;
        var onlyAffectsView = modifiers.HasFlag(ModifierKeys.Control) && e.Key is Key.R or Key.D0 or Key.NumPad0
            or Key.D1 or Key.NumPad1 or Key.OemPlus or Key.Add or Key.OemMinus or Key.Subtract;
        var togglesCrop = modifiers == ModifierKeys.None && Keys.Find(e.Key) == Shortcut.Crop;
        if (!onlyAffectsView && !togglesCrop) FinishEditing();
        e.Handled = true;
        await command();
    }

    /// <summary>Keys that mean something else while a tool is open.</summary>
    private Func<Task>? FindToolCommand(Key key, ModifierKeys modifiers)
    {
        switch (Surface.Tool, modifiers, key)
        {
            case (CropTool or WandTool, ModifierKeys.None, Key.Enter):
                return Do(() => Surface.CloseTool(apply: true));
            case (CropTool, ModifierKeys.None, Key.Escape) or (CropTool, ModifierKeys.Control, Key.Z):
                return Do(() => Surface.CloseTool(apply: false));
            case (CropTool, ModifierKeys.None, Key.Delete or Key.Back):
                return Do(() => { }); // Too easy to mean something else than deleting the photo.
            case (WandTool { HasSteps: true } wand, ModifierKeys.None, Key.Escape):
                return Do(wand.ClearSelection);
            case (WandTool, ModifierKeys.None, Key.Escape):
                return Do(() => Surface.CloseTool(apply: true));
            case (WandTool wand, ModifierKeys.None, Key.Delete or Key.Back):
                return () => wand.CutAsync(keepSelection: false);
            case (WandTool wand, ModifierKeys.None, _) when key == Keys[Shortcut.Brush]:
                return Do(() => wand.Brushing = !wand.Brushing);
            case (WandTool wand, ModifierKeys.Control | ModifierKeys.Shift, Key.I):
                return Do(wand.Invert);
            case (WandTool { Brushing: true } wand, ModifierKeys.None, Key.OemOpenBrackets or Key.OemCloseBrackets):
                return Do(() => wand.BrushSize = ResizeBrush(wand.BrushSize, key == Key.OemCloseBrackets));
            case (BrushTool brush, ModifierKeys.None, Key.OemOpenBrackets or Key.OemCloseBrackets):
                return Do(() => brush.Size = ResizeBrush(brush.Size, key == Key.OemCloseBrackets));
            case (PenTool or BucketTool or BrushTool, ModifierKeys.None, Key.Enter or Key.Escape):
                return Do(() => Surface.CloseTool(apply: true));
            case (PenTool or BucketTool or BrushTool, ModifierKeys.None, Key.Delete or Key.Back):
                return Do(() => { }); // Nothing is shown as selected, so it is unclear what would go.
            case (IColorTool { UsesColor: true } colorTool, ModifierKeys.None, _) when key == Keys[Shortcut.PickColor]:
                return Do(() => PickColor(c => colorTool.Color = ColorButton.KeepOpacity(colorTool.Color, c)));
            case (IColorTool { UsesColor: true } colorTool, ModifierKeys.None, _) when PaletteIndex(key) is { } index:
                return Do(() =>
                {
                    if (index < Palette.Colors.Count) colorTool.Color = Palette.Colors[index];
                });
            default:
                return null;
        }
    }

    /// <summary>What a letter key does. Which letter that is, is up to <see cref="Shortcuts"/>.</summary>
    private Func<Task>? Run(Shortcut shortcut) => shortcut switch
    {
        Shortcut.Pen => Do(() => TogglePen(erasing: false)),
        Shortcut.Erase => Do(ToggleEraser),
        Shortcut.Brush => Do(() => ToggleBrush(BrushMode.Paint)),
        Shortcut.Fill => Do(ToggleBucket),
        Shortcut.Smudge => Do(() => ToggleBrush(BrushMode.Smudge)),
        Shortcut.Clone => Do(() => ToggleBrush(BrushMode.Clone)),
        Shortcut.Spray => Do(() => ToggleBrush(BrushMode.Spray)),
        Shortcut.Wand => Do(ToggleWand),
        Shortcut.Crop => Do(ToggleCrop),
        Shortcut.Text => Do(() => AddBox(BoxShape.None)),
        Shortcut.Box => Do(() => AddBox(BoxShape.Box)),
        Shortcut.Speech => Do(() => AddBox(BoxShape.Speech)),
        Shortcut.Mask => Do(AddMask),
        Shortcut.Hide => Do(ToggleHidden),
        Shortcut.Rotate => Do(() => Active?.RotateQuarter(clockwise: true)),
        Shortcut.Mirror => Do(() => Active?.Mirror(vertically: false)),
        _ => null, // picking a colour only means something while a tool with a colour is open
    };

    /// <summary>Keys 1 to 9 and 0 stand for the colours in the palette, in that order.</summary>
    private static int? PaletteIndex(Key key) => key switch
    {
        >= Key.D1 and <= Key.D9 => key - Key.D1,
        >= Key.NumPad1 and <= Key.NumPad9 => key - Key.NumPad1,
        Key.D0 or Key.NumPad0 => 9,
        _ => null,
    };

    /// <summary>A step larger or smaller, in proportion, so that it is quick at any size.</summary>
    private static double ResizeBrush(double size, bool larger) =>
        larger ? Math.Max(size + 1, Math.Round(size * 1.25)) : Math.Min(size - 1, Math.Round(size / 1.25));

    private static Func<Task> Do(Action action) => () =>
    {
        action();
        return Task.CompletedTask;
    };

    private Func<Task>? FindCommand(Key key, ModifierKeys modifiers)
    {
        const ModifierKeys ctrl = ModifierKeys.Control;
        const ModifierKeys shift = ModifierKeys.Shift;

        return (modifiers, key) switch
        {
            (ctrl, Key.N) => Do(NewCanvas),
            (ctrl, Key.O) => Do(() => Open_Click(this, new RoutedEventArgs())),
            (ctrl | shift, Key.O) => Do(() => AddPhotos_Click(this, new RoutedEventArgs())),
            (ctrl, Key.S) when Active is { } d => () => SaveAsync(d),
            (ctrl | shift, Key.S) when Active is { } d => () => SaveAsync(d, askForName: true),
            (ctrl, Key.E) => ExportAsync,
            (ctrl, Key.W) when Active is { } d => () => CloseCanvasAsync(d),
            (ctrl, Key.Tab) => Do(() => Workspace.Cycle(1)),
            (ctrl | shift, Key.Tab) => Do(() => Workspace.Cycle(-1)),

            (ctrl, Key.C) => Do(() => Copy()),
            (ctrl, Key.X) => Do(() => { if (Active?.Target != null && Copy()) Active.DeleteTarget(); }),
            (ctrl, Key.V) => PasteAsync,
            (ctrl, Key.Z) => Do(Undo),
            (ctrl, Key.Y) or (ctrl | shift, Key.Z) => Do(() => Active?.Redo()),

            (ModifierKeys.None, Key.Delete or Key.Back) => Do(() => Active?.DeleteTarget()),
            (ModifierKeys.None, Key.Escape) => Do(() => { if (IsFullScreen && Active?.HasTarget != true) ToggleFullScreen(); else Active?.Select(null); }),
            (ModifierKeys.None, Key.Enter) when Active?.SelectedLayer is BoxLayer => Do(BoxPanel.EditText),
            (ModifierKeys.None, _) when Keys.Find(key) is { } shortcut => Run(shortcut),
            (shift, _) when key == Keys[Shortcut.Rotate] => Do(() => Active?.RotateQuarter(clockwise: false)),
            (shift, _) when key == Keys[Shortcut.Mirror] => Do(() => Active?.Mirror(vertically: true)),
            (ctrl, Key.M) => Do(() => Active?.MergeDown()),
            (ctrl, Key.OemCloseBrackets) => Do(() => Active?.Reorder(1)),
            (ctrl, Key.OemOpenBrackets) => Do(() => Active?.Reorder(-1)),
            (ModifierKeys.None or shift, Key.Left) => Nudge(-1, 0),
            (ModifierKeys.None or shift, Key.Right) => Nudge(1, 0),
            (ModifierKeys.None or shift, Key.Up) => Nudge(0, -1),
            (ModifierKeys.None or shift, Key.Down) => Nudge(0, 1),

            (ctrl, Key.R) => Do(ToggleRulers),
            (ModifierKeys.None, Key.F11) => Do(ToggleFullScreen),
            (ctrl, Key.D0 or Key.NumPad0) => Do(Surface.FitToWindow),
            (ctrl, Key.D1 or Key.NumPad1) => Do(Surface.ZoomToActualSize),
            (ctrl or (ctrl | shift), Key.OemPlus or Key.Add) => Do(() => Surface.ZoomBy(1.25)),
            (ctrl, Key.OemMinus or Key.Subtract) => Do(() => Surface.ZoomBy(0.8)),
            _ => null,
        };

        Func<Task> Nudge(int x, int y) =>
            Do(() => Active?.MoveSelected(new Vector(x, y) * (modifiers == shift ? 10 : 1)));
    }
}
