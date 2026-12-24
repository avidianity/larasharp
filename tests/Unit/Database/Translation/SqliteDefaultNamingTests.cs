using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Targets;
using Xunit;

namespace Larasharp.Tests.Unit.Database.Translation;

public sealed class SqliteDefaultNamingTests
{
    [Fact]
    public void HandlesPostgres63ByteDefaultNamingCollisionsAndAlterIfExists()
    {
        var longTable = new string('t', 55);
        var longCol = new string('c', 55);
        var ddl = $"""
            create table {longTable} (
                id int primary key,
                {longCol} text unique,
                v int check (v > 0) check (v < 100),
                check (v <> 50),
                check (v <> 60)
            );
            create index on {longTable} ({longCol});
            create index on {longTable} ({longCol});
            create index on {longTable} ((v + 1));
            create index on {longTable} ((v + 1));
            alter table {longTable} add column if not exists extra text;
            alter table {longTable} add column if not exists extra text;
            alter table {longTable} drop column if exists extra;
            alter table {longTable} drop column if exists extra;
            alter table {longTable} drop constraint if exists nonexistent_con;
            alter table {longTable} add column if not exists uniq_col text unique;
            alter table {longTable} add column if not exists uniq_col text unique;
            alter table {longTable} drop constraint if exists {SqlitePostgresNamingProbe(longTable, "uniq_col", "key")};
            """;
        var parsed = SqliteTranslationTargetTests.Parse("20260101000001_long.sql", SqlFileKind.Migration, ddl);
        var output = new SqliteTranslationTarget().TranslateAll([parsed])[0];
        Assert.True(output.Succeeded, string.Join('\n', output.Diagnostics.Select(static d => d.Format())));
        Assert.Contains("no-op", output.RenderedBody!, StringComparison.Ordinal);

        var badMissingOk = SqliteTranslationTargetTests.Parse("20260101000002_bad.sql", SqlFileKind.Migration,
            "alter table unknown_tbl add column if not exists x text;");
        Assert.False(new SqliteTranslationTarget().TranslateAll([badMissingOk])[0].Succeeded);
    }

    private static string SqlitePostgresNamingProbe(string table, string col, string label) =>
        $"{table[..50]}_{col[..8]}_{label}";
}
