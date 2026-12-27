using System.Data.Common;
using System.Globalization;
using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Drivers;
using Larasharp.Framework.Validation.Contracts;
using Xunit;

namespace Larasharp.Tests.Unit.Bootstrap;

public sealed class DatabaseRuleCheckerUnitTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public void ConstructorRejectsNullConnection() =>
        Assert.Throws<ArgumentNullException>(() => new DatabaseRuleChecker(null!));

    [Fact]
    public void BuildQueryDefaultsIgnoreColumnSupportsNullClausesAndFormatsTypedValues()
    {
        var guid = Guid.Parse("11111111-2222-3333-4444-555555555555");
        var dt = new DateTime(2026, 4, 5, 10, 20, 30, DateTimeKind.Utc);
        var dto = new DateTimeOffset(2026, 4, 5, 10, 20, 30, TimeSpan.Zero);
        var dateOnly = new DateOnly(2026, 4, 5);
        var timeOnly = new TimeOnly(10, 20, 30);

        var query = new DatabaseRuleQuery(
            "users",
            "id",
            null,
            IgnoreValue: 42,
            IgnoreColumn: null,
            Clauses:
            [
                new DatabaseRuleClause(DatabaseRuleClauseKind.IsNull, "deleted_at", null),
                new DatabaseRuleClause(DatabaseRuleClauseKind.IsNotNull, "verified_at", null),
                new DatabaseRuleClause(DatabaseRuleClauseKind.Equals, "active", true),
                new DatabaseRuleClause(DatabaseRuleClauseKind.Equals, "locked", false),
                new DatabaseRuleClause(DatabaseRuleClauseKind.Equals, "external_id", guid),
                new DatabaseRuleClause(DatabaseRuleClauseKind.Equals, "created_at", dt),
                new DatabaseRuleClause(DatabaseRuleClauseKind.Equals, "updated_at", dto),
                new DatabaseRuleClause(DatabaseRuleClauseKind.Equals, "birth_date", dateOnly),
                new DatabaseRuleClause(DatabaseRuleClauseKind.Equals, "wakeup_time", timeOnly),
                new DatabaseRuleClause(DatabaseRuleClauseKind.Equals, "label", new CustomLabel("alpha")),
            ]);

        var (sql, parameters) = PostgresLookup.Build(DatabaseRuleChecker.ToLookup(query)).Render(new PostgresDatabaseDriver());
        Assert.Contains("\"id\" <> $2", sql, StringComparison.Ordinal);
        Assert.Contains("\"deleted_at\" IS NULL", sql, StringComparison.Ordinal);
        Assert.Contains("\"verified_at\" IS NOT NULL", sql, StringComparison.Ordinal);
        Assert.Equal(new SqlParameter(null, null, "unknown"), parameters[0]);
        Assert.Equal(new SqlParameter("42", null, "unknown"), parameters[1]);
        Assert.Equal(new SqlParameter("true", null, "unknown"), parameters[2]);
        Assert.Equal(new SqlParameter("false", null, "unknown"), parameters[3]);
        Assert.Equal(new SqlParameter(guid.ToString("D"), null, "unknown"), parameters[4]);
        Assert.Equal(new SqlParameter(dt.ToString("O", CultureInfo.InvariantCulture), null, "unknown"), parameters[5]);
        Assert.Equal(new SqlParameter(dto.ToString("O", CultureInfo.InvariantCulture), null, "unknown"), parameters[6]);
        Assert.Equal(new SqlParameter(dateOnly.ToString("O", CultureInfo.InvariantCulture), null, "unknown"), parameters[7]);
        Assert.Equal(new SqlParameter(timeOnly.ToString("O", CultureInfo.InvariantCulture), null, "unknown"), parameters[8]);
        Assert.Equal(new SqlParameter("alpha", null, "unknown"), parameters[9]);

        var badClause = new DatabaseRuleQuery(
            "users",
            "id",
            1,
            Clauses: [new DatabaseRuleClause((DatabaseRuleClauseKind)999, "col", 1)]);
        Assert.Throws<ArgumentOutOfRangeException>(() => DatabaseRuleChecker.ToLookup(badClause));
    }

    [Fact]
    public async Task ExistsAsyncRejectsNulTextWithoutQueryingDatabase()
    {
        var stub = new StubConnection("default", result: true);
        await using var stubLifetime = stub.ConfigureAwait(true);
        var checker = new DatabaseRuleChecker(stub);

        Assert.False(await checker.ExistsAsync(new DatabaseRuleQuery("users", "email", "a\0b"), Token).ConfigureAwait(true));
        Assert.False(await checker.ExistsAsync(new DatabaseRuleQuery("users", "email", '\0'), Token).ConfigureAwait(true));
        Assert.False(await checker.ExistsAsync(new DatabaseRuleQuery("users", "email", "ok", IgnoreValue: "x\0y"), Token).ConfigureAwait(true));
        Assert.False(await checker.ExistsAsync(
            new DatabaseRuleQuery("users", "email", "ok", Clauses: [new DatabaseRuleClause(DatabaseRuleClauseKind.Equals, "role", "a\0b")]),
            Token).ConfigureAwait(true));
        Assert.Equal(0, stub.ScalarCalls);
    }

    [Fact]
    public async Task ExistsAsyncRoutesAmbientAndNamedConnections()
    {
        var primary = new StubConnection("default", result: true);
        await using var primaryLifetime = primary.ConfigureAwait(true);
        var secondary = new StubConnection("analytics", result: true);
        await using var secondaryLifetime = secondary.ConfigureAwait(true);
        var manager = new StubManager(secondary);
        await using var managerLifetime = manager.ConfigureAwait(true);

        var noManagerChecker = new DatabaseRuleChecker(primary);
        Assert.True(await noManagerChecker.ExistsAsync(new DatabaseRuleQuery("users", "email", "a@b.com", ConnectionName: "default"), Token).ConfigureAwait(true));
        Assert.Equal(1, primary.ScalarCalls);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => noManagerChecker.ExistsAsync(new DatabaseRuleQuery("users", "email", "a@b.com", ConnectionName: "analytics"), Token).AsTask()).ConfigureAwait(true);

        var managedChecker = new DatabaseRuleChecker(primary, manager);
        Assert.True(await managedChecker.ExistsAsync(new DatabaseRuleQuery("users", "email", "a@b.com", ConnectionName: "analytics"), Token).ConfigureAwait(true));
        Assert.Equal(1, secondary.ScalarCalls);
        Assert.True(secondary.OnWriteCalled);
    }

    private sealed class CustomLabel(string text)
    {
        public override string ToString() => text;
    }

    private sealed class StubManager(IDatabaseConnection target) : IDatabaseManager
    {
        public bool DestructiveCommandsProhibited => false;
        public DatabaseConnectionOptions CentralOptions => throw new NotSupportedException();
        public IDatabaseConnection Connection(string? name = null) => target;
        public IDatabaseConnection CentralConnection() => target;
        public DatabaseConnection CreateConnection(DatabaseConnectionOptions options, string? directory = null) => throw new NotSupportedException();
        public void ProhibitDestructiveCommands(bool prohibit = true) { }
        public IDisposable Listen(Action<QueryExecuted> listener) => throw new NotSupportedException();
        public IDisposable WhenQueryingForLongerThan(TimeSpan threshold, Action<QueryExecuted> listener) => throw new NotSupportedException();
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class StubConnection(string name, bool result) : IDatabaseConnection
    {
        public string Name => name;
        public IDatabaseDriver Driver { get; } = new PostgresDatabaseDriver();
        public DbDataSource WriteSource => throw new NotSupportedException();
        public DbDataSource ReadSource => throw new NotSupportedException();
        public int ScalarCalls { get; private set; }
        public bool OnWriteCalled { get; private set; }

        public IDatabaseConnection OnWrite()
        {
            OnWriteCalled = true;
            return this;
        }

        public Task<T?> ScalarAsync<T>(SqlQuery query, CancellationToken cancellationToken = default)
        {
            ScalarCalls++;
            return Task.FromResult((T?)(object)result);
        }

        public Task<int> ExecuteAsync(SqlQuery query, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<bool> ExistsAsync(SqlQuery query, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<T>> QueryAsync<T>(SqlQuery query, Func<DbDataReader, T> map, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<T> QueryFirstAsync<T>(SqlQuery query, Func<DbDataReader, T> map, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<T?> QueryFirstOrDefaultAsync<T>(SqlQuery query, Func<DbDataReader, T> map, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<T> QuerySingleAsync<T>(SqlQuery query, Func<DbDataReader, T> map, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<T?> QuerySingleOrDefaultAsync<T>(SqlQuery query, Func<DbDataReader, T> map, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<T> QueryMultipleAsync<T>(SqlQuery query, Func<SqlGridReader, CancellationToken, Task<T>> read, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<T> QueryMultipleAsync<T>(IReadOnlyList<SqlQuery> queries, Func<SqlGridReader, CancellationToken, Task<T>> read, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public IAsyncEnumerable<T> StreamAsync<T>(SqlQuery query, Func<DbDataReader, T> map, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<int[]> ExecuteBatchAsync(IReadOnlyList<SqlQuery> queries, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<int> ExecuteFileAsync(string fileName, IReadOnlyList<(string Name, object? Value)>? parameters = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<T?> ScalarFileAsync<T>(string fileName, IReadOnlyList<(string Name, object? Value)>? parameters = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<T>> QueryFileAsync<T>(string fileName, Func<DbDataReader, T> map, IReadOnlyList<(string Name, object? Value)>? parameters = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<T?> QueryFileFirstOrDefaultAsync<T>(string fileName, Func<DbDataReader, T> map, IReadOnlyList<(string Name, object? Value)>? parameters = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<T> QueryFileSingleAsync<T>(string fileName, Func<DbDataReader, T> map, IReadOnlyList<(string Name, object? Value)>? parameters = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public IAsyncEnumerable<T> StreamFileAsync<T>(string fileName, Func<DbDataReader, T> map, IReadOnlyList<(string Name, object? Value)>? parameters = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task TransactionAsync(Func<DatabaseTransaction, Task> work, TransactionOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<T> TransactionAsync<T>(Func<DatabaseTransaction, Task<T>> work, TransactionOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<T> WithContextAsync<T>(DatabaseSessionContext context, Func<IDatabaseConnection, Task<T>> work, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<T> WithRawConnectionAsync<T>(Func<DbConnection, DbTransaction?, CancellationToken, Task<T>> work, bool useReadReplica = false, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
