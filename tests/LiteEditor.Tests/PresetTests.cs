using System.Windows.Media;
using LiteEditor.Models;

namespace LiteEditor.Tests;

public sealed class PresetTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("LiteEditorTests");

    // In a folder that does not exist yet, as on first use.
    private string FilePath => Path.Combine(_folder.FullName, "LiteEditor", "sizes.json");

    public void Dispose() => _folder.Delete(recursive: true);

    private static CanvasState Canvas(int width, int height, Color? background = null, params Guide[] guides) =>
        CanvasState.Blank(width, height) with { Background = background ?? Colors.White, Guides = [.. guides] };

    private IEnumerable<CanvasPreset> SavedTemplates() => new PresetLibrary(FilePath).All.Where(p => p.IsCustom);

    private void WriteFile(string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, text);
    }

    [Fact]
    public void Templates_are_there_next_time_with_background_and_guides()
    {
        var canvas = Canvas(1500, 500, Color.FromArgb(0, 255, 255, 255), new(true, 33.25), new(false, 90), new(true, 700));
        new PresetLibrary(FilePath).Save("  Shop_banner é ", canvas);

        var template = Assert.Single(SavedTemplates());
        Assert.Equal("Shop_banner é", template.Name);
        Assert.True(template.Describes(canvas));

        var made = new Workspace().NewCanvas(template);
        Assert.Equal((1500, 500, canvas.Background), (made.State.Width, made.State.Height, made.State.Background));
        Assert.Equal(canvas.Guides.ToHashSet(), made.State.Guides.ToHashSet());
        Assert.False(made.HasUnsavedWork);
    }

    [Fact]
    public void Applying_a_template_keeps_photos_and_is_one_undo_step()
    {
        var document = new CanvasDocument("c", Canvas(1000, 500, null, new Guide(false, 5)));
        document.AddPhotos([TestImages.NoisePhoto(100, 100)]);
        var before = document.State;

        document.ApplyPreset(CanvasPreset.FromCanvas("T", Canvas(300, 400, Colors.Black, new Guide(true, 150))));
        Assert.Equal((300, 400, Colors.Black), (document.State.Width, document.State.Height, document.State.Background));
        Assert.Equal([new Guide(true, 150)], document.State.Guides);
        Assert.Same(before.Layers, document.State.Layers);
        document.Undo();
        Assert.Same(before, document.State);

        // A built-in size changes nothing but the size.
        document.ApplyPreset(new PresetLibrary(FilePath).All[0]);
        Assert.Equal((1920, 1080), (document.State.Width, document.State.Height));
        Assert.Equal(before.Guides, document.State.Guides);
    }

    [Fact]
    public void Templates_of_the_same_size_are_told_apart()
    {
        var library = new PresetLibrary(FilePath);
        var halves = Canvas(1920, 1080, null, new Guide(true, 960));
        var black = Canvas(1920, 1080, Colors.Black);
        library.Save("Halves", halves);
        library.Save("Black", black);

        Assert.Equal("Halves", library.Find(halves)!.Name);
        Assert.Equal("Black", library.Find(black)!.Name);
        Assert.Equal("Full HD", library.Find(Canvas(1920, 1080))!.Name);
        Assert.Equal("Full HD", library.Find(Canvas(1920, 1080, null, new Guide(true, 5)))!.Name);
        Assert.Null(library.Find(Canvas(1921, 1080)));
        Assert.Equal("Halves", library.Find(halves with { Guides = [.. halves.Guides.Reverse()] })!.Name);
    }

    [Fact]
    public void Saving_under_the_same_name_replaces_in_place()
    {
        var library = new PresetLibrary(FilePath);
        library.Save("One", Canvas(100, 100));
        library.Save("Two", Canvas(200, 200));
        var two = library.FindTemplate("Two");
        library.Save("ONE", Canvas(100, 100, null, new Guide(true, 50)));

        Assert.Equal(["ONE", "Two"], library.All.Where(p => p.IsCustom).Select(p => p.Name));
        Assert.Equal([1, 0], SavedTemplates().Select(p => p.Guides!.Count));
        Assert.Same(two, library.FindTemplate("two")); // untouched entries stay, so a list keeps its selection

        library.Remove(library.FindTemplate("one")!);
        Assert.Equal(["Two"], SavedTemplates().Select(p => p.Name));
    }

    [Fact]
    public void Two_open_copies_keep_each_others_templates()
    {
        var a = new PresetLibrary(FilePath);
        var b = new PresetLibrary(FilePath);
        a.Save("From A", Canvas(111, 222));
        b.Save("From B", Canvas(333, 444));
        Assert.Equal(["From A", "From B"], SavedTemplates().Select(p => p.Name));
        Assert.NotNull(b.FindTemplate("From A"));
    }

    [Fact]
    public void Names_must_be_filled_in_and_not_built_in()
    {
        Assert.NotNull(PresetLibrary.FindNameProblem("  "));
        Assert.NotNull(PresetLibrary.FindNameProblem("square "));
        Assert.Null(PresetLibrary.FindNameProblem("Flyer"));
    }

    [Fact]
    public void Sizes_saved_by_the_previous_version_still_work()
    {
        WriteFile("""[{"Name":"Flyer","Width":900,"Height":1200}]""");
        var library = new PresetLibrary(FilePath);
        var flyer = library.Find(Canvas(900, 1200, Colors.Black, new Guide(true, 5)))!;
        Assert.Equal("Flyer", flyer.Name);

        // It is only a size, so it leaves background and guides alone.
        var applied = flyer.ApplyTo(Canvas(10, 10, Colors.Black, new Guide(true, 5)));
        Assert.Equal((900, 1200, Colors.Black, 1), (applied.Width, applied.Height, applied.Background, applied.Guides.Count));

        library.Save("Other", Canvas(50, 50));
        Assert.Null(SavedTemplates().First().Background);
    }

    [Fact]
    public void Damaged_file_does_not_stop_the_app_and_is_kept_aside()
    {
        WriteFile("oops");
        var library = new PresetLibrary(FilePath);
        Assert.DoesNotContain(library.All, p => p.IsCustom);

        library.Save("Flyer", Canvas(900, 1200));
        Assert.Equal("oops", File.ReadAllText(FilePath + ".damaged"));
        Assert.Single(SavedTemplates());
    }

    [Fact]
    public void Unusable_entries_in_the_file_are_skipped()
    {
        WriteFile("""
            [null, {"Name":"Zero","Width":0,"Height":5}, {"Width":5,"Height":5}, {"Name":"Huge","Width":999999,"Height":5},
             {"Name":"Good","Width":50,"Height":60}, {"Name":"good","Width":70,"Height":80},
             {"Name":"Bad colour","Width":50,"Height":60,"Background":"nonsense"}]
            """);
        Assert.Equal(["Good", "Bad colour"], SavedTemplates().Select(p => p.Name));
    }
}
