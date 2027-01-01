using Larasharp.Framework.Testing.Runner;
using Larasharp.Framework.Testing.Runner.Mtp;
using Larasharp.Framework.Testing.Runner.Timings;
using Larasharp.Framework.Testing.Runner.Xunit;
using Microsoft.Testing.Platform.Builder;
using Xunit;

namespace Larasharp.Tests.Unit.Testing.Runner;

[Collection("RunnerSession")]
public sealed class ImpactTestFrameworkTests
{
    [Fact]
    public async Task RegistersExtensionsWithPlatformBuilder()
    {
        var builder = await TestApplication.CreateBuilderAsync(["--tia-explain"]);

        TestingPlatformBuilderHook.AddExtensions(builder, ["--tia-explain"]);

        Assert.Throws<ArgumentNullException>(() => TestingPlatformBuilderHook.AddExtensions(null!, []));
        Assert.Throws<ArgumentNullException>(() => TestingPlatformBuilderHook.AddExtensions(builder, null!));
    }

    [Fact]
    public async Task CreatesExecutorAndRunsEmptyOrExplainSessions()
    {
        var defaultFramework = new ImpactTestFramework();
        var configuredFramework = new ImpactTestFramework(configFileName: null);
        await using var defaultScope = defaultFramework.ConfigureAwait(false);
        await using var configuredScope = configuredFramework.ConfigureAwait(false);
        var assembly = typeof(ImpactTestFrameworkTests).Assembly;

        var executor = Assert.IsType<ImpactTestFrameworkExecutor>(defaultFramework.GetExecutor(assembly));
        Assert.IsType<ImpactTestFrameworkExecutor>(configuredFramework.GetExecutor(assembly));
        Assert.Throws<ArgumentNullException>(() => defaultFramework.GetExecutor(null!));

        ImpactSessionContext.SetCurrent(null);
        await executor.RunTestCases([], RunnerFixtureHarness.NullSink(), RunnerFixtureHarness.EmptyExecutionOptions(), CancellationToken.None);

        var explainSummary = await RunnerFixtureHarness.RunWithOptionsAsync(
            executor, [], new Dictionary<string, string[]> { ["tia-explain"] = [] });
        Assert.Single(explainSummary);

        var tempDir = RunnerFixtureHarness.CreateTempDirectory();
        try
        {
            var obsPath = Path.Combine(tempDir, "obs.json");
            var manifestPath = Path.Combine(tempDir, "manifest.json");
            ExecutionRecorderSink.WriteAtomic(
                obsPath,
                new TimingObservationFile(1, "tests/Demo.csproj", null, null, null, true, [], []));

            var mergeSummary = await RunnerFixtureHarness.RunWithOptionsAsync(
                executor, [], new Dictionary<string, string[]> { ["merge-timings"] = [obsPath], ["into"] = [manifestPath] });
            Assert.Single(mergeSummary);
            Assert.True(File.Exists(manifestPath));
        }
        finally
        {
            RunnerFixtureHarness.TryDeleteDirectory(tempDir);
        }
    }
}
