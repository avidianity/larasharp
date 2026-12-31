using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Drivers;
using Larasharp.Framework.Database.Parsing;
using Larasharp.Framework.Database.Targets;
using Xunit;

namespace Larasharp.Tests.Unit.Database.Translation;

public sealed class SqlDirectiveTests
{
    [Fact]
    public async Task SkipInUpDoesNotLeakIntoDownAndDownReallyDropsTablesOnSqlite()
    {
        var sql = """
            -- +migrate Up
            -- +translate skip sqlite: needs an extension
            create extension if not exists plpgsql;
            create table a (id bigint primary key);
            -- +migrate Down
            drop table a;
            """;

        var body = TranslateMigration("20260101000001_a.sql", sql);
        Assert.Contains("-- +migrate Down\nDROP TABLE \"a\";", body, StringComparison.Ordinal);

        await VerifyUpAndDownOnSqliteAsync(body, "a");
    }

    [Theory]
    [InlineData("first")]
    [InlineData("middle")]
    [InlineData("last")]
    public async Task SkipsOnFirstMiddleAndLastStatementsOfUpAndDownStayInTheirSection(string position)
    {
        var upBlock = position switch
        {
            "first" => """
                -- +translate skip sqlite: skip first up
                create extension if not exists plpgsql;
                create table a (id bigint primary key);
                create table b (id bigint primary key);
                """,
            "middle" => """
                create table a (id bigint primary key);
                -- +translate skip sqlite: skip middle up
                create extension if not exists plpgsql;
                create table b (id bigint primary key);
                """,
            _ => """
                create table a (id bigint primary key);
                create table b (id bigint primary key);
                -- +translate skip sqlite: skip last up
                create extension if not exists plpgsql;
                """,
        };

        var downBlock = position switch
        {
            "first" => """
                -- +translate skip sqlite: skip first down
                drop extension if exists plpgsql;
                drop table b;
                drop table a;
                """,
            "middle" => """
                drop table b;
                -- +translate skip sqlite: skip middle down
                drop extension if exists plpgsql;
                drop table a;
                """,
            _ => """
                drop table b;
                drop table a;
                -- +translate skip sqlite: skip last down
                drop extension if exists plpgsql;
                """,
        };

        var sql = $"-- +migrate Up\n{upBlock}\n-- +migrate Down\n{downBlock}";
        var parsed = ParseMigration("20260101000001_matrix.sql", sql);
        var output = new SqliteTranslationTarget().Translate(parsed);
        Assert.True(output.Succeeded, string.Join('\n', output.Diagnostics.Select(static d => d.Format())));
        Assert.Contains($"-- +translate skipped (sqlite): skip {position} up", output.RenderedBody!, StringComparison.Ordinal);
        Assert.Contains($"-- +translate skipped (sqlite): skip {position} down", output.RenderedBody!, StringComparison.Ordinal);
        Assert.Contains("DROP TABLE \"a\";", output.RenderedBody!, StringComparison.Ordinal);
        Assert.Contains("DROP TABLE \"b\";", output.RenderedBody!, StringComparison.Ordinal);

        await VerifyUpAndDownOnSqliteAsync(output.RenderedBody!, "a", "b");
    }

    [Fact]
    public void SupportsTwoTargetsOnOneStatementFileWithoutDownAndNoTransaction()
    {
        var twoTargets = ParseMigration("20260101000001_two.sql", """
            -- +migrate NoTransaction
            -- +migrate Up
            -- +translate skip sqlite: no extension in sqlite
            -- +translate skip mysql: no extension in mysql
            create extension if not exists plpgsql;
            create table a (id bigint primary key);
            """);
        Assert.True(twoTargets.NoTransaction);
        Assert.Equal("no extension in sqlite", twoTargets.UpStatements[0].SkipDirectives["sqlite"]);
        Assert.Equal("no extension in mysql", twoTargets.UpStatements[0].SkipDirectives["mysql"]);

        var output = new SqliteTranslationTarget().Translate(twoTargets);
        Assert.True(output.Succeeded, string.Join('\n', output.Diagnostics.Select(static d => d.Format())));
        Assert.Contains("-- +migrate NoTransaction", output.RenderedBody!, StringComparison.Ordinal);
        Assert.Contains("CREATE TABLE \"a\"", output.RenderedBody!, StringComparison.Ordinal);
    }

    [Fact]
    public void SkipLeftAtEndOfUpBeforeDownIsReportedWithFileAndLine()
    {
        var sql = """
            -- +migrate Up
            create table a (id bigint primary key);
            -- +translate skip sqlite: dangling at end of up
            -- +migrate Down
            drop table a;
            """;

        var (_, diagnostics) = PostgresSourceParser.ParseFile(
            "database/migrations/pgsql/20260101000001_dangle.sql",
            "20260101000001_dangle.sql",
            SqlFileKind.Migration,
            "pgsql",
            sql);

        var err = Assert.Single(diagnostics);
        Assert.Equal("database/migrations/pgsql/20260101000001_dangle.sql", err.File);
        Assert.Equal(3, err.Line);
    }

    [Fact]
    public void IgnoresDirectiveTextInsideStringsDollarQuotesAndBlockComments()
    {
        var sql = """
            -- +migrate Up
            create table notes (id bigint primary key, body text not null);
            insert into notes (id, body) values (1, '
            -- +translate skip sqlite: inside single-quoted string
            ');
            insert into notes (id, body) values (2, $$
            -- +translate skip sqlite: inside dollar quote
            $$);
            /*
            -- +translate skip sqlite: inside block comment
            */
            create table kept (id bigint primary key);
            """;

        var body = TranslateMigration("20260101000001_comments.sql", sql);
        Assert.Contains("CREATE TABLE \"kept\"", body, StringComparison.Ordinal);
        Assert.DoesNotContain("-- +translate skipped", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RecognizesMigrateAndTranslateDirectivesAfterMultiByteUtf8Characters()
    {
        var sql = """
            -- +migrate Up
            create table prices (id bigint primary key, symbol text not null default '€ café 🚀');
            -- +translate skip sqlite: extension not available after multi-byte UTF-8
            create extension if not exists plpgsql;
            -- +migrate Down
            drop table prices;
            """;

        var body = TranslateMigration("20260101000001_utf8.sql", sql);
        Assert.Contains("-- +translate skipped (sqlite): extension not available after multi-byte UTF-8", body, StringComparison.Ordinal);
        Assert.Contains("-- +migrate Down\nDROP TABLE \"prices\";", body, StringComparison.Ordinal);

        await VerifyUpAndDownOnSqliteAsync(body, "prices");
    }

    [Fact]
    public void WarnsWhenSkipDirectiveTargetsUnregisteredDialect()
    {
        var dir = Path.Combine(Path.GetTempPath(), "larasharp-skip-warn-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(dir, "database", "migrations", "pgsql"));
        try
        {
            File.WriteAllText(Path.Combine(dir, "database", "migrations", "pgsql", "20260101000001_typo.sql"), """
                -- +migrate Up
                -- +translate skip sqllite: typo in target name
                create table a (id bigint primary key);
                """);
            var translator = new SqlTranslator([new SqliteTranslationTarget()]);
            var report = translator.TranslateDirectory(dir, "pgsql", ["sqlite"]);
            Assert.True(report.Succeeded);
            Assert.Contains(report.Warnings, static w => w.Contains("sqllite", StringComparison.Ordinal));
        }
        finally
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
    }

    private static string TranslateMigration(string name, string sql)
    {
        var output = new SqliteTranslationTarget().Translate(ParseMigration(name, sql));
        Assert.True(output.Succeeded, string.Join('\n', output.Diagnostics.Select(static d => d.Format())));
        return output.RenderedBody!;
    }

    private static ParsedSqlFile ParseMigration(string name, string sql)
    {
        var (parsed, diagnostics) = PostgresSourceParser.ParseFile(
            $"database/migrations/pgsql/{name}", name, SqlFileKind.Migration, "pgsql", sql);
        Assert.Empty(diagnostics);
        return parsed!;
    }

    private static async Task VerifyUpAndDownOnSqliteAsync(string sqliteMigrationSql, params string[] tableNames)
    {
        var dir = Path.Combine(Path.GetTempPath(), "larasharp-updown-" + Guid.NewGuid().ToString("N"));
        var migDir = Path.Combine(dir, "database", "migrations", "sqlite");
        Directory.CreateDirectory(migDir);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(migDir, "20260101000001_test.sql"), sqliteMigrationSql, TestContext.Current.CancellationToken).ConfigureAwait(false);
            var dbFile = Path.Combine(dir, "test.sqlite");
            var driver = new SqliteDatabaseDriver();
            var opts = SqliteConnectionOptions.FromConnectionString("default", $"Data Source={dbFile}");
            var dbDir = Path.Combine(dir, "database");
            var ct = TestContext.Current.CancellationToken;

            await MigrationCommand.RunAsync(["migrate"], opts, driver, environment: "testing", directory: dbDir, cancellationToken: ct).ConfigureAwait(false);
            await MigrationCommand.RunAsync(["migrate:rollback"], opts, driver, environment: "testing", directory: dbDir, cancellationToken: ct).ConfigureAwait(false);

            var source = driver.CreateDataSource(opts);
            await using (source.ConfigureAwait(false))
            {
                var conn = new DatabaseConnection("default", driver, source, directory: dbDir);
                await using (conn.ConfigureAwait(false))
                {
                    foreach (var table in tableNames)
                    {
                        var count = await conn.ScalarAsync<long>(
                            $"select count(*) from sqlite_master where type = 'table' and name = '{table}'",
                            cancellationToken: ct).ConfigureAwait(false);
                        Assert.Equal(0L, count);
                    }
                }
            }
        }
        finally
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
    }
}
