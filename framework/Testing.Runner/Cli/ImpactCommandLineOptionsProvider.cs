using System.Globalization;
using Microsoft.Testing.Platform.CommandLine;
using Microsoft.Testing.Platform.Extensions;
using Microsoft.Testing.Platform.Extensions.CommandLine;

namespace Larasharp.Framework.Testing.Runner.Cli;

internal sealed class ImpactCommandLineOptionsProvider : ICommandLineOptionsProvider
{
    private static readonly CommandLineOption[] Options =
    [
        new(RunnerOptionNames.Affected, "Run only tests affected by changes since the last run or base ref.", ArgumentArity.Zero, false),
        new(RunnerOptionNames.Tia, "Alias for --affected.", ArgumentArity.Zero, false),
        new(RunnerOptionNames.TiaBase, "Git base ref used by --affected (for example, origin/main).", ArgumentArity.ExactlyOne, false),
        new(RunnerOptionNames.TiaExplain, "Print the TIA and shard plan without executing tests.", ArgumentArity.Zero, false),
        new(RunnerOptionNames.DryRun, "Alias for --tia-explain: print the shard and TIA plan without executing tests.", ArgumentArity.Zero, false),
        new(RunnerOptionNames.TiaReset, "Clear the local TIA cache and dependency graph before running.", ArgumentArity.Zero, false),
        new(RunnerOptionNames.TiaVerify, "Run the full suite and fail if TIA would have missed any failing test.", ArgumentArity.Zero, false),
        new(RunnerOptionNames.TiaAllowCi, "Allow --affected to run when a CI environment variable is set.", ArgumentArity.Zero, false),
        new(RunnerOptionNames.TiaCacheDir, "Override the local TIA cache directory (default .larasharp/tia).", ArgumentArity.ExactlyOne, false),
        new(RunnerOptionNames.NoCache, "Execute selected tests live without replaying cached results.", ArgumentArity.Zero, false),
        new(RunnerOptionNames.Shard, "Run 1-based shard '<index>/<count>' (for example, 1/4).", ArgumentArity.ExactlyOne, false),
        new(RunnerOptionNames.ShardGranularity, "Shard partition unit: 'collection' (default) or 'class'.", ArgumentArity.ExactlyOne, false),
        new(RunnerOptionNames.TimingsIn, "Path to a timing manifest JSON used to weight shards.", ArgumentArity.ExactlyOne, false),
        new(RunnerOptionNames.TimingsOut, "Write raw per-shard timing observations JSON to this path.", ArgumentArity.ExactlyOne, false),
        new(RunnerOptionNames.MergeTimings, "Merge raw shard timing JSON files into a manifest without running tests.", ArgumentArity.OneOrMore, false),
        new(RunnerOptionNames.Into, "Destination timing manifest path for --merge-timings.", ArgumentArity.ExactlyOne, false),
        new(RunnerOptionNames.EmaAlpha, "EMA smoothing factor in (0, 1] for --merge-timings (default 0.3).", ArgumentArity.ExactlyOne, false),
    ];

    public string Uid => "Larasharp.Testing.Runner.CommandLine";

    public string Version => typeof(ImpactCommandLineOptionsProvider).Assembly.GetName().Version?.ToString() ?? "0.5.4";

    public string DisplayName => "Larasharp Testing Runner";

    public string Description => "Pure-.NET Test Impact Analysis (TIA) and time-balanced sharding options.";

    public Task<bool> IsEnabledAsync() => Task.FromResult(true);

    public IReadOnlyCollection<CommandLineOption> GetCommandLineOptions() => Options;

    public Task<ValidationResult> ValidateOptionArgumentsAsync(CommandLineOption commandOption, string[] arguments)
    {
        var value = arguments.Length > 0 ? arguments[0] : null;
        return commandOption.Name switch
        {
            RunnerOptionNames.Shard => ValidateShard(value),
            RunnerOptionNames.ShardGranularity => ValidateGranularity(value),
            RunnerOptionNames.EmaAlpha => ValidateAlpha(value),
            _ => ValidationResult.ValidTask,
        };
    }

    public Task<ValidationResult> ValidateCommandLineOptionsAsync(ICommandLineOptions commandLineOptions)
    {
        if (commandLineOptions.IsOptionSet(RunnerOptionNames.Into) && !commandLineOptions.IsOptionSet(RunnerOptionNames.MergeTimings))
            return ValidationResult.InvalidTask("'--into' can only be used together with '--merge-timings'.");

        if (commandLineOptions.IsOptionSet(RunnerOptionNames.EmaAlpha) && !commandLineOptions.IsOptionSet(RunnerOptionNames.MergeTimings))
            return ValidationResult.InvalidTask("'--ema-alpha' can only be used together with '--merge-timings'.");

        var affected = commandLineOptions.IsOptionSet(RunnerOptionNames.Affected)
            || commandLineOptions.IsOptionSet(RunnerOptionNames.Tia);
        var allowCi = commandLineOptions.IsOptionSet(RunnerOptionNames.TiaAllowCi);
        var (ciAllowed, ciError) = CiGuard.Validate(affected, allowCi);
        if (!ciAllowed)
            return ValidationResult.InvalidTask(ciError!);

        return ValidationResult.ValidTask;
    }

    private static Task<ValidationResult> ValidateShard(string? value) =>
        ShardSpec.TryParse(value, out _, out var error)
            ? ValidationResult.ValidTask
            : ValidationResult.InvalidTask(error!);

    private static Task<ValidationResult> ValidateGranularity(string? value) =>
        string.Equals(value, "collection", StringComparison.OrdinalIgnoreCase)
        || string.Equals(value, "class", StringComparison.OrdinalIgnoreCase)
            ? ValidationResult.ValidTask
            : ValidationResult.InvalidTask($"Invalid --shard-granularity '{value}'. Expected 'collection' or 'class'.");

    private static Task<ValidationResult> ValidateAlpha(string? value)
    {
        if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var alpha)
            || double.IsNaN(alpha)
            || alpha <= 0.0
            || alpha > 1.0)
        {
            return ValidationResult.InvalidTask($"Invalid --ema-alpha '{value}'. Expected a number in (0, 1].");
        }

        return ValidationResult.ValidTask;
    }
}
