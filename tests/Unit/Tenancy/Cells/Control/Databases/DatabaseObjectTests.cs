using Larasharp.Framework.Tenancy.Databases;
using Xunit;

namespace Larasharp.Tests.Unit.Tenancy.Cells.Control.Databases;

public sealed class DatabaseObjectTests
{
    [Theory]
    [InlineData("table", "public.notes", "other", true)]
    [InlineData("table", "public.notes", "cell", false)]
    [InlineData("cast", "(a AS b)", "", false)]
    [InlineData("index", "public.notes_pkey", "other", false)]
    [InlineData("composite type", "public.pair", "other", false)]
    [InlineData("schema", "public", "pg_database_owner", false)]
    [InlineData("schema", "framework", "other", true)]
    public void AnObjectOfAnotherLoginIsFound(string kind, string name, string owner, bool isFound) =>
        Assert.Equal(isFound, new DatabaseObject(kind, name, owner, "").BelongsToOther("cell"));

    [Theory]
    [InlineData("statistics object", "statistics public.stats")]
    [InlineData("text search configuration", "text search configuration public.stats")]
    public void TheTitleFitsInAStatement(string kind, string title) =>
        Assert.Equal(title, new DatabaseObject(kind, "public.stats", "", "").Title);
}
