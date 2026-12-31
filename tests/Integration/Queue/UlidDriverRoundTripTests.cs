using Larasharp.Framework.Cache;
using Larasharp.Framework.Cache.Drivers;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Workers;
using Larasharp.Framework.Support;
using Larasharp.Tests.Support.Database;
using Larasharp.Tests.Support.Queue;
using StackExchange.Redis;
using Xunit;

namespace Larasharp.Tests.Integration.Queue;

[Trait("Category", "Integration")]
public sealed class UlidDriverRoundTripTests
{
    public static bool DatabaseEnabled => Environment.GetEnvironmentVariable("DRIVER_POSTGRES") != null;
    public static bool RedisEnabled => Environment.GetEnvironmentVariable("DRIVER_REDIS") != null;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact(Skip = "Requires disposable service", SkipUnless = nameof(DatabaseEnabled))]
    public Task PostgresCacheRoundTripsUlidPayload() => TemplateDatabase.RunAsync(
        Environment.GetEnvironmentVariable("DRIVER_POSTGRES")!,
        async database =>
        {
            var central = new CentralPostgres(database);
            await using (central.ConfigureAwait(true))
            {
                var backend = new DatabaseCache(central.Files);
                await backend.InitializeAsync(Token).ConfigureAwait(true);
                var store = new CacheStore(backend, "ulid-pg", () => DateTimeOffset.UtcNow);
                var payload = new UlidCachePayload(Ulid.New(), Ulid.New());
                await store.PutAsync("order", payload, TimeSpan.FromMinutes(5)).ConfigureAwait(true);
                Assert.Equal(payload, await store.GetAsync<UlidCachePayload>("order").ConfigureAwait(true));
            }
        },
        Token);

    [Fact(Skip = "Requires disposable service", SkipUnless = nameof(RedisEnabled))]
    public async Task RedisCacheRoundTripsUlidPayload()
    {
        using var mux = await ConnectionMultiplexer.ConnectAsync(Environment.GetEnvironmentVariable("DRIVER_REDIS")!).ConfigureAwait(true);
        var backend = new RedisCache(mux.GetDatabase());
        var store = new CacheStore(backend, $"ulid-redis-{Ulid.New()}", () => DateTimeOffset.UtcNow);
        var payload = new UlidCachePayload(Ulid.New(), null);
        await store.PutAsync("order", payload, TimeSpan.FromMinutes(5)).ConfigureAwait(true);
        Assert.Equal(payload, await store.GetAsync<UlidCachePayload>("order", cancellationToken: TestContext.Current.CancellationToken).ConfigureAwait(true));
        await store.ForgetAsync("order", TestContext.Current.CancellationToken).ConfigureAwait(true);
    }

    [Theory, MemberData(nameof(Harness.Durable), MemberType = typeof(Harness))]
    public Task DurableQueueDriversRoundTripUlidJobPayload(string driver) => Harness.QueueAsync(driver, async (harness, queue) =>
    {
        var orderId = Ulid.New();
        var batchId = Ulid.New();
        await queue.DispatchAsync(new UlidPayloadJob { OrderId = orderId, BatchId = batchId }, Token).ConfigureAwait(true);
        var worker = new Worker(queue, new WorkerOptions { Queues = ["default"] });
        Assert.Equal([JobOutcome.Succeeded], await Harness.StepsAsync(worker, 1).ConfigureAwait(true));
        Assert.Equal([$"{orderId}:{batchId}"], harness.Journal.Entries);
    });

    private sealed record UlidCachePayload(Ulid OrderId, Ulid? ParentId);

    private sealed class UlidPayloadJob : Job
    {
        public Ulid OrderId { get; init; }
        public Ulid? BatchId { get; init; }

        public override Task HandleAsync(JobContext context, CancellationToken cancellationToken)
        {
            context.Services!.GetRequiredService<Journal>().Add($"{OrderId}:{BatchId}");
            return Task.CompletedTask;
        }
    }
}
