using Xunit;

namespace Larasharp.Tests.Integration.Database;

/// <summary>Checks that a statement which fails on PostgreSQL never gives a value on SQLite.</summary>
[Trait("Category", "Integration")]
public sealed class SqlTranslationErrorTests
{
    private static readonly string[] NumberCasts = ["select @p::numeric(12, 2) as v;", "select @p::double precision as v;"];

    private static readonly string[] DecimalLists =
    [
        "select id from e where a in (@p, 2.35) order by id;",
        "select id from e where a not in (2.35, @p) order by id;",
        "select id from e where a in (@p, 4, 2.35) order by id;",
    ];

    [Fact(SkipUnless = nameof(DatabaseTests.Configured), SkipType = typeof(DatabaseTests), Skip = "Set TEST_DATABASE_URL to a disposable PostgreSQL server.")]
    public Task AStatementThatFailsOnPostgresNeverGivesAValueOnSqlite() =>
        SqlDatabasePair.RunAsync(SqlErrorCases.Schema, static async (databases, ct) =>
        {
            var differences = new List<string>();
            foreach (var sql in SqlErrorCases.FailingExpressions.Select(static e => $"select id, {e} as v from e order by id").Concat(SqlErrorCases.Failing))
                await ExpectErrorAsync(databases, sql, null, differences, ct).ConfigureAwait(false);
            foreach (var (sql, value) in SqlErrorCases.FailingWithParameter)
                await ExpectErrorAsync(databases, sql, value, differences, ct).ConfigureAwait(false);
            AssertNone(differences);
        });

    [Fact(SkipUnless = nameof(DatabaseTests.Configured), SkipType = typeof(DatabaseTests), Skip = "Set TEST_DATABASE_URL to a disposable PostgreSQL server.")]
    public Task TextIsReadAsANumberOnlyWhenPostgresReadsTheSameNumber() =>
        SqlDatabasePair.RunAsync(SqlErrorCases.Schema, static async (databases, ct) =>
        {
            string[] fixedCases = ["1.2.3", "1-2", "--1", "", " ", ".", "-", "+", "+.", "-.5", "5.", "+5", "+-5", "1e3", "1e", "e1", "1_000", "0x1F", "Infinity", " 1 ", "1\n", "1.50", "-0", "00012.5"];
            var random = new SqlCaseRandom(22);
            var differences = new List<string>();
            var accepted = 0;
            foreach (var text in fixedCases.Concat(Enumerable.Range(0, 600).Select(_ => SqlErrorCases.NextNumberText(random))).Distinct(StringComparer.Ordinal))
            {
                foreach (var sql in NumberCasts)
                {
                    var (expected, actual) = await databases.RunAsync([sql], [("p", text)], ct).ConfigureAwait(false);
                    if (actual.Error is not null)
                        continue;
                    accepted++;
                    if ((expected.Error ?? SqlDatabasePair.FindDifference(expected.Rows, actual.Rows)) is { } difference)
                        differences.Add($"'{text}' {sql} {difference}");
                }
            }
            AssertNone(differences);
            Assert.InRange(accepted, 200, 900);
        });

    /// <summary>Division by zero is an error only when the dividend is not NULL.</summary>
    [Fact(SkipUnless = nameof(DatabaseTests.Configured), SkipType = typeof(DatabaseTests), Skip = "Set TEST_DATABASE_URL to a disposable PostgreSQL server.")]
    public Task QuotientsWithoutAnErrorAreEqual() =>
        SqlDatabasePair.RunAsync(SqlErrorCases.Schema, static async (databases, ct) =>
        {
            var differences = new List<string>();
            foreach (var expression in SqlErrorCases.WorkingQuotients)
            {
                var (expected, actual) = await databases.RunAsync([SqlErrorCases.Rows, $"select id, {expression} as v from e order by id;"], null, ct).ConfigureAwait(false);
                if ((expected.Error ?? actual.Error ?? SqlDatabasePair.FindDifference(expected.Rows, actual.Rows)) is { } difference)
                    differences.Add($"{expression}\n  {difference}");
            }
            AssertNone(differences);
        });

    /// <summary>A <c>float</c> or <c>double</c> parameter changes the type of the whole list on PostgreSQL, so a decimal in it may match no row.</summary>
    [Fact(SkipUnless = nameof(DatabaseTests.Configured), SkipType = typeof(DatabaseTests), Skip = "Set TEST_DATABASE_URL to a disposable PostgreSQL server.")]
    public Task AFloatingPointParameterInADecimalListIsRefused() =>
        SqlDatabasePair.RunAsync(SqlErrorCases.Schema, static async (databases, ct) =>
        {
            const string Row = "insert into e (id, a) values (1, 2.35), (2, 4);";
            foreach (var sql in DecimalLists)
            {
                foreach (var value in new object[] { 0.1f, 4f, 2.35d })
                {
                    var (_, refused) = await databases.RunAsync([Row, sql], [("p", value)], ct).ConfigureAwait(false);
                    Assert.Contains("bind a decimal", refused.Error, StringComparison.Ordinal);
                }
                foreach (var value in new object?[] { 4m, 4, 0.1m, null })
                {
                    var (expected, actual) = await databases.RunAsync([Row, sql], [("p", value)], ct).ConfigureAwait(false);
                    Assert.Null(expected.Error ?? actual.Error ?? SqlDatabasePair.FindDifference(expected.Rows, actual.Rows));
                }
            }
        });

    private static async Task ExpectErrorAsync(SqlDatabasePair databases, string sql, object? value, List<string> differences, CancellationToken ct)
    {
        string[] scripts = sql.StartsWith("select", StringComparison.Ordinal) ? [SqlErrorCases.Rows, sql + ";"] : [SqlErrorCases.Rows, sql + ";", SqlErrorCases.ReadAll];
        var (expected, actual) = await databases.RunAsync(scripts, [("p", value)], ct).ConfigureAwait(false);
        if (expected.Error is null)
            differences.Add($"{sql} with {value}\n  PostgreSQL has no error, SQLite: {actual.Error}");
        else if (actual.Error is null)
            differences.Add($"{sql} with {value}\n  PostgreSQL {expected.Error}\n  SQLite {string.Join("; ", actual.Rows)}");
    }

    private static void AssertNone(List<string> differences) =>
        Assert.True(differences.Count == 0, $"{differences.Count} statements differ:\n{string.Join('\n', differences)}");
}
