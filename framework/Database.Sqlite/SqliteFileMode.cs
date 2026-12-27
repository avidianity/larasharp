namespace Larasharp.Framework.Database;

[System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
internal static class SqliteFileMode
{
    internal static void Apply(string path, UnixFileMode mode, Action<string, UnixFileMode> set)
    {
        try
        {
            set(path, mode);
        }
        catch (UnauthorizedAccessException)
        {
            // The creator's umask can restrict the file until the creator sets its final mode.
            Thread.Sleep(25);
            if (File.GetUnixFileMode(path) != mode)
                throw;
        }
    }
}
