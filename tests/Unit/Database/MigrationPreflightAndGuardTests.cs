using Larasharp.App.Bootstrap;
using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Migrations;
using Larasharp.Tests.Support.Core;
using Xunit;

namespace Larasharp.Tests.Unit.Database;

public sealed class MigrationPreflightAndGuardTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task RejectsWrongCaseMigrationFolderEvenWhenExactFolderAlsoExists()
    {
        using var workspace = new TempWorkspace();
        var setup = await SqliteTestFixture.InitItemsWithRowAsync(workspace, "wrong_case_sibling.sqlite", Token);
        File.Delete(Path.Combine(setup.MigrationsDir, "20260101000000_items.sql"));

        var wrongCase = Path.Combine(setup.DbDir, "migrations", "SQLITE");
        Directory.CreateDirectory(wrongCase);
        await File.WriteAllTextAsync(
            Path.Combine(wrongCase, "20260101000000_a.sql"),
            "CREATE TABLE a (id INTEGER PRIMARY KEY);",
            Token);

        await AssertFreshFailsAndKeepsRowAsync(setup, "SQLITE");

        // Even when both folders hold SQL, the wrong-case sibling must still fail.
        await SqliteTestFixture.WriteMigrationAsync(
            setup.MigrationsDir,
            "20260101000000_items.sql",
            "CREATE TABLE items (id INTEGER PRIMARY KEY, name TEXT NOT NULL);",
            Token);
        await AssertFreshFailsAndKeepsRowAsync(setup, "SQLITE");
    }

    [Fact]
    public async Task RefusesMigrateFreshWhenActiveFolderIsEmptyOrMissingAndSuggestsDbWipe()
    {
        using var workspace = new TempWorkspace();
        var setup = await SqliteTestFixture.InitItemsWithRowAsync(workspace, "empty_fresh.sqlite", Token);
        File.Delete(Path.Combine(setup.MigrationsDir, "20260101000000_items.sql"));

        var emptyError = await AssertFreshFailsAndKeepsRowAsync(setup, "db:wipe");
        Assert.Contains(setup.MigrationsDir, emptyError.Message, StringComparison.Ordinal);

        Directory.Delete(setup.MigrationsDir, recursive: true);
        await AssertFreshFailsAndKeepsRowAsync(setup, "db:wipe");
    }

    public static TheoryData<string, string> SeedMatrixCases()
    {
        var data = new TheoryData<string, string>();
        foreach (var scenario in new[] { "wrong_case_dir", "wrong_case_file", "nested_file", "other_dialect_only", "missing_seed" })
        {
            foreach (var command in new[] { "migrate:fresh", "migrate:refresh", "db:seed" })
                data.Add(scenario, command);
        }
        return data;
    }

    public static TheoryData<string, string> EmptySeedCases()
    {
        var data = new TheoryData<string, string>();
        foreach (var content in new[] { "", "   \n\t  ", "-- comment only\n/* block comment */" })
        {
            foreach (var command in new[] { "migrate:fresh", "migrate:refresh", "db:seed" })
                data.Add(content, command);
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(SeedMatrixCases))]
    public async Task SeedMatrixFailsClearlyThroughCliAndPreservesData(string scenario, string commandName)
    {
        using var workspace = new TempWorkspace();
        var setup = await SqliteTestFixture.InitItemsWithRowAsync(workspace, $"seed_{scenario}.sqlite", Token);
        SqliteTestFixture.WriteSqliteEnv(workspace, "SeedTest", "sqlite", setup.Options.Database);

        var queriesRoot = Path.Combine(setup.DbDir, "queries");
        if (scenario == "wrong_case_dir")
            await WriteQueryAsync(queriesRoot, "SQLITE", "seed.sql");
        else if (scenario == "wrong_case_file")
            await WriteQueryAsync(queriesRoot, "sqlite", "SEED.sql");
        else if (scenario == "nested_file")
            await WriteQueryAsync(queriesRoot, Path.Combine("sqlite", "sub"), "seed.sql");
        else if (scenario == "other_dialect_only")
            await WriteQueryAsync(queriesRoot, "pgsql", "seed.sql");

        var kernel = ApplicationDefinition.Create(typeof(SqlFileCatalog).Assembly).CreateConsole(workspace.Root);
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exit = await kernel.RunAsync(BuildSeedCommand(commandName), output, error);
        var errText = error.ToString();

        Assert.NotEqual(0, exit);
        Assert.False(string.IsNullOrWhiteSpace(errText));
        Assert.DoesNotContain("Runtime command failed.", errText, StringComparison.Ordinal);
        Assert.Equal("keep", await SqliteTestFixture.ReadItemNameAsync(setup, Token));
    }

    [Theory]
    [MemberData(nameof(EmptySeedCases))]
    public async Task RejectsEmptyWhitespaceOrCommentOnlySeedBeforeWipe(string content, string commandName)
    {
        using var workspace = new TempWorkspace();
        var setup = await SqliteTestFixture.InitItemsWithRowAsync(workspace, "empty_seed.sqlite", Token);
        var sqliteQueries = Path.Combine(setup.DbDir, "queries", "sqlite");
        Directory.CreateDirectory(sqliteQueries);
        await File.WriteAllTextAsync(Path.Combine(sqliteQueries, "seed.sql"), content, Token);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            SqliteTestFixture.RunCmdAsync(BuildSeedCommand(commandName), setup.Options, setup.Driver, setup.DbDir, Token));
        Assert.True(MigrationFailure.IsSafe(error));
        Assert.Equal("keep", await SqliteTestFixture.ReadItemNameAsync(setup, Token));
    }

    [Theory]
    [InlineData("BEGIN; CREATE TABLE x (id int);", "BEGIN")]
    [InlineData("CREATE TABLE x (id int); COMMIT;", "COMMIT")]
    [InlineData("CREATE TABLE x (id int); ROLLBACK;", "ROLLBACK")]
    [InlineData("START TRANSACTION; CREATE TABLE x (id int);", "START TRANSACTION")]
    [InlineData("CREATE TABLE x (id int); END;", "END")]
    public void PostgresDialectRejectsTopLevelTransactionControlInTransactionalMigrations(string sql, string keyword)
    {
        IDatabaseMigrationDialect dialect = new PostgresMigrationDialect();
        var error = Assert.Throws<InvalidOperationException>(() =>
            dialect.ValidateMigrationSql("20260101000000_tx.sql", sql, noTransaction: false));
        Assert.True(MigrationFailure.IsSafe(error));
        Assert.Contains(keyword, error.Message, StringComparison.Ordinal);

        // Allowed when NoTransaction is set.
        dialect.ValidateMigrationSql("20260101000000_tx.sql", sql, noTransaction: true);
    }

    [Theory]
    [InlineData("CREATE TABLE x (id int); -- BEGIN; COMMIT;")]
    [InlineData("/* START TRANSACTION; /* nested ROLLBACK; */ END; */ CREATE TABLE x (id int);")]
    [InlineData("/* unclosed block comment BEGIN;")]
    [InlineData("INSERT INTO logs (msg) VALUES ('BEGIN; ''quoted'' COMMIT; ROLLBACK;');")]
    [InlineData("INSERT INTO logs (msg) VALUES (E'escaped \\' ''doubled'' BEGIN; COMMIT;');")]
    [InlineData("CREATE TABLE \"BEGIN\" (\"COMMIT\" int, \"END\" text);")]
    [InlineData("CREATE FUNCTION f() RETURNS void LANGUAGE plpgsql AS $$ BEGIN PERFORM $1; END; $$;")]
    [InlineData("CREATE FUNCTION g() RETURNS void LANGUAGE plpgsql AS $body$ BEGIN PERFORM 1; END; $body$;")]
    [InlineData("START WITH 1; CREATE SEQUENCE s START 1;")]
    [InlineData("SELECT $1, $2; -- trailing")]
    public void PostgresDialectAllowsTransactionKeywordsInsideCommentsStringsIdentifiersAndDollarQuotes(string sql)
    {
        IDatabaseMigrationDialect dialect = new PostgresMigrationDialect();
        dialect.ValidateMigrationSql("20260101000000_safe.sql", sql, noTransaction: false);
    }

    [Fact]
    public async Task MakeMigrationIgnoresEnvExampleWhenProcessEnvConfiguresAppAndDefaultsToPgsqlWithoutInference()
    {
        // 1. APP_NAME in process env -> app uses process env, so .env.example (sqlite) must not be read -> pgsql.
        using (var ws = new TempWorkspace())
        {
            await File.WriteAllTextAsync(Path.Combine(ws.Root, ".env.example"), "DB_CONNECTION=sqlite\n", Token);
            var prevAppName = Environment.GetEnvironmentVariable("APP_NAME");
            try
            {
                Environment.SetEnvironmentVariable("APP_NAME", "FromEnv");
                var kernel = Application.Configure().CreateConsole(ws.Root);
                using var output = new StringWriter();
                using var error = new StringWriter();
                Assert.Equal(0, await kernel.RunAsync(["make:migration", "env_wins"], output, error));
                Assert.Empty(error.ToString());
                Assert.True(File.Exists(Path.Combine(ws.Root, "database", "migrations", "pgsql", output.ToString().Trim())));
            }
            finally
            {
                Environment.SetEnvironmentVariable("APP_NAME", prevAppName);
            }
        }

        // 2. No env files and only migrations/sqlite/ exists -> no folder inference; defaults to pgsql.
        using (var ws = new TempWorkspace())
        {
            Directory.CreateDirectory(Path.Combine(ws.Root, "database", "migrations", "sqlite"));
            var kernel = Application.Configure().CreateConsole(ws.Root);
            using var output = new StringWriter();
            using var error = new StringWriter();
            Assert.Equal(0, await kernel.RunAsync(["make:migration", "default_pgsql"], output, error));
            Assert.Empty(error.ToString());
            Assert.True(File.Exists(Path.Combine(ws.Root, "database", "migrations", "pgsql", output.ToString().Trim())));
        }
    }

    private static string[] BuildSeedCommand(string commandName) =>
        commandName == "db:seed" ? ["db:seed"] : [commandName, "--seed"];

    private static async Task WriteQueryAsync(string queriesRoot, string subDir, string fileName)
    {
        var dir = Path.Combine(queriesRoot, subDir);
        Directory.CreateDirectory(dir);
        await File.WriteAllTextAsync(Path.Combine(dir, fileName), "INSERT INTO items (id, name) VALUES (2, 's');", Token).ConfigureAwait(false);
    }

    private static async Task<InvalidOperationException> AssertFreshFailsAndKeepsRowAsync(
        (string DbDir, string MigrationsDir, DatabaseConnectionOptions Options, Larasharp.Framework.Database.Drivers.SqliteDatabaseDriver Driver) setup,
        string expectedMessageFragment)
    {
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            SqliteTestFixture.RunCmdAsync(["migrate:fresh"], setup.Options, setup.Driver, setup.DbDir, Token)).ConfigureAwait(false);
        Assert.True(MigrationFailure.IsSafe(error));
        Assert.Contains(expectedMessageFragment, error.Message, StringComparison.Ordinal);
        Assert.Equal("keep", await SqliteTestFixture.ReadItemNameAsync(setup, Token).ConfigureAwait(false));
        return error;
    }
}
