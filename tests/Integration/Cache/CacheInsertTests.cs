using Larasharp.Framework.Cache;
using Larasharp.Framework.Cache.Drivers;
using Larasharp.Tests.Support.Database;
using Xunit;

namespace Larasharp.Tests.Integration.Cache;

public sealed class CacheInsertTests
{
    [Theory(Skip = "Requires PostgreSQL", SkipUnless = nameof(CacheTests.DatabaseEnabled), SkipType = typeof(CacheTests))]
    [InlineData(CacheVerb.Add, false)]
    [InlineData(CacheVerb.Put, false)]
    [InlineData(CacheVerb.Increment, false)]
    [InlineData(CacheVerb.Add, true)]
    [InlineData(CacheVerb.Put, true)]
    [InlineData(CacheVerb.Increment, true)]
    public async Task AWindowStartsAfterTheCompetingInsertFinishes(CacheVerb verb, bool commit)
    {
        await CacheSchema.EnsureAsync().ConfigureAwait(true);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        var token = timeout.Token;
        var central = new CentralPostgres(Environment.GetEnvironmentVariable("DRIVER_POSTGRES")!);
        await using var lifetime = central.ConfigureAwait(true);
        var cache = new DatabaseCache(central.Files);
        await cache.InitializeAsync(token).ConfigureAwait(true);
        var scope = Guid.NewGuid().ToString("N");
        var holder = await central.Source.OpenConnectionAsync(token).ConfigureAwait(true);
        await using var opened = holder.ConfigureAwait(true);
        var transaction = await holder.BeginTransactionAsync(token).ConfigureAwait(true);
        await using var close = transaction.ConfigureAwait(true);
        using var insert = holder.CreateCommand();
        insert.CommandText = "insert into framework.cache_entries(scope, key, value, expires) values ($1, 'key', '4', floor(extract(epoch from clock_timestamp()) * 1000)::bigint + 60000)";
        insert.Parameters.AddWithValue(scope);
        await insert.ExecuteNonQueryAsync(token).ConfigureAwait(true);
        var write = cache.ExecuteAsync(new(scope, "key", verb, "1", TimeSpan.FromMilliseconds(500)), token);
        using var blocked = central.Source.CreateCommand("select exists(select 1 from pg_stat_activity where $1 = any(pg_blocking_pids(pid)))");
        blocked.Parameters.AddWithValue(holder.ProcessID);
        while (await blocked.ExecuteScalarAsync(token).ConfigureAwait(true) is not true)
            await Task.Delay(10, token).ConfigureAwait(true);
        await Task.Delay(650, token).ConfigureAwait(true);
        // Sample the database clock immediately before releasing the competing transaction.
        using var clock = holder.CreateCommand();
        clock.CommandText = "select floor(extract(epoch from clock_timestamp()) * 1000)::bigint";
        var ending = Assert.IsType<long>(await clock.ExecuteScalarAsync(token).ConfigureAwait(true));
        if (commit)
            await transaction.CommitAsync(token).ConfigureAwait(true);
        else
            await transaction.RollbackAsync(token).ConfigureAwait(true);

        var entry = await write.ConfigureAwait(true);
        using var inspect = central.Source.CreateCommand("delete from framework.cache_entries where scope = $1 and key = 'key' returning value, expires");
        inspect.Parameters.AddWithValue(scope);
        var row = await inspect.ExecuteReaderAsync(token).ConfigureAwait(true);
        await using var reader = row.ConfigureAwait(true);
        Assert.True(await row.ReadAsync(token).ConfigureAwait(true));
        var saved = row.GetString(0);
        Assert.True(row.GetInt64(1) >= ending + 500);
        Assert.Equal(commit ? verb switch { CacheVerb.Increment => "5", CacheVerb.Add => "4", _ => "1" } : "1", saved);
        if (commit && verb == CacheVerb.Add)
            Assert.Null(entry);
        else
            Assert.Equal(saved, entry?.Value);
    }
}
