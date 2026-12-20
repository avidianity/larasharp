namespace Larasharp.Framework.Console;

public static class ProjectRoot
{
    public static bool IsSource(string root) => File.Exists(Path.Combine(root, "app", "Larasharp.App.csproj"));

    public static string Find(string workingDirectory)
    {
        for (var folder = new DirectoryInfo(workingDirectory); folder != null; folder = folder.Parent)
        {
            if (IsSource(folder.FullName))
                return folder.FullName;
        }
        return workingDirectory;
    }
}
