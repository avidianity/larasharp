using Larasharp.Framework.Bootstrap.Http;
using Larasharp.Framework.Cache;
using Larasharp.Framework.Cache.Contracts;
using Larasharp.Framework.Cache.Drivers;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Http;
using Larasharp.Framework.Http.Contracts;
using Larasharp.Framework.Http.Exceptions;
using Larasharp.Framework.Http.Idempotency;
using Larasharp.Framework.Http.RateLimiting;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Middleware;
using Larasharp.Framework.Queue.Workers;
using Larasharp.Tests.Support.Core;
using Larasharp.Tests.Support.Queue;
using Microsoft.Extensions.Options;
using System.Text;
using Xunit;

namespace Larasharp.Tests.Integration.Foundation;

/// <summary>Uses the same key in two isolation scopes on every shared driver.</summary>
[Trait("Category", "Integration")]
public sealed class IsolationDriverMatrixTests
{
    private const string First = "tenant-a";
    private const string Second = "tenant-b";
    private static readonly TimeSpan Ttl = TimeSpan.FromMinutes(5);

    private readonly SwitchedScope scope = new();

    public static TheoryData<string> Drivers => [Harness.Memory, Harness.Database, Harness.Redis];

    [Theory]
    [MemberData(nameof(Drivers))]
    public Task CacheValuesAndLocksStayInTheirScope(string driver) => Harness.RunAsync(driver, async harness =>
    {
        using var fixture = new Fixture();
        var backend = CreateCache(harness);
        using var disposable = backend as IDisposable;
        var config = await NamedAsync(fixture, harness.Schema).ConfigureAwait(true);
        var services = new ServiceCollection()
            .AddKeyedSingleton(config.Cache.Store, backend)
            .BuildServiceProvider();
        await using (services.ConfigureAwait(true))
        {
            var manager = new CacheManager(services, config, harness.Time, scope);
            var held = new List<IAsyncDisposable>();
            foreach (var current in new[] { null, First, Second })
            {
                scope.Current = current;
                Assert.Null(await manager.Store().GetAsync("profile:42").ConfigureAwait(true));
                await manager.Store().PutAsync("profile:42", current ?? "central", Ttl).ConfigureAwait(true);
                var acquired = await manager.Store().Lock("report", Ttl).AcquireAsync().ConfigureAwait(true);
                Assert.NotNull(acquired);
                held.Add(acquired);
                Assert.Equal(current ?? "central", await manager.Store().RememberAsync(
                    "remembered", Ttl, _ => Task.FromResult(current ?? "central"), Harness.Token).ConfigureAwait(true));
            }

            scope.Current = First;
            Assert.Null(await manager.Store().Lock("report", Ttl).AcquireAsync().ConfigureAwait(true));
            await manager.Store().ClearAsync().ConfigureAwait(true);
            Assert.Null(await manager.Store().GetAsync("profile:42").ConfigureAwait(true));
            scope.Current = Second;
            Assert.Equal(Second, await manager.Store().GetAsync("profile:42").ConfigureAwait(true));
            scope.Current = null;
            Assert.Equal("central", await manager.Store().GetAsync("profile:42").ConfigureAwait(true));
            foreach (var item in held)
                await item.DisposeAsync().ConfigureAwait(true);
        }
    });

    [Theory]
    [MemberData(nameof(Drivers))]
    public Task RateLimitsStayInTheirScope(string driver) => Harness.RunAsync(driver, async harness =>
    {
        var limiter = new RequestLimiter(harness.Time, CreateThrottle(harness), scope);
        foreach (var current in new[] { First, Second })
        {
            scope.Current = current;
            Assert.Equal(0, await limiter.HitAsync("api", "user:42", 1, Harness.Token).ConfigureAwait(true));
        }

        await Assert.ThrowsAsync<HttpException>(() => limiter.HitAsync("api", "user:42", 1, Harness.Token)).ConfigureAwait(true);
    });

    [Theory]
    [MemberData(nameof(Drivers))]
    public Task IdempotentResponsesStayInTheirScope(string driver) => Harness.RunAsync(driver, async harness =>
    {
        var store = new IdempotencyStore(harness.Time, Options.Create(new HttpOptions()), CreateClaims(harness), scope);
        foreach (var current in new[] { First, Second })
        {
            scope.Current = current;
            var owner = Assert.IsType<IdempotencyOwner>(await store.ClaimAsync("user:42\npay", "same", Harness.Token).ConfigureAwait(true));
            scope.Current = null;
            await store.CompleteAsync(owner, new StoredResponse(200, "text/plain", null, Encoding.UTF8.GetBytes(current))).ConfigureAwait(true);
        }

        foreach (var current in new[] { First, Second })
        {
            scope.Current = current;
            var replay = Assert.IsType<IdempotencyReplay>(await store.ClaimAsync("user:42\npay", "same", Harness.Token).ConfigureAwait(true));
            Assert.Equal(current, Encoding.UTF8.GetString(replay.Response.Body.Span));
        }
    });

    [Theory]
    [MemberData(nameof(Drivers))]
    public Task QueueLocksStayInTheirScope(string driver) => Harness.RunAsync(driver, async harness =>
    {
        harness.Register(typeof(IIsolationScope), scope);
        var queue = harness.Manager();
        var atomics = queue.Runtime.Atomics;
        var contexts = new Dictionary<string, JobContext>(StringComparer.Ordinal);
        foreach (var current in new[] { First, Second })
        {
            scope.Current = current;
            var payload = queue.Package(new UniqueReportJob(), queue.Connection("main"), null);
            Assert.True(await atomics.LockAsync(payload.Unique!.Key, payload.Unique.Owner, Ttl, Harness.Token).ConfigureAwait(true));
            contexts[current] = new JobContext(payload, "main", queue.Runtime, Harness.Token);
        }

        var entered = 0;
        await EnterAsync(First, () => EnterAsync(Second, () => Task.FromResult(entered++))).ConfigureAwait(true);
        Assert.Equal(1, entered);

        scope.Current = null;
        var first = contexts[First].Payload.Unique!;
        var second = contexts[Second].Payload.Unique!;
        await queue.UnlockAllAsync(Harness.Token, first).ConfigureAwait(true);
        Assert.True(await atomics.LockAsync(first.Key, "next", Ttl, Harness.Token).ConfigureAwait(true));
        Assert.False(await atomics.LockAsync(second.Key, "next", Ttl, Harness.Token).ConfigureAwait(true));

        Task EnterAsync(string current, Func<Task> inner)
        {
            scope.Current = current;
            var context = contexts[current];
            return new RateLimited("reports", 1, Ttl).HandleAsync(
                context, () => new WithoutOverlapping("reports").HandleAsync(context, inner));
        }
    });

    private static async Task<ApplicationOptions> NamedAsync(Fixture fixture, string name)
    {
        var settings = await File.ReadAllTextAsync(fixture.PathName, Harness.Token).ConfigureAwait(true);
        settings = settings.Replace("APP_NAME=" + fixture.Config.App.Name, "APP_NAME=" + name, StringComparison.Ordinal);
        await File.WriteAllTextAsync(fixture.PathName, settings, Harness.Token).ConfigureAwait(true);
        return ApplicationOptions.Load(fixture.PathName);
    }

    private static ICacheDriver CreateCache(Harness harness) => harness.Driver switch
    {
        Harness.Database => new PostgresCache(harness.DataSource!),
        Harness.Redis => new RedisCache(harness.RedisDatabase!),
        _ => new ArrayCache(harness.Time),
    };

    private static IThrottleStore? CreateThrottle(Harness harness) => harness.Driver switch
    {
        Harness.Database => new PostgresThrottleStore(new HttpPostgres(harness.DataSource!, "http:"), harness.Time),
        Harness.Redis => new RedisThrottleStore(new HttpRedis(harness.RedisDatabase!, harness.Schema + ":"), harness.Time),
        _ => null,
    };

    private static IIdempotencyClaimStore? CreateClaims(Harness harness) => harness.Driver switch
    {
        Harness.Database => new PostgresIdempotencyClaimStore(new HttpPostgres(harness.DataSource!, "http:"), harness.Time, Ttl),
        Harness.Redis => new RedisIdempotencyClaimStore(new HttpRedis(harness.RedisDatabase!, harness.Schema + ":"), Ttl),
        _ => null,
    };

    private sealed class SwitchedScope : IIsolationScope
    {
        public string? Current { get; set; }
    }

    internal sealed class UniqueReportJob : Job
    {
        protected internal override string UniqueId => "42";
        public override Task HandleAsync(JobContext context, CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
