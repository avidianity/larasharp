using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Bootstrap.Http;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Database;
using Larasharp.Framework.Http.Contracts;
using Larasharp.Framework.Redis;
using Larasharp.Framework.Http.Middleware;
using Larasharp.Framework.Http.RateLimiting;
using Larasharp.Framework.Http.Idempotency;
using Larasharp.Framework.Support;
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
public sealed class SharedHttpTests
{
    private const string Path = "/v1/test-widgets";
    private const string Body = """{"name":"Bolt","quantity":5}""";

    [Theory]
    [InlineData("redis")]
    [InlineData("database")]
    public Task ReplayedFailuresKeepRetryAfter(string store) => WithHostsAsync(store, ReplayChecks.CheckRetryAsync);

    [Theory]
    [InlineData("redis")]
    [InlineData("database")]
    public Task PendingClaimsSurviveWaiterTimeouts(string store) => WithHostsAsync(store, ReplayChecks.CheckPendingAsync);

    [Theory]
    [InlineData("redis")]
    [InlineData("database")]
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

    [Theory]
    [InlineData("redis")]
    [InlineData("database")]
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

    [Theory]
    [InlineData("redis")]
    [InlineData("database")]
    public Task ReleasedOwnerCannotOverwriteNewClaim(string store) => WithHostsAsync(store, async (first, second) =>
    {
        var left = first.Service<IdempotencyStore>();
        var right = second.Service<IdempotencyStore>();
        var token = TestApi.Cancellation;
        var original = Assert.IsType<IdempotencyOwner>(await left.ClaimAsync("order", "first", token).ConfigureAwait(true));
        await left.AbandonAsync(original).ConfigureAwait(true);
        Assert.True(await RemainingTtlAsync(store, first, original.Key).ConfigureAwait(true) > TimeSpan.Zero);
        await left.ReleaseAsync(original).ConfigureAwait(true);
        var current = Assert.IsType<IdempotencyOwner>(await right.ClaimAsync("order", "second", token).ConfigureAwait(true));
        Assert.True(await RemainingTtlAsync(store, first, current.Key).ConfigureAwait(true) > TimeSpan.Zero);
        await left.AbandonAsync(original).ConfigureAwait(true);
        await left.CompleteAsync(original, new StoredResponse(200, null, null, ReadOnlyMemory<byte>.Empty)).ConfigureAwait(true);
        await left.ReleaseAsync(original).ConfigureAwait(true);
        Assert.IsType<IdempotencyMismatch>(await left.ClaimAsync("order", "first", token).ConfigureAwait(true));
        await right.ReleaseAsync(current).ConfigureAwait(true);
    });

    [Theory]
    [InlineData("redis")]
    [InlineData("database")]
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

    [Fact]
    public async Task PostgresStoresResetExpiredWindowsAndReclaimExpiredClaims()
    {
        var connection = Environment.GetEnvironmentVariable("DRIVER_POSTGRES");
        Assert.SkipWhen(string.IsNullOrEmpty(connection), "Requires disposable PostgreSQL");
        var central = new CentralPostgres(connection);
        await using var centralLifetime = central.ConfigureAwait(true);
        var clock = new Clock();
        clock.Freeze(new DateTimeOffset(2031, 6, 1, 0, 0, 0, TimeSpan.Zero));
        var postgres = new HttpPostgres(central.Files, $"http:test:{Guid.NewGuid():N}:");
        var throttle = new PostgresThrottleStore(postgres, clock);
        var claims = new PostgresIdempotencyClaimStore(postgres, clock, TimeSpan.FromMinutes(1));
        var token = TestApi.Cancellation;
        try
        {
            var first = await throttle.IncrementAsync("api", "caller", TimeSpan.FromSeconds(10), token).ConfigureAwait(true);
            var second = await throttle.IncrementAsync("api", "caller", TimeSpan.FromSeconds(10), token).ConfigureAwait(true);
            Assert.Equal(1, first.Count);
            Assert.Equal(2, second.Count);
            Assert.Equal(first.ResetAt, second.ResetAt);
            clock.Advance(TimeSpan.FromSeconds(10));
            await throttle.DecrementAsync("api", "caller", token).ConfigureAwait(true);
            var reset = await throttle.IncrementAsync("api", "caller", TimeSpan.FromSeconds(10), token).ConfigureAwait(true);
            Assert.Equal(1, reset.Count);

            var owner = Assert.IsType<IdempotencyOwner>(await claims.ClaimAsync("job", "fp-1", token).ConfigureAwait(true));
            clock.Advance(TimeSpan.FromMinutes(1));
            var reclaimed = Assert.IsType<IdempotencyOwner>(await claims.ClaimAsync("job", "fp-2", token).ConfigureAwait(true));
            Assert.NotEqual(owner.Token, reclaimed.Token);
            await claims.ReleaseAsync(reclaimed).ConfigureAwait(true);
        }
        finally
        {
            await ClearPostgresAsync(postgres, central.Source).ConfigureAwait(true);
        }
    }

    [Fact]
    public async Task HttpPostgresInitializeIsSafeUnderConcurrentColdStart()
    {
        var connection = Environment.GetEnvironmentVariable("DRIVER_POSTGRES");
        Assert.SkipWhen(string.IsNullOrEmpty(connection), "Requires disposable PostgreSQL");
        var token = TestApi.Cancellation;
        await TemplateDatabase.RunFreshAsync(connection!, async database =>
        {
            var central = new CentralPostgres(database);
            await using (central.ConfigureAwait(true))
            {
                await Task.WhenAll(Enumerable.Range(0, 8)
                    .Select(_ => new HttpPostgres(central.Files, "http:cold:").EnsureSchemaAsync(token))).ConfigureAwait(true);
            }
        }, token).ConfigureAwait(true);
    }

    [Fact]
    public async Task PostgresStoresKeepWhatTheyWroteWhenTheCallerRollsBack()
    {
        var connection = Environment.GetEnvironmentVariable("DRIVER_POSTGRES");
        Assert.SkipWhen(string.IsNullOrEmpty(connection), "Requires disposable PostgreSQL");
        var token = TestApi.Cancellation;
        var central = new CentralPostgres(connection!);
        await using var centralLifetime = central.ConfigureAwait(true);
        var postgres = new HttpPostgres(central.Files, $"http:test:{Guid.NewGuid():N}:");
        var throttle = new PostgresThrottleStore(postgres, TimeProvider.System);
        await Assert.ThrowsAsync<InvalidOperationException>(() => central.Databases.CentralConnection().TransactionAsync<bool>(async _ =>
        {
            await throttle.IncrementAsync("api", "caller", TimeSpan.FromMinutes(1), token).ConfigureAwait(false);
            throw new InvalidOperationException("roll back");
        }, cancellationToken: token)).ConfigureAwait(true);

        var next = await throttle.IncrementAsync("api", "caller", TimeSpan.FromMinutes(1), token).ConfigureAwait(true);
        Assert.Equal(2, next.Count);
        await ClearPostgresAsync(postgres, central.Source).ConfigureAwait(true);
    }

    private static async Task<TimeSpan> RemainingTtlAsync(string store, WebApplication host, string key)
    {
        if (store == "redis")
        {
            var ttl = await host.Service<HttpRedis>().Database.KeyTimeToLiveAsync(key).ConfigureAwait(true);
            Assert.NotNull(ttl);
            return ttl.Value;
        }
        var postgres = host.Service<HttpPostgres>();
        using var command = host.Service<NpgsqlDataSource>().CreateCommand(
            "SELECT expires FROM framework.cache_entries WHERE scope = $1 AND key = $2");
        command.Parameters.AddWithValue(postgres.ClaimScope);
        command.Parameters.AddWithValue(key);
        var expires = (long)(await command.ExecuteScalarAsync(TestApi.Cancellation).ConfigureAwait(true))!;
        return DateTimeOffset.FromUnixTimeMilliseconds(expires) - host.Service<TimeProvider>().GetUtcNow();
    }

    private static async Task WithHostsAsync(string store, Func<WebApplication, WebApplication, Task> test)
    {
        var envKey = store == "redis" ? "DRIVER_REDIS" : "DRIVER_POSTGRES";
        var address = Environment.GetEnvironmentVariable(envKey);
        Assert.SkipWhen(string.IsNullOrEmpty(address), $"Requires disposable {store}");
        using var fixture = new Fixture();
        var config = await LoadStoreConfigAsync(fixture, store, address!).ConfigureAwait(true);
        var setup = Widgets.Setup(options => options.RateLimits["sign-in"] = 1, services =>
        {
            services.AddSingleton(config);
            if (store == "redis")
                new RedisServiceProvider(config).Register(services);
            else
                new DatabaseServiceProvider(config).Register(services);
                new PostgresDatabaseServiceProvider().Register(services);
            new BootstrapServiceProvider(config).Register(services);
        });
        var first = TestApi.Create(setup);
        await using (first.ConfigureAwait(true))
        {
            var second = TestApi.Create(setup);
            await using (second.ConfigureAwait(true))
            {
                try
                {
                    await test(first, second).ConfigureAwait(true);
                }
                finally
                {
                    if (store == "redis")
                        await ClearRedisAsync(first.Service<ConnectionMultiplexer>(), config).ConfigureAwait(true);
                    else
                        await ClearPostgresAsync(first.Service<HttpPostgres>(), first.Service<NpgsqlDataSource>()).ConfigureAwait(true);
                }
            }
        }
    }

    private static async Task<ApplicationOptions> LoadStoreConfigAsync(Fixture fixture, string store, string address)
    {
        var name = Guid.NewGuid().ToString("N");
        var settings = (await File.ReadAllTextAsync(fixture.PathName, TestApi.Cancellation).ConfigureAwait(true))
            .Replace("APP_NAME=" + fixture.Config.App.Name, "APP_NAME=" + name, StringComparison.Ordinal)
            .Replace("CACHE_STORE=array", "CACHE_STORE=" + store, StringComparison.Ordinal);
        if (store == "redis")
        {
            await File.WriteAllTextAsync(fixture.PathName, settings + "\nREDIS_CONNECTION=" + address, TestApi.Cancellation).ConfigureAwait(true);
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
        return ApplicationOptions.Load(fixture.PathName);
    }

    private static async Task ClearRedisAsync(ConnectionMultiplexer connection, ApplicationOptions config)
    {
        var redis = HttpRedis.Create(config, connection);
        var server = connection.GetServers()[0];
        await foreach (var key in server.KeysAsync(pattern: redis.Prefix + "*").ConfigureAwait(true))
            await redis.Database.KeyDeleteAsync(key).ConfigureAwait(true);
    }

    private static async Task ClearPostgresAsync(HttpPostgres postgres, NpgsqlDataSource source)
    {
        using var command = source.CreateCommand(
            "DELETE FROM framework.cache_entries WHERE scope = $1 OR scope = $2");
        command.Parameters.AddWithValue(postgres.LimitScope);
        command.Parameters.AddWithValue(postgres.ClaimScope);
        await command.ExecuteNonQueryAsync(TestApi.Cancellation).ConfigureAwait(true);
    }
}
