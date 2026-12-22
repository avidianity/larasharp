using Larasharp.Framework.Queue;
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
    private int calls;
    private long? forcedTtlMs;
    private bool returnNullScript;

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

    [Fact]
    public async Task LazyFactoryDefersResolutionAndValidatesNulls()
    {
        Assert.Throws<ArgumentNullException>(() => new RedisAtomicStore((IDatabase)null!));
        Assert.Throws<ArgumentNullException>(() => new RedisAtomicStore((Func<IDatabase>)null!));

        var database = Create<IDatabase, RedisAtomicStoreTests>();
        var factoryCalls = 0;
        var store = new RedisAtomicStore(() =>
        {
            factoryCalls++;
            return database;
        });

        Assert.Equal(0, factoryCalls);
        Assert.Equal(7L, await store.GetAsync("counter", Token));
        Assert.Equal(1, factoryCalls);
    }

    [Theory]
    [InlineData(-1L)]
    [InlineData(-2L)]
    public async Task ClampsNegativeTtlFromIncrementLuaToZero(long returnedTtl)
    {
        var now = new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
        var clock = new Clock();
        clock.Freeze(now);
        var database = Create<IDatabase, RedisAtomicStoreTests>();
        var recorder = (RedisAtomicStoreTests)(object)database;
        recorder.forcedTtlMs = returnedTtl;
        var store = new RedisAtomicStore(database, clock);

        var count = await store.IncrementAsync("key", TimeSpan.FromSeconds(10), Token);

        Assert.Equal(1L, count.Value);
        Assert.Equal(now, count.ResetAt);
        Assert.Contains("ttl < 0", QueueLua.Text("increment.lua"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task HonoursPreCancelledTokenBeforeCallingRedis()
    {
        var clock = new Clock();
        var database = Create<IDatabase, RedisAtomicStoreTests>();
        var recorder = (RedisAtomicStoreTests)(object)database;
        var store = new RedisAtomicStore(database, clock);
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAsync<OperationCanceledException>(() => store.LockAsync("k", "o", TimeSpan.FromSeconds(5), cts.Token));
        await Assert.ThrowsAsync<OperationCanceledException>(() => store.UnlockAsync("k", "o", cts.Token));
        await Assert.ThrowsAsync<OperationCanceledException>(() => store.IncrementAsync("k", TimeSpan.FromSeconds(5), cts.Token));
        await Assert.ThrowsAsync<OperationCanceledException>(() => store.ForgetAsync("k", cts.Token));
        await Assert.ThrowsAsync<OperationCanceledException>(() => store.SetAsync("k", 1, TimeSpan.FromSeconds(5), cts.Token));
        await Assert.ThrowsAsync<OperationCanceledException>(() => store.GetAsync("k", cts.Token));
        await Assert.ThrowsAsync<OperationCanceledException>(() => store.ReadCountAsync("k", cts.Token));
        Assert.Equal(0, recorder.calls);
    }

    [Fact]
    public async Task ReadCountReturnsValueAndExpiryOrNullWhenMissing()
    {
        var now = new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
        var clock = new Clock();
        clock.Freeze(now);
        var database = Create<IDatabase, RedisAtomicStoreTests>();
        var recorder = (RedisAtomicStoreTests)(object)database;
        var store = new RedisAtomicStore(database, clock);

        recorder.forcedTtlMs = 2500;
        var present = await store.ReadCountAsync("throttle:k", Token);
        Assert.NotNull(present);
        Assert.Equal(1L, present.Value);
        Assert.Equal(now.AddMilliseconds(2500), present.ResetAt);

        recorder.returnNullScript = true;
        Assert.Null(await store.ReadCountAsync("throttle:missing", Token));
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        calls++;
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
        if (targetMethod?.Name == nameof(IDatabase.StringGetAsync))
            return Task.FromResult((RedisValue)7L);
        if (targetMethod?.Name == nameof(IDatabase.ScriptEvaluateAsync) && args is not null)
        {
            if (returnNullScript)
                return Task.FromResult(RedisResult.Create(RedisValue.Null));
            var values = args.OfType<RedisValue[]>().FirstOrDefault();
            var ttl = forcedTtlMs ?? (values is { Length: > 0 } ? (long)values[0] : 0L);
            if (values is { Length: > 0 })
                incrementWindowsMs.Add((long)values[0]);
            RedisResult[] result = [RedisResult.Create(1L), RedisResult.Create(ttl)];
            return Task.FromResult(RedisResult.Create(result));
        }
        throw new NotSupportedException($"Unexpected IDatabase call: {targetMethod?.Name}");
    }
}
