using Larasharp.Framework.Database.Contracts;

namespace Larasharp.Framework.Database.Files;

/// <summary>Discovers source SQL files and plans or applies atomic writes and orphan removals.</summary>
internal static class SqlTranslationWorkspace
{
    internal static IReadOnlyList<SourceSqlEntry> DiscoverSources(string rootPath, string sourceDriver)
    {
        var entries = new List<SourceSqlEntry>();
        DiscoverFolder(rootPath, Path.Combine("database", "migrations", sourceDriver), SqlFileKind.Migration, entries);
        DiscoverFolder(rootPath, Path.Combine("database", "queries", sourceDriver), SqlFileKind.Query, entries);
        return entries;
    }

    internal static SqlFileAction? TryDetectHandwritten(
        string rootPath,
        string target,
        ParsedSqlFile source)
    {
        var folderSegment = source.Kind == SqlFileKind.Migration ? "migrations" : "queries";
        var fullTarget = Path.Combine(rootPath, "database", folderSegment, target, source.FileName);
        if (!File.Exists(fullTarget))
            return null;

        var existing = File.ReadAllText(fullTarget);
        var header = GeneratedFileHeader.TryParse(existing);
        var relativeTarget = $"database/{folderSegment}/{target}/{source.FileName}";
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

    internal static (IReadOnlyList<SqlFileAction> Actions, IReadOnlyList<PlannedWrite> Writes, IReadOnlyList<string> Deletes) Plan(
        string rootPath,
        IReadOnlyList<string> targets,
        IReadOnlyList<ParsedSqlFile> sources,
        IReadOnlyDictionary<string, IReadOnlyList<SqlTargetOutput>> outputsByTarget,
        IReadOnlyList<SqlFileAction> handwrittenActions)
    {
        var actions = new List<SqlFileAction>(handwrittenActions);
        var writes = new List<PlannedWrite>();
        var deletes = new List<string>();

        var expectedByKind = new Dictionary<SqlFileKind, HashSet<string>>
        {
            [SqlFileKind.Migration] = new(StringComparer.OrdinalIgnoreCase),
            [SqlFileKind.Query] = new(StringComparer.OrdinalIgnoreCase),
        };
        foreach (var source in sources)
            expectedByKind[source.Kind].Add(source.FileName);

        foreach (var target in targets)
        {
            foreach (var output in outputsByTarget[target])
                PlanOutput(rootPath, target, output, actions, writes);

            PlanOrphans(rootPath, target, SqlFileKind.Migration, expectedByKind[SqlFileKind.Migration], actions, deletes);
            PlanOrphans(rootPath, target, SqlFileKind.Query, expectedByKind[SqlFileKind.Query], actions, deletes);
        }

        return (actions, writes, deletes);
    }

    internal static void Apply(IReadOnlyList<PlannedWrite> writes, IReadOnlyList<string> deletes)
    {
        foreach (var write in writes)
            AtomicFileWriter.Write(write.FullPath, write.Content);
        foreach (var deletePath in deletes)
        {
            if (File.Exists(deletePath))
                File.Delete(deletePath);
        }
    }

    private static void DiscoverFolder(
        string rootPath,
        string relativeFolder,
        SqlFileKind kind,
        List<SourceSqlEntry> entries)
    {
        var fullFolder = Path.Combine(rootPath, relativeFolder);
        if (!Directory.Exists(fullFolder))
            return;

        var files = Directory.EnumerateFiles(fullFolder, "*", SearchOption.TopDirectoryOnly)
            .Where(static path => path.EndsWith(".sql", StringComparison.OrdinalIgnoreCase))
            .OrderBy(static path => Path.GetFileName(path), StringComparer.Ordinal)
            .ToArray();

        EnsureNoCaseCollisions(files, relativeFolder);

        foreach (var fullPath in files)
        {
            var fileName = Path.GetFileName(fullPath);
            var relativePath = $"{relativeFolder.Replace('\\', '/')}/{fileName}";
            var raw = File.ReadAllText(fullPath);
            entries.Add(new SourceSqlEntry(relativePath, fileName, kind, raw));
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
                    $"Folder '{relativeFolder.Replace('\\', '/')}' contains SQL files that differ only by case: '{fileName}'.");
            }
        }
    }

    private static void PlanOutput(
        string rootPath,
        string target,
        SqlTargetOutput output,
        List<SqlFileAction> actions,
        List<PlannedWrite> writes)
    {
        var folderSegment = output.Source.Kind == SqlFileKind.Migration ? "migrations" : "queries";
        var relativeTarget = $"database/{folderSegment}/{target}/{output.Source.FileName}";
        var fullTarget = Path.Combine(rootPath, "database", folderSegment, target, output.Source.FileName);
        var rendered = GeneratedFileHeader.Render(output.Source.RelativePath, output.Source.SourceHash, output.RenderedBody!);

        if (!File.Exists(fullTarget))
        {
            actions.Add(new SqlFileAction(target, relativeTarget, SqlFileActionKind.Created, output.Source.RelativePath));
            writes.Add(new PlannedWrite(fullTarget, rendered));
            return;
        }

        var existing = File.ReadAllText(fullTarget);
        var header = GeneratedFileHeader.TryParse(existing);
        if (header is null)
        {
            actions.Add(new SqlFileAction(target, relativeTarget, SqlFileActionKind.Handwritten, output.Source.RelativePath));
            return;
        }

        if (!header.BodyIntact)
        {
            var kind = string.Equals(header.SourceHash, output.Source.SourceHash, StringComparison.Ordinal)
                ? SqlFileActionKind.Handwritten
                : SqlFileActionKind.HandwrittenSourceChanged;
            actions.Add(new SqlFileAction(target, relativeTarget, kind, output.Source.RelativePath));
            return;
        }

        var existingNormalized = GeneratedFileHeader.NormalizeText(existing);
        if (string.Equals(existingNormalized, rendered, StringComparison.Ordinal))
        {
            actions.Add(new SqlFileAction(target, relativeTarget, SqlFileActionKind.Unchanged, output.Source.RelativePath));
            return;
        }

        actions.Add(new SqlFileAction(target, relativeTarget, SqlFileActionKind.Updated, output.Source.RelativePath));
        writes.Add(new PlannedWrite(fullTarget, rendered));
    }

    private static void PlanOrphans(
        string rootPath,
        string target,
        SqlFileKind kind,
        HashSet<string> expectedFiles,
        List<SqlFileAction> actions,
        List<string> deletes)
    {
        var folderSegment = kind == SqlFileKind.Migration ? "migrations" : "queries";
        var fullFolder = Path.Combine(rootPath, "database", folderSegment, target);
        if (!Directory.Exists(fullFolder))
            return;

        var existingFiles = Directory.EnumerateFiles(fullFolder, "*", SearchOption.TopDirectoryOnly)
            .Where(static path => path.EndsWith(".sql", StringComparison.OrdinalIgnoreCase))
            .OrderBy(static path => Path.GetFileName(path), StringComparer.Ordinal);

        foreach (var fullPath in existingFiles)
        {
            var fileName = Path.GetFileName(fullPath);
            if (expectedFiles.Contains(fileName))
                continue;

            var existing = File.ReadAllText(fullPath);
            var header = GeneratedFileHeader.TryParse(existing);
            if (header is null || !header.BodyIntact)
                continue;

            var relativeTarget = $"database/{folderSegment}/{target}/{fileName}";
            actions.Add(new SqlFileAction(target, relativeTarget, SqlFileActionKind.Deleted, header.SourcePath));
            deletes.Add(fullPath);
        }
    }

    internal sealed record SourceSqlEntry(string RelativePath, string FileName, SqlFileKind Kind, string RawContent);

    internal sealed record PlannedWrite(string FullPath, string Content);
}
