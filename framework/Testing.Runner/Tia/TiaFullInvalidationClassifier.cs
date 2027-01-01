namespace Larasharp.Framework.Testing.Runner.Tia;

internal static class TiaFullInvalidationClassifier
{
    private static readonly string[] BuildExtensions = [".csproj", ".fsproj", ".vbproj", ".props", ".targets", ".slnx", ".sln"];
    private static readonly string[] BuildFileNames = ["global.json", "nuget.config", "packages.lock.json"];
    private static readonly string[] DocExtensions = [".md", ".txt", ".rst"];

    internal static (bool FullInvalidation, string? Reason) Classify(
        IEnumerable<string> changedPaths,
        string? storedEnvironmentFingerprint,
        string currentEnvironmentFingerprint)
    {
        if (!string.IsNullOrEmpty(storedEnvironmentFingerprint)
            && !string.Equals(storedEnvironmentFingerprint, currentEnvironmentFingerprint, StringComparison.Ordinal))
        {
            return (true, "runtime/OS/environment fingerprint changed");
        }

        foreach (var rawPath in changedPaths)
        {
            var path = Normalize(rawPath);
            var reason = MatchFullInvalidationPath(path);
            if (reason is not null)
                return (true, $"{reason} ({path})");
        }

        return (false, null);
    }

    internal static bool IsDocumentationPath(string repoRelativePath)
    {
        var path = Normalize(repoRelativePath);
        if (path.StartsWith("docs/", StringComparison.OrdinalIgnoreCase))
            return true;

        var fileName = Path.GetFileName(path);
        if (fileName.StartsWith("README", StringComparison.OrdinalIgnoreCase)
            || fileName.StartsWith("LICENSE", StringComparison.OrdinalIgnoreCase)
            || fileName.Equals("CHANGELOG.md", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return HasExtension(fileName, DocExtensions);
    }

    private static string? MatchFullInvalidationPath(string path)
    {
        var fileName = Path.GetFileName(path);
        if (IsBuildOrPackageFile(fileName))
            return "build or package configuration changed";
        if (IsConfigOrEnvironmentFile(path, fileName))
            return "environment or configuration file changed";
        if (IsBootstrapOrProgramFile(path, fileName))
            return "application bootstrap or program file changed";
        if (IsMigrationOrSeederFile(path))
            return "migration or seeder changed";
        if (IsSourceGeneratorFile(path))
            return "source generator changed";
        return null;
    }

    private static bool IsBuildOrPackageFile(string fileName) =>
        HasExtension(fileName, BuildExtensions)
        || BuildFileNames.Any(name => fileName.Equals(name, StringComparison.OrdinalIgnoreCase));

    private static bool IsConfigOrEnvironmentFile(string path, string fileName) =>
        fileName.Equals(".env", StringComparison.OrdinalIgnoreCase)
        || fileName.StartsWith(".env.", StringComparison.OrdinalIgnoreCase)
        || (fileName.StartsWith("appsettings", StringComparison.OrdinalIgnoreCase)
            && fileName.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
        || HasSegment(path, "config");

    private static bool IsBootstrapOrProgramFile(string path, string fileName) =>
        HasSegment(path, "bootstrap")
        || fileName.Equals("Program.cs", StringComparison.OrdinalIgnoreCase)
        || fileName.Equals("AssemblyInfo.cs", StringComparison.OrdinalIgnoreCase);

    private static bool IsMigrationOrSeederFile(string path) =>
        HasSegment(path, "migrations")
        || HasSegment(path, "seeders");

    private static bool IsSourceGeneratorFile(string path)
    {
        foreach (var segment in path.Split('/'))
        {
            if (segment.Equals("Generators", StringComparison.OrdinalIgnoreCase)
                || segment.EndsWith(".Generators", StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    private static bool HasSegment(string path, string segment) =>
        path.StartsWith(segment + "/", StringComparison.OrdinalIgnoreCase)
        || path.Contains("/" + segment + "/", StringComparison.OrdinalIgnoreCase);

    private static bool HasExtension(string fileName, string[] extensions)
    {
        foreach (var extension in extensions)
        {
            if (fileName.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    private static string Normalize(string path) => path.Replace('\\', '/').TrimStart('/');
}
