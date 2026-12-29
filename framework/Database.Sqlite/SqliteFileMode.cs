using System.Diagnostics;

namespace Larasharp.Framework.Database;

[System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
internal static class SqliteFileMode
{
    internal static void Apply(string path, UnixFileMode mode, Action<string, UnixFileMode> set, Action<int>? sleep = null)
    {
        try
        {
            set(path, mode);
        }
        catch (UnauthorizedAccessException)
        {
            // The creator's umask can restrict the file until the creator sets its final mode.
            var started = Stopwatch.GetTimestamp();
            while (File.GetUnixFileMode(path) != mode)
            {
                if (Stopwatch.GetElapsedTime(started) >= TimeSpan.FromSeconds(1))
                    throw;
                (sleep ?? Thread.Sleep)(25);
            }
        }
    }
}
