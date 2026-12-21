using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Bootstrap.Http;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Http.Contracts;
using Larasharp.Framework.Redis;
using Larasharp.Framework.Http.Middleware;
using Larasharp.Framework.Http.Idempotency;
using Larasharp.Tests.Support.Core;
using Larasharp.Tests.Support.Http;
using System.Net;
using StackExchange.Redis;
using Xunit;

namespace Larasharp.Tests.Integration.Http;

[Trait("Category", "Integration")]
public sealed class SharedHttpTests
{
    private const string Path = "/v1/test-widgets";
    private const string Body = """{"name":"Bolt","quantity":5}""";

    [Fact]
    public Task ReplayedFailuresKeepRetryAfter() => WithHostsAsync(Unit.Http.ReplayTests.CheckRetryAsync);

    [Fact]
    public Task PendingClaimsSurviveWaiterTimeouts() => WithHostsAsync(Unit.Http.ReplayTests.CheckPendingAsync);

    [Fact]
    public Task ReplaysAcrossHosts() => WithHostsAsync(async (first, second) =>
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

    [Fact]
    public Task SharesNamedLimitsAcrossHosts() => WithHostsAsync(async (first, second) =>
    {
        using var left = await first.StartClientAsync().ConfigureAwait(true);
        using var right = await second.StartClientAsync().ConfigureAwait(true);
        using var allowed = await left.SendJsonAsync(HttpMethod.Post, "/v1/test-sign-ins").ConfigureAwait(true);
        using var refused = await right.SendJsonAsync(HttpMethod.Post, "/v1/test-sign-ins").ConfigureAwait(true);
        Assert.Equal(HttpStatusCode.NoContent, allowed.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
        Assert.Equal("0", refused.Headers.GetValues(ThrottleMiddleware.RemainingHeader).Single());
        Assert.InRange(refused.Headers.RetryAfter!.Delta!.Value.TotalSeconds, 1, 60);
        using var other = await right.GetPathAsync("/health").ConfigureAwait(true);
        Assert.Equal(HttpStatusCode.OK, other.StatusCode);
    });

    [Fact]
    public Task ReleasedOwnerCannotOverwriteNewClaim() => WithHostsAsync(async (first, second) =>
    {
        var left = first.Service<IdempotencyStore>();
        var right = second.Service<IdempotencyStore>();
        var token = TestApi.Cancellation;
        var original = Assert.IsType<IdempotencyOwner>(await left.ClaimAsync("order", "first", token).ConfigureAwait(true));
        await left.AbandonAsync(original).ConfigureAwait(true);
        var abandonedTtl = await first.Service<HttpRedis>().Database.KeyTimeToLiveAsync(original.Key).ConfigureAwait(true);
        Assert.NotNull(abandonedTtl);
        Assert.True(abandonedTtl.Value > TimeSpan.Zero);
        await left.ReleaseAsync(original).ConfigureAwait(true);
        var current = Assert.IsType<IdempotencyOwner>(await right.ClaimAsync("order", "second", token).ConfigureAwait(true));
        var ttl = await first.Service<HttpRedis>().Database.KeyTimeToLiveAsync(current.Key).ConfigureAwait(true);
        Assert.NotNull(ttl);
        Assert.True(ttl.Value > TimeSpan.Zero);
        await left.AbandonAsync(original).ConfigureAwait(true);
        await left.CompleteAsync(original, new StoredResponse(200, null, null, ReadOnlyMemory<byte>.Empty)).ConfigureAwait(true);
        await left.ReleaseAsync(original).ConfigureAwait(true);
        Assert.IsType<IdempotencyMismatch>(await left.ClaimAsync("order", "first", token).ConfigureAwait(true));
        await right.ReleaseAsync(current).ConfigureAwait(true);
    });

    private static async Task WithHostsAsync(Func<WebApplication, WebApplication, Task> test)
    {
        var address = Environment.GetEnvironmentVariable("DRIVER_REDIS");
        Assert.SkipWhen(string.IsNullOrEmpty(address), "Requires disposable Redis");
        using var fixture = new Fixture();
        var name = Guid.NewGuid().ToString("N");
        var settings = (await File.ReadAllTextAsync(fixture.PathName, TestApi.Cancellation).ConfigureAwait(true))
            .Replace("APP_NAME=" + fixture.Config.App.Name, "APP_NAME=" + name, StringComparison.Ordinal)
            .Replace("CACHE_STORE=array", "CACHE_STORE=redis", StringComparison.Ordinal);
        await File.WriteAllTextAsync(fixture.PathName, settings + "\nREDIS_CONNECTION=" + address, TestApi.Cancellation).ConfigureAwait(true);
        var config = ApplicationOptions.Load(fixture.PathName);
        var setup = Widgets.Setup(options => options.RateLimits["sign-in"] = 1, services =>
        {
            services.AddSingleton(config);
            new RedisServiceProvider(config).Register(services);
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
                    await ClearAsync(first.Service<ConnectionMultiplexer>(), config).ConfigureAwait(true);
                }
            }
        }
    }

    private static async Task ClearAsync(ConnectionMultiplexer connection, ApplicationOptions config)
    {
        var redis = HttpRedis.Create(config, connection);
        var server = connection.GetServers()[0];
        await foreach (var key in server.KeysAsync(pattern: redis.Prefix + "*").ConfigureAwait(true))
            await redis.Database.KeyDeleteAsync(key).ConfigureAwait(true);
    }
}
