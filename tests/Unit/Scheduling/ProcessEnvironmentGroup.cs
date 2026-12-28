using System.Diagnostics.CodeAnalysis;
using Xunit;

namespace Larasharp.Tests.Unit.Scheduling;

/// <summary>Runs alone, because the process environment belongs to the whole process.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
[SuppressMessage("Maintainability", "CA1515:Consider making public types internal", Justification = "xUnit requires collection definition classes to be public.")]
public sealed class ProcessEnvironmentGroup
{
    public const string Name = "Process environment";
}
