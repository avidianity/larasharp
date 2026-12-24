using Larasharp.Framework.Database.Contracts;

namespace Larasharp.Framework.Database.Files;

/// <summary>Discovers source SQL files and plans or applies atomic writes and orphan removals.</summary>
internal static class SqlTranslationWorkspace
{
    internal static IReadOnlyList<SourceSqlEntry> DiscoverSources(SqlFolders folders, string sourceDriver)
    {
        var entries = new List<SourceSqlEntry>();
        DiscoverFolder(folders, sourceDriver, SqlFileKind.Migration, entries);
        DiscoverFolder(folders, sourceDriver, SqlFileKind.Query, entries);
        if (entries.Count == 0)
        {
            throw new InvalidOperationException(
                $"No SQL source files found under '{folders.RelativePath(SqlFileKind.Migration, sourceDriver)}' or '{folders.RelativePath(SqlFileKind.Query, sourceDriver)}'.");
        }
        return entries;
    }

    internal static void EnsureNoTargetCaseCollisions(SqlFolders folders, string target, IReadOnlyList<ParsedSqlFile> sources)
    {
        EnsureFolderCaseCollisions(folders, target, SqlFileKind.Migration, sources);
        EnsureFolderCaseCollisions(folders, target, SqlFileKind.Query, sources);
    }

    internal static SqlFileAction? TryDetectHandwritten(
        SqlFolders folders,
        string target,
        ParsedSqlFile source)
    {
        var fullTarget = Path.Combine(folders.FullPath(source.Kind, target), source.FileName);
        if (!File.Exists(fullTarget))
            return null;

        var existing = File.ReadAllText(fullTarget);
        var header = GeneratedFileHeader.TryParse(existing);
        var relativeTarget = $"{folders.RelativePath(source.Kind, target)}/{source.FileName}";
        if (header is null)
            return new SqlFileAction(target, relativeTarget, SqlFileActionKind.Handwritten, source.RelativePath);

        if (!header.BodyIntact)
        {
            var kind = string.Equals(header.SourceHash, source.SourceHash, StringComparison.Ordinal)
                ? SqlFileActionKind.Handwritten
                : SqlFileActionKind.HandwrittenSourceChanged;
            return new SqlFileAction(target, relativeTarget, kind, source.RelativePath);
        }

        return null;
    }

    /// <summary>Reads the handwritten migrations of a target by file name, also those without a source file.</summary>
    internal static Dictionary<string, string> ReadHandwrittenMigrations(SqlFolders folders, string target) =>
        ListTargetSqlFiles(folders.FullPath(SqlFileKind.Migration, target))
            .Select(static path => (Name: Path.GetFileName(path), Sql: File.ReadAllText(path)))
            .Where(static file => GeneratedFileHeader.TryParse(file.Sql) is not { BodyIntact: true })
            .ToDictionary(static file => file.Name, static file => file.Sql, StringComparer.Ordinal);

    internal static (IReadOnlyList<SqlFileAction> Actions, IReadOnlyList<PlannedWrite> Writes, IReadOnlyList<string> Deletes) Plan(
        SqlFolders folders,
        IReadOnlyList<string> targets,
        IReadOnlyList<ParsedSqlFile> sources,
        IReadOnlyDictionary<string, IReadOnlyList<SqlTargetOutput>> outputsByTarget,
        IReadOnlyList<SqlFileAction> presetActions,
        IReadOnlyDictionary<string, HashSet<string>> skippedByTarget)
    {
        var actions = new List<SqlFileAction>(presetActions);
        var writes = new List<PlannedWrite>();
        var deletes = new List<string>();

        foreach (var target in targets)
        {
            var skipped = skippedByTarget[target];
            var expectedMigrations = BuildExpectedSet(sources, SqlFileKind.Migration, skipped);
            var expectedQueries = BuildExpectedSet(sources, SqlFileKind.Query, skipped);

            foreach (var output in outputsByTarget[target])
                PlanOutput(folders, target, output, actions, writes);

            PlanOrphans(folders, target, SqlFileKind.Migration, expectedMigrations, actions, deletes);
            PlanOrphans(folders, target, SqlFileKind.Query, expectedQueries, actions, deletes);
        }

        return (actions, writes, deletes);
    }

    internal static void Apply(IReadOnlyList<PlannedWrite> writes, IReadOnlyList<string> deletes)
    {
        AtomicFileWriter.WriteAll(writes);
        foreach (var deletePath in deletes)
        {
            if (File.Exists(deletePath))
                File.Delete(deletePath);
        }
    }

    private static HashSet<string> BuildExpectedSet(
        IReadOnlyList<ParsedSqlFile> sources,
        SqlFileKind kind,
        HashSet<string> skipped)
    {
        var expected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var source in sources)
        {
            if (source.Kind == kind && !skipped.Contains(source.RelativePath))
                expected.Add(source.FileName);
        }
        return expected;
    }

    private static void DiscoverFolder(
        SqlFolders folders,
        string sourceDriver,
        SqlFileKind kind,
        List<SourceSqlEntry> entries)
    {
        var fullFolder = folders.FullPath(kind, sourceDriver);
        if (!Directory.Exists(fullFolder))
            return;

        var files = Directory.EnumerateFiles(fullFolder, "*", SearchOption.TopDirectoryOnly)
            .Where(static path => path.EndsWith(".sql", StringComparison.OrdinalIgnoreCase))
            .OrderBy(static path => Path.GetFileName(path), StringComparer.Ordinal)
            .ToArray();

        var relativeFolder = folders.RelativePath(kind, sourceDriver);
        EnsureNoCaseCollisions(files, relativeFolder);

        foreach (var fullPath in files)
        {
            var fileName = Path.GetFileName(fullPath);
            var relativePath = $"{relativeFolder}/{fileName}";
            var raw = File.ReadAllText(fullPath);
            entries.Add(new SourceSqlEntry(relativePath, fileName, kind, raw));
        }
    }

    private static string[] ListTargetSqlFiles(string fullFolder) =>
        Directory.Exists(fullFolder)
            ? Directory.EnumerateFiles(fullFolder, "*", SearchOption.TopDirectoryOnly)
                .Where(static path => path.EndsWith(".sql", StringComparison.OrdinalIgnoreCase))
                .OrderBy(static path => Path.GetFileName(path), StringComparer.Ordinal)
                .ToArray()
            : [];

    private static void EnsureFolderCaseCollisions(
        SqlFolders folders,
        string target,
        SqlFileKind kind,
        IReadOnlyList<ParsedSqlFile> sources)
    {
        var relativeFolder = folders.RelativePath(kind, target);
        var existingPaths = ListTargetSqlFiles(folders.FullPath(kind, target));
        if (existingPaths.Length == 0)
            return;

        EnsureNoCaseCollisions(existingPaths, relativeFolder);

        var byIgnoreCase = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in existingPaths)
        {
            var name = Path.GetFileName(path);
            byIgnoreCase[name] = name;
        }

        foreach (var source in sources)
        {
            if (source.Kind == kind
                && byIgnoreCase.TryGetValue(source.FileName, out var existing)
                && !string.Equals(existing, source.FileName, StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"Target file '{relativeFolder}/{existing}' differs from source '{source.RelativePath}' only by case.");
            }
        }
    }

    internal static void EnsureNoCaseCollisions(string[] files, string relativeFolder)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var fullPath in files)
        {
            var fileName = Path.GetFileName(fullPath);
            if (!seen.Add(fileName))
            {
                throw new InvalidOperationException(
                    $"Folder '{relativeFolder}' contains SQL files that differ only by case: '{fileName}'.");
            }
        }
    }

    private static void PlanOutput(
        SqlFolders folders,
        string target,
        SqlTargetOutput output,
        List<SqlFileAction> actions,
        List<PlannedWrite> writes)
    {
        var relativeTarget = $"{folders.RelativePath(output.Source.Kind, target)}/{output.Source.FileName}";
        var fullTarget = Path.Combine(folders.FullPath(output.Source.Kind, target), output.Source.FileName);
        var rendered = GeneratedFileHeader.Render(output.Source.RelativePath, output.Source.SourceHash, output.RenderedBody!);

        if (!File.Exists(fullTarget))
        {
            actions.Add(new SqlFileAction(target, relativeTarget, SqlFileActionKind.Created, output.Source.RelativePath));
            writes.Add(new PlannedWrite(fullTarget, rendered));
            return;
        }

        var existingNormalized = GeneratedFileHeader.NormalizeText(File.ReadAllText(fullTarget));
        if (string.Equals(existingNormalized, rendered, StringComparison.Ordinal))
        {
            actions.Add(new SqlFileAction(target, relativeTarget, SqlFileActionKind.Unchanged, output.Source.RelativePath));
            return;
        }

        actions.Add(new SqlFileAction(target, relativeTarget, SqlFileActionKind.Updated, output.Source.RelativePath));
        writes.Add(new PlannedWrite(fullTarget, rendered));
    }

    private static void PlanOrphans(
        SqlFolders folders,
        string target,
        SqlFileKind kind,
        HashSet<string> expectedFiles,
        List<SqlFileAction> actions,
        List<string> deletes)
    {
        foreach (var fullPath in ListTargetSqlFiles(folders.FullPath(kind, target)))
        {
            var fileName = Path.GetFileName(fullPath);
            if (expectedFiles.Contains(fileName))
                continue;

            var existing = File.ReadAllText(fullPath);
            var header = GeneratedFileHeader.TryParse(existing);
            if (header is null || !header.BodyIntact)
                continue;

            var relativeTarget = $"{folders.RelativePath(kind, target)}/{fileName}";
            actions.Add(new SqlFileAction(target, relativeTarget, SqlFileActionKind.Deleted, header.SourcePath));
            deletes.Add(fullPath);
        }
    }

    internal sealed record SourceSqlEntry(string RelativePath, string FileName, SqlFileKind Kind, string RawContent);

    internal sealed record PlannedWrite(string FullPath, string Content);
}
