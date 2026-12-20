namespace Larasharp.Framework.Console.Stubs;

public sealed record SourceFile(string RelativePath, string Content)
{
    internal void Check(string root)
    {
        var path = root;
        foreach (var segment in RelativePath.Split(Path.DirectorySeparatorChar))
        {
            path = Path.Combine(path, segment);
            if (new FileInfo(path).LinkTarget is not null)
                throw new IOException(CommandRegistry.Message("link"));
        }
        if (File.Exists(path) || Directory.Exists(path))
            throw new IOException($"{CommandRegistry.Message("exists")}: {RelativePath}");
    }
}
