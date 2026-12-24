using Larasharp.Framework.Http;
using Larasharp.Framework.Http.Contracts;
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
        var old = Assert.IsType<IdempotencyOwner>(await store.ClaimAsync("key", "body", token));
        var waiting = store.ClaimAsync("key", "body", token);
        await store.ReleaseAsync(old);
        var next = Assert.IsType<IdempotencyOwner>(await waiting.ConfigureAwait(true));
        Assert.NotEqual(old.Token, next.Token);

        await store.ReleaseAsync(old);
        await store.CompleteAsync(old, new StoredResponse(500, null, null, ReadOnlyMemory<byte>.Empty));
        await store.CompleteAsync(next, new StoredResponse(201, null, null, ReadOnlyMemory<byte>.Empty));
        var replay = Assert.IsType<IdempotencyReplay>(await store.ClaimAsync("key", "body", token));
        Assert.Equal(201, replay.Response.Status);
    }

    [Fact]
    public async Task KeyExpiresBeforeNextSweepAndCanBeReleasedTwice()
    {
        var time = new ManualTime();
        var lifetime = TimeSpan.FromSeconds(10);
        var store = new IdempotencyStore(time, Options.Create(new HttpOptions { IdempotencyLifetime = lifetime }));
        var token = TestApi.Cancellation;
        var first = Assert.IsType<IdempotencyOwner>(await store.ClaimAsync("key", "first", token));
        await store.CompleteAsync(first, new StoredResponse(201, null, null, ReadOnlyMemory<byte>.Empty));
        time.Advance(lifetime);
        var next = Assert.IsType<IdempotencyOwner>(await store.ClaimAsync("key", "next", token));
        await store.ReleaseAsync(next);
        await store.ReleaseAsync(next);
        await store.CompleteAsync(next, new StoredResponse(500, null, null, ReadOnlyMemory<byte>.Empty));
        Assert.IsType<IdempotencyOwner>(await store.ClaimAsync("key", "last", token));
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

        var owner = Assert.IsType<IdempotencyOwner>(await store.ClaimAsync("evict-key", "body", token));
        var waiting = store.ClaimAsync("evict-key", "body", token);
        Assert.False(waiting.IsCompleted);

        await store.AbandonAsync(owner);
        time.Advance(TimeSpan.FromMinutes(1));
        _ = Assert.IsType<IdempotencyOwner>(await store.ClaimAsync("other-key", "body", token));

        var next = Assert.IsType<IdempotencyOwner>(await waiting.WaitAsync(TimeSpan.FromSeconds(60), token));
        Assert.NotEqual(owner.Token, next.Token);
    }

    [Fact]
    public async Task CustomClaimStoreReceivesAbandonAndSwallowsCleanupFailureOnCancellation()
    {
        var custom = new FailingAbandonStore();
        var store = new IdempotencyStore(new ManualTime(), Options.Create(new HttpOptions()), custom);
        Assert.Equal(0, store.TrackedCount);
        var owner = Assert.IsType<IdempotencyOwner>(await store.ClaimAsync("custom", "fp", TestApi.Cancellation));
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            IdempotentResponse.RunAsync(new DefaultHttpContext(), _ => throw new OperationCanceledException(), store, owner));
        Assert.Equal(1, custom.AbandonCalls);
    }

    private sealed class FailingAbandonStore : IIdempotencyClaimStore
    {
        public int AbandonCalls { get; private set; }

        public Task<IdempotencyClaim> ClaimAsync(string key, string fingerprint, CancellationToken cancellationToken) =>
            Task.FromResult<IdempotencyClaim>(new IdempotencyOwner(key, fingerprint, Guid.NewGuid()));

        public Task CompleteAsync(IdempotencyOwner owner, StoredResponse response) => Task.CompletedTask;

        public Task AbandonAsync(IdempotencyOwner owner)
        {
            AbandonCalls++;
            throw new IOException("backing store unreachable");
        }

        public Task ReleaseAsync(IdempotencyOwner owner) => Task.CompletedTask;
    }
}
