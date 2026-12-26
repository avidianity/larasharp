using System.Diagnostics.CodeAnalysis;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Cells.Control.Databases;

/// <summary>The tests that copy databases share two servers and the PostgreSQL tools.</summary>
[CollectionDefinition(Name)]
[SuppressMessage("Maintainability", "CA1515:Consider making public types internal", Justification = "xUnit requires collection definition classes to be public.")]
public sealed class CopyGroup : ICollectionFixture<CopyServers>
{
    internal const string Name = "Database copy";
}
