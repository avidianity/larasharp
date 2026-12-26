using Larasharp.Tests.Integration;
using Larasharp.Tests.Integration.Database;
using Larasharp.Tests.Integration.Tenancy.Cells.Control.Databases;
using Larasharp.Tests.Integration.Tenancy.Cells.Control.Servers;
using Larasharp.Tests.Integration.Tenancy.Cells.Control.Tenants;
using Larasharp.Tests.Integration.Tenancy.Jobs;
using System.Diagnostics.CodeAnalysis;
using Xunit;

[assembly: TestCollectionOrderer(typeof(LongTestsFirst))]

namespace Larasharp.Tests.Integration;

/// <summary>Starts the collections that take longest first, so the run does not wait for one of them at the end. The other ones keep the random order of xUnit.</summary>
[SuppressMessage("Maintainability", "CA1515:Consider making public types internal", Justification = "The test runner creates the orderer.")]
public sealed class LongTestsFirst : global::Xunit.v3.ITestCollectionOrderer
{
    /// <summary>The longest one comes first.</summary>
    private static readonly string[] Longest =
    [
        CopyGroup.Name,
        NameOf<TenantRandomWorkTests>(),
        NameOf<KillBackTests>(),
        NameOf<ServerCheckTests>(),
        NameOf<KillBetweenTests>(),
        NameOf<SqlTranslationShapeTests>(),
        NameOf<KillTests>(),
        NameOf<SqlTranslationGeneratedQueryTests>(),
        NameOf<NewTenantRecoveryTests>(),
        NameOf<SqlTranslationLayerTests>(),
        NameOf<NewTenantDangerTests>(),
    ];

    public IReadOnlyCollection<TTestCollection> OrderTestCollections<TTestCollection>(IReadOnlyCollection<TTestCollection> testCollections)
        where TTestCollection : global::Xunit.Sdk.ITestCollection =>
        [.. global::Xunit.v3.DefaultTestCollectionOrderer.Instance.OrderTestCollections(testCollections).OrderBy(static collection => Rank(collection.TestCollectionDisplayName))];

    private static int Rank(string collection)
    {
        var rank = Array.FindIndex(Longest, name => collection.StartsWith(name, StringComparison.Ordinal));
        return rank < 0 ? Longest.Length : rank;
    }

    /// <summary>xUnit gives this name to the collection of a class without a named one.</summary>
    private static string NameOf<TTests>() => $"Test collection for {typeof(TTests).FullName} ";
}
