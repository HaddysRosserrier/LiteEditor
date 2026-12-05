using System.IO;

namespace LiteEditor.Imaging;

public static class AtomicFile
{
    /// <summary>
    /// Writes to a temporary file and then swaps it in, so a failed save never damages an existing file.
    /// </summary>
    public static void Write(string path, Action<Stream> write)
    {
        var temp = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, $".{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = File.Create(temp)) write(stream);
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            File.Delete(temp);
        }
    }
}
