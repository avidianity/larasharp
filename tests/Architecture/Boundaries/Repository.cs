using Larasharp.Framework.Console;

namespace Larasharp.Tests.Architecture.Boundaries;

/// <summary>Finds files of the repository. The rules read files and not assemblies, so a new package takes part without a reference to it.</summary>
internal static class Repository
{
    internal static string Root { get; } = ProjectRoot.Find(AppContext.BaseDirectory);

    internal static string Relative(string path) => Path.GetRelativePath(Root, path).Replace('\\', '/');

    internal static string Read(string relativePath) => File.ReadAllText(Path.Combine(Root, relativePath));

    /// <summary>Returns the relative paths of all files with this extension, without build output.</summary>
    internal static string[] Files(string folder, string extension) =>
    [
        .. new DirectoryInfo(Path.Combine(Root, folder)).EnumerateDirectories()
            .Where(static directory => directory.Name is not ("bin" or "obj"))
            .SelectMany(directory => Files(Relative(directory.FullName), extension))
            .Concat(Directory.EnumerateFiles(Path.Combine(Root, folder), "*" + extension).Select(Relative))
            .Order(StringComparer.Ordinal),
    ];
}
