using Larasharp.Framework.Cache;
using Larasharp.Framework.Cache.Drivers;
using Larasharp.Tests.Support.Database;
using Npgsql;
using Xunit;

namespace Larasharp.Tests.Integration.Cache;

public sealed class CachePoolTests
{
    public static bool DatabaseEnabled => CacheTests.DatabaseEnabled;

    [Trait("Category", "Integration")]
    [Fact(Skip = "Requires disposable service", SkipUnless = nameof(DatabaseEnabled))]
    public async Task CacheProgressesWhileTransactionsOccupyTheEntirePool()
    {
        var token = TestContext.Current.CancellationToken;
        await CacheSchema.EnsureAsync();
        var settings = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("DRIVER_POSTGRES"))
        {
            MaxPoolSize = 5,
            Timeout = 5,
        };
        var central = new CentralPostgres(settings.ConnectionString);
        await using var lifetime = central.ConfigureAwait(true);
        var driver = new DatabaseCache(central.Files);
        await driver.InitializeAsync(TestContext.Current.CancellationToken);
        var cache = new CacheStore(driver, Guid.NewGuid().ToString(), () => DateTimeOffset.UtcNow);
        var full = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = 0;
        await Task.WhenAll(Enumerable.Range(0, 20).Select(async worker =>
        {
            var connection = await central.Source.OpenConnectionAsync(token).ConfigureAwait(false);
            await using var connectionLifetime = connection.ConfigureAwait(false);
            var transaction = await connection.BeginTransactionAsync(token).ConfigureAwait(false);
            await using var transactionLifetime = transaction.ConfigureAwait(false);
            if (Interlocked.Increment(ref started) == 5)
                full.SetResult();
            await full.Task.WaitAsync(token).ConfigureAwait(false);
            for (var i = 0; i < 20; i++)
                await cache.PutAsync($"{worker}/{i}", "live", TimeSpan.FromMinutes(1)).ConfigureAwait(false);
            await transaction.RollbackAsync(token).ConfigureAwait(false);
        }));
        for (var worker = 0; worker < 20; worker++)
            for (var i = 0; i < 20; i++)
                Assert.Equal("live", await cache.GetAsync($"{worker}/{i}", TestContext.Current.CancellationToken));
        await cache.ClearAsync(TestContext.Current.CancellationToken);
    }
}
