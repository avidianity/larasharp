using Larasharp.Framework.Tenancy.Central;
using Larasharp.Framework.Tenancy.Deploys;
using Larasharp.Framework.Tenancy.Descriptions;
using Larasharp.Framework.Tenancy.Exceptions;
using Xunit;

namespace Larasharp.Tests.Unit.Tenancy.Cells.Control.Deploys;

/// <summary>The tests of <c>cell:create</c> cover the rule for the address, which both commands share.</summary>
public sealed class SwitchCellInputTests
{
    [Fact]
    public void TheDescriptionMustBeOfTheSameVersion()
    {
        Assert.Equal(("1.4.1", "http://new"), (Create("1.4.1", "http://NEW/").Version, Create("1.4.1", "http://NEW/").Url));
        Assert.Contains(
            "is of version 1.4.1, and not of version 1.4.2", Assert.Throws<TenancyException>(() => Create("1.4.2", "http://new")).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AnAddressWithAPasswordIsRefusedWithoutShowingIt()
    {
        var error = Assert.Throws<TenancyException>(() => Create("1.4.1", "http://user:topsecret@cell-a"));

        Assert.DoesNotContain("topsecret", error.Message, StringComparison.Ordinal);
    }

    private static SwitchCellInput Create(string version, string url) => SwitchCellInput.Create(
        new CellRow(Guid.CreateVersion7(), "cell-a", "active", "1.4", "1.4.0", "http://cell-a", null, "cell_a", null),
        version,
        url,
        ApplicationDescription.Parse("""{"version":"1.4.1","keys":{},"jobs":[],"migrations":{"central":[],"tenant":[]}}"""));
}
