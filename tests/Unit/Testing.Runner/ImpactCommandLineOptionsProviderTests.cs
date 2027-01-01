using Larasharp.Framework.Testing.Runner.Cli;
using Xunit;

namespace Larasharp.Tests.Unit.Testing.Runner;

public sealed class ImpactCommandLineOptionsProviderTests
{
    [Fact]
    public async Task ExposesAllRequiredOptionsAndMetadata()
    {
        var provider = new ImpactCommandLineOptionsProvider();

        Assert.True(await provider.IsEnabledAsync());
        Assert.False(string.IsNullOrWhiteSpace(provider.Uid));
        Assert.False(string.IsNullOrWhiteSpace(provider.Version));
        Assert.False(string.IsNullOrWhiteSpace(provider.DisplayName));
        Assert.False(string.IsNullOrWhiteSpace(provider.Description));

        var names = provider.GetCommandLineOptions().Select(static option => option.Name).ToHashSet(StringComparer.Ordinal);
        string[] expected =
        [
            "affected",
            "tia",
            "tia-base",
            "tia-explain",
            "tia-reset",
            "tia-verify",
            "tia-allow-ci",
            "tia-cache-dir",
            "no-cache",
            "shard",
            "shard-granularity",
            "timings-in",
            "timings-out",
            "merge-timings",
            "into",
            "ema-alpha",
        ];

        foreach (var option in expected)
            Assert.Contains(option, names);
    }

    [Theory]
    [InlineData("shard", "1/4", true)]
    [InlineData("shard", "5/4", false)]
    [InlineData("shard", "bad", false)]
    [InlineData("shard-granularity", "collection", true)]
    [InlineData("shard-granularity", "class", true)]
    [InlineData("shard-granularity", "method", false)]
    [InlineData("ema-alpha", "0.3", true)]
    [InlineData("ema-alpha", "1", true)]
    [InlineData("ema-alpha", "0", false)]
    [InlineData("ema-alpha", "1.5", false)]
    [InlineData("ema-alpha", "NaN", false)]
    [InlineData("tia-base", "origin/main", true)]
    public async Task ValidatesOptionArguments(string optionName, string argument, bool expectedValid)
    {
        var provider = new ImpactCommandLineOptionsProvider();
        var option = Assert.Single(provider.GetCommandLineOptions(), item => item.Name == optionName);

        var result = await provider.ValidateOptionArgumentsAsync(option, [argument]);

        Assert.Equal(expectedValid, result.IsValid);
    }

    [Fact]
    public async Task ValidatesOptionArgumentsWhenMissingValue()
    {
        var provider = new ImpactCommandLineOptionsProvider();
        var shardOption = Assert.Single(provider.GetCommandLineOptions(), item => item.Name == "shard");

        var result = await provider.ValidateOptionArgumentsAsync(shardOption, []);

        Assert.False(result.IsValid);
    }

    [Fact]
    public async Task ValidatesMergeOptionDependencies()
    {
        var provider = new ImpactCommandLineOptionsProvider();

        var ok = await provider.ValidateCommandLineOptionsAsync(new FakeCommandLineOptions());
        Assert.True(ok.IsValid);

        var intoAlone = await provider.ValidateCommandLineOptionsAsync(
            new FakeCommandLineOptions(new Dictionary<string, string[]> { ["into"] = ["timings.json"] }));
        Assert.False(intoAlone.IsValid);

        var alphaAlone = await provider.ValidateCommandLineOptionsAsync(
            new FakeCommandLineOptions(new Dictionary<string, string[]> { ["ema-alpha"] = ["0.5"] }));
        Assert.False(alphaAlone.IsValid);

        var mergeComplete = await provider.ValidateCommandLineOptionsAsync(
            new FakeCommandLineOptions(new Dictionary<string, string[]>
            {
                ["merge-timings"] = ["s1.json", "s2.json"],
                ["into"] = ["timings.json"],
                ["ema-alpha"] = ["0.4"],
            }));
        Assert.True(mergeComplete.IsValid);
    }
}
