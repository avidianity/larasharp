#pragma warning disable TPEXP // Tests exercise ZeroTestsExitCodeConfigSource which implements MTP's experimental IConfigurationSource API.

using Larasharp.Framework.Testing.Runner.Mtp;
using Microsoft.Testing.Platform.CommandLine;
using Xunit;

namespace Larasharp.Tests.Unit.Testing.Runner;

public sealed class ZeroTestsExitCodeConfigSourceTests
{
    [Fact]
    public async Task ExposesMetadataAndRunsBelowCliAndEnv()
    {
        var source = new ZeroTestsExitCodeConfigSource();

        Assert.True(await source.IsEnabledAsync());
        Assert.Equal(2, source.Order);
        Assert.False(string.IsNullOrWhiteSpace(source.Uid));
        Assert.False(string.IsNullOrWhiteSpace(source.Version));
        Assert.False(string.IsNullOrWhiteSpace(source.DisplayName));
        Assert.False(string.IsNullOrWhiteSpace(source.Description));
    }

    [Fact]
    public async Task DoesNotIgnoreExitCodeWhenNoZeroEligibleOptionIsSet()
    {
        var source = new ZeroTestsExitCodeConfigSource();
        var provider = await source.BuildAsync(CommandLineParseResult.Empty);
        await provider.LoadAsync();

        Assert.False(provider.TryGet("commandLineOptions:ignore-exit-code", out var value));
        Assert.Null(value);
    }

    [Theory]
    [InlineData("affected")]
    [InlineData("tia")]
    [InlineData("tia-explain")]
    [InlineData("shard")]
    [InlineData("merge-timings")]
    public async Task SetsIgnoreExitCodeEightForZeroEligibleOptions(string optionName)
    {
        var source = new ZeroTestsExitCodeConfigSource();
        var parsed = new CommandLineParseResult(null, [new CommandLineParseOption(optionName, [])], []);
        var provider = await source.BuildAsync(parsed);
        await provider.LoadAsync();

        Assert.True(provider.TryGet("commandLineOptions:ignore-exit-code", out var value));
        Assert.Equal("8", value);
        Assert.False(provider.TryGet("other:key", out var missing));
        Assert.Null(missing);
    }
}
