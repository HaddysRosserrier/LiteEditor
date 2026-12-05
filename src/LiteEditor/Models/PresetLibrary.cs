using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using System.Windows.Media;
using LiteEditor.Imaging;

namespace LiteEditor.Models;

/// <summary>The built-in canvas sizes plus the templates the user has saved, which are kept in a small JSON file.</summary>
public sealed class PresetLibrary
{
    public const int MaxNameLength = 40;

    private static readonly CanvasPreset[] BuiltIn =
    [
        new("Full HD", 1920, 1080),
        new("4K", 3840, 2160),
        new("Square", 1080, 1080),
        new("Portrait 4:5", 1080, 1350),
        new("Story 9:16", 1080, 1920),
        new("A4, 300 dpi", 2480, 3508),
        new("A4 landscape, 300 dpi", 3508, 2480),
    ];

    // The last three are missing in files written before templates had a background and guides.
    private sealed record SavedTemplate(string? Name, int Width, int Height,
        string? Background = null, double[]? VerticalGuides = null, double[]? HorizontalGuides = null);

    private readonly string _path;
    private readonly ObservableCollection<CanvasPreset> _all = new(BuiltIn);

    public PresetLibrary(string path)
    {
        _path = path;
        All = new ReadOnlyObservableCollection<CanvasPreset>(_all);

        // Unreadable templates must not stop the app from starting.
        try { Show(Read()); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
    }

    /// <summary>Built-in sizes first, then templates in the order they were added.</summary>
    public ReadOnlyObservableCollection<CanvasPreset> All { get; }

    /// <summary>
    /// The preset that best describes a canvas: one that matches in everything, or else a plain size.
    /// </summary>
    public CanvasPreset? Find(CanvasState state) =>
        _all.FirstOrDefault(p => p.IsCustom && p.Describes(state))
        ?? _all.FirstOrDefault(p => p.Background == null && p.HasSizeOf(state));

    /// <summary>The template with this name, ignoring upper and lower case.</summary>
    public CanvasPreset? FindTemplate(string name) => _all.FirstOrDefault(p => p.IsCustom && SameName(p.Name, name.Trim()));

    /// <summary>Explains why a template cannot have this name, or returns null if it can.</summary>
    public static string? FindNameProblem(string name) =>
        string.IsNullOrWhiteSpace(name) ? "Enter a name."
        : BuiltIn.Any(p => SameName(p.Name, name.Trim())) ? "A built-in size already has this name."
        : null;

    /// <summary>Saves a canvas's size, background and guides, replacing any template with the same name.</summary>
    /// <exception cref="IOException">The template could not be stored.</exception>
    public void Save(string name, CanvasState state)
    {
        var template = CanvasPreset.FromCanvas(name.Trim(), state);
        Update(saved =>
        {
            var index = saved.FindIndex(p => SameName(p.Name, template.Name));
            if (index < 0) saved.Add(template);
            else saved[index] = template;
        });
    }

    /// <exception cref="IOException">The change could not be stored.</exception>
    public void Remove(CanvasPreset preset) => Update(saved => saved.RemoveAll(p => SameName(p.Name, preset.Name)));

    private static bool SameName(string a, string b) => a.Equals(b, StringComparison.CurrentCultureIgnoreCase);

    private void Update(Action<List<CanvasPreset>> change)
    {
        // Read again first, so that two open copies of the app do not undo each other's changes.
        List<CanvasPreset> saved;
        try
        {
            saved = Read();
        }
        catch (JsonException)
        {
            File.Move(_path, _path + ".damaged", overwrite: true);
            saved = [];
        }

        change(saved);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
        AtomicFile.Write(_path, stream => JsonSerializer.Serialize(stream,
            saved.Select(ToFile), new JsonSerializerOptions { WriteIndented = true }));
        Show(saved);
    }

    private List<CanvasPreset> Read()
    {
        if (!File.Exists(_path)) return [];
        var templates = JsonSerializer.Deserialize<List<SavedTemplate?>>(File.ReadAllText(_path)) ?? [];
        return
        [
            .. templates.OfType<SavedTemplate>()
                .Where(t => !string.IsNullOrWhiteSpace(t.Name)
                    && t.Width is >= 1 and <= CanvasState.MaxSide && t.Height is >= 1 and <= CanvasState.MaxSide)
                .Select(FromFile)
                .DistinctBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase),
        ];
    }

    private static SavedTemplate ToFile(CanvasPreset p) => new(p.Name, p.Width, p.Height, p.Background?.ToString(),
        p.Guides?.Where(g => g.Vertical).Select(g => g.Position).ToArray(),
        p.Guides?.Where(g => !g.Vertical).Select(g => g.Position).ToArray());

    private static CanvasPreset FromFile(SavedTemplate t)
    {
        var size = new CanvasPreset(t.Name!.Trim(), t.Width, t.Height, IsCustom: true);
        if (t.Background == null) return size;
        try
        {
            return size with
            {
                Background = (Color)ColorConverter.ConvertFromString(t.Background),
                Guides = [.. (t.VerticalGuides ?? []).Select(x => new Guide(true, x)),
                          .. (t.HorizontalGuides ?? []).Select(y => new Guide(false, y))],
            };
        }
        catch (FormatException)
        {
            return size; // The size is still useful without the rest.
        }
    }

    /// <summary>Changes only what differs, so a template that is selected in a list stays selected.</summary>
    private void Show(List<CanvasPreset> saved)
    {
        foreach (var gone in _all.Where(p => p.IsCustom && !saved.Any(p.IsSameAs)).ToList()) _all.Remove(gone);
        for (var i = 0; i < saved.Count; i++)
        {
            var at = BuiltIn.Length + i;
            if (at >= _all.Count || !_all[at].IsSameAs(saved[i])) _all.Insert(at, saved[i]);
        }
    }
}
