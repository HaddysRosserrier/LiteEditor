using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using LiteEditor.Imaging;

namespace LiteEditor.Models;

/// <summary>All open canvases and which one is in front.</summary>
public sealed class Workspace : INotifyPropertyChanged
{
    private CanvasDocument? _active;
    private string _status = "";
    private int _untitledCount;

    public event PropertyChangedEventHandler? PropertyChanged;

    public ObservableCollection<CanvasDocument> Documents { get; } = [];

    public CanvasDocument? Active
    {
        get => _active;
        set
        {
            if (_active == value) return;
            _active?.Commit();
            _active = value;
            Notify();
            Notify(nameof(HasActive));
        }
    }

    public bool HasActive => Active != null;

    public string Status
    {
        get => _status;
        set
        {
            _status = value;
            Notify();
        }
    }

    /// <summary>Opens an empty canvas: Full HD, or as described by a preset.</summary>
    public CanvasDocument NewCanvas(CanvasPreset? preset = null)
    {
        var blank = CanvasState.Blank(1920, 1080);
        return Open(new CanvasDocument($"Canvas {++_untitledCount}", preset?.ApplyTo(blank) ?? blank));
    }

    public CanvasDocument OpenPhoto(LoadedPhoto photo) => Open(CanvasDocument.FromPhoto(photo));

    /// <summary>The open canvas that was loaded from or saved to this file, if any.</summary>
    public CanvasDocument? FindByPath(string path)
    {
        var full = Path.GetFullPath(path);
        return Documents.FirstOrDefault(d => string.Equals(d.FilePath, full, StringComparison.OrdinalIgnoreCase));
    }

    public void Close(CanvasDocument document)
    {
        var index = Documents.IndexOf(document);
        if (index < 0) return;
        if (Active == document)
            Active = Documents.Count == 1 ? null : Documents[index == Documents.Count - 1 ? index - 1 : index + 1];
        Documents.RemoveAt(index);
    }

    /// <summary>Switches to the next (+1) or previous (-1) canvas, wrapping around.</summary>
    public void Cycle(int step)
    {
        if (Active == null) return;
        var count = Documents.Count;
        Active = Documents[(Documents.IndexOf(Active) + step + count) % count];
    }

    public CanvasDocument Open(CanvasDocument document)
    {
        Documents.Add(document);
        Active = document;
        return document;
    }

    private void Notify([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
