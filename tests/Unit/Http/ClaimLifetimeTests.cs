using Larasharp.Framework.Http;
using Larasharp.Framework.Http.Idempotency;
using Larasharp.Tests.Support.Http;
using Microsoft.Extensions.Options;
using Xunit;

namespace Larasharp.Tests.Unit.Http;

public sealed class ClaimLifetimeTests
{
    [Fact]
    public async Task ReleasedClaimPassesToWaiterAndRejectsStaleWrites()
    {
        var store = new IdempotencyStore(new ManualTime(), Options.Create(new HttpOptions()));
        var token = TestApi.Cancellation;
        var old = Assert.IsType<IdempotencyStore.Owner>(await store.ClaimAsync("key", "body", token));
        var waiting = store.ClaimAsync("key", "body", token);
        await store.ReleaseAsync(old);
        var next = Assert.IsType<IdempotencyStore.Owner>(await waiting.ConfigureAwait(true));
        Assert.NotEqual(old.Token, next.Token);

        await store.ReleaseAsync(old);
        await store.CompleteAsync(old, new StoredResponse(500, null, null, []));
        await store.CompleteAsync(next, new StoredResponse(201, null, null, []));
        var replay = Assert.IsType<IdempotencyStore.Replay>(await store.ClaimAsync("key", "body", token));
        Assert.Equal(201, replay.Response.Status);
    }

    [Fact]
    public async Task KeyExpiresBeforeNextSweepAndCanBeReleasedTwice()
    {
        var time = new ManualTime();
        var lifetime = TimeSpan.FromSeconds(10);
        var store = new IdempotencyStore(time, Options.Create(new HttpOptions { IdempotencyLifetime = lifetime }));
        var token = TestApi.Cancellation;
        var first = Assert.IsType<IdempotencyStore.Owner>(await store.ClaimAsync("key", "first", token));
        await store.CompleteAsync(first, new StoredResponse(201, null, null, []));
        time.Advance(lifetime);
        var next = Assert.IsType<IdempotencyStore.Owner>(await store.ClaimAsync("key", "next", token));
        await store.ReleaseAsync(next);
        await store.ReleaseAsync(next);
        await store.CompleteAsync(next, new StoredResponse(500, null, null, []));
        Assert.IsType<IdempotencyStore.Owner>(await store.ClaimAsync("key", "last", token));
    }

    [Fact]
    public async Task ExpiredEntryEvictionWakesWaitingDuplicate()
    {
        var time = new ManualTime();
        var store = new IdempotencyStore(time, Options.Create(new HttpOptions
        {
            IdempotencyLifetime = TimeSpan.FromMinutes(1),
            IdempotencyWait = TimeSpan.FromMinutes(5),
        }));
        var token = TestApi.Cancellation;

        var owner = Assert.IsType<IdempotencyStore.Owner>(await store.ClaimAsync("evict-key", "body", token));
        var waiting = store.ClaimAsync("evict-key", "body", token);
        Assert.False(waiting.IsCompleted);

        store.Abandon(owner);
        time.Advance(TimeSpan.FromMinutes(1));
        _ = Assert.IsType<IdempotencyStore.Owner>(await store.ClaimAsync("other-key", "body", token));

        var next = Assert.IsType<IdempotencyStore.Owner>(await waiting.WaitAsync(TimeSpan.FromSeconds(2), token));
        Assert.NotEqual(owner.Token, next.Token);
    }
}
