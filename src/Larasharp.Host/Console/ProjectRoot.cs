namespace Larasharp.Host;

internal static class ProjectRoot
{
    internal static string Find(string workingDirectory)
    {
        for (var folder = new DirectoryInfo(workingDirectory); folder != null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, "Larasharp.slnx")))
                return folder.FullName;
        }
        return workingDirectory;
    }
}
