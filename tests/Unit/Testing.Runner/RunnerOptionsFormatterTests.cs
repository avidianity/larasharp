using Larasharp.Framework.Testing.Runner.Cli;
using Xunit;

namespace Larasharp.Tests.Unit.Testing.Runner;

public sealed class RunnerOptionsFormatterTests
{
    [Fact]
    public void DescribesExplainPlanWithAllOptions()
    {
        var options = new RunnerOptions(
            Affected: true,
            TiaBase: "origin/main",
            TiaExplain: true,
            TiaReset: true,
            TiaVerify: true,
            TiaAllowCi: true,
            TiaCacheDir: ".larasharp/tia",
            NoCache: true,
            Shard: new ShardSpec(1, 4),
            ShardGranularity: ShardGranularity.Class,
            TimingsIn: "in.json",
            TimingsOut: "out.json",
            MergeTimings: [],
            MergeInto: null,
            EmaAlpha: 0.3);

        var line = RunnerOptionsFormatter.DescribePlan(options, 12);

        string[] expectedFragments =
        [
            "mode=explain",
            "discovered=12",
            "affected=true",
            "base=origin/main",
            "cache=.larasharp/tia",
            "reset=true",
            "verify=true",
            "allow-ci=true",
            "no-cache=true",
            "shard=1/4 (class)",
            "timings-in=in.json",
            "timings-out=out.json",
        ];
        Assert.All(expectedFragments, fragment => Assert.Contains(fragment, line, StringComparison.Ordinal));
    }

    [Fact]
    public void DescribesMergeTimingsPlanWithDefaultAndExplicitDestination()
    {
        var defaultDest = new RunnerOptions(
            Affected: false,
            TiaBase: null,
            TiaExplain: false,
            TiaReset: false,
            TiaVerify: false,
            TiaAllowCi: false,
            TiaCacheDir: null,
            NoCache: false,
            Shard: null,
            ShardGranularity: ShardGranularity.Collection,
            TimingsIn: null,
            TimingsOut: null,
            MergeTimings: ["a.json", "b.json"],
            MergeInto: null,
            EmaAlpha: 0.3);

        var explicitDest = defaultDest with { MergeInto = "timings.json", EmaAlpha = 0.5 };

        var first = RunnerOptionsFormatter.DescribePlan(defaultDest, 0);
        var second = RunnerOptionsFormatter.DescribePlan(explicitDest, 0);

        Assert.Contains("mode=merge-timings", first, StringComparison.Ordinal);
        Assert.Contains("into=<stdout>", first, StringComparison.Ordinal);
        Assert.Contains("into=timings.json", second, StringComparison.Ordinal);
        Assert.Contains("alpha=0.5", second, StringComparison.Ordinal);
    }
}
