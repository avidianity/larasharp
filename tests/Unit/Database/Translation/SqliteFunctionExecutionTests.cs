using System.Diagnostics.CodeAnalysis;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Targets;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Larasharp.Tests.Unit.Database.Translation;

public sealed class SqliteFunctionExecutionTests
{
    [Fact]
    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "Executes translated test SQL against an in-memory SQLite database.")]
    public void SingleArgumentConcatWsMatchesPostgresOnRealSqlite()
    {
        var query = SqliteTranslationTargetTests.Parse(
            "query.sql",
            SqlFileKind.Query,
            "SELECT concat_ws(','), concat_ws(NULL);");
        var output = new SqliteTranslationTarget().TranslateAll([query])[0];

        Assert.True(output.Succeeded, string.Join('\n', output.Diagnostics.Select(static d => d.Format())));
        Assert.Contains("concat_ws(',', NULL)", output.RenderedBody!, StringComparison.Ordinal);
        Assert.Contains("concat_ws(NULL, NULL)", output.RenderedBody!, StringComparison.Ordinal);

        using var conn = new SqliteConnection("Data Source=:memory:");
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = output.RenderedBody!;
        using var reader = cmd.ExecuteReader();
        Assert.True(reader.Read());
        Assert.Equal(string.Empty, reader.GetString(0));
        Assert.True(reader.IsDBNull(1));
    }
}
