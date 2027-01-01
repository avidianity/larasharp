#pragma warning disable TPEXP // Microsoft.Testing.Platform configuration sources are marked experimental in 2.5.3 and required to supply a lower-priority zero-test exit code default.

using Larasharp.Framework.Testing.Runner.Cli;
using Microsoft.Testing.Platform.CommandLine;
using Microsoft.Testing.Platform.Configurations;

namespace Larasharp.Framework.Testing.Runner.Mtp;

internal sealed class ZeroTestsExitCodeConfigSource : IConfigurationSource
{
    private const string IgnoreExitCodeKey = "commandLineOptions:ignore-exit-code";

    public string Uid => "Larasharp.Testing.Runner.ZeroTestsConfig";

    public string Version => typeof(ZeroTestsExitCodeConfigSource).Assembly.GetName().Version?.ToString() ?? "0.5.4";

    public string DisplayName => "Larasharp Zero-Test Exit Code Configuration";

    public string Description => "Allows empty shards, zero-affected runs, and explain/merge modes to exit with code 0.";

    // Runs below CLI (0) and environment variables (1) so explicit user settings always win.
    public int Order => 2;

    public Task<bool> IsEnabledAsync() => Task.FromResult(true);

    public Task<IConfigurationProvider> BuildAsync(CommandLineParseResult commandLineParseResult)
    {
        var allowZero = commandLineParseResult.IsOptionSet(RunnerOptionNames.Affected)
            || commandLineParseResult.IsOptionSet(RunnerOptionNames.Tia)
            || commandLineParseResult.IsOptionSet(RunnerOptionNames.TiaExplain)
            || commandLineParseResult.IsOptionSet(RunnerOptionNames.TiaReset)
            || commandLineParseResult.IsOptionSet(RunnerOptionNames.DryRun)
            || commandLineParseResult.IsOptionSet(RunnerOptionNames.Shard)
            || commandLineParseResult.IsOptionSet(RunnerOptionNames.MergeTimings);

        return Task.FromResult<IConfigurationProvider>(new Provider(allowZero));
    }

    private sealed class Provider(bool allowZero) : IConfigurationProvider
    {
        public Task LoadAsync() => Task.CompletedTask;

        public bool TryGet(string key, out string? value)
        {
            if (allowZero && string.Equals(key, IgnoreExitCodeKey, StringComparison.OrdinalIgnoreCase))
            {
                value = "8";
                return true;
            }

            value = null;
            return false;
        }
    }
}
