using Larasharp.Framework.Testing.Runner.Cli;

namespace Larasharp.Framework.Testing.Runner.Sharding;

internal sealed record ShardPlan(
    ShardSpec Spec,
    IReadOnlyList<ShardUnit> AssignedUnits,
    IReadOnlySet<string> AssignedUnitKeys,
    IReadOnlyList<ShardUnit> AllUnits,
    IReadOnlyList<long> ShardLoadsMs)
{
    internal long AssignedWeightMs => ShardLoadsMs[Spec.Index - 1];

    internal int AssignedTestCaseCount => AssignedUnits.Sum(static unit => unit.TestCaseCount);

    internal int AssignedClassCount => AssignedUnits.Sum(static unit => unit.ClassNames.Count);
}
