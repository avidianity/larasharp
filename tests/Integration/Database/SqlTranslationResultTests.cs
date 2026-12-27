using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Drivers;
using Larasharp.Framework.Database.Targets;
using Larasharp.Tests.Support.Database;
using System.Data.Common;
using Xunit;

namespace Larasharp.Tests.Integration.Database;

/// <summary>Runs every statement of <see cref="SqlResultCorpus"/> on both databases and compares columns, rows and value types.</summary>
[Trait("Category", "Integration")]
public sealed class SqlTranslationResultTests
{
    [Fact(SkipUnless = nameof(DatabaseTests.Configured), SkipType = typeof(DatabaseTests), Skip = "Set TEST_DATABASE_URL to a disposable PostgreSQL server.")]
    public Task CorpusStatementsHaveTheSameResultsOnBothDatabasesOrAreRefused() =>
        TemplateDatabase.RunFreshAsync(Environment.GetEnvironmentVariable("TEST_DATABASE_URL")!, CompareAllAsync, TestContext.Current.CancellationToken);

    private static async Task CompareAllAsync(string postgresConnectionString)
    {
        var ct = TestContext.Current.CancellationToken;
        var driver = new PostgresDatabaseDriver();
        var source = driver.CreateDataSource(PostgresConnectionOptions.FromConnectionString("default", postgresConnectionString));
        await using var sourceLifetime = source.ConfigureAwait(false);
        var connection = await source.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var connectionLifetime = connection.ConfigureAwait(false);

        var failures = new List<string>();
        foreach (var (name, schema, cases) in SqlResultCorpus.Groups)
        {
            await SqlTranslationMatrixAndGeneratorTests.ExecuteRawAsync(
                connection, "drop schema public cascade; create schema public;" + schema, ct).ConfigureAwait(false);
            foreach (var resultCase in cases)
            {
                if (await FindFailureAsync(connection, driver, schema, resultCase, ct).ConfigureAwait(false) is { } failure)
                    failures.Add($"[{name}] {resultCase.Sql}\n  {failure}");
            }
        }
        Assert.True(failures.Count == 0, $"{failures.Count} statements failed:\n{string.Join('\n', failures)}");
    }

    private static async Task<string?> FindFailureAsync(
        DbConnection postgres,
        PostgresDatabaseDriver postgresDriver,
        string schema,
        SqlResultCase resultCase,
        CancellationToken ct)
    {
        var outputs = new SqliteTranslationTarget().TranslateAll(ParseCase(schema, resultCase));
        if (outputs.FirstOrDefault(static o => !o.Succeeded) is { } refused)
        {
            return resultCase.Expected == SqlResultOutcome.Refused
                ? null
                : $"Expected {resultCase.Expected}, but the translation was refused: {refused.Diagnostics[0].Format()}";
        }

        string[] postgresScripts = resultCase.Then is null ? [resultCase.Sql] : [resultCase.Sql, resultCase.Then];
        var transaction = await postgres.BeginTransactionAsync(ct).ConfigureAwait(false);
        await using var transactionLifetime = transaction.ConfigureAwait(false);
        var postgresResult = await RunAsync(postgres, postgresDriver, postgresScripts, resultCase.Parameters, transaction, ct).ConfigureAwait(false);
        await transaction.RollbackAsync(ct).ConfigureAwait(false);

        var sqliteScripts = outputs.Select(static o => o.RenderedBody!).ToArray();
        var sqliteResult = await RunOnSqliteAsync(sqliteScripts, schema.Length > 0, resultCase.Parameters, ct).ConfigureAwait(false);

        var actual = Classify(postgresResult, sqliteResult);
        return actual == resultCase.Expected
            ? null
            : $"""
                Expected {resultCase.Expected}, got {actual?.ToString() ?? "a different result"}.
                  PostgreSQL: {SqlResultComparison.Describe(postgresResult)}
                  SQLite:     {SqlResultComparison.Describe(sqliteResult)}
                  SQLite SQL: {string.Join('\n', sqliteScripts)}
                """;
    }

    private static List<ParsedSqlFile> ParseCase(string schema, SqlResultCase resultCase)
    {
        List<ParsedSqlFile> files = schema.Length > 0 ? [SqlTranslationGeneratedQueryTests.Parse("20260101000001_schema.sql", SqlFileKind.Migration, schema)] : [];
        files.Add(SqlTranslationGeneratedQueryTests.Parse(
            resultCase.IsMigration ? "20260101000002_case.sql" : "case.sql",
            resultCase.IsMigration ? SqlFileKind.Migration : SqlFileKind.Query,
            resultCase.Sql));
        if (resultCase.Then is not null)
            files.Add(SqlTranslationGeneratedQueryTests.Parse("then.sql", SqlFileKind.Query, resultCase.Then));
        return files;
    }

    private static async Task<(string[] Columns, string[] Rows, string? Error)> RunOnSqliteAsync(
        string[] scripts,
        bool startsWithSchema,
        (string Name, object? Value)[]? parameters,
        CancellationToken ct)
    {
        var driver = new SqliteDatabaseDriver();
        var source = driver.CreateDataSource(SqliteConnectionOptions.FromConnectionString("default", "Data Source=:memory:"));
        await using var sourceLifetime = source.ConfigureAwait(false);
        var connection = await source.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var connectionLifetime = connection.ConfigureAwait(false);
        if (startsWithSchema)
        {
            await SqlTranslationMatrixAndGeneratorTests.ExecuteRawAsync(connection, scripts[0], ct).ConfigureAwait(false);
            scripts = scripts[1..];
        }
        return await RunAsync(connection, driver, [.. scripts.Select(ApplyForeignKeyDirective)], parameters, null, ct).ConfigureAwait(false);
    }

    private static string ApplyForeignKeyDirective(string script) =>
        script.Contains("-- +migrate WithoutForeignKeys", StringComparison.Ordinal)
            ? $"PRAGMA foreign_keys = OFF;\n{script}\nPRAGMA foreign_keys = ON;"
            : script;

    private static SqlResultOutcome? Classify(
        (string[] Columns, string[] Rows, string? Error) postgres,
        (string[] Columns, string[] Rows, string? Error) sqlite)
    {
        if (sqlite.Error is not null)
            return postgres.Error is not null ? SqlResultOutcome.BothFail : SqlResultOutcome.SqliteRaises;
        return SqlResultComparison.SameResult(postgres, sqlite) ? SqlResultOutcome.Same : null;
    }

    private static async Task<(string[] Columns, string[] Rows, string? Error)> RunAsync(
        DbConnection connection,
        IDatabaseDriver driver,
        IReadOnlyList<string> scripts,
        (string Name, object? Value)[]? parameters,
        DbTransaction? transaction,
        CancellationToken ct)
    {
        (string[] Columns, string[] Rows, string? Error) result = ([], [], null);
        foreach (var script in scripts)
        {
            var used = (parameters ?? []).Where(p => script.Contains("@" + p.Name, StringComparison.Ordinal)).ToArray();
            try
            {
                result = await SqlTranslationMatrixAndGeneratorTests.QueryRowsAsync(connection, driver, script, used, ct, transaction).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is InvalidCastException or ArgumentOutOfRangeException)
            {
                // Npgsql cannot represent a date outside the years 1 to 9999.
                result = ([], [], ex.Message);
            }
            if (result.Error is not null)
                break;
        }
        return result;
    }
}
