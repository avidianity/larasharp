using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Files;
using Larasharp.Framework.Database.Parsing;
using System.Globalization;

namespace Larasharp.Framework.Database;

/// <summary>Coordinates one-pass PostgreSQL parsing and multi-target SQL translation.</summary>
public sealed class SqlTranslator
{
    private readonly Dictionary<string, ISqlTranslationTarget> targets;

    /// <summary>Initializes a new instance of the <see cref="SqlTranslator"/> class.</summary>
    public SqlTranslator(IEnumerable<ISqlTranslationTarget> registeredTargets)
    {
        ArgumentNullException.ThrowIfNull(registeredTargets);
        targets = new Dictionary<string, ISqlTranslationTarget>(StringComparer.Ordinal);
        foreach (var target in registeredTargets)
        {
            var normalized = NormalizeDriver(target.Name);
            targets[normalized] = target;
        }
    }

    /// <summary>Gets the registered target names.</summary>
    public IReadOnlyCollection<string> RegisteredTargets => targets.Keys;

    /// <summary>Translates or checks all migrations and queries in the folder <paramref name="databasePath"/> under <paramref name="rootPath"/>.</summary>
    public SqlTranslationReport TranslateDirectory(
        string rootPath,
        string sourceDriver,
        IReadOnlyList<string> targetNames,
        bool checkOnly = false,
        IReadOnlyList<SkippedSqlFile>? skippedFiles = null,
        string databasePath = SqlTranslationOptions.DefaultDatabasePath)
    {
        var folders = new SqlFolders(rootPath, databasePath);
        ArgumentNullException.ThrowIfNull(targetNames);
        var normalizedSource = NormalizeDriver(sourceDriver);
        if (!string.Equals(normalizedSource, "pgsql", StringComparison.Ordinal))
            throw new ArgumentException($"Unsupported source dialect '{sourceDriver}'. Only 'pgsql' is supported as a source.", nameof(sourceDriver));

        var resolvedTargets = ResolveTargets(targetNames, normalizedSource);
        var entries = SqlTranslationWorkspace.DiscoverSources(folders, normalizedSource);
        var (parsedFiles, parseDiagnostics) = ParseAllSources(entries, normalizedSource);
        var targetNameList = resolvedTargets.Select(static t => t.Name).ToArray();

        if (parseDiagnostics.Count > 0)
            return new SqlTranslationReport(normalizedSource, targetNameList, checkOnly, [], parseDiagnostics);

        var warnings = CollectSkipTargetWarnings(parsedFiles);
        var (skippedLookup, skipDiagnostics) = BuildSkippedLookup(parsedFiles, skippedFiles, warnings);
        if (skipDiagnostics.Count > 0)
            return new SqlTranslationReport(normalizedSource, targetNameList, checkOnly, [], skipDiagnostics, warnings);

        var notes = new List<string>();
        var (outputsByTarget, presetActions, skippedByTarget, targetDiagnostics) =
            TranslateAllTargets(folders, resolvedTargets, parsedFiles, skippedLookup, notes);
        if (targetDiagnostics.Count > 0)
            return new SqlTranslationReport(normalizedSource, targetNameList, checkOnly, presetActions, targetDiagnostics, warnings, notes);

        var (actions, writes, deletes) = SqlTranslationWorkspace.Plan(
            folders, targetNameList, parsedFiles, outputsByTarget, presetActions, skippedByTarget);
        if (!checkOnly)
            SqlTranslationWorkspace.Apply(writes, deletes);

        return new SqlTranslationReport(normalizedSource, targetNameList, checkOnly, actions, [], warnings, notes);
    }

    private (Dictionary<string, HashSet<string>> ByTarget, List<SqlTranslationDiagnostic> Diagnostics) BuildSkippedLookup(
        List<ParsedSqlFile> parsedFiles,
        IReadOnlyList<SkippedSqlFile>? skippedFiles,
        List<string> warnings)
    {
        var byTarget = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var diagnostics = new List<SqlTranslationDiagnostic>();
        if (skippedFiles is null || skippedFiles.Count == 0)
            return (byTarget, diagnostics);

        foreach (var entry in skippedFiles)
        {
            var normalizedTarget = NormalizeDriver(entry.Target);
            if (!targets.ContainsKey(normalizedTarget))
                warnings.Add($"SkipFile('{entry.Target}', '{entry.FileName}') targets unregistered dialect '{normalizedTarget}'.");

            var matched = parsedFiles.FirstOrDefault(f =>
                string.Equals(f.FileName, entry.FileName, StringComparison.OrdinalIgnoreCase)
                || string.Equals(f.RelativePath, entry.FileName.Replace('\\', '/'), StringComparison.OrdinalIgnoreCase));
            if (matched is null)
            {
                diagnostics.Add(new SqlTranslationDiagnostic(
                    entry.FileName, 0, normalizedTarget, "SkipFile",
                    $"Skipped file '{entry.FileName}' does not match any source SQL file.",
                    "Remove the stale SkipFile entry or correct the file name."));
                continue;
            }

            if (!byTarget.TryGetValue(normalizedTarget, out var set))
            {
                set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                byTarget[normalizedTarget] = set;
            }
            set.Add(matched.RelativePath);
        }

        return (byTarget, diagnostics);
    }

    private List<string> CollectSkipTargetWarnings(IReadOnlyList<ParsedSqlFile> parsedFiles)
    {
        var warnings = new List<string>();
        foreach (var file in parsedFiles)
        {
            foreach (var stmt in file.UpStatements.Concat(file.DownStatements))
            {
                foreach (var targetName in stmt.SkipDirectives.Keys)
                {
                    if (!targets.ContainsKey(targetName))
                    {
                        warnings.Add($"{file.RelativePath}:{stmt.StartLine.ToString(CultureInfo.InvariantCulture)} "
                            + $"Skip directive targets unregistered dialect '{targetName}'.");
                    }
                }
            }
        }
        return warnings;
    }

    private static (List<ParsedSqlFile> Files, List<SqlTranslationDiagnostic> Diagnostics) ParseAllSources(
        IReadOnlyList<SqlTranslationWorkspace.SourceSqlEntry> entries,
        string sourceDriver)
    {
        var parsedFiles = new List<ParsedSqlFile>(entries.Count);
        var diagnostics = new List<SqlTranslationDiagnostic>();
        foreach (var entry in entries)
        {
            var (parsed, errors) = PostgresSourceParser.ParseFile(
                entry.RelativePath, entry.FileName, entry.Kind, sourceDriver, entry.RawContent);
            if (errors.Count > 0)
                diagnostics.AddRange(errors);
            else
                parsedFiles.Add(parsed!);
        }
        return (parsedFiles, diagnostics);
    }

    private static (
        Dictionary<string, IReadOnlyList<SqlTargetOutput>> Outputs,
        List<SqlFileAction> PresetActions,
        Dictionary<string, HashSet<string>> SkippedByTarget,
        List<SqlTranslationDiagnostic> Diagnostics) TranslateAllTargets(
        SqlFolders folders,
        List<ISqlTranslationTarget> resolvedTargets,
        List<ParsedSqlFile> parsedFiles,
        Dictionary<string, HashSet<string>> skippedLookup,
        List<string> notes)
    {
        var outputsByTarget = new Dictionary<string, IReadOnlyList<SqlTargetOutput>>(StringComparer.Ordinal);
        var presetActions = new List<SqlFileAction>();
        var skippedByTarget = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var diagnostics = new List<SqlTranslationDiagnostic>();

        foreach (var target in resolvedTargets)
        {
            SqlTranslationWorkspace.EnsureNoTargetCaseCollisions(folders, target.Name, parsedFiles);
            skippedLookup.TryGetValue(target.Name, out var configuredSkips);
            var activeSkips = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            skippedByTarget[target.Name] = activeSkips;

            var filesForTarget = FilterFilesForTarget(folders, target, parsedFiles, configuredSkips, presetActions, activeSkips, notes);
            var outputs = target.TranslateAll(AddHandwrittenMigrations(folders, target.Name, filesForTarget));
            outputsByTarget[target.Name] = outputs;
            foreach (var output in outputs)
            {
                diagnostics.AddRange(output.Diagnostics);
                notes.AddRange(output.Notes);
            }
        }

        return (outputsByTarget, presetActions, skippedByTarget, diagnostics);
    }

    private static List<ParsedSqlFile> FilterFilesForTarget(
        SqlFolders folders,
        ISqlTranslationTarget target,
        List<ParsedSqlFile> parsedFiles,
        HashSet<string>? configuredSkips,
        List<SqlFileAction> presetActions,
        HashSet<string> activeSkips,
        List<string> notes)
    {
        var targetName = target.Name;
        var filesForTarget = new List<ParsedSqlFile>(parsedFiles.Count);
        foreach (var source in parsedFiles)
        {
            if (SqlTranslationWorkspace.TryDetectHandwritten(folders, targetName, source) is { } handwritten)
            {
                presetActions.Add(handwritten);
                filesForTarget.Add(source with { IsHandwritten = true });
                continue;
            }

            var isSkipped = configuredSkips?.Contains(source.RelativePath) == true;
            if (!isSkipped && target.ExplainFrameworkSkip(source) is { } reason)
            {
                isSkipped = true;
                notes.Add($"{source.RelativePath} [{targetName}]: skipped this Larasharp migration, because {reason}.");
            }
            if (isSkipped)
            {
                presetActions.Add(new SqlFileAction(
                    targetName, $"{folders.RelativePath(source.Kind, targetName)}/{source.FileName}", SqlFileActionKind.Skipped, source.RelativePath));
                activeSkips.Add(source.RelativePath);
                filesForTarget.Add(source with { IsHandwritten = true });
                continue;
            }

            filesForTarget.Add(source);
        }
        return filesForTarget;
    }

    /// <summary>Attaches the text of each handwritten migration, and adds those without a source file at the place where the runner applies them.</summary>
    private static List<ParsedSqlFile> AddHandwrittenMigrations(SqlFolders folders, string targetName, List<ParsedSqlFile> files)
    {
        var handwritten = SqlTranslationWorkspace.ReadHandwrittenMigrations(folders, targetName);
        if (handwritten.Count == 0)
            return files;

        var migrations = files.Where(static f => f.Kind == SqlFileKind.Migration)
            .Select(f => handwritten.Remove(f.FileName, out var sql) ? f with { HandwrittenSql = sql } : f)
            .ToList();
        migrations.AddRange(handwritten.Select(h => new ParsedSqlFile(
            $"{folders.RelativePath(SqlFileKind.Migration, targetName)}/{h.Key}", h.Key, SqlFileKind.Migration, targetName, SourceHash: string.Empty,
            HasMigrationMarkers: false, NoTransaction: false, WithoutForeignKeys: false, UpStatements: [], DownStatements: [])
        {
            IsHandwritten = true,
            HandwrittenSql = h.Value,
        }));
        return [.. migrations.OrderBy(static f => f.FileName, StringComparer.Ordinal), .. files.Where(static f => f.Kind == SqlFileKind.Query)];
    }

    private List<ISqlTranslationTarget> ResolveTargets(IReadOnlyList<string> targetNames, string sourceDriver)
    {
        if (targetNames.Count == 0)
            throw new ArgumentException("At least one target dialect must be specified.", nameof(targetNames));

        var resolved = new List<ISqlTranslationTarget>(targetNames.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var rawName in targetNames)
        {
            var name = NormalizeDriver(rawName);
            if (!seen.Add(name))
                continue;
            if (string.Equals(name, sourceDriver, StringComparison.Ordinal))
                throw new ArgumentException($"Target dialect '{name}' cannot be the same as the source dialect '{sourceDriver}'.", nameof(targetNames));
            if (!targets.TryGetValue(name, out var target))
            {
                var available = string.Join(", ", targets.Keys.Order(StringComparer.Ordinal));
                throw new ArgumentException($"Unknown target dialect '{name}'. Registered targets: {available}.", nameof(targetNames));
            }
            resolved.Add(target);
        }
        return resolved;
    }

    private static string NormalizeDriver(string driver)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(driver);
        return DirectiveParser.NormalizeAsciiLower(driver.Trim());
    }
}
