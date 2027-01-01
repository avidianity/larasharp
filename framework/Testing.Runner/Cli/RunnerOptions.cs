using System.Globalization;
using Microsoft.Testing.Platform.CommandLine;

namespace Larasharp.Framework.Testing.Runner.Cli;

internal sealed record RunnerOptions(
    bool Affected,
    string? TiaBase,
    bool TiaExplain,
    bool TiaReset,
    bool TiaVerify,
    bool TiaAllowCi,
    string? TiaCacheDir,
    bool NoCache,
    ShardSpec? Shard,
    ShardGranularity ShardGranularity,
    string? TimingsIn,
    string? TimingsOut,
    IReadOnlyList<string> MergeTimings,
    string? MergeInto,
    double EmaAlpha,
    bool HasUserFilter = false)
{
    internal const double DefaultEmaAlpha = 0.3;

    private static readonly string[] FilterOptionNames =
    [
        "treenode-filter",
        "filter-uid",
        "filter-display-name",
        "filter-namespace",
        "filter-class",
        "filter-method",
        "filter-trait",
        "filter-query",
    ];

    internal static RunnerOptions From(ICommandLineOptions commandLine)
    {
        var affected = commandLine.IsOptionSet(RunnerOptionNames.Affected)
            || commandLine.IsOptionSet(RunnerOptionNames.Tia);
        var shardRaw = SingleValue(commandLine, RunnerOptionNames.Shard);
        ShardSpec? shard = ShardSpec.TryParse(shardRaw, out var parsedShard, out _) ? parsedShard : null;
        var granularityRaw = SingleValue(commandLine, RunnerOptionNames.ShardGranularity);
        var granularity = string.Equals(granularityRaw, "class", StringComparison.OrdinalIgnoreCase)
            ? ShardGranularity.Class
            : ShardGranularity.Collection;
        var alphaRaw = SingleValue(commandLine, RunnerOptionNames.EmaAlpha);
        var alpha = double.TryParse(alphaRaw, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedAlpha)
            ? parsedAlpha
            : DefaultEmaAlpha;
        var mergeFiles = commandLine.TryGetOptionArgumentList(RunnerOptionNames.MergeTimings, out var files)
            ? files
            : [];

        return new RunnerOptions(
            Affected: affected,
            TiaBase: SingleValue(commandLine, RunnerOptionNames.TiaBase),
            TiaExplain: commandLine.IsOptionSet(RunnerOptionNames.TiaExplain)
                || commandLine.IsOptionSet(RunnerOptionNames.DryRun),
            TiaReset: commandLine.IsOptionSet(RunnerOptionNames.TiaReset),
            TiaVerify: commandLine.IsOptionSet(RunnerOptionNames.TiaVerify),
            TiaAllowCi: commandLine.IsOptionSet(RunnerOptionNames.TiaAllowCi),
            TiaCacheDir: SingleValue(commandLine, RunnerOptionNames.TiaCacheDir),
            NoCache: commandLine.IsOptionSet(RunnerOptionNames.NoCache),
            Shard: shard,
            ShardGranularity: granularity,
            TimingsIn: SingleValue(commandLine, RunnerOptionNames.TimingsIn),
            TimingsOut: SingleValue(commandLine, RunnerOptionNames.TimingsOut),
            MergeTimings: mergeFiles,
            MergeInto: SingleValue(commandLine, RunnerOptionNames.Into),
            EmaAlpha: alpha,
            HasUserFilter: HasAnyFilterOption(commandLine));
    }

    internal bool AllowsZeroTests =>
        Affected || TiaExplain || Shard is not null || MergeTimings.Count > 0;

    private static bool HasAnyFilterOption(ICommandLineOptions commandLine) =>
        FilterOptionNames.Any(commandLine.IsOptionSet);

    private static string? SingleValue(ICommandLineOptions commandLine, string name) =>
        commandLine.TryGetOptionArgumentList(name, out var values) && values.Length > 0 ? values[0] : null;
}
