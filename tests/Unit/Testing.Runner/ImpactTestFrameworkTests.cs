using Larasharp.Framework.Testing.Runner;
using Larasharp.Framework.Testing.Runner.Cli;
using Larasharp.Framework.Testing.Runner.Mtp;
using Larasharp.Framework.Testing.Runner.Xunit;
using Microsoft.Testing.Platform.Builder;
using Xunit;
using Xunit.Sdk;

namespace Larasharp.Tests.Unit.Testing.Runner;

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

        var sink = new NullMessageSink();
        var executionOptions = new NullExecutionOptions();

        ImpactSessionContext.SetCurrent(null);
        await executor.RunTestCases([], sink, executionOptions, CancellationToken.None);

        var explainContext = new ImpactSessionContext(RunnerOptions.From(
            new FakeCommandLineOptions(new Dictionary<string, string[]> { ["tia-explain"] = [] })));
        ImpactSessionContext.SetCurrent(explainContext);
        try
        {
            await executor.RunTestCases([], sink, executionOptions, CancellationToken.None);
            Assert.Single(explainContext.SnapshotSummary());
        }
        finally
        {
            ImpactSessionContext.SetCurrent(null);
        }

        var mergeContext = new ImpactSessionContext(RunnerOptions.From(
            new FakeCommandLineOptions(new Dictionary<string, string[]> { ["merge-timings"] = ["a.json"] })));
        ImpactSessionContext.SetCurrent(mergeContext);
        try
        {
            await executor.RunTestCases([], sink, executionOptions, CancellationToken.None);
            Assert.Single(mergeContext.SnapshotSummary());
        }
        finally
        {
            ImpactSessionContext.SetCurrent(null);
        }
    }

    private sealed class NullMessageSink : IMessageSink
    {
        public bool OnMessage(IMessageSinkMessage message) => true;
    }

    private sealed class NullExecutionOptions : ITestFrameworkExecutionOptions
    {
        public TValue? GetValue<TValue>(string name) => default;

        public void SetValue<TValue>(string name, TValue value)
        {
        }

        public string ToJson() => "{}";
    }
}
