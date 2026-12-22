using Larasharp.Framework.Configuration;

namespace Larasharp.Tests.Support.Core;

internal sealed class TempWorkspace : IDisposable
{
    private readonly DirectoryInfo directory;

    internal TempWorkspace(string prefix = "larasharp-test-")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(prefix);
        directory = Directory.CreateTempSubdirectory(prefix);
    }

    internal string Root => directory.FullName;

    internal string Name => directory.Name;

    internal string PathOf(params string[] segments)
    {
        ArgumentNullException.ThrowIfNull(segments);
        if (segments.Length == 0)
            return Root;

        var parts = new string[segments.Length + 1];
        parts[0] = Root;
        Array.Copy(segments, 0, parts, 1, segments.Length);
        return Path.Combine(parts);
    }

    internal string CreateSubdirectory(string relativePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(relativePath);
        var path = PathOf(relativePath);
        Directory.CreateDirectory(path);
        return path;
    }

    internal string WriteFile(string relativePath, string content)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(relativePath);
        ArgumentNullException.ThrowIfNull(content);
        var path = PrepareParent(relativePath);
        File.WriteAllText(path, content);
        return path;
    }

    internal string WriteOwnerOnly(string relativePath, string content, bool overwrite = true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(relativePath);
        ArgumentNullException.ThrowIfNull(content);
        var path = PrepareParent(relativePath);
        FileProtection.WriteOwnerOnly(path, content, overwrite: overwrite);
        return path;
    }

    public void Dispose()
    {
        if (!Directory.Exists(Root))
            return;

        try
        {
            directory.Delete(recursive: true);
        }
        catch (IOException)
        {
            // Ignore transient Windows file handle release delays during test cleanup.
        }
        catch (UnauthorizedAccessException)
        {
            // Ignore transient Windows permission/lock delays during test cleanup.
        }
    }

    private string PrepareParent(string relativePath)
    {
        var path = PathOf(relativePath);
        if (Path.GetDirectoryName(path) is { Length: > 0 } parent)
            Directory.CreateDirectory(parent);
        return path;
    }
}
