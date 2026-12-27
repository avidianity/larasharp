using Larasharp.Framework.Configuration;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Drivers;
using Larasharp.Tests.Support.Core;
using Larasharp.Tests.Support.Database;
using System.Data;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Npgsql;
using Xunit;

namespace Larasharp.Tests.Integration.Database;

public sealed class DatabaseTests
{
    private static string? Admin => Environment.GetEnvironmentVariable("TEST_DATABASE_URL");
    public static bool Configured => !string.IsNullOrEmpty(Admin);
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>Skips a test when no server is configured.</summary>
    internal static void Require(FactAttribute test)
    {
        test.SkipUnless = nameof(Configured);
        test.SkipType = typeof(DatabaseTests);
        test.Skip = "Set TEST_DATABASE_URL to a disposable PostgreSQL server.";
    }

    [Fact(DisplayName = "LS-010__production_guard")]
    public async Task ProductionRejectsDestructiveCommands()
    {
        foreach (var command in new[] { "migrate:rollback", "migrate:reset", "migrate:refresh", "migrate:fresh", "db:wipe", "db:seed" })
            await Assert.ThrowsAsync<InvalidOperationException>(() => PostgresMigrations.RunAsync([command], "", "production", cancellationToken: Token));
    }

    [Trait("Category", "Integration")]
    [Fact(SkipUnless = nameof(Configured), Skip = "Set TEST_DATABASE_URL to a disposable PostgreSQL server.")]
    public Task HistoryAndAudit() => TemplateDatabase.RunAsync(Admin!, CheckWritesAsync, Token);

    private static async Task CheckWritesAsync(string database)
    {
        var settings = new NpgsqlConnectionStringBuilder(database) { Pooling = true, MaxPoolSize = 1 };
        var source = NpgsqlDataSource.Create(settings);
        await using var sourceLifetime = source.ConfigureAwait(true);
        await ExecuteRawAsync(source, """
            create table sample(id int primary key, value int, token_hash text, opaque text);
            create trigger capture after insert or update or delete on sample
            for each row execute function history.capture('opaque');
            """).ConfigureAwait(true);
        var directory = Directory.CreateTempSubdirectory("test queries ");
        try
        {
            var queries = Directory.CreateDirectory(Path.Combine(directory.FullName, "queries", "pgsql"));
            await File.WriteAllTextAsync(Path.Combine(queries.FullName, "write.sql"), """
                insert into sample values (@id, 1, 'hidden', 'excluded');
                update sample set value = 2 where id = @id;
                delete from sample where id = @id;
                insert into sample select * from jsonb_populate_record(null::sample,
                    (select before_row from history.changes where action = 'DELETE' and record_id = cast(@id as text)));
                """, Token).ConfigureAwait(true);
            await SqlSession.RunAsync(source, new PostgresDatabaseDriver(), "tester", "request", async session =>
            {
                await session.ExecuteAsync("write", ("id", 7)).ConfigureAwait(true);
                return await WriteAuditAsync(session, "access").ConfigureAwait(true);
            }, directory.FullName, Token).ConfigureAwait(true);
            await Assert.ThrowsAsync<InvalidOperationException>(() => SqlSession.RunAsync<int>(source, new PostgresDatabaseDriver(), "other", "rollback", async session =>
            {
                await session.ExecuteAsync("write", ("id", 8)).ConfigureAwait(true);
                throw new InvalidOperationException();
            }, directory.FullName, Token)).ConfigureAwait(true);
            await VerifyAsync(source).ConfigureAwait(true);
        }
        finally
        {
            directory.Delete(true);
        }
    }

    private static Task<int> WriteAuditAsync(SqlSession session, string name) =>
        session.ExecuteAsync(SqlQuery.From($"insert into public.security_audit(event, succeeded) values ({name}, {true})"));

    private static async Task VerifyAsync(NpgsqlDataSource source)
    {
        var db = new DatabaseConnection("verify", new PostgresDatabaseDriver(), source, ownsSources: false);
        await using var dbLifetime = db.ConfigureAwait(true);
        Assert.Equal(4L, await db.ScalarAsync<long>(SqlQuery.Raw("""
            select count(*) from history.changes where actor='tester' and request_id='request'
            and record_id='7' and not (coalesce(before_row, after_row) ?| array['token_hash','opaque'])
            """), Token).ConfigureAwait(true));
        Assert.Equal(2, await db.ScalarAsync<int>($"select value from sample where id = {7}", Token).ConfigureAwait(true));
        Assert.Equal(4L, await db.ScalarAsync<long>(SqlQuery.Raw("select count(*) from history.changes"), Token).ConfigureAwait(true));
        Assert.Equal(1L, await db.ScalarAsync<long>(SqlQuery.Raw("""
            select count(*) from history.changes where action='UPDATE'
            and before_row->>'value'='1' and after_row->>'value'='2'
            """), Token).ConfigureAwait(true));
        Assert.Equal(1L, await db.ScalarAsync<long>(SqlQuery.Raw("""
            select count(*) from security_audit where actor='tester' and request_id='request' and event='access'
            """), Token).ConfigureAwait(true));
        var missingActor = await Assert.ThrowsAsync<PostgresException>(() => db.ExecuteAsync(SqlQuery.Raw("delete from sample"), Token)).ConfigureAwait(true);
        Assert.Equal(PostgresErrorCodes.NotNullViolation, missingActor.SqlState);
        foreach (var sql in new[] { "truncate security_audit", "delete from security_audit", "update security_audit set succeeded=false" })
            await Assert.ThrowsAsync<PostgresException>(() => db.ExecuteAsync(SqlQuery.Raw(sql), Token)).ConfigureAwait(true);

        // Tables without an 'id' column: custom PK via tg_argv[0], explicit pk=, and composite PK fallback.
        await ExecuteRawAsync(source, """
            create table countries(code text primary key, name text not null);
            create trigger capture after insert or update or delete on countries
            for each row execute function history.capture('code');

            create table memberships(org_id int not null, user_id int not null, role text not null, primary key (org_id, user_id));
            create trigger capture after insert or update or delete on memberships
            for each row execute function history.capture();
            """).ConfigureAwait(true);

        await db.WithContextAsync(new DatabaseSessionContext("tester", "req-non-id"), async conn =>
        {
            await conn.ExecuteAsync($"insert into countries(code, name) values ({"US"}, {"United States"})", Token).ConfigureAwait(false);
            await conn.ExecuteAsync($"insert into memberships(org_id, user_id, role) values ({1}, {2}, {"admin"})", Token).ConfigureAwait(false);
        }, Token).ConfigureAwait(true);

        Assert.Equal("US", await db.ScalarAsync<string>(SqlQuery.Raw("select record_id from history.changes where table_name = 'countries'"), Token).ConfigureAwait(true));
        var compositeId = await db.ScalarAsync<string>(SqlQuery.Raw("select record_id from history.changes where table_name = 'memberships'"), Token).ConfigureAwait(true);
        Assert.False(string.IsNullOrWhiteSpace(compositeId));
    }

    [Trait("Category", "Integration")]
    [Fact(SkipUnless = nameof(Configured), Skip = "Set TEST_DATABASE_URL to a disposable PostgreSQL server.")]
    public Task RestoresNestedSessions() => TemplateDatabase.RunAsync(Admin!, async database =>
    {
        var source = NpgsqlDataSource.Create(database);
        await using var sourceLifetime = source.ConfigureAwait(true);
        var callbacks = new List<string>();
        await SqlSession.RunAsync(source, new PostgresDatabaseDriver(), "a", "outer", async session =>
        {
            await WriteAuditAsync(session, "first").ConfigureAwait(true);
            await SqlSession.RunAsync(source, new PostgresDatabaseDriver(), "b", "inner", inner => WriteAuditAsync(inner, "second"), cancellationToken: Token).ConfigureAwait(true);
            await WriteAuditAsync(session, "third").ConfigureAwait(true);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                SqlSession.RunAsync<int>(source, new PostgresDatabaseDriver(), "c", "failed", async inner =>
                {
                    DatabaseTransaction.Current!.AfterCommit(_ => RecordAsync("discard"));
                    DatabaseTransaction.Current.AfterRollback(_ => RecordAsync("rollback"));
                    await WriteAuditAsync(inner, "discard").ConfigureAwait(true);
                    throw new InvalidOperationException();
                }, cancellationToken: Token)).ConfigureAwait(true);
            DatabaseTransaction.Current!.AfterCommit(_ => RecordAsync("commit"));
            return await WriteAuditAsync(session, "fourth").ConfigureAwait(true);
        }, cancellationToken: Token).ConfigureAwait(true);
        var db = new DatabaseConnection("check", new PostgresDatabaseDriver(), source, ownsSources: false);
        await using var dbLifetime = db.ConfigureAwait(true);
        var rows = await db.QueryAsync(
            SqlQuery.Raw("select event || ':' || actor || ':' || request_id from security_audit order by event"),
            static reader => reader.GetString(0),
            Token).ConfigureAwait(true);
        Assert.Equal(["first:a:outer", "fourth:a:outer", "second:b:inner", "third:a:outer"], rows);
        Assert.Equal(["rollback", "commit"], callbacks);

        Task RecordAsync(string value)
        {
            callbacks.Add(value);
            return Task.CompletedTask;
        }
    }, Token);

    [Trait("Category", "Integration")]
    [Fact(SkipUnless = nameof(Configured), Skip = "Set TEST_DATABASE_URL to a disposable PostgreSQL server.")]
    public Task DeferredCommitFailurePropagatesOriginalExceptionAndRunsRollbackCallbacks() => TemplateDatabase.RunAsync(Admin!, async database =>
    {
        var source = NpgsqlDataSource.Create(database);
        await using var sourceLifetime = source.ConfigureAwait(true);
        await ExecuteRawAsync(source, """
            create table deferred_unique(id int primary key, code int unique deferrable initially deferred);
            insert into deferred_unique values (1, 10);
            """).ConfigureAwait(true);

        var commitRan = false;
        var rollbackRan = false;
        var error = await Assert.ThrowsAsync<PostgresException>(() => DatabaseTransaction.RunAsync(source, async tx =>
        {
            tx.AfterCommit(_ =>
            {
                commitRan = true;
                return Task.CompletedTask;
            });
            tx.AfterRollback(_ =>
            {
                rollbackRan = true;
                return Task.CompletedTask;
            });
            using var command = tx.Connection.CreateCommand();
            command.Transaction = tx.Transaction;
            command.CommandText = "insert into deferred_unique values (2, 10)";
            await command.ExecuteNonQueryAsync(Token).ConfigureAwait(true);
        }, Token)).ConfigureAwait(true);

        Assert.Equal(PostgresErrorCodes.UniqueViolation, error.SqlState);
        Assert.False(commitRan);
        Assert.True(rollbackRan);
    }, Token);

    [Trait("Category", "Integration")]
    [Fact(SkipUnless = nameof(Configured), Skip = "Set TEST_DATABASE_URL to a disposable PostgreSQL server.")]
    public Task DatabaseHealthCheckExecutesSelectOne() => TemplateDatabase.RunAsync(Admin!, async database =>
    {
        var builder = new NpgsqlConnectionStringBuilder(database);
        using var fixture = new Fixture();
        await File.AppendAllTextAsync(fixture.PathName,
            $"\nCACHE_STORE=database\nDB_HOST={builder.Host}\nDB_PORT={builder.Port}\nDB_DATABASE={builder.Database}\nDB_USERNAME={builder.Username}\nDB_PASSWORD={builder.Password}\n",
            Token).ConfigureAwait(true);
        var services = new ServiceCollection();
        services.AddLogging();
        new ConfigurationServiceProvider(ApplicationOptions.Load(fixture.PathName)).Register(services);
        new DatabaseServiceProvider().Register(services);
        new PostgresDatabaseServiceProvider().Register(services);
        new Larasharp.Framework.Cache.DatabaseCacheServiceProvider().Register(services);
        var provider = services.BuildServiceProvider();
        await using var providerLifetime = provider.ConfigureAwait(true);
        var health = provider.GetRequiredService<HealthCheckService>();
        var report = await health.CheckHealthAsync(Token).ConfigureAwait(true);
        Assert.Equal(HealthStatus.Healthy, report.Status);
        Assert.Equal(HealthStatus.Healthy, report.Entries["database"].Status);
    }, Token);

    [Trait("Category", "Integration")]
    [Fact(SkipUnless = nameof(Configured), Skip = "Set TEST_DATABASE_URL to a disposable PostgreSQL server.")]
    public Task DatabaseConnectionSupportsInterpolatedQueriesStreamingBatchingAndListeners() => TemplateDatabase.RunAsync(Admin!, async database =>
    {
        var drivers = new Dictionary<string, IDatabaseDriver>(StringComparer.Ordinal) { ["pgsql"] = new PostgresDatabaseDriver() };
        var options = PostgresConnectionOptions.FromConnectionString("default", database);
        var manager = new DatabaseManager(drivers, options);
        await using var managerLifetime = manager.ConfigureAwait(true);
        var observed = new List<QueryExecuted>();
        using var subscription = manager.Listen(observed.Add);
        var db = manager.Connection();

        await db.ExecuteAsync(SqlQuery.Raw("create table items(id int primary key, label text not null);"), Token).ConfigureAwait(true);
        var batchCounts = await db.ExecuteBatchAsync([
            SqlQuery.From($"insert into items(id, label) values ({1}, {"alpha"})"),
            SqlQuery.From($"insert into items(id, label) values ({2}, {"beta"})"),
            SqlQuery.From($"insert into items(id, label) values ({3}, {"gamma"})"),
        ], Token).ConfigureAwait(true);
        Assert.Equal([1, 1, 1], batchCounts);

        var table = SqlQuery.Identifier("items");
        var filter = SqlQuery.From($"id >= {2}");
        var rows = await db.QueryAsync(
            $"select id, label from {table} where {filter} order by id",
            static r => (Id: r.GetInt32(0), Label: r.GetString(1)),
            Token).ConfigureAwait(true);
        Assert.Equal([(2, "beta"), (3, "gamma")], rows);

        var single = await db.QuerySingleAsync($"select label from items where id = {1}", static r => r.GetString(0), Token).ConfigureAwait(true);
        Assert.Equal("alpha", single);
        Assert.Null(await db.QueryFirstOrDefaultAsync($"select label from items where id = {99}", static r => r.GetString(0), Token).ConfigureAwait(true));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            db.QuerySingleAsync(SqlQuery.Raw("select label from items"), static r => r.GetString(0), Token)).ConfigureAwait(true);

        var streamed = new List<int>();
        await foreach (var id in db.StreamAsync($"select id from items order by id", static r => r.GetInt32(0), Token).ConfigureAwait(true))
            streamed.Add(id);
        Assert.Equal([1, 2, 3], streamed);

        var isolation = await db.TransactionAsync(async _ =>
            await db.ScalarAsync<string>(SqlQuery.Raw("show transaction_isolation"), Token).ConfigureAwait(true),
            new TransactionOptions(IsolationLevel.Serializable, Attempts: 2),
            Token).ConfigureAwait(true);
        Assert.Equal("serializable", isolation);

        var rawCount = await db.WithRawConnectionAsync(async (conn, _, ct) =>
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "select count(*) from items";
            return Convert.ToInt32(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(true), CultureInfo.InvariantCulture);
        }, useReadReplica: true, cancellationToken: Token).ConfigureAwait(true);
        Assert.Equal(3, rawCount);

        Assert.NotEmpty(observed);
        Assert.All(observed, entry => Assert.Equal("pgsql", entry.DriverName));
        Assert.Contains(observed, entry => entry.Succeeded && entry.ParameterCount == 1);
    }, Token);

    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "Test helper executes static test fixture DDL.")]
    private static async Task ExecuteRawAsync(NpgsqlDataSource source, string sql)
    {
        var connection = await source.OpenConnectionAsync(Token).ConfigureAwait(true);
        await using (connection.ConfigureAwait(true))
        {
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            await command.ExecuteNonQueryAsync(Token).ConfigureAwait(true);
        }
    }
}
