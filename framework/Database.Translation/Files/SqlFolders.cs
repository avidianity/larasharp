using Larasharp.Framework.Database.Contracts;

namespace Larasharp.Framework.Database.Files;

/// <summary>Locates the <c>migrations</c> and <c>queries</c> folders of each driver under one database folder.</summary>
internal sealed class SqlFolders
{
    private readonly string rootPath;
    private readonly string databasePath;

    internal SqlFolders(string rootPath, string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        var segments = databasePath.Trim().Replace('\\', '/').TrimEnd('/').Split('/');
        if (Path.IsPathRooted(databasePath) || segments.Any(static segment => segment is "" or "." or ".."))
            throw new ArgumentException($"The database folder '{databasePath}' must be a path below the base path, such as 'database/tenant'.", nameof(databasePath));
        this.rootPath = rootPath;
        this.databasePath = string.Join('/', segments);
    }

    /// <summary>Gets the folder of a driver, relative to the base path and with forward slashes.</summary>
    internal string RelativePath(SqlFileKind kind, string driver) =>
        $"{databasePath}/{(kind == SqlFileKind.Migration ? "migrations" : "queries")}/{driver}";

    internal string FullPath(SqlFileKind kind, string driver) => Path.Combine(rootPath, RelativePath(kind, driver));
}
