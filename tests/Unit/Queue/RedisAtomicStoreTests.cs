using Larasharp.Framework.Queue.Locks;
using Larasharp.Framework.Support;
using StackExchange.Redis;
using System.Reflection;
using Xunit;

namespace Larasharp.Tests.Unit.Queue;

public class RedisAtomicStoreTests : DispatchProxy
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private readonly List<Expiration?> stringSetExpiries = [];
    private readonly List<long> incrementWindowsMs = [];

    [Fact]
    public async Task ClampsSubMillisecondTtlAndWindowToAtLeastOneMillisecond()
    {
        var clock = new Clock();
        clock.Freeze(new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero));
        var database = Create<IDatabase, RedisAtomicStoreTests>();
        var recorder = (RedisAtomicStoreTests)(object)database;
        var store = new RedisAtomicStore(database, clock);

        Assert.True(await store.LockAsync("lock-key", "owner-1", TimeSpan.FromTicks(1), Token));
        await store.SetAsync("set-key", 42, TimeSpan.FromTicks(500), Token);
        var count1 = await store.IncrementAsync("inc-sub", TimeSpan.FromTicks(1), Token);
        var count2 = await store.IncrementAsync("inc-frac", TimeSpan.FromMilliseconds(1.2), Token);

        Expiration oneMs = TimeSpan.FromMilliseconds(1);
        Assert.Equal([oneMs, oneMs], recorder.stringSetExpiries);
        Assert.Equal([1L, 2L], recorder.incrementWindowsMs);
        Assert.Equal(1, count1.Value);
        Assert.Equal(1, count2.Value);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task RejectsNonPositiveTtlAndWindow(int seconds)
    {
        var clock = new Clock();
        var database = Create<IDatabase, RedisAtomicStoreTests>();
        var recorder = (RedisAtomicStoreTests)(object)database;
        var store = new RedisAtomicStore(database, clock);
        var duration = TimeSpan.FromSeconds(seconds);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>("ttl", () => store.LockAsync("lock-key", "owner-1", duration, Token));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>("ttl", () => store.SetAsync("set-key", 42, duration, Token));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>("window", () => store.IncrementAsync("inc-key", duration, Token));
        Assert.Empty(recorder.stringSetExpiries);
        Assert.Empty(recorder.incrementWindowsMs);
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        if (targetMethod?.Name == nameof(IDatabase.StringSetAsync) && args is not null)
        {
            var expiry = args.Select(arg => arg switch
            {
                TimeSpan span => (Expiration?)span,
                Expiration exp => exp,
                _ => null,
            }).FirstOrDefault(exp => exp is not null);
            stringSetExpiries.Add(expiry);
            return Task.FromResult(true);
        }
        if (targetMethod?.Name == nameof(IDatabase.ScriptEvaluateAsync) && args is not null)
        {
            var values = args.OfType<RedisValue[]>().First();
            incrementWindowsMs.Add((long)values[0]);
            RedisResult[] result = [RedisResult.Create(1L), RedisResult.Create((long)values[0])];
            return Task.FromResult(RedisResult.Create(result));
        }
        throw new NotSupportedException($"Unexpected IDatabase call: {targetMethod?.Name}");
    }
}
