using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Targets;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Larasharp.Tests.Unit.Database.Translation;

public sealed class SqliteAddColumnExecutionTests
{
    [Theory]
    [InlineData("alter table items add column code text not null;")]
    [InlineData("alter table items add column code text not null default null;")]
    public void AddColumnNotNullWithoutNonNullDefaultRebuildsAndMatchesPostgresOnRealSqlite(string alterSql)
    {
        var outputs = TranslateAll("create table items (id int primary key, name text);", alterSql);
        var createSql = outputs[0].RenderedBody!;
        var migrationSql = outputs[1].RenderedBody!;

        Assert.Contains("-- +migrate WithoutForeignKeys", migrationSql, StringComparison.Ordinal);
        Assert.Contains("__larasharp_rebuild_items", migrationSql, StringComparison.Ordinal);

        // Empty table succeeds in real SQLite, matching PostgreSQL.
        using (var emptyConn = OpenMemorySqlite())
        {
            ExecuteSql(emptyConn, createSql);
            ExecuteSql(emptyConn, migrationSql);
            ExecuteSql(emptyConn, "INSERT INTO items (id, name, code) VALUES (1, 'a', 'ok');");
            var nullInsertEx = Assert.Throws<SqliteException>(() =>
                ExecuteSql(emptyConn, "INSERT INTO items (id, name, code) VALUES (2, 'b', NULL);"));
            Assert.Contains("NOT NULL constraint failed", nullInsertEx.Message, StringComparison.Ordinal);
        }

        // Non-empty table fails with NOT NULL constraint failed, matching PostgreSQL.
        using (var populatedConn = OpenMemorySqlite())
        {
            ExecuteSql(populatedConn, createSql);
            ExecuteSql(populatedConn, "INSERT INTO items (id, name) VALUES (1, 'existing');");
            var ex = Assert.Throws<SqliteException>(() => ExecuteSql(populatedConn, migrationSql));
            Assert.Contains("NOT NULL constraint failed", ex.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void AddColumnWithConvertedConstantDefaultsRunsInPlaceOnRealSqlite()
    {
        var outputs = TranslateAll(
            new SqliteTranslationOptions { AllowApproximateNumeric = true },
            "create table items (id int primary key);",
            """
            alter table items add column active boolean not null default 'true';
            alter table items add column price numeric(10,2) default 1.50;
            alter table items add column created_at timestamptz default '2026-01-01T00:00:00+02:00';
            alter table items add column big bigint default '42';
            alter table items add column neg int default -5;
            alter table items add column label text default 'it''s ok';
            alter table items add column raw bytea default '\xCAFE';
            """);

        var createSql = outputs[0].RenderedBody!;
        var alterSql = outputs[1].RenderedBody!;

        Assert.DoesNotContain("__larasharp_rebuild_items", alterSql, StringComparison.Ordinal);
        Assert.Contains("DEFAULT 1", alterSql, StringComparison.Ordinal);
        Assert.Contains("DEFAULT 1.5", alterSql, StringComparison.Ordinal);
        Assert.Contains("DEFAULT '2025-12-31T22:00:00.0000000Z'", alterSql, StringComparison.Ordinal);
        Assert.Contains("DEFAULT 42", alterSql, StringComparison.Ordinal);
        Assert.Contains("DEFAULT -5", alterSql, StringComparison.Ordinal);
        Assert.Contains("DEFAULT 'it''s ok'", alterSql, StringComparison.Ordinal);
        Assert.Contains("DEFAULT X'CAFE'", alterSql, StringComparison.Ordinal);

        using var conn = OpenMemorySqlite();
        ExecuteSql(conn, createSql);
        ExecuteSql(conn, "INSERT INTO items (id) VALUES (1);");
        ExecuteSql(conn, alterSql);

        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT active, price, created_at, big, neg, label, hex(raw) FROM items WHERE id = 1;";
        using var reader = cmd.ExecuteReader();
        Assert.True(reader.Read());
        Assert.Equal(1L, reader.GetInt64(0));
        Assert.Equal(1.5d, reader.GetDouble(1));
        Assert.Equal("2025-12-31T22:00:00.0000000Z", reader.GetString(2));
        Assert.Equal(42L, reader.GetInt64(3));
        Assert.Equal(-5L, reader.GetInt64(4));
        Assert.Equal("it's ok", reader.GetString(5));
        Assert.Equal("CAFE", reader.GetString(6));
    }

    [Fact]
    public void AddColumnWithParenthesizedConvertedDefaultRebuildsAndExecutesOnRealSqlite()
    {
        var outputs = TranslateAll(
            "create table items (id int primary key);",
            "alter table items add column rate double precision not null default 1.5;");

        var createSql = outputs[0].RenderedBody!;
        var alterSql = outputs[1].RenderedBody!;

        Assert.Contains("__larasharp_rebuild_items", alterSql, StringComparison.Ordinal);
        Assert.Contains("DEFAULT (CAST(1.5 AS REAL))", alterSql, StringComparison.Ordinal);

        using var conn = OpenMemorySqlite();
        ExecuteSql(conn, createSql);
        ExecuteSql(conn, "INSERT INTO items (id) VALUES (1);");
        ExecuteSql(conn, alterSql);

        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT rate FROM items WHERE id = 1;";
        Assert.Equal(1.5d, Convert.ToDouble(cmd.ExecuteScalar(), CultureInfo.InvariantCulture));
    }

    [Fact]
    public void AddColumnNotNullWithDefaultThenDropDefaultBackfillsExistingRowsAndRejectsFutureNullsOnRealSqlite()
    {
        using var conn = ApplyUsersAlter("alter table users add column role text not null default 'member', alter column role drop default;");

        Assert.Equal("member", QueryScalar(conn, "SELECT role FROM users WHERE id = 1;"));
        var ex = Assert.Throws<SqliteException>(() => ExecuteSql(conn, "INSERT INTO users (id) VALUES (2);"));
        Assert.Contains("NOT NULL constraint failed", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("alter table users add column role text, alter column role set default 'member';", null, "member")]
    [InlineData("alter table users add column role text default 'a', alter column role set default 'b';", "a", "b")]
    public void AddColumnThenSetDefaultBackfillsAddTimeDefaultAndUsesNewDefaultForFutureRowsOnRealSqlite(
        string alterSql,
        string? expectedExisting,
        string expectedInserted)
    {
        using var conn = ApplyUsersAlter(alterSql);
        ExecuteSql(conn, "INSERT INTO users (id) VALUES (2);");

        var existing = QueryScalar(conn, "SELECT role FROM users WHERE id = 1;");
        if (expectedExisting is null)
            Assert.Equal(DBNull.Value, existing);
        else
            Assert.Equal(expectedExisting, existing);

        Assert.Equal(expectedInserted, QueryScalar(conn, "SELECT role FROM users WHERE id = 2;"));
    }

    private static SqliteConnection ApplyUsersAlter(string alterSql)
    {
        var outputs = TranslateAll("create table users (id int primary key);", alterSql);
        var conn = OpenMemorySqlite();
        ExecuteSql(conn, outputs[0].RenderedBody!);
        ExecuteSql(conn, "INSERT INTO users (id) VALUES (1);");
        ExecuteSql(conn, outputs[1].RenderedBody!);
        return conn;
    }

    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "Executes constant test queries against an in-memory SQLite database.")]
    private static object? QueryScalar(SqliteConnection conn, string sql)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        return cmd.ExecuteScalar();
    }

    private static SqliteConnection OpenMemorySqlite()
    {
        var conn = new SqliteConnection("Data Source=:memory:");
        conn.Open();
        return conn;
    }

    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "Executes translated test SQL against an in-memory SQLite database.")]
    private static void ExecuteSql(SqliteConnection conn, string sql)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private static IReadOnlyList<SqlTargetOutput> TranslateAll(params string[] sqls) =>
        TranslateAll(null, sqls);

    private static IReadOnlyList<SqlTargetOutput> TranslateAll(SqliteTranslationOptions? options, params string[] sqls)
    {
        var files = sqls.Select((sql, i) =>
            SqliteTranslationTargetTests.Parse($"2026010100000{i + 1}_m{i + 1}.sql", SqlFileKind.Migration, sql)).ToArray();
        var outputs = new SqliteTranslationTarget(options).TranslateAll(files);
        Assert.All(outputs, static o => Assert.True(o.Succeeded, string.Join('\n', o.Diagnostics.Select(static d => d.Format()))));
        return outputs;
    }
}
