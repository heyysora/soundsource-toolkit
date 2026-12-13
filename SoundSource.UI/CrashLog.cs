using System.IO;

namespace SoundSource.UI;

/// <summary>
/// Where an error nobody caught is written down.
///
/// The window starts most of its work as a task it does not wait for (a button's click
/// handler cannot be async all the way down), so an exception escaping one of those used
/// to vanish: the status line stayed on "building…" and nothing anywhere said why. One
/// escaping on the drawing thread took the whole window down, with the project's unsaved
/// work in it. Both now end up in a dated log in the settings folder, and the window
/// stays up and says where that log is.
/// </summary>
public static class CrashLog
{
    public static string Dir => Path.Combine(Settings.AppDataDir, "logs");

    /// <summary>Append one error to today's log. Returns the log's path, or null when it could not be written.</summary>
    public static string Write(string where, Exception ex)
    {
        if (ex is null) return null;
        try
        {
            Directory.CreateDirectory(Dir);
            var path = Path.Combine(Dir, $"errors-{DateTime.Now:yyyy-MM-dd}.log");
            var version = typeof(CrashLog).Assembly.GetName().Version;
            File.AppendAllText(path,
                $"---- {DateTime.Now:yyyy-MM-dd HH:mm:ss}  {where}  SoundSource {version}  " +
                $"{System.Runtime.InteropServices.RuntimeInformation.OSDescription}{Environment.NewLine}" +
                ex + Environment.NewLine + Environment.NewLine);
            return path;
        }
        catch
        {
            // Nowhere to write it. The status line still says what happened.
            return null;
        }
    }

    /// <summary>The innermost message, which is the one that names the actual problem.</summary>
    public static string Short(Exception ex)
    {
        while (ex is AggregateException { InnerExceptions.Count: 1 } agg) ex = agg.InnerExceptions[0];
        return ex?.InnerException is { } inner && ex is System.Reflection.TargetInvocationException
            ? inner.Message : ex?.Message ?? "";
    }
}
