using Larasharp.Framework.Testing.Runner.Cli;
using Larasharp.Framework.Testing.Runner.Mtp;
using Larasharp.Framework.Testing.Runner.Sharding;
using Xunit.Sdk;
using Xunit.v3;

namespace Larasharp.Framework.Testing.Runner.Xunit;

internal sealed class ImpactTestFrameworkExecutor(IXunitTestAssembly testAssembly) : XunitTestFrameworkExecutor(testAssembly)
{
    public override ValueTask RunTestCases(
        IReadOnlyCollection<IXunitTestCase> testCases,
        IMessageSink executionMessageSink,
        ITestFrameworkExecutionOptions executionOptions,
        CancellationToken cancellationToken)
    {
        var context = ImpactSessionContext.Current;
        if (context is null)
            return ImpactTestAssemblyRunner.RunCasesAsync(TestAssembly, testCases, executionMessageSink, executionOptions, cancellationToken);

        var options = context.Options;
        if (options.MergeTimings.Count > 0)
        {
            context.AddSummary(RunnerOptionsFormatter.DescribePlan(options, testCases.Count));
            return ImpactTestAssemblyRunner.RunEmptyAsync(TestAssembly, executionMessageSink, executionOptions, cancellationToken);
        }

        IReadOnlyCollection<IXunitTestCase> selected = testCases;
        ShardPlan? shardPlan = null;
        if (options.Shard is { } shardSpec)
        {
            shardPlan = ShardPlanner.BuildPlan(testCases, shardSpec, options.ShardGranularity);
            selected = ShardPlanner.FilterTestCases(testCases, shardPlan, options.ShardGranularity);
            foreach (var line in ShardPlanner.FormatPlanSummary(shardPlan, options.TiaExplain))
                context.AddSummary(line);
        }

        if (options.TiaExplain)
        {
            if (shardPlan is null)
                context.AddSummary(RunnerOptionsFormatter.DescribePlan(options, testCases.Count));
            return ImpactTestAssemblyRunner.RunEmptyAsync(TestAssembly, executionMessageSink, executionOptions, cancellationToken);
        }

        if (selected.Count == 0 && shardPlan is not null)
            return ImpactTestAssemblyRunner.RunEmptyAsync(TestAssembly, executionMessageSink, executionOptions, cancellationToken);

        return ImpactTestAssemblyRunner.RunCasesAsync(TestAssembly, selected, executionMessageSink, executionOptions, cancellationToken);
    }
}
