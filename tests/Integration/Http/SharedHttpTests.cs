using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Cache;
using Larasharp.Framework.Cache.Contracts;
using Larasharp.Framework.Http;
using Larasharp.Tests.Integration.Cache;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Database;
using Larasharp.Framework.Http.Contracts;
using Larasharp.Framework.Redis;
using Larasharp.Framework.Http.Middleware;
using Larasharp.Framework.Http.RateLimiting;
using Larasharp.Framework.Http.Idempotency;
using Larasharp.Tests.Support.Core;
using Larasharp.Tests.Support.Database;
using Larasharp.Tests.Support.Http;
using System.Globalization;
using System.Net;
using Npgsql;
using StackExchange.Redis;
using Xunit;

namespace Larasharp.Tests.Integration.Http;

[Trait("Category", "Integration")]
public sealed partial class SharedHttpTests
{
    public static TheoryData<string> Stores => ["redis", "database", "sqlite"];

    private const string Path = "/v1/test-widgets";
    private const string Body = """{"name":"Bolt","quantity":5}""";

    [Fact]
    public async Task BlockedHttpOperationsGiveUpPromptly()
    {
        var token = TestContext.Current.CancellationToken;
        var url = Environment.GetEnvironmentVariable("DRIVER_POSTGRES");
        Assert.SkipWhen(string.IsNullOrEmpty(url), "Requires disposable PostgreSQL");
        await TemplateDatabase.RunAsync(url, async database =>
        {
            var central = new CentralPostgres(database);
            await using var lifetime = central.ConfigureAwait(true);
            var driver = new Larasharp.Framework.Cache.Drivers.DatabaseCache(central.Files);
            await driver.InitializeAsync(token).ConfigureAwait(true);
            var throttle = new CacheThrottleStore(driver, "http:blocked:", TimeProvider.System);
            await using var stopThrottle = throttle.ConfigureAwait(true);
            var connection = await central.Source.OpenConnectionAsync(token).ConfigureAwait(true);
            await using var opened = connection.ConfigureAwait(true);
            var transaction = await connection.BeginTransactionAsync(token).ConfigureAwait(true);
            await using var rollback = transaction.ConfigureAwait(true);
            using var command = connection.CreateCommand();
            command.CommandText = "lock table framework.cache_entries in access exclusive mode";
            await command.ExecuteNonQueryAsync(token).ConfigureAwait(true);
            var requests = Enumerable.Range(0, 12).Select(async _ =>
                await Assert.ThrowsAsync<Larasharp.Framework.Http.Exceptions.HttpException>(() =>
                    throttle.IncrementAsync("limit", "id", TimeSpan.FromMinutes(1), token).AsTask()).ConfigureAwait(true));
            var errors = await Task.WhenAll(requests).WaitAsync(TimeSpan.FromSeconds(5), token).ConfigureAwait(true);
            Assert.All(errors, error => Assert.Equal(503, error.Status));
        }, token).ConfigureAwait(true);
    }

    [Theory, MemberData(nameof(Stores))]
    public Task ReplayedFailuresKeepRetryAfter(string store) => WithHostsAsync(store, ReplayChecks.CheckRetryAsync);

    [Theory, MemberData(nameof(Stores))]
    public Task PendingClaimsSurviveWaiterTimeouts(string store) => WithHostsAsync(store, ReplayChecks.CheckPendingAsync);

    [Theory, MemberData(nameof(Stores))]
    public Task ReplaysAcrossHosts(string store) => WithHostsAsync(store, async (first, second) =>
    {
        using var left = await first.StartClientAsync().ConfigureAwait(true);
        using var right = await second.StartClientAsync().ConfigureAwait(true);
        var responses = await Task.WhenAll(left.SendJsonAsync(HttpMethod.Post, Path, Body, "receipt"),
            right.SendJsonAsync(HttpMethod.Post, Path, Body, "receipt")).ConfigureAwait(true);
        using var original = responses[0];
        using var other = responses[1];
        Assert.Equal(HttpStatusCode.Created, original.StatusCode);
        Assert.Equal(original.StatusCode, other.StatusCode);
        Assert.Equal(1, first.Service<WidgetStore>().Handled + second.Service<WidgetStore>().Handled);
        Assert.Single(new[] { original, other }, response => response.Headers.Contains(IdempotencyMiddleware.ReplayedHeader));
        Assert.Equal(original.Headers.Location, other.Headers.Location);
        Assert.Equal((await TestApi.ReadAsync(original).ConfigureAwait(true)).ToJsonString(),
            (await TestApi.ReadAsync(other).ConfigureAwait(true)).ToJsonString());
        using var changed = await right.SendJsonAsync(HttpMethod.Post, Path, "{}", "receipt").ConfigureAwait(true);
        Assert.Equal(HttpStatusCode.Conflict, changed.StatusCode);
    });

    [Theory, MemberData(nameof(Stores))]
    public Task SharesNamedLimitsAcrossHosts(string store) => WithHostsAsync(store, async (first, second) =>
    {
        using var left = await first.StartClientAsync().ConfigureAwait(true);
        using var right = await second.StartClientAsync().ConfigureAwait(true);
        using var allowed = await left.SendJsonAsync(HttpMethod.Post, "/v1/test-sign-ins").ConfigureAwait(true);
        using var refused = await right.SendJsonAsync(HttpMethod.Post, "/v1/test-sign-ins").ConfigureAwait(true);
        Assert.Equal(HttpStatusCode.NoContent, allowed.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
        Assert.Equal("0", refused.Headers.GetValues(RequestLimiter.RemainingHeader).Single());
        Assert.InRange(refused.Headers.RetryAfter!.Delta!.Value.TotalSeconds, 1, 60);
        using var other = await right.GetPathAsync("/health").ConfigureAwait(true);
        Assert.Equal(HttpStatusCode.OK, other.StatusCode);
    });

    [Theory, MemberData(nameof(Stores))]
    public Task ReleasedOwnerCannotOverwriteNewClaim(string store) => WithHostsAsync(store, async (first, second) =>
    {
        var left = first.Service<IdempotencyStore>();
        var right = second.Service<IdempotencyStore>();
        var token = TestApi.Cancellation;
        var original = Assert.IsType<IdempotencyOwner>(await left.ClaimAsync("order", "first", token).ConfigureAwait(true));
        await Task.Delay(750, token).ConfigureAwait(true);
        var before = await RemainingTtlAsync(first, original.Key).ConfigureAwait(true);
        await left.AbandonAsync(original).ConfigureAwait(true);
        Assert.True(await RemainingTtlAsync(first, original.Key).ConfigureAwait(true) > before);
        await left.ReleaseAsync(original).ConfigureAwait(true);
        var current = Assert.IsType<IdempotencyOwner>(await right.ClaimAsync("order", "second", token).ConfigureAwait(true));
        Assert.True(await RemainingTtlAsync(first, current.Key).ConfigureAwait(true) > TimeSpan.Zero);
        await left.AbandonAsync(original).ConfigureAwait(true);
        using var log = new LogCapture(LogLevel.Warning);
        first.Service<ILoggerFactory>().AddProvider(log);
        await left.CompleteAsync(original, new StoredResponse(200, null, null, ReadOnlyMemory<byte>.Empty)).ConfigureAwait(true);
        var warning = Assert.Single(log.Errors, line => line.Contains("claim expired", StringComparison.Ordinal));
        Assert.DoesNotContain(original.Key, warning, StringComparison.Ordinal);
        await left.ReleaseAsync(original).ConfigureAwait(true);
        Assert.IsType<IdempotencyMismatch>(await left.ClaimAsync("order", "first", token).ConfigureAwait(true));
        await right.ReleaseAsync(current).ConfigureAwait(true);
    });

    [Theory, MemberData(nameof(Stores))]
    public Task ReleasedRequestsAreSharedAcrossHosts(string store) => WithHostsAsync(store, async (first, second) =>
    {
        var window = TimeSpan.FromMinutes(1);
        var token = TestApi.Cancellation;
        var (left, right) = (first.Service<IThrottleStore>(), second.Service<IThrottleStore>());
        await left.DecrementAsync("release", "caller", token).ConfigureAwait(true);
        var one = await left.IncrementAsync("release", "caller", window, token).ConfigureAwait(true);
        Assert.Equal(1, one.Count);
        Assert.Equal(2, (await right.IncrementAsync("release", "caller", window, token).ConfigureAwait(true)).Count);
        await right.DecrementAsync("release", "caller", token).ConfigureAwait(true);
        var again = await left.IncrementAsync("release", "caller", window, token).ConfigureAwait(true);
        Assert.Equal(2, again.Count);
        Assert.InRange((again.ResetAt - one.ResetAt).Duration(), TimeSpan.Zero, TimeSpan.FromSeconds(1));
    });

    [Theory, MemberData(nameof(Stores))]
    public Task StoresReclaimExpiredEntries(string store) => WithHostsAsync(store, async (first, second) =>
    {
        var driver = Driver(first);
        var prefix = Prefix(first);
        var token = TestApi.Cancellation;
        var window = TimeSpan.FromSeconds(3);
        var throttle = new CacheThrottleStore(driver, prefix, TimeProvider.System);
        await using var stopThrottle = throttle.ConfigureAwait(true);
        var claims = new CacheIdempotencyClaimStore(driver, prefix, window);
        await using var cleanup = claims.ConfigureAwait(true);
        var owner = Assert.IsType<IdempotencyOwner>(await claims.ClaimAsync("job", "fp-1", token).ConfigureAwait(true));
        var one = await throttle.IncrementAsync("api", "caller", window, token).ConfigureAwait(true);
        await driver.ExecuteAsync(new("data:" + prefix, "*", CacheVerb.Clear), token).ConfigureAwait(true);
        Assert.IsType<IdempotencyMismatch>(await claims.ClaimAsync("job", "fp-2", token).ConfigureAwait(true));
        var two = await throttle.IncrementAsync("api", "caller", window, token).ConfigureAwait(true);
        Assert.Equal(2, two.Count);
        Assert.InRange((one.ResetAt - two.ResetAt).Duration(), TimeSpan.Zero, TimeSpan.FromMilliseconds(100));
        await Task.Delay(window, token).ConfigureAwait(true);
        await throttle.DecrementAsync("api", "caller", token).ConfigureAwait(true);
        var next = await second.Service<IThrottleStore>().IncrementAsync("api", "caller", window, token).ConfigureAwait(true);
        Assert.Equal(1, next.Count);
        var reclaimed = Assert.IsType<IdempotencyOwner>(await claims.ClaimAsync("job", "fp-2", token).ConfigureAwait(true));
        Assert.NotEqual(owner.Token, reclaimed.Token);
    });

    [Theory]
    [InlineData("database")]
    [InlineData("sqlite")]
    public Task StoresKeepWritesWhenTheCallerRollsBack(string store) => WithHostsAsync(store, async (first, second) =>
    {
        var token = TestApi.Cancellation;
        var throttle = first.Service<IThrottleStore>();
        var connection = first.Service<Larasharp.Framework.Database.Contracts.IDatabaseManager>().CentralConnection();
        await Assert.ThrowsAsync<InvalidOperationException>(() => connection.TransactionAsync<bool>(async _ =>
        {
            await throttle.IncrementAsync("api", "caller", TimeSpan.FromMinutes(1), token).ConfigureAwait(false);
            await first.Service<IIdempotencyClaimStore>().ClaimAsync("job", "first", token).ConfigureAwait(false);
            throw new InvalidOperationException("roll back");
        }, cancellationToken: token)).ConfigureAwait(true);
        Assert.Equal(2, (await throttle.IncrementAsync("api", "caller", TimeSpan.FromMinutes(1), token).ConfigureAwait(true)).Count);
        Assert.IsType<IdempotencyMismatch>(await second.Service<IIdempotencyClaimStore>().ClaimAsync("job", "second", token).ConfigureAwait(true));
    });

    private static ICacheDriver Driver(WebApplication app) =>
        app.Services.GetRequiredKeyedService<ICacheDriver>(app.Service<SettingsStore>().Get<CacheOptions>().Store);

    private static string Prefix(WebApplication app) => HttpCacheKeys.Prefix(app.Service<SettingsStore>().Get<AppOptions>());

    private static async Task<TimeSpan> RemainingTtlAsync(WebApplication app, string key) =>
        (await Driver(app).ExecuteAsync(new(Prefix(app) + "claim", key, CacheVerb.Get), TestApi.Cancellation).ConfigureAwait(true))!.Remaining;

    private static async Task WithHostsAsync(string store, Func<WebApplication, WebApplication, Task> test,
        Func<string, string>? redirect = null, TimeSpan? timeout = null, Action<IServiceCollection>? configure = null)
    {
        var envKey = store == "redis" ? "DRIVER_REDIS" : "DRIVER_POSTGRES";
        using var fixture = new Fixture();
        var address = store == "sqlite" ? System.IO.Path.Combine(fixture.Root, "test.sqlite") : Environment.GetEnvironmentVariable(envKey);
        Assert.SkipWhen(string.IsNullOrEmpty(address), $"Requires disposable {store}");
        if (store == "database")
            await CacheSchema.EnsureAsync().ConfigureAwait(true);
        var config = await LoadStoreConfigAsync(fixture, store, redirect?.Invoke(address!) ?? address!).ConfigureAwait(true);
        ApplicationBuilderOptions Setup(bool local) => Widgets.Setup(options => options.RateLimits["sign-in"] = 1, services =>
        {
            if (local)
                services.AddSingleton<IThrottleStore>(new MemoryThrottleStore(TimeProvider.System));
            services.AddSingleton(config);
            if (store == "redis")
                new RedisServiceProvider().Register(services);
            else
            {
                new DatabaseServiceProvider().Register(services);
                if (store == "database")
                    new PostgresDatabaseServiceProvider().Register(services);
            }
            new BootstrapServiceProvider(config).Register(services);
            configure?.Invoke(services);
        });
        var first = TestApi.Create(Setup(redirect is not null));
        await using (first.ConfigureAwait(true))
        {
            var second = TestApi.Create(Setup(false));
            await using (second.ConfigureAwait(true))
            {
                try
                {
                    await test(first, second).WaitAsync(timeout ?? TimeSpan.FromSeconds(35), TestApi.Cancellation).ConfigureAwait(true);
                }
                finally
                {
                    if (store == "redis")
                        await ClearRedisAsync(second.Service<ConnectionMultiplexer>(), config).ConfigureAwait(true);
                    else if (store == "database")
                        await ClearPostgresAsync(Prefix(first), first.Service<NpgsqlDataSource>()).ConfigureAwait(true);
                }
            }
        }
    }

    private static async Task<SettingsStore> LoadStoreConfigAsync(Fixture fixture, string store, string address)
    {
        var name = Guid.NewGuid().ToString("N");
        var settings = (await File.ReadAllTextAsync(fixture.PathName, TestApi.Cancellation).ConfigureAwait(true))
            .Replace("APP_NAME=" + fixture.Config.Get<AppOptions>().Name, "APP_NAME=" + name, StringComparison.Ordinal)
            .Replace("CACHE_STORE=array", "CACHE_STORE=" + (store == "sqlite" ? "database" : store), StringComparison.Ordinal);
        if (store == "redis")
        {
            await File.WriteAllTextAsync(fixture.PathName, settings + "\nREDIS_CONNECTION=" + address, TestApi.Cancellation).ConfigureAwait(true);
        }
        else if (store == "sqlite")
        {
            await File.WriteAllBytesAsync(address, [], TestApi.Cancellation).ConfigureAwait(true);
            await File.WriteAllTextAsync(fixture.PathName, settings + $"\nDB_CONNECTION=sqlite\nDB_DATABASE={address}", TestApi.Cancellation).ConfigureAwait(true);
        }
        else
        {
            var builder = new NpgsqlConnectionStringBuilder(address);
            var lines = string.Join('\n',
                $"DB_HOST={builder.Host}",
                $"DB_PORT={builder.Port.ToString(CultureInfo.InvariantCulture)}",
                $"DB_DATABASE={builder.Database}",
                $"DB_USERNAME={builder.Username}",
                $"DB_PASSWORD={builder.Password}");
            await File.WriteAllTextAsync(fixture.PathName, settings + "\n" + lines, TestApi.Cancellation).ConfigureAwait(true);
        }
        return SettingsStore.Load(fixture.PathName);
    }

    private static async Task ClearRedisAsync(ConnectionMultiplexer connection, SettingsStore config)
    {
        var prefix = HttpCacheKeys.Prefix(config.Get<AppOptions>());
        var server = connection.GetServers()[0];
        await foreach (var key in server.KeysAsync(pattern: "framework:*:" + prefix + "*").ConfigureAwait(true))
            await connection.GetDatabase().KeyDeleteAsync(key).ConfigureAwait(true);
    }

    private static async Task ClearPostgresAsync(string prefix, NpgsqlDataSource source)
    {
        using var command = source.CreateCommand(
            "DELETE FROM framework.cache_entries WHERE scope = $1 OR scope = $2");
        command.Parameters.AddWithValue(prefix + "limit");
        command.Parameters.AddWithValue(prefix + "claim");
        await command.ExecuteNonQueryAsync(TestApi.Cancellation).ConfigureAwait(true);
    }
}
