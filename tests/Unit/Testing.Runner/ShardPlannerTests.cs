using Larasharp.Framework.Testing.Runner;
using Larasharp.Framework.Testing.Runner.Cli;
using Larasharp.Framework.Testing.Runner.Sharding;
using Larasharp.Framework.Testing.Runner.Xunit;
using Xunit;
using Xunit.v3;

namespace Larasharp.Tests.Unit.Testing.Runner;

public sealed class ShardPlannerTests
{
    [Fact]
    public void ClassifierDetectsAllExplicitCollectionFormsAndRespectsGranularity()
    {
        Assert.Equal("NamedGroup", ShardUnitClassifier.GetExplicitCollectionName(typeof(NamedCollectionClass)));
        Assert.Equal(CollectionAttribute.GetCollectionNameForType(typeof(TypedCollectionDef)), ShardUnitClassifier.GetExplicitCollectionName(typeof(TypeCollectionClass)));
        Assert.Equal(CollectionAttribute.GetCollectionNameForType(typeof(TypedCollectionDef)), ShardUnitClassifier.GetExplicitCollectionName(typeof(GenericCollectionClass)));
        Assert.Equal("NamedGroup", ShardUnitClassifier.GetExplicitCollectionName(typeof(DerivedCollectionClass)));
        Assert.Null(ShardUnitClassifier.GetExplicitCollectionName(typeof(UnannotatedClass)));

        var (collectionKey, collectionName) = ShardUnitClassifier.Classify(typeof(NamedCollectionClass), "Named", ShardGranularity.Collection);
        Assert.Equal("collection:NamedGroup", collectionKey);
        Assert.Equal("NamedGroup", collectionName);

        var (classKey, none) = ShardUnitClassifier.Classify(typeof(NamedCollectionClass), "Named", ShardGranularity.Class);
        Assert.Equal("class:Named", classKey);
        Assert.Null(none);

        var (plainKey, plainNone) = ShardUnitClassifier.Classify(typeof(UnannotatedClass), "Plain", ShardGranularity.Collection);
        Assert.Equal("class:Plain", plainKey);
        Assert.Null(plainNone);
    }

    [Fact]
    public void PartitionCoversEveryUnitExactlyOnceWithDeterministicSha256TieBreak()
    {
        var units = Enumerable.Range(1, 13)
            .Select(static i =>
            {
                var key = $"class:Tests.Class{i:D2}";
                return new ShardUnit(key, null, [$"Tests.Class{i:D2}"], 1, 100, ShardUnit.ComputeDeterministicHash(key));
            })
            .ToArray();

        var seen = new List<string>();
        var firstRunAssignments = new List<string[]>();
        for (var shard = 1; shard <= 4; shard++)
        {
            var plan = ShardPlanner.Partition(units, new ShardSpec(shard, 4));
            var keys = plan.AssignedUnits.Select(static unit => unit.Key).ToArray();
            firstRunAssignments.Add(keys);
            seen.AddRange(keys);
            Assert.Equal(plan.AssignedUnits.Sum(static u => u.WeightMs), plan.AssignedWeightMs);
            Assert.Equal(plan.AssignedUnits.Count, plan.AssignedClassCount);
            Assert.Equal(plan.AssignedUnits.Count, plan.AssignedTestCaseCount);
        }

        Assert.Equal(units.Length, seen.Count);
        Assert.Equal(units.Length, seen.Distinct(StringComparer.Ordinal).Count());

        // Reversed input order must yield identical assignments across every shard.
        var reversed = units.Reverse().ToArray();
        for (var shard = 1; shard <= 4; shard++)
        {
            var plan = ShardPlanner.Partition(reversed, new ShardSpec(shard, 4));
            Assert.Equal(firstRunAssignments[shard - 1], plan.AssignedUnits.Select(static u => u.Key).ToArray());
        }

        // Known SHA-256 vector guarantees cross-OS determinism.
        Assert.Equal(
            "961bec6b2b2467133becbef3811d0d9c465fc901956e70b90c4249c3369798be",
            ShardUnit.ComputeDeterministicHash("class:Tests.Class01"));
    }

    [Fact]
    public void EmptyShardsAndDetailedFormattingBehaveDeterministically()
    {
        var unit = new ShardUnit("class:Tests.Only", null, ["Tests.Only"], 2, 200, ShardUnit.ComputeDeterministicHash("class:Tests.Only"));

        var populated = ShardPlanner.Partition([unit], new ShardSpec(1, 3));
        var empty = ShardPlanner.Partition([unit], new ShardSpec(2, 3));

        Assert.Single(populated.AssignedUnits);
        Assert.Empty(empty.AssignedUnits);
        Assert.Equal(0, empty.AssignedWeightMs);

        var brief = ShardPlanner.FormatPlanSummary(populated, detailed: false);
        Assert.Single(brief);
        Assert.Contains("shard 1/3", brief[0], StringComparison.Ordinal);

        var detailed = ShardPlanner.FormatPlanSummary(populated, detailed: true);
        Assert.Equal(2, detailed.Count);
        Assert.Contains("class:Tests.Only", detailed[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task BuildPlanAndExecutorFilterDiscoveredTestCases()
    {
        var framework = new ImpactTestFramework();
        await using var scope = framework.ConfigureAwait(false);
        var discoverer = framework.GetDiscoverer(typeof(ShardPlannerTests).Assembly);
        var discovered = new List<IXunitTestCase>();

        await discoverer.Find(
            testCase =>
            {
                if (testCase is IXunitTestCase xunitCase)
                    discovered.Add(xunitCase);
                return new ValueTask<bool>(true);
            },
            RunnerFixtureHarness.EmptyDiscoveryOptions(),
            types: [typeof(ShardSpecTests), typeof(RunnerOptionsTests)]);

        Assert.NotEmpty(discovered);

        var plan1 = ShardPlanner.BuildPlan(discovered, new ShardSpec(1, 2), ShardGranularity.Collection);
        var plan2 = ShardPlanner.BuildPlan(discovered, new ShardSpec(2, 2), ShardGranularity.Collection, static u => u.WeightMs + 50);
        var filtered1 = ShardPlanner.FilterTestCases(discovered, plan1, ShardGranularity.Collection);
        var filtered2 = ShardPlanner.FilterTestCases(discovered, plan2, ShardGranularity.Collection);
        Assert.Equal(discovered.Count, filtered1.Count + filtered2.Count);

        var emptyPlan = ShardPlanner.BuildPlan(discovered, new ShardSpec(10, 10), ShardGranularity.Collection);
        Assert.Empty(ShardPlanner.FilterTestCases(discovered, emptyPlan, ShardGranularity.Collection));

        var executor = Assert.IsType<ImpactTestFrameworkExecutor>(framework.GetExecutor(typeof(ShardPlannerTests).Assembly));
        var explainSummary = await RunnerFixtureHarness.RunWithOptionsAsync(
            executor, discovered, new Dictionary<string, string[]> { ["shard"] = ["1/2"], ["dry-run"] = [] });
        Assert.NotEmpty(explainSummary);

        var emptySummary = await RunnerFixtureHarness.RunWithOptionsAsync(
            executor, discovered, new Dictionary<string, string[]> { ["shard"] = ["10/10"] });
        Assert.Contains("0/", emptySummary[0], StringComparison.Ordinal);
    }

    private abstract class TypedCollectionDef;

    [Collection("NamedGroup")]
    private abstract class NamedCollectionClass;

    private abstract class DerivedCollectionClass : NamedCollectionClass;

    [Collection(typeof(TypedCollectionDef))]
    private abstract class TypeCollectionClass;

    [Collection<TypedCollectionDef>]
    private abstract class GenericCollectionClass;

    private abstract class UnannotatedClass;
}
