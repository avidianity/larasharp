using System.Reflection;

namespace Larasharp.Framework.Testing.Runner.Timings;

internal static class ProjectIdentityResolver
{
    internal const string ProjectFullPathMetadataKey = "Larasharp.Testing.ProjectFullPath";
    internal const string ConfigurationMetadataKey = "Larasharp.Testing.Configuration";

    internal static string ResolveRepoRoot(Assembly assembly)
    {
        var projectFullPath = GetMetadata(assembly, ProjectFullPathMetadataKey);
        var start = !string.IsNullOrWhiteSpace(projectFullPath)
            ? Path.GetDirectoryName(Path.GetFullPath(projectFullPath))
            : AppContext.BaseDirectory;
        return FindRepositoryRoot(start) ?? start ?? Directory.GetCurrentDirectory();
    }

    internal static string ResolveConfiguration(Assembly assembly) =>
        GetMetadata(assembly, ConfigurationMetadataKey) ?? "Debug";

    internal static string ResolveProjectKey(Assembly assembly)
    {
        var projectFullPath = GetMetadata(assembly, ProjectFullPathMetadataKey);
        if (!string.IsNullOrWhiteSpace(projectFullPath))
            return ToRepoRelativePosixPath(projectFullPath);

        return assembly.GetName().Name ?? "unknown";
    }

    internal static string ToRepoRelativePosixPath(string fullPath)
    {
        var normalized = Path.GetFullPath(fullPath);
        var root = FindRepositoryRoot(Path.GetDirectoryName(normalized));
        if (root is not null)
            return Path.GetRelativePath(root, normalized).Replace('\\', '/');

        return Path.GetFileName(normalized);
    }

    internal static string? FindRepositoryRoot(string? startDirectory)
    {
        if (string.IsNullOrWhiteSpace(startDirectory))
            return null;

        var current = new DirectoryInfo(startDirectory);
        string? solutionRoot = null;
        while (current is not null)
        {
            var gitPath = Path.Combine(current.FullName, ".git");
            if (Directory.Exists(gitPath) || File.Exists(gitPath))
                return current.FullName;

            if (solutionRoot is null && current.Exists
                && (current.EnumerateFiles("*.slnx").Any() || current.EnumerateFiles("*.sln").Any()))
            {
                solutionRoot = current.FullName;
            }

            current = current.Parent;
        }

        return solutionRoot;
    }

    private static string? GetMetadata(Assembly assembly, string key) =>
        assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(attribute => string.Equals(attribute.Key, key, StringComparison.Ordinal))
            ?.Value;
}
