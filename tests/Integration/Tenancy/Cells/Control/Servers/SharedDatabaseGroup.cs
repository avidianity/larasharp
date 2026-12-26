using System.Diagnostics.CodeAnalysis;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Cells.Control.Servers;

/// <summary>Changes <c>postgres</c> and <c>template1</c>, which all other tests use too, so its tests run alone.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
[SuppressMessage("Maintainability", "CA1515:Consider making public types internal", Justification = "xUnit requires collection definition classes to be public.")]
public sealed class SharedDatabaseGroup
{
    public const string Name = "shared databases";
}
