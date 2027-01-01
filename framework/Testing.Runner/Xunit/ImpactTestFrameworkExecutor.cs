using Larasharp.Framework.Testing.Runner.Cli;
using Larasharp.Framework.Testing.Runner.Mtp;
using Larasharp.Framework.Testing.Runner.Sharding;
using Larasharp.Framework.Testing.Runner.Timings;
using Xunit.Sdk;
using Xunit.v3;

namespace Larasharp.Framework.Testing.Runner.Xunit;

internal sealed class ImpactTestFrameworkExecutor(IXunitTestAssembly testAssembly) : XunitTestFrameworkExecutor(testAssembly)
{
    public override async ValueTask RunTestCases(
        IReadOnlyCollection<IXunitTestCase> testCases,
        IMessageSink executionMessageSink,
        ITestFrameworkExecutionOptions executionOptions,
        CancellationToken cancellationToken)
    {
        var context = ImpactSessionContext.Current;
        if (context is null)
        {
            await ImpactTestAssemblyRunner.RunCasesAsync(TestAssembly, testCases, executionMessageSink, executionOptions, cancellationToken).ConfigureAwait(false);
            return;
        }

        var options = context.Options;
        if (options.MergeTimings.Count > 0)
        {
            context.AddSummary(RunnerOptionsFormatter.DescribePlan(options, testCases.Count));
            await ImpactTestAssemblyRunner.RunEmptyAsync(TestAssembly, executionMessageSink, executionOptions, cancellationToken).ConfigureAwait(false);
            return;
        }

        var (selected, shardPlan) = ApplyShardSelection(testCases, options, context);
        if (options.TiaExplain)
        {
            if (shardPlan is null)
                context.AddSummary(RunnerOptionsFormatter.DescribePlan(options, testCases.Count));
            await ImpactTestAssemblyRunner.RunEmptyAsync(TestAssembly, executionMessageSink, executionOptions, cancellationToken).ConfigureAwait(false);
            return;
        }

        await ExecuteWithTimingAsync(testCases, selected, shardPlan, options, context, executionMessageSink, executionOptions, cancellationToken).ConfigureAwait(false);
    }

    private static (IReadOnlyCollection<IXunitTestCase> Selected, ShardPlan? Plan) ApplyShardSelection(
        IReadOnlyCollection<IXunitTestCase> testCases,
        RunnerOptions options,
        ImpactSessionContext context)
    {
        if (options.Shard is not { } shardSpec)
            return (testCases, null);

        var shardPlan = ShardPlanner.BuildPlan(testCases, shardSpec, options.ShardGranularity);
        var selected = ShardPlanner.FilterTestCases(testCases, shardPlan, options.ShardGranularity);
        foreach (var line in ShardPlanner.FormatPlanSummary(shardPlan, options.TiaExplain))
            context.AddSummary(line);
        return (selected, shardPlan);
    }

    private async ValueTask ExecuteWithTimingAsync(
        IReadOnlyCollection<IXunitTestCase> allDiscovered,
        IReadOnlyCollection<IXunitTestCase> selected,
        ShardPlan? shardPlan,
        RunnerOptions options,
        ImpactSessionContext context,
        IMessageSink executionMessageSink,
        ITestFrameworkExecutionOptions executionOptions,
        CancellationToken cancellationToken)
    {
        var recorder = options.TimingsOut is not null
            ? new ExecutionRecorderSink(executionMessageSink, allDiscovered, selected)
            : null;
        var activeSink = recorder ?? executionMessageSink;

        try
        {
            if (selected.Count == 0 && shardPlan is not null)
                await ImpactTestAssemblyRunner.RunEmptyAsync(TestAssembly, activeSink, executionOptions, cancellationToken).ConfigureAwait(false);
            else
                await ImpactTestAssemblyRunner.RunCasesAsync(TestAssembly, selected, activeSink, executionOptions, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            if (recorder is not null && options.TimingsOut is not null)
                FlushTimingObservation(recorder, options, context);
        }
    }

    private void FlushTimingObservation(ExecutionRecorderSink recorder, RunnerOptions options, ImpactSessionContext context)
    {
        var projectKey = ProjectIdentityResolver.ResolveProjectKey(TestAssembly.Assembly);
        var outputPath = TimingPathResolver.ResolveOutputPath(options.TimingsOut!, projectKey, options.Shard);
        var observation = recorder.BuildObservation(projectKey, options.Shard, completeSelection: !options.Affected);
        ExecutionRecorderSink.WriteAtomic(outputPath, observation);
        context.AddArtifact(outputPath);
    }
}
