using System.IO;
using System.Text;

namespace SoundSource;

/// <summary>
/// Writing a file someone would lose work over, without a window in which it is half written.
///
/// File.WriteAllText truncates first and writes second, so a crash, a full disk or a machine
/// losing power between the two leaves an empty or cut-off settings.json or .sndsrc behind: the
/// AES key and paks folder gone, or a project that no longer opens. Here the text goes to a
/// file beside the target and is moved over it only once it is all on disk, which on every
/// file system this runs on replaces the old file in one step.
/// </summary>
public static class SafeFile
{
    /// <param name="keepBackup">
    /// Keep the version being replaced as <c>{path}.bak</c>, so one bad save is not the end
    /// of a project. Best effort: a backup that cannot be written does not stop the save.
    /// </param>
    public static void WriteAllText(string path, string text, Encoding encoding = null, bool keepBackup = false)
    {
        var full = Path.GetFullPath(path);
        var dir = Path.GetDirectoryName(full)!;
        Directory.CreateDirectory(dir);

        var tmp = Path.Combine(dir, $".{Path.GetFileName(full)}.{Guid.NewGuid():N}.tmp");
        try
        {
            using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var w = new StreamWriter(fs, encoding ?? new UTF8Encoding(false)))
            {
                w.Write(text);
                w.Flush();
                fs.Flush(flushToDisk: true);
            }

            if (keepBackup && File.Exists(full))
            {
                try { File.Copy(full, full + ".bak", overwrite: true); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }

            File.Move(tmp, full, overwrite: true);
        }
        finally
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>
    /// Put a file that could not be read aside under a dated name, so the next save cannot
    /// overwrite it and whatever is in it can still be recovered by hand. Returns where it
    /// went, or null when it could not be moved.
    /// </summary>
    public static string SetAside(string path, string why = "corrupt")
    {
        try
        {
            if (!File.Exists(path)) return null;
            var to = $"{path}.{why}-{DateTime.Now:yyyyMMdd-HHmmss}";
            File.Copy(path, to, overwrite: true);
            return to;
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }
}
