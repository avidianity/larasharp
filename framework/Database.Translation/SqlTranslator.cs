using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Files;
using Larasharp.Framework.Database.Parsing;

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

    /// <summary>Translates or checks all migrations and queries under <paramref name="rootPath"/>.</summary>
    public SqlTranslationReport TranslateDirectory(
        string rootPath,
        string sourceDriver,
        IReadOnlyList<string> targetNames,
        bool checkOnly = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootPath);
        ArgumentNullException.ThrowIfNull(targetNames);
        var normalizedSource = NormalizeDriver(sourceDriver);
        if (!string.Equals(normalizedSource, "pgsql", StringComparison.Ordinal))
            throw new ArgumentException($"Unsupported source dialect '{sourceDriver}'. Only 'pgsql' is supported as a source.", nameof(sourceDriver));

        var resolvedTargets = ResolveTargets(targetNames, normalizedSource);
        var entries = SqlTranslationWorkspace.DiscoverSources(rootPath, normalizedSource);
        var (parsedFiles, parseDiagnostics) = ParseAllSources(entries, normalizedSource);
        var targetNameList = resolvedTargets.Select(static t => t.Name).ToArray();

        if (parseDiagnostics.Count > 0)
            return new SqlTranslationReport(normalizedSource, targetNameList, checkOnly, [], parseDiagnostics);

        var (outputsByTarget, handwrittenActions, targetDiagnostics) = TranslateAllTargets(rootPath, resolvedTargets, parsedFiles);
        if (targetDiagnostics.Count > 0)
            return new SqlTranslationReport(normalizedSource, targetNameList, checkOnly, handwrittenActions, targetDiagnostics);

        var (actions, writes, deletes) = SqlTranslationWorkspace.Plan(rootPath, targetNameList, parsedFiles, outputsByTarget, handwrittenActions);
        if (!checkOnly)
            SqlTranslationWorkspace.Apply(writes, deletes);

        return new SqlTranslationReport(normalizedSource, targetNameList, checkOnly, actions, []);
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
        List<SqlFileAction> Handwritten,
        List<SqlTranslationDiagnostic> Diagnostics) TranslateAllTargets(
        string rootPath,
        List<ISqlTranslationTarget> resolvedTargets,
        List<ParsedSqlFile> parsedFiles)
    {
        var outputsByTarget = new Dictionary<string, IReadOnlyList<SqlTargetOutput>>(StringComparer.Ordinal);
        var handwrittenActions = new List<SqlFileAction>();
        var diagnostics = new List<SqlTranslationDiagnostic>();

        foreach (var target in resolvedTargets)
        {
            var filesForTarget = FilterNonHandwritten(rootPath, target.Name, parsedFiles, handwrittenActions);
            var outputs = target.TranslateAll(filesForTarget);
            outputsByTarget[target.Name] = outputs;
            foreach (var output in outputs)
                diagnostics.AddRange(output.Diagnostics);
        }

        return (outputsByTarget, handwrittenActions, diagnostics);
    }

    private static List<ParsedSqlFile> FilterNonHandwritten(
        string rootPath,
        string targetName,
        List<ParsedSqlFile> parsedFiles,
        List<SqlFileAction> handwrittenActions)
    {
        var filesForTarget = new List<ParsedSqlFile>(parsedFiles.Count);
        foreach (var source in parsedFiles)
        {
            if (SqlTranslationWorkspace.TryDetectHandwritten(rootPath, targetName, source) is { } handwritten)
            {
                handwrittenActions.Add(handwritten);
                filesForTarget.Add(source with { IsHandwritten = true });
            }
            else
            {
                filesForTarget.Add(source);
            }
        }
        return filesForTarget;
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
