using Larasharp.Framework.Tenancy.Databases;
using Xunit;

namespace Larasharp.Tests.Unit.Tenancy.Cells.Control.Databases;

public sealed class DatabaseCheckTests
{
    [Fact]
    public void EachDifferenceIsNamedWithoutItsValue()
    {
        Dictionary<string, string> before = new(StringComparer.Ordinal) { ["same"] = "1", ["lost"] = "1", ["changed"] = "private" };
        Dictionary<string, string> after = new(StringComparer.Ordinal) { ["same"] = "1", ["changed"] = "Private", ["new"] = "1" };

        Assert.Equal(["changed", "lost (missing)", "new (added)"], DatabaseCheck.Compare(before, after));
        Assert.Empty(DatabaseCheck.Compare(before, before));
    }
}
