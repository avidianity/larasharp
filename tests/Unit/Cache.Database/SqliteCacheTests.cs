using Larasharp.Framework.Cache;
using Larasharp.Framework.Cache.Drivers;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Drivers;
using Larasharp.Tests.Support.Core;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Xunit;

namespace Larasharp.Tests.Unit.Cache.Database;

public sealed class SqliteCacheTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MissingStorageStaysEmptyUntilFirstWrite(bool existing)
    {
        using var workspace = new TempWorkspace();
        var path = workspace.PathOf("app.cache.sqlite");
        if (existing)
            File.WriteAllBytes(path, []);
        await WithCacheAsync(workspace, async cache =>
        {
            Assert.Null(await cache.ExecuteAsync(new("data:test", "key", CacheVerb.Get), Token).ConfigureAwait(true));
            Assert.Null(await cache.ExecuteAsync(new("data:test", "key", CacheVerb.Increment, "1"), Token).ConfigureAwait(true));
            Assert.Equal(0, await cache.PruneAsync(Token).ConfigureAwait(true));
            Assert.Equal(HealthStatus.Healthy, (await cache.CheckHealthAsync(new HealthCheckContext(), Token).ConfigureAwait(true)).Status);
            Assert.Equal(existing, File.Exists(path));
            if (existing)
                Assert.Equal(0, new FileInfo(path).Length);
            await cache.ExecuteAsync(new("data:test", "key", CacheVerb.Put, "value", TimeSpan.FromMinutes(1)), Token).ConfigureAwait(true);
            Assert.Equal("value", (await cache.ExecuteAsync(new("data:test", "key", CacheVerb.Get), Token).ConfigureAwait(true))?.Value);
        });
        Assert.False(File.Exists(workspace.PathOf("app.sqlite")));
    }

    [Fact]
    public async Task CacheRecognizesDatabaseRefusalsButNotSqlMistakes()
    {
        await WithCacheAsync(null, cache =>
        {
            Assert.True(cache.IsUnavailable(new SqliteException("locked", 5)));
            Assert.True(cache.IsUnavailable(new SqliteException("cannot open", 14)));
            Assert.True(cache.IsUnavailable(new UnauthorizedAccessException("denied", new IOException())));
            Assert.False(cache.IsUnavailable(new SqliteException("syntax error", 1)));
            Assert.False(cache.IsUnavailable(new InvalidOperationException("bug")));
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task APartialSchemaKeepsItsDataAndLeavesTheMissingTableAlone()
    {
        using var workspace = new TempWorkspace();
        await WithCacheAsync(workspace, async cache =>
        {
            await cache.ExecuteAsync(new("data:test", "key", CacheVerb.Put, "value", TimeSpan.FromMinutes(1)), Token).ConfigureAwait(true);
        });
        using var connection = new SqliteConnection($"Data Source={workspace.PathOf("app.cache.sqlite")};Pooling=False");
        await connection.OpenAsync(Token).ConfigureAwait(true);
        using var command = connection.CreateCommand();
        command.CommandText = "drop table cache_locks";
        await command.ExecuteNonQueryAsync(Token).ConfigureAwait(true);
        await WithCacheAsync(workspace, async cache =>
        {
            Assert.Equal("value", (await cache.ExecuteAsync(new("data:test", "key", CacheVerb.Get), Token).ConfigureAwait(true))?.Value);
            Assert.Null(await cache.ExecuteAsync(new("locks:test", "key", CacheVerb.Get), Token).ConfigureAwait(true));
            Assert.Equal(0, await cache.PruneAsync(Token).ConfigureAwait(true));
            command.CommandText = "select count(*) from sqlite_schema where name = 'cache_locks'";
            Assert.Equal(0L, await command.ExecuteScalarAsync(Token).ConfigureAwait(true));
            Assert.NotNull(await cache.ExecuteAsync(new("locks:test", "key", CacheVerb.Add, "owner", TimeSpan.FromMinutes(1)), Token).ConfigureAwait(true));
            Assert.Equal(1L, await command.ExecuteScalarAsync(Token).ConfigureAwait(true));
        });
    }

    [Fact]
    public async Task InMemoryReadsShareTheWritersDatabase()
    {
        await WithCacheAsync(null, async cache =>
        {
            Assert.Null(await cache.ExecuteAsync(new("data:test", "key", CacheVerb.Get), Token).ConfigureAwait(true));
            await cache.ExecuteAsync(new("data:test", "key", CacheVerb.Put, "value", TimeSpan.FromMinutes(1)), Token).ConfigureAwait(true);
            Assert.Equal("value", (await cache.ExecuteAsync(new("data:test", "key", CacheVerb.Get), Token).ConfigureAwait(true))?.Value);
        });
    }

    [Fact]
    public async Task HealthExplainsAnUnwritableDirectoryWithoutCreatingFiles()
    {
        if (OperatingSystem.IsWindows())
            return;
        using var workspace = new TempWorkspace();
        var original = File.GetUnixFileMode(workspace.Root);
        try
        {
            File.SetUnixFileMode(workspace.Root, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            await WithCacheAsync(workspace, async cache =>
            {
                var result = await cache.CheckHealthAsync(new HealthCheckContext(), Token).ConfigureAwait(true);
                Assert.Equal(HealthStatus.Unhealthy, result.Status);
                Assert.Contains("writable", result.Description, StringComparison.Ordinal);
            });
            Assert.Empty(Directory.GetFileSystemEntries(workspace.Root));
        }
        finally
        {
            File.SetUnixFileMode(workspace.Root, original);
        }
    }

    [Fact]
    public async Task ConcurrentFirstWritersShareOneCounter()
    {
        using var workspace = new TempWorkspace();
        var counts = new System.Collections.Concurrent.ConcurrentBag<string>();
        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => WithCacheAsync(workspace, async cache =>
        {
            var entry = await cache.ExecuteAsync(new("data:test", "key", CacheVerb.Increment, "1", TimeSpan.FromMinutes(1)), Token).ConfigureAwait(true);
            counts.Add(Assert.IsType<CacheEntry>(entry).Value);
        }), Token)));
        Assert.Equal(["1", "2", "3", "4", "5", "6", "7", "8"], counts.Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DeletedStorageIsRecreatedByTheNextWriter(bool readFirst)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows refuses to delete a database file that a pooled connection holds open.");
        using var workspace = new TempWorkspace();
        var path = workspace.PathOf("app.cache.sqlite");
        await WithCacheAsync(workspace, async cache =>
        {
            var put = new CacheOperation("data:test", "key", CacheVerb.Put, "old", TimeSpan.FromMinutes(1));
            var get = new CacheOperation("data:test", "key", CacheVerb.Get);
            await cache.ExecuteAsync(put, Token).ConfigureAwait(true);
            File.Delete(path);
            if (readFirst)
                Assert.Null(await cache.ExecuteAsync(get, Token).ConfigureAwait(true));
            await cache.ExecuteAsync(put with { Value = "new" }, Token).ConfigureAwait(true);
            Assert.True(File.Exists(path));
            Assert.Equal("new", (await cache.ExecuteAsync(get, Token).ConfigureAwait(true))?.Value);
        });
    }

    [Fact]
    public async Task ExistingDatabaseWaitsForTheConfiguredBusyTimeout()
    {
        using var workspace = new TempWorkspace();
        await WithCacheAsync(workspace, async cache =>
        {
            await cache.ExecuteAsync(new("data:test", "key", CacheVerb.Put, "value", TimeSpan.FromMinutes(1)), Token).ConfigureAwait(true);
            using var holder = new SqliteConnection($"Data Source={workspace.PathOf("app.cache.sqlite")};Pooling=False");
            await holder.OpenAsync(Token).ConfigureAwait(true);
            using var transaction = await holder.BeginTransactionAsync(Token).ConfigureAwait(true);
            var forget = Task.Run(() => cache.ExecuteAsync(new("data:test", "key", CacheVerb.Forget), Token), Token);
            await Task.Delay(TimeSpan.FromMilliseconds(2500), Token).ConfigureAwait(true);
            await transaction.RollbackAsync(Token).ConfigureAwait(true);
            Assert.NotNull(await forget.ConfigureAwait(true));
        }, 5000);
    }

    private static async Task WithCacheAsync(TempWorkspace? workspace, Func<DatabaseCache, Task> test, int? busy = null)
    {
        var manager = new DatabaseManager(new Dictionary<string, IDatabaseDriver>(StringComparer.Ordinal) { ["sqlite"] = new SqliteDatabaseDriver() },
            new SqliteConnectionOptions("default", workspace?.PathOf("app.sqlite") ?? ":memory:") { BusyTimeoutMilliseconds = busy });
        await using var managerLifetime = manager.ConfigureAwait(true);
        var files = new PackageSqlFiles(manager, PackageSql.FindAll(DatabaseCacheServiceProvider.Package, typeof(DatabaseCache).Assembly, "Larasharp.Framework.Cache.Sql"));
        await using var filesLifetime = files.ConfigureAwait(true);
        await test(new DatabaseCache(files)).ConfigureAwait(true);
    }
}
