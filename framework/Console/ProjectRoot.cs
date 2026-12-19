namespace Larasharp.Framework.Console;

internal static class ProjectRoot
{
    internal static string Find(string workingDirectory)
    {
        for (var folder = new DirectoryInfo(workingDirectory); folder != null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, "app", "Larasharp.App.csproj")))
                return folder.FullName;
        }
        return workingDirectory;
    }
}
