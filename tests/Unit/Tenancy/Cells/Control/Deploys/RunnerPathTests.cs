using Larasharp.Framework.Tenancy.Deploys;
using Larasharp.Framework.Tenancy.Migrations;
using Xunit;

namespace Larasharp.Tests.Unit.Tenancy.Cells.Control.Deploys;

/// <summary>The control tool sees only the names of PostgreSQL, and the migration runner also those of its own schema and of public.</summary>
public sealed class RunnerPathTests
{
    [Theory]
    [InlineData("public", "public")]
    [InlineData(null, "sales")]
    [InlineData("public", "sales", "public")]
    [InlineData("cell_a", "public", "cell_a")]
    [InlineData("pg_catalog", "public", "cell_a", "pg_catalog")]
    public void ANameMeansTheFirstObjectInThePath(string? expected, params string[] schemas)
    {
        var tables = schemas.Select(static schema => new ExistingTable(schema, "orders", false, false, false, new Dictionary<string, ColumnType>(StringComparer.Ordinal)));
        var types = schemas.Select(static schema => new ExistingType(schema, "state", false, TypeKind.Enum));
        var none = new HashSet<string>(StringComparer.Ordinal);
        var facts = RunnerPath.Apply(new DatabaseFacts([.. tables], [.. types], [], [], none, none, [], []), "cell_a");

        Assert.Equal(expected, facts.Tables.SingleOrDefault(static table => table.IsVisible)?.Schema);
        Assert.Equal(expected, facts.Types.SingleOrDefault(static type => type.IsVisible)?.Schema);
    }
}
