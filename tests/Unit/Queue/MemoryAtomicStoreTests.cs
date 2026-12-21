using Larasharp.Framework.Queue.Locks;
using Larasharp.Framework.Support;
using Xunit;

namespace Larasharp.Tests.Unit.Queue;

public sealed class MemoryAtomicStoreTests
{
    [Fact]
    public async Task ExpiredOwnerCannotUnlockReplacement()
    {
        var clock = new Clock();
        clock.Freeze(DateTimeOffset.UnixEpoch);
        var store = new MemoryAtomicStore(clock);
        var token = TestContext.Current.CancellationToken;
        var ttl = TimeSpan.FromMinutes(1);
        Assert.True(await store.LockAsync("job", "first", ttl, token));
        Assert.False(await store.LockAsync("job", "second", ttl, token));
        clock.Advance(ttl);
        Assert.True(await store.LockAsync("job", "second", ttl, token));
        await store.UnlockAsync("job", "first", token);
        Assert.False(await store.LockAsync("job", "third", ttl, token));
        await store.UnlockAsync("job", "second", token);
        await store.UnlockAsync("job", "second", token);
        Assert.True(await store.LockAsync("job", "third", ttl, token));
    }

    [Fact]
    public async Task CounterUsesFixedWindowAndSupportsReset()
    {
        var clock = new Clock();
        clock.Freeze(DateTimeOffset.UnixEpoch);
        var store = new MemoryAtomicStore(clock);
        var token = TestContext.Current.CancellationToken;
        var window = TimeSpan.FromMinutes(1);
        var first = await store.IncrementAsync("hits", window, token);
        clock.Advance(window / 2);
        var next = await store.IncrementAsync("hits", window, token);
        Assert.Equal(2, next.Value);
        Assert.Equal(first.ResetAt, next.ResetAt);
        clock.Advance(window / 2);
        Assert.Null(await store.GetAsync("hits", token));
        Assert.Equal(1, (await store.IncrementAsync("hits", window, token)).Value);
        await store.SetAsync("hits", 12, window, token);
        Assert.Equal(12, await store.GetAsync("hits", token));
        await store.ForgetAsync("hits", token);
        Assert.Null(await store.GetAsync("hits", token));
    }

    [Fact]
    public async Task EvictsExpiredKeysOnReadUnlockAndPeriodicSweep()
    {
        var clock = new Clock();
        clock.Freeze(DateTimeOffset.UnixEpoch);
        var store = new MemoryAtomicStore(clock);
        var token = TestContext.Current.CancellationToken;
        var ttl = TimeSpan.FromSeconds(10);

        await store.SetAsync("ephemeral", 1, ttl, token);
        Assert.True(await store.LockAsync("stale-lock", "owner-a", ttl, token));
        Assert.Equal(2, store.Count);

        clock.Advance(ttl);
        Assert.Null(await store.GetAsync("ephemeral", token));
        Assert.Equal(1, store.Count);

        await store.UnlockAsync("stale-lock", "other-owner", token);
        Assert.Equal(0, store.Count);

        // Fill past the 64-entry sweep threshold with short-lived keys, expire them, then write one new key.
        for (var i = 0; i < 80; i++)
            await store.SetAsync($"k:{i}", i, ttl, token);
        Assert.Equal(80, store.Count);

        clock.Advance(ttl);
        await store.SetAsync("fresh", 99, ttl, token);
        Assert.Equal(1, store.Count);
        Assert.Equal(99, await store.GetAsync("fresh", token));
    }
}
