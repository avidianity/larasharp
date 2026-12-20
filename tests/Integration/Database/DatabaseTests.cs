using Larasharp.Framework.Database;
using Larasharp.Tests.Support.Database;
using Dapper;
using Npgsql;
using Xunit;

namespace Larasharp.Tests.Integration.Database;

public sealed class DatabaseTests
{
    private static string? Admin => Environment.GetEnvironmentVariable("TEST_DATABASE_URL");
    public static bool Configured => !string.IsNullOrEmpty(Admin);
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact(DisplayName = "LS-010__production_guard")]
    public async Task ProductionRejectsDestructiveCommands()
    {
        foreach (var command in new[] { "migrate:fresh", "db:seed" })
            await Assert.ThrowsAsync<InvalidOperationException>(() => MigrationCommand.RunAsync([command], "", "production", cancellationToken: Token));
    }

    [Trait("Category", "Integration")]
    [Fact(SkipUnless = nameof(Configured), Skip = "Set TEST_DATABASE_URL to a disposable PostgreSQL server.")]
    public Task HistoryAndAudit() => TemplateDatabase.RunAsync(Admin!, CheckWritesAsync, Token);

    private static async Task CheckWritesAsync(string database)
    {
        var settings = new NpgsqlConnectionStringBuilder(database) { Pooling = true, MaxPoolSize = 1 };
        var source = NpgsqlDataSource.Create(settings);
        await using var sourceLifetime = source.ConfigureAwait(true);
        var setup = await source.OpenConnectionAsync(Token).ConfigureAwait(true);
        await using (setup.ConfigureAwait(true))
        {
            await setup.ExecuteAsync("""
                create table sample(id int primary key, value int, token_hash text, opaque text);
                create trigger capture after insert or update or delete on sample
                for each row execute function history.capture('opaque');
                """).ConfigureAwait(true);
        }
        var directory = Directory.CreateTempSubdirectory("test queries ");
        try
        {
            var queries = Directory.CreateDirectory(Path.Combine(directory.FullName, "queries"));
            foreach (var path in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "database", "queries")))
                File.Copy(path, Path.Combine(queries.FullName, Path.GetFileName(path)));
            await File.WriteAllTextAsync(Path.Combine(queries.FullName, "write.sql"), """
                insert into sample values (@id, 1, 'hidden', 'excluded');
                update sample set value = 2 where id = @id;
                delete from sample where id = @id;
                insert into sample select * from jsonb_populate_record(null::sample,
                    (select before_row from history.changes where action = 'DELETE' and record_id = cast(@id as text)));
                """, Token).ConfigureAwait(true);
            await SqlSession.RunAsync(source, "tester", "request", async session =>
            {
                await session.ExecuteAsync("write", new { id = 7 }).ConfigureAwait(true);
                return await session.ExecuteAsync("audit", new { @event = "access", succeeded = true }).ConfigureAwait(true);
            }, directory.FullName, Token).ConfigureAwait(true);
            await Assert.ThrowsAsync<InvalidOperationException>(() => SqlSession.RunAsync<int>(source, "other", "rollback", async session =>
            {
                await session.ExecuteAsync("write", new { id = 8 }).ConfigureAwait(true);
                throw new InvalidOperationException();
            }, directory.FullName, Token)).ConfigureAwait(true);
            await VerifyAsync(source).ConfigureAwait(true);
        }
        finally
        {
            directory.Delete(true);
        }
    }

    private static async Task VerifyAsync(NpgsqlDataSource source)
    {
        var connection = await source.OpenConnectionAsync(Token).ConfigureAwait(true);
        await using var connectionLifetime = connection.ConfigureAwait(true);
        Assert.Equal(4, await connection.ExecuteScalarAsync<int>("""
            select count(*) from history.changes where actor='tester' and request_id='request'
            and record_id='7' and not (coalesce(before_row, after_row) ?| array['token_hash','opaque'])
            """).ConfigureAwait(true));
        Assert.Equal(2, await connection.ExecuteScalarAsync<int>("select value from sample where id=7").ConfigureAwait(true));
        Assert.Equal(4, await connection.ExecuteScalarAsync<int>("select count(*) from history.changes").ConfigureAwait(true));
        Assert.Equal(1, await connection.ExecuteScalarAsync<int>("""
            select count(*) from history.changes where action='UPDATE'
            and before_row->>'value'='1' and after_row->>'value'='2'
            """).ConfigureAwait(true));
        Assert.Equal(1, await connection.ExecuteScalarAsync<int>("""
            select count(*) from security_audit where actor='tester' and request_id='request' and event='access'
            """).ConfigureAwait(true));
        var missingActor = await Assert.ThrowsAsync<PostgresException>(() => connection.ExecuteAsync("delete from sample")).ConfigureAwait(true);
        Assert.Equal(PostgresErrorCodes.NotNullViolation, missingActor.SqlState);
        foreach (var sql in new[] { "truncate security_audit", "delete from security_audit", "update security_audit set succeeded=false" })
            await Assert.ThrowsAsync<PostgresException>(() => connection.ExecuteAsync(sql)).ConfigureAwait(true);
    }

    [Trait("Category", "Integration")]
    [Fact(SkipUnless = nameof(Configured), Skip = "Set TEST_DATABASE_URL to a disposable PostgreSQL server.")]
    public Task RestoresNestedSessions() => TemplateDatabase.RunAsync(Admin!, async database =>
    {
        var source = NpgsqlDataSource.Create(database);
        await using var sourceLifetime = source.ConfigureAwait(true);
        var callbacks = new List<string>();
        await SqlSession.RunAsync(source, "a", "outer", async session =>
        {
            await WriteAsync(session, "first").ConfigureAwait(true);
            await SqlSession.RunAsync(source, "b", "inner", inner => WriteAsync(inner, "second"), cancellationToken: Token).ConfigureAwait(true);
            await WriteAsync(session, "third").ConfigureAwait(true);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                SqlSession.RunAsync<int>(source, "c", "failed", async inner =>
                {
                    DatabaseTransaction.Current!.AfterCommit(_ => RecordAsync("discard"));
                    DatabaseTransaction.Current.AfterRollback(_ => RecordAsync("rollback"));
                    await WriteAsync(inner, "discard").ConfigureAwait(true);
                    throw new InvalidOperationException();
                }, cancellationToken: Token)).ConfigureAwait(true);
            DatabaseTransaction.Current!.AfterCommit(_ => RecordAsync("commit"));
            return await WriteAsync(session, "fourth").ConfigureAwait(true);
        }, cancellationToken: Token).ConfigureAwait(true);
        var connection = await source.OpenConnectionAsync(Token).ConfigureAwait(true);
        await using var connectionLifetime = connection.ConfigureAwait(true);
        var rows = await connection.QueryAsync<string>(
            "select event || ':' || actor || ':' || request_id from security_audit order by event").ConfigureAwait(true);
        Assert.Equal(["first:a:outer", "fourth:a:outer", "second:b:inner", "third:a:outer"], rows);
        Assert.Equal(["rollback", "commit"], callbacks);

        Task RecordAsync(string value)
        {
            callbacks.Add(value);
            return Task.CompletedTask;
        }

        static Task<int> WriteAsync(SqlSession session, string name) =>
            session.ExecuteAsync("audit", new { @event = name, succeeded = true });
    }, Token);
}
