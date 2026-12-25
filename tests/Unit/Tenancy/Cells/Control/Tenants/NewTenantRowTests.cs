using Larasharp.Framework.Tenancy.Databases;
using Larasharp.Framework.Tenancy.Tenants;
using Xunit;

namespace Larasharp.Tests.Unit.Tenancy.Cells.Control.Tenants;

public sealed class NewTenantRowTests
{
    [Theory]
    [InlineData("acme", "acme_")]
    [InlineData("a-b", "a_b_")]
    [InlineData("a234567890123456789012345678901", "a23456789012345678901234567890_")]
    public void EachAttemptGetsAValidNameOfItsOwn(string code, string start)
    {
        ArgumentNullException.ThrowIfNull(start);

        var name = NewTenantRow.NewDatabaseName(code);

        Assert.StartsWith(start, name, StringComparison.Ordinal);
        Assert.InRange(name.Length, start.Length + 32, 63);
        Assert.Equal(name, TenantDatabaseName.Validate(name));
        Assert.NotEqual(name, NewTenantRow.NewDatabaseName(code));
    }
}
