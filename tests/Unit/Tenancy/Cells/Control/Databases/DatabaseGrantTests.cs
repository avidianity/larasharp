using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Support;
using Larasharp.Framework.Tenancy.Databases;
using Larasharp.Framework.Tenancy.Databases.Moves;
using Xunit;

namespace Larasharp.Tests.Unit.Tenancy.Cells.Control.Databases;

public sealed class DatabaseGrantTests
{
    private static readonly TenantDatabase Copy = new(new DatabaseConnectionOptions("control", "pgsql", "east", 5432, "copy", "control", new Secret("")), "cell \"b\"");

    [Theory]
    [InlineData("cell", "\"cell \"\"b\"\"\"", null)]
    [InlineData("control", "\"control\"", null)]
    [InlineData("public", "public", null)]
    [InlineData("role a b", "\"a b\"", "a b")]
    public void TheGranteeGetsTheNameOfTheOtherSide(string grantee, string written, string? role)
    {
        var grant = new DatabaseGrant("table", "public.notes", "(body)", "SELECT", IsGrantable: true, grantee);
        Assert.Equal(role, grant.Role);
        Assert.Equal($"grant SELECT (body) on table public.notes to {written} with grant option", grant.Write(Copy, give: true));
        Assert.Equal($"revoke SELECT (body) on table public.notes from {written}", grant.Write(Copy, give: false));
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("framework", " in schema framework")]
    public void ADefaultRightNamesItsOwner(string schema, string written) => Assert.Equal(
        $"alter default privileges for role \"cell \"\"b\"\"\"{written} grant SELECT on tables to public",
        new DatabaseGrant("default tables", schema, "", "SELECT", IsGrantable: false, "public").Write(Copy, give: true));
}
