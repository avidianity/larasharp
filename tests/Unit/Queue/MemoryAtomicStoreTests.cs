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
}
