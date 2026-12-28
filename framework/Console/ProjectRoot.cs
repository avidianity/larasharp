namespace Larasharp.Framework.Console;

public static class ProjectRoot
{
    public static bool IsSource(string root)
    {
        var app = Path.Combine(root, "app");
        return Directory.Exists(app) && Directory.EnumerateFiles(app, "*.csproj").Any();
    }

    public static string Find(string workingDirectory)
    {
        for (var folder = new DirectoryInfo(workingDirectory); folder != null; folder = folder.Parent)
        {
            if (IsSource(folder.FullName))
                return folder.FullName;
        }
        return workingDirectory;
    }

    /// <summary>Reads application and test namespaces for code generation.</summary>
    public static (string App, string Tests) Namespaces(string root)
    {
        var appDir = Path.Combine(root, "app");
        var project = Directory.Exists(appDir) ? Directory.EnumerateFiles(appDir, "*.csproj").FirstOrDefault() : null;
        if (project is null)
            return ("Larasharp.App", "Larasharp.Tests");
        var app = Path.GetFileNameWithoutExtension(project);
        var stem = app.EndsWith(".App", StringComparison.Ordinal) ? app[..^4] : app;
        return (app, stem + ".Tests");
    }
}
