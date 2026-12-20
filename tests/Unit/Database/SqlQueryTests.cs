using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Drivers;
using System.Data.Common;
using Xunit;

namespace Larasharp.Tests.Unit.Database;

public sealed class SqlQueryTests
{
    private static readonly PostgresDatabaseDriver Postgres = new();
    private static readonly NamedDriver MySqlLike = new();

    [Fact]
    public void InterpolatedQueriesBindParametersAndSpliceNestedQueriesAcrossDrivers()
    {
        var table = SqlQuery.Qualified("public", "users");
        var filter = SqlQuery.From($"status = {"active"} and age >= {21}");
        var query = SqlQuery.From($"select id from {table} where {filter} and tenant_id = {7}");

        var (pgSql, pgParams) = query.Render(Postgres);
        Assert.Equal("select id from \"public\".\"users\" where status = $1 and age >= $2 and tenant_id = $3", pgSql);
        Assert.Equal(["active", 21, 7], pgParams);

        var (mySql, myParams) = query.Render(MySqlLike);
        Assert.Equal("select id from `public`.`users` where status = @p0 and age >= @p1 and tenant_id = @p2", mySql);
        Assert.Equal(["active", 21, 7], myParams);
    }

    [Fact]
    public void JoinAppendRawAndEmptyComposeCleanly()
    {
        var predicates = SqlQuery.Join(" and ", [
            SqlQuery.Empty,
            SqlQuery.From($"a = {1}"),
            SqlQuery.From($"b = {SqlQuery.Parameter("two")}"),
            SqlQuery.Empty,
        ]);
        var full = SqlQuery.Empty
            .AppendRaw("select * from ")
            .AppendIdentifier("orders")
            .Append($" where {predicates}")
            .Append(SqlQuery.Empty)
            .AppendRaw("");

        var (sql, parameters) = full.Render(Postgres);
        Assert.Equal("select * from \"orders\" where a = $1 and b = $2", sql);
        Assert.Equal([1, "two"], parameters);
        Assert.True(SqlQuery.Empty.IsEmpty);
        Assert.True(SqlQuery.Raw("").IsEmpty);
        Assert.True(SqlQuery.Join(", ", [SqlQuery.Empty]).IsEmpty);
        Assert.Equal("ab", SqlQuery.Join("", [SqlQuery.Raw("a"), SqlQuery.Raw("b")]).Render(Postgres).Sql);

        var emptyBuilder = new SqlQueryBuilder(0, 0);
        emptyBuilder.AppendLiteral("");
        Assert.True(SqlQuery.From(emptyBuilder).IsEmpty);
    }

    [Fact]
    public void RejectsInvalidIdentifiersAndNullArguments()
    {
        Assert.Throws<ArgumentException>(() => SqlQuery.Identifier(" "));
        Assert.Throws<ArgumentException>(() => SqlQuery.Qualified());
        Assert.Throws<ArgumentNullException>(() => SqlQuery.Raw(null!));
        Assert.Throws<ArgumentNullException>(() => SqlQuery.Empty.Render(null!));
        Assert.Throws<ArgumentOutOfRangeException>(() => Postgres.FormatParameter(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => Postgres.BindParameter(new Npgsql.NpgsqlParameter(), -1, 1));
        var nullParam = new Npgsql.NpgsqlParameter();
        Postgres.BindParameter(nullParam, 0, null);
        Assert.Equal(DBNull.Value, nullParam.Value);
        Assert.Throws<ArgumentException>(() => Postgres.QuoteIdentifier("bad\0name"));
        Assert.Equal("\"a\"\"b\"", Postgres.QuoteIdentifier("a\"b"));
    }

    private sealed class NamedDriver : IDatabaseDriver
    {
        public string Name => "mysql-fake";
        public IDatabaseMigrationDialect Migrations => throw new NotSupportedException();
        public DbDataSource CreateDataSource(DatabaseConnectionOptions options, bool useReadReplica = false) => throw new NotSupportedException();
        public string FormatParameter(int index) => $"@p{index}";
        public void BindParameter(DbParameter parameter, int index, object? value)
        {
            parameter.ParameterName = FormatParameter(index);
            parameter.Value = value ?? DBNull.Value;
        }
        public string QuoteIdentifier(string identifier) => $"`{identifier.Replace("`", "``", StringComparison.Ordinal)}`";
        public bool IsTransientFailure(Exception exception) => false;
        public Task ApplySessionContextAsync(DbConnection connection, DbTransaction transaction, DatabaseSessionContext? context, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<DatabaseSessionContext?> ReadSessionContextAsync(DbConnection connection, DbTransaction transaction, CancellationToken cancellationToken = default) => Task.FromResult<DatabaseSessionContext?>(null);
    }
}
