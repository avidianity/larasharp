using Larasharp.Framework.Tenancy.Deploys;
using Larasharp.Framework.Tenancy.Exceptions;
using Xunit;

namespace Larasharp.Tests.Unit.Tenancy.Cells.Control.Deploys;

/// <summary>The tests of <c>cell:create</c> cover the rule for the address, which both commands share.</summary>
public sealed class SwitchCellInputTests
{
    private static readonly SwitchCellInput Valid = new(Guid.CreateVersion7(), "cell-a", "1.4.1", "http://cell-a-2:8080", "{}");

    [Fact]
    public void TheDescriptionMustBeOfTheSameVersion()
    {
        Valid.Check("1.4.1");
        Assert.Contains("is of version 1.4.0, and not of version 1.4.1", Assert.Throws<TenancyException>(() => Valid.Check("1.4.0")).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AnAddressWithAPasswordIsRefusedWithoutShowingIt()
    {
        var error = Assert.Throws<TenancyException>(() => (Valid with { Url = "http://user:topsecret@cell-a" }).Check("1.4.1"));

        Assert.DoesNotContain("topsecret", error.Message, StringComparison.Ordinal);
    }
}
