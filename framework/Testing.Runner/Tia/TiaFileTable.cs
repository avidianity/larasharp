using System.Globalization;
using System.Text;
using Larasharp.Framework.Testing.Runner.Timings;

namespace Larasharp.Framework.Testing.Runner.Tia;

internal sealed class TiaFileTable
{
    private readonly Dictionary<string, int> pathToId = new(StringComparer.Ordinal);
    private readonly Dictionary<int, string> idToPath = [];
    private int nextId = 1;

    internal IReadOnlyDictionary<int, string> IdToPath => idToPath;

    internal IReadOnlyDictionary<string, int> PathToId => pathToId;

    internal int GetOrAssign(string repoRelativePath)
    {
        var normalized = Normalize(repoRelativePath);
        if (pathToId.TryGetValue(normalized, out var existing))
            return existing;

        var id = nextId++;
        pathToId[normalized] = id;
        idToPath[id] = normalized;
        return id;
    }

    internal bool TryGetPath(int fileId, out string path) => idToPath.TryGetValue(fileId, out path!);

    internal bool TryGetId(string repoRelativePath, out int fileId) =>
        pathToId.TryGetValue(Normalize(repoRelativePath), out fileId);

    internal void Register(int id, string repoRelativePath)
    {
        if (id <= 0 || string.IsNullOrWhiteSpace(repoRelativePath))
            return;

        var normalized = Normalize(repoRelativePath);
        idToPath[id] = normalized;
        pathToId[normalized] = id;
        if (id >= nextId)
            nextId = id + 1;
    }

    internal static string MapFilePath(string repoRoot) =>
        Path.Combine(Path.GetFullPath(repoRoot), ".larasharp", "tia", "file-map.txt");

    internal static string AssemblyMapPath(string assemblyPath) =>
        Path.ChangeExtension(assemblyPath, ".tia.map");

    internal static TiaFileTable LoadForRepository(string repoRoot, string? outputDirectory = null)
    {
        var table = new TiaFileTable();
        LoadFromFile(MapFilePath(repoRoot), table);
        if (!string.IsNullOrWhiteSpace(outputDirectory) && Directory.Exists(outputDirectory))
        {
            foreach (var mapFile in Directory.EnumerateFiles(outputDirectory, "*.tia.map").OrderBy(static f => f, StringComparer.Ordinal))
                LoadFromFile(mapFile, table);
        }

        return table;
    }

    internal void SaveToFile(string path)
    {
        var builder = new StringBuilder();
        foreach (var (id, filePath) in idToPath.OrderBy(static pair => pair.Key))
        {
            builder.Append(id.ToString(CultureInfo.InvariantCulture));
            builder.Append('\t');
            builder.AppendLine(filePath);
        }

        TimingFileWriter.WriteUtf8Line(path, builder.ToString().TrimEnd('\r', '\n'));
    }

    internal static void SaveSubset(string path, IEnumerable<(int Id, string Path)> entries)
    {
        var builder = new StringBuilder();
        foreach (var (id, filePath) in entries.OrderBy(static item => item.Id))
        {
            builder.Append(id.ToString(CultureInfo.InvariantCulture));
            builder.Append('\t');
            builder.AppendLine(Normalize(filePath));
        }

        TimingFileWriter.WriteUtf8Line(path, builder.ToString().TrimEnd('\r', '\n'));
    }

    internal static string Normalize(string path) => path.Replace('\\', '/').TrimStart('/');

    internal static string EnsureTrailingSeparator(string path) =>
        Path.EndsInDirectorySeparator(path) ? path : path + Path.DirectorySeparatorChar;

    internal static string CanonicalizePath(string path)
    {
        var full = Path.GetFullPath(path);
        var pending = new Stack<string>();
        var current = full;

        while (!Directory.Exists(current) && !File.Exists(current))
        {
            var parent = Path.GetDirectoryName(current);
            if (string.IsNullOrEmpty(parent) || string.Equals(parent, current, StringComparison.Ordinal))
                return full;

            pending.Push(Path.GetFileName(current));
            current = parent;
        }

        var resolved = Directory.Exists(current)
            ? ResolveDirectoryTarget(current)
            : ResolveFileTarget(current);
        return CombineRemaining(resolved, pending);
    }

    private static string ResolveDirectoryTarget(string directory)
    {
        var segments = new Stack<string>();
        var info = new DirectoryInfo(directory);

        while (true)
        {
            if (info.ResolveLinkTarget(returnFinalTarget: true) is { } link)
                return CombineRemaining(link.FullName, segments);

            if (info.Parent is null)
                return CombineRemaining(info.FullName, segments);

            segments.Push(info.Name);
            info = info.Parent;
        }
    }

    private static string ResolveFileTarget(string filePath)
    {
        var info = new FileInfo(filePath);
        if (info.ResolveLinkTarget(returnFinalTarget: true) is { } link)
            return link.FullName;

        return Path.Combine(ResolveDirectoryTarget(info.DirectoryName!), info.Name);
    }

    private static string CombineRemaining(string root, Stack<string> segments)
    {
        var result = root;
        while (segments.Count > 0)
            result = Path.Combine(result, segments.Pop());
        return result;
    }

    private static void LoadFromFile(string path, TiaFileTable table)
    {
        if (!File.Exists(path))
            return;

        foreach (var line in File.ReadLines(path))
        {
            var tab = line.IndexOf('\t', StringComparison.Ordinal);
            if (tab <= 0 || tab >= line.Length - 1)
                continue;

            if (int.TryParse(line.AsSpan(0, tab), NumberStyles.Integer, CultureInfo.InvariantCulture, out var id))
                table.Register(id, line[(tab + 1)..]);
        }
    }
}
