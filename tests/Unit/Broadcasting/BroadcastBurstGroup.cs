using System.Diagnostics.CodeAnalysis;
using Xunit;

namespace Larasharp.Tests.Unit.Broadcasting;

/// <summary>Runs alone, because its multi-hub presence burst tests flood the shared thread pool.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
[SuppressMessage("Maintainability", "CA1515:Consider making public types internal", Justification = "xUnit requires collection definition classes to be public.")]
public sealed class BroadcastBurstGroup
{
    public const string Name = "BroadcastBurst";
}
