using System.Globalization;

namespace Larasharp.Framework.Testing.Runner.Cli;

internal static class RunnerOptionsFormatter
{
    internal static string DescribePlan(RunnerOptions options, int discoveredCount)
    {
        var parts = new List<string>(8)
        {
            options.MergeTimings.Count > 0 ? "mode=merge-timings" : "mode=explain",
            string.Create(CultureInfo.InvariantCulture, $"discovered={discoveredCount}"),
        };

        AppendTiaParts(parts, options);
        AppendShardParts(parts, options);
        return "Larasharp runner: " + string.Join(", ", parts);
    }

    private static void AppendTiaParts(List<string> parts, RunnerOptions options)
    {
        if (options.Affected)
            parts.Add("affected=true");
        if (options.TiaBase is not null)
            parts.Add($"base={options.TiaBase}");
        if (options.TiaCacheDir is not null)
            parts.Add($"cache={options.TiaCacheDir}");
        if (options.TiaReset)
            parts.Add("reset=true");
        if (options.TiaVerify)
            parts.Add("verify=true");
        if (options.TiaAllowCi)
            parts.Add("allow-ci=true");
        if (options.NoCache)
            parts.Add("no-cache=true");
    }

    private static void AppendShardParts(List<string> parts, RunnerOptions options)
    {
        if (options.Shard is { } shard)
        {
            var granularity = options.ShardGranularity == ShardGranularity.Class ? "class" : "collection";
            parts.Add($"shard={shard} ({granularity})");
        }
        if (options.TimingsIn is not null)
            parts.Add($"timings-in={options.TimingsIn}");
        if (options.TimingsOut is not null)
            parts.Add($"timings-out={options.TimingsOut}");
        if (options.MergeTimings.Count > 0)
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"merge={options.MergeTimings.Count} into={options.MergeInto ?? "<stdout>"} alpha={options.EmaAlpha}"));
    }
}
