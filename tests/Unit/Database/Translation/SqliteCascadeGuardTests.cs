using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Targets;
using Xunit;

namespace Larasharp.Tests.Unit.Database.Translation;

/// <summary>Checks that a migration which rebuilds a table, and so runs without foreign keys, cannot skip a cascade.</summary>
public sealed class SqliteCascadeGuardTests
{
    private const string Schema = """
        create table a (id int primary key, n int);
        create table c (id int primary key, a_id int references a on delete cascade on update cascade);
        create table s (id int primary key, up int references s on delete set null);
        create table plain (id int primary key, a_id int references c);
        """;

    private const string Rebuild = "alter table a alter column n type bigint;";

    [Theory]
    [InlineData(Rebuild + " delete from a where id = 1;")]
    [InlineData("delete from a where id = 1; " + Rebuild)]
    [InlineData("update a set id = 5 where id = 1; " + Rebuild)]
    [InlineData("insert into a (id, n) values (1, 9) on conflict (id) do update set id = 5; " + Rebuild)]
    [InlineData("delete from s where id = 1; " + Rebuild)]
    [InlineData("-- +migrate WithoutForeignKeys\ndelete from a where id = 1;")]
    public void AWriteThatNeedsACascadeIsRefusedNextToARebuild(string migration)
    {
        var output = Translate(migration);

        Assert.False(output.Succeeded, $"Expected a refusal, got: {output.RenderedBody}");
        Assert.Contains(output.Diagnostics, static d => d.Format().Contains("migration", StringComparison.Ordinal)
            && d.Format().Contains("foreign key", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("delete from a where id = 1;")]
    [InlineData("update a set id = 5 where id = 1;")]
    [InlineData("update a set n = 5 where id = 1; " + Rebuild)]
    [InlineData("insert into a (id, n) values (1, 9) on conflict (id) do update set n = excluded.n; " + Rebuild)]
    [InlineData("delete from c where a_id = 1; " + Rebuild)]
    [InlineData("alter table c drop constraint c_a_id_fkey; delete from a where id = 1;")]
    public void OtherWritesStillTranslate(string migration)
    {
        var output = Translate(migration);

        Assert.True(output.Succeeded, string.Join('\n', output.Diagnostics.Select(static d => d.Format())));
    }

    [Fact]
    public void AWriteInsideACommonTableExpressionIsRefused()
    {
        var output = Translate("with gone as (delete from a where id = 1 returning id) select id from gone; " + Rebuild);

        Assert.Contains(output.Diagnostics, static d => d.Construct == "data-modifying CTE");
    }

    [Fact]
    public void AWriteToATableThatASkippedStatementChangedIsRefusedNextToARebuild()
    {
        var output = Translate("-- +translate skip sqlite: not needed\nalter table s add column extra int;\ndelete from s where id = 1; " + Rebuild);

        Assert.False(output.Succeeded, $"Expected a refusal, got: {output.RenderedBody}");
    }

    [Fact]
    public void ATypeChangeWithAUsingClauseNamesThatClause()
    {
        var diagnostic = Assert.Single(Translate("alter table a alter column n type bigint using n * 2;").Diagnostics);

        Assert.Equal("ALTER COLUMN 'n' TYPE ... USING", diagnostic.Construct);
    }

    private static SqlTargetOutput Translate(string migration) => new SqliteTranslationTarget().TranslateAll(
    [
        SqliteTranslationTargetTests.Parse("20260101000001_schema.sql", SqlFileKind.Migration, Schema),
        SqliteTranslationTargetTests.Parse("20260101000002_change.sql", SqlFileKind.Migration, migration),
    ])[1];
}
