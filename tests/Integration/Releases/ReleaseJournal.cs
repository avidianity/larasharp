namespace Larasharp.Tests.Integration.Releases;

/// <summary>Records in one file what the processes of several releases did, in order.</summary>
internal sealed class ReleaseJournal(string root)
{
    private readonly string path = Path.Combine(root, "journal.txt");

    internal void Add(string entry)
    {
        using var file = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
        file.Write(System.Text.Encoding.UTF8.GetBytes($"{entry}\n"));
    }

    internal string[] Read()
    {
        if (!File.Exists(path))
            return [];
        using var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
        return reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries);
    }
}
