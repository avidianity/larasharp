using Larasharp.Framework.Cache;
using Larasharp.Framework.Cache.Drivers;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Locks;
using Larasharp.Tests.Integration.Tenancy.Cells.Control.Databases;
using Larasharp.Tests.Support.Core;
using Larasharp.Tests.Support.Database;
using Larasharp.Tests.Support.Queue;
using Npgsql;
using Xunit;

namespace Larasharp.Tests.Integration.Queue;

public sealed class LockRecoveryTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    internal static async Task<int> ClaimAsync(DatabaseManager manager, string row)
    {
        await using var lifetime = manager.ConfigureAwait(false);
        using var fixture = new Fixture();
        var options = ApplicationOptions.Load(fixture.PathName, new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["QUEUE_CONNECTION"] = "sync",
            ["CACHE_STORE"] = row == "13" ? "database" : "array",
            ["DB_PASSWORD"] = "test",
            ["DB_CONNECTION"] = row == "3" ? "sqlite" : "pgsql",
            ["DB_DATABASE"] = "test.sqlite",
        });
        var services = new ServiceCollection().AddSingleton(options).AddSingleton(TimeProvider.System)
            .AddSingleton<IDatabaseManager>(manager).AddSingleton<PackageSqlFiles>();
        new CacheServiceProvider().Register(services);
        new QueueServiceProvider().Register(services);
        if (row == "3")
            new DatabaseQueueServiceProvider().Register(services);
        else
            new DatabaseCacheServiceProvider().Register(services);
        var provider = services.BuildServiceProvider();
        await using var close = provider.ConfigureAwait(false);
        var store = provider.GetRequiredService<IAtomicStore>();
        var won = await store.LockAsync("race-" + row, Guid.NewGuid().ToString("N"), TimeSpan.FromMinutes(1), CancellationToken.None).ConfigureAwait(false);
        return won ? 10 : 0;
    }

    [Fact]
    public Task RowWaitPreservesTheWholeLease() => Harness.RunAsync(Harness.Database, async harness =>
    {
        var source = harness.DataSource!;
        var connection = await source.OpenConnectionAsync(Token).ConfigureAwait(true);
        await using var lifetime = connection.ConfigureAwait(true);
        var transaction = await connection.BeginTransactionAsync(Token).ConfigureAwait(true);
        await using var scope = transaction.ConfigureAwait(true);
        var command = connection.CreateCommand();
        await using var statement = command.ConfigureAwait(true);
        command.CommandText = "insert into framework.job_atomics (key, expires_at) values ('held', clock_timestamp())";
        await command.ExecuteNonQueryAsync(Token).ConfigureAwait(true);
        var claim = harness.CreateAtomics().LockAsync("held", "owner", TimeSpan.FromSeconds(2), Token);
        command.CommandText = "select exists(select from pg_locks where not granted and pg_backend_pid() = any(pg_blocking_pids(pid)))";
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(Token);
        limit.CancelAfter(TimeSpan.FromSeconds(10));
        while (await command.ExecuteScalarAsync(limit.Token).ConfigureAwait(true) is not true)
            await Task.Delay(20, limit.Token).ConfigureAwait(true);
        await Task.Delay(TimeSpan.FromSeconds(3), Token).ConfigureAwait(true);
        command.CommandText = "select clock_timestamp()";
        var beforeRelease = Assert.IsType<DateTime>(await command.ExecuteScalarAsync(Token).ConfigureAwait(true));
        await transaction.CommitAsync(Token).ConfigureAwait(true);
        Assert.True(await claim.ConfigureAwait(true));
        command.CommandText = "select expires_at from framework.job_atomics where key = 'held'";
        var expiry = Assert.IsType<DateTime>(await command.ExecuteScalarAsync(Token).ConfigureAwait(true));
        Assert.True(expiry >= beforeRelease.AddSeconds(2));
    });

    [Fact]
    public async Task BothLocksSurviveImmediateShutdown()
    {
        var container = $"larasharp-locks-{Guid.NewGuid():N}";
        var password = Guid.NewGuid().ToString("N");
        string[] owner = Environment.GetEnvironmentVariable("LARASHARP_TEST_LABEL") is { Length: > 0 } label ? ["--label", label] : [];
        await Docker.RunAsync(["run", "--detach", "--name", container, .. owner, "--publish", "127.0.0.1::5432",
            "--env", $"POSTGRES_PASSWORD={password}", Docker.Image]).ConfigureAwait(true);
        try
        {
            var address = await ReadyAsync(container, password).ConfigureAwait(true);
            await PostgresMigrations.RunAsync(["migrate"], address, "testing", cancellationToken: Token).ConfigureAwait(true);
            await CheckAsync(address, true).ConfigureAwait(true);
            await Docker.RunAsync("exec", "--user", "postgres", container, "pg_ctl", "stop", "-m", "immediate", "-W").ConfigureAwait(true);
            await Docker.RunAsync("wait", container).ConfigureAwait(true);
            await Docker.RunAsync("start", container).ConfigureAwait(true);
            await CheckAsync(await ReadyAsync(container, password).ConfigureAwait(true), false).ConfigureAwait(true);
        }
        finally
        {
            await Docker.RunAsync("rm", "--force", "--volumes", container).ConfigureAwait(true);
        }
    }

    private static async Task<string> ReadyAsync(string container, string password)
    {
        var port = (await Docker.RunAsync("port", container, "5432").ConfigureAwait(false)).Split(':')[^1];
        var address = $"Host=127.0.0.1;Port={port};Database=postgres;Username=postgres;Password={password};Pooling=false";
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(Token);
        limit.CancelAfter(TimeSpan.FromSeconds(60));
        while (true)
        {
            try
            {
                await TemplateDatabase.ExecuteAsync(address, "select 1").ConfigureAwait(false);
                return address;
            }
            catch (NpgsqlException)
            {
                await Task.Delay(200, limit.Token).ConfigureAwait(false);
            }
        }
    }

    private static async Task CheckAsync(string address, bool expected)
    {
        var central = new CentralPostgres(address);
        await using var lifetime = central.ConfigureAwait(false);
        var jobs = new DatabaseAtomicStore(central.Files, central.Databases, TimeProvider.System);
        var cache = new CacheAtomicStore(new DatabaseCache(central.Files), TimeProvider.System, "recovery");
        foreach (var store in (IAtomicStore[])[jobs, cache])
            Assert.Equal(expected, await store.LockAsync("survivor", Guid.NewGuid().ToString("N"), TimeSpan.FromMinutes(5), Token).ConfigureAwait(false));
    }
}
