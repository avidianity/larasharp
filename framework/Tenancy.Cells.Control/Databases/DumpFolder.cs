using Larasharp.Framework.Tenancy.Exceptions;

namespace Larasharp.Framework.Tenancy.Databases;

/// <summary>The folder for the dump of one move. Only the user of the control tool can read it, and it goes away at the end.</summary>
internal sealed class DumpFolder : IDisposable
{
    private const UnixFileMode Private = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    private readonly string path;

    private DumpFolder(string path) => this.path = path;

    /// <summary>Gets the place for the files. The tool makes this folder itself.</summary>
    internal string Files => Path.Combine(path, "dump");

    internal static DumpFolder Create(string root, Guid move)
    {
        Delete(root, move);
        var folder = PathOf(root, move);
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(folder);
            return new DumpFolder(folder);
        }

        Directory.CreateDirectory(folder, Private);
        return File.GetUnixFileMode(folder) == Private
            ? new DumpFolder(folder)
            : throw new TenancyException($"Other users can read the folder '{folder}'. Delete it, and then start the move again.");
    }

    /// <summary>Deletes what a killed process left.</summary>
    internal static void Delete(string root, Guid move)
    {
        var folder = PathOf(root, move);
        if (Directory.Exists(folder))
            Directory.Delete(folder, recursive: true);
    }

    public void Dispose()
    {
        if (Directory.Exists(path))
            Directory.Delete(path, recursive: true);
    }

    private static string PathOf(string root, Guid move) => Path.Combine(root, ServerSession.NameOf(move));
}
