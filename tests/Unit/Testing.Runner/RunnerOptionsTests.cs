using Larasharp.Framework.Testing.Runner.Cli;
using Xunit;

namespace Larasharp.Tests.Unit.Testing.Runner;

public sealed class RunnerOptionsTests
{
    [Fact]
    public void ParsesDefaultsWhenNoOptionsAreSet()
    {
        var options = RunnerOptions.From(new FakeCommandLineOptions());

        Assert.False(options.Affected);
        Assert.Null(options.TiaBase);
        Assert.False(options.TiaExplain);
        Assert.False(options.TiaReset);
        Assert.False(options.TiaVerify);
        Assert.False(options.TiaAllowCi);
        Assert.Null(options.TiaCacheDir);
        Assert.False(options.NoCache);
        Assert.Null(options.Shard);
        Assert.Equal(ShardGranularity.Collection, options.ShardGranularity);
        Assert.Null(options.TimingsIn);
        Assert.Null(options.TimingsOut);
        Assert.Empty(options.MergeTimings);
        Assert.Null(options.MergeInto);
        Assert.Equal(RunnerOptions.DefaultEmaAlpha, options.EmaAlpha);
        Assert.False(options.AllowsZeroTests);
    }

    [Fact]
    public void ParsesAllExplicitOptionsAndTiaAlias()
    {
        var options = RunnerOptions.From(new FakeCommandLineOptions(new Dictionary<string, string[]>
        {
            ["tia"] = [],
            ["tia-base"] = ["origin/main"],
            ["tia-explain"] = [],
            ["tia-reset"] = [],
            ["tia-verify"] = [],
            ["tia-allow-ci"] = [],
            ["tia-cache-dir"] = ["/tmp/tia"],
            ["no-cache"] = [],
            ["shard"] = ["2/4"],
            ["shard-granularity"] = ["class"],
            ["timings-in"] = ["in.json"],
            ["timings-out"] = ["out.json"],
            ["merge-timings"] = ["a.json", "b.json"],
            ["into"] = ["merged.json"],
            ["ema-alpha"] = ["0.25"],
        }));

        Assert.True(options.Affected);
        Assert.Equal("origin/main", options.TiaBase);
        Assert.True(options.TiaExplain);
        Assert.True(options.TiaReset);
        Assert.True(options.TiaVerify);
        Assert.True(options.TiaAllowCi);
        Assert.Equal("/tmp/tia", options.TiaCacheDir);
        Assert.True(options.NoCache);
        Assert.Equal(new ShardSpec(2, 4), options.Shard);
        Assert.Equal(ShardGranularity.Class, options.ShardGranularity);
        Assert.Equal("in.json", options.TimingsIn);
        Assert.Equal("out.json", options.TimingsOut);
        Assert.Equal(["a.json", "b.json"], options.MergeTimings);
        Assert.Equal("merged.json", options.MergeInto);
        Assert.Equal(0.25, options.EmaAlpha);
        Assert.True(options.AllowsZeroTests);
    }

    [Fact]
    public void AllowsZeroTestsForEachZeroEligibleMode()
    {
        Assert.True(RunnerOptions.From(new FakeCommandLineOptions(new Dictionary<string, string[]> { ["affected"] = [] })).AllowsZeroTests);
        Assert.True(RunnerOptions.From(new FakeCommandLineOptions(new Dictionary<string, string[]> { ["tia-explain"] = [] })).AllowsZeroTests);
        Assert.True(RunnerOptions.From(new FakeCommandLineOptions(new Dictionary<string, string[]> { ["shard"] = ["1/2"] })).AllowsZeroTests);
        Assert.True(RunnerOptions.From(new FakeCommandLineOptions(new Dictionary<string, string[]> { ["merge-timings"] = ["a.json"] })).AllowsZeroTests);
    }
}
