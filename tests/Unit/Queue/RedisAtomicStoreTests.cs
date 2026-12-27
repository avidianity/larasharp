using Larasharp.Framework.Redis;
using Larasharp.Framework.Support;
using StackExchange.Redis;
using System.Reflection;
using Xunit;

namespace Larasharp.Tests.Unit.Queue;

public class RedisAtomicStoreTests : DispatchProxy
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private readonly List<long> stringSetExpiries = [];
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
        var store = new RedisScriptStore(() => database, clock, "test");

        Assert.True(await store.LockAsync("lock-key", "owner-1", TimeSpan.FromTicks(1), Token));
        await store.SetAsync("set-key", 42, TimeSpan.FromTicks(500), Token);
        var count1 = await store.IncrementAsync("inc-sub", TimeSpan.FromTicks(1), Token);
        var count2 = await store.IncrementAsync("inc-frac", TimeSpan.FromMilliseconds(1.2), Token);

        const long oneMs = 1;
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
        var store = new RedisScriptStore(() => database, clock, "test");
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
        Assert.Throws<ArgumentNullException>(() => new RedisScriptStore(null!, TimeProvider.System, "test"));

        var database = Create<IDatabase, RedisAtomicStoreTests>();
        var factoryCalls = 0;
        var store = new RedisScriptStore(() =>
        {
            factoryCalls++;
            return database;
        }, TimeProvider.System, "test");

        Assert.Equal(0, factoryCalls);
        Assert.Equal(1L, await store.GetAsync("counter", Token));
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
        var store = new RedisScriptStore(() => database, clock, "test");

        var count = await store.IncrementAsync("key", TimeSpan.FromSeconds(10), Token);

        Assert.Equal(1L, count.Value);
        Assert.Equal(now, count.ResetAt);
    }

    [Fact]
    public async Task HonoursPreCancelledTokenBeforeCallingRedis()
    {
        var clock = new Clock();
        var database = Create<IDatabase, RedisAtomicStoreTests>();
        var recorder = (RedisAtomicStoreTests)(object)database;
        var store = new RedisScriptStore(() => database, clock, "test");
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
        var store = new RedisScriptStore(() => database, clock, "test");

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
        if (targetMethod?.Name == nameof(IDatabase.ScriptEvaluateAsync) && args is not null)
        {
            if (returnNullScript)
                return Task.FromResult(RedisResult.Create(RedisValue.Null));
            var values = args.OfType<RedisValue[]>().Single();
            var ttl = forcedTtlMs ?? (values[3].ToString().Length > 0 ? (long)values[3] : 0L);
            if (values[1] == "increment")
                incrementWindowsMs.Add(ttl);
            else
                stringSetExpiries.Add(ttl);
            RedisResult[] result = [RedisResult.Create(1L), RedisResult.Create(ttl)];
            return Task.FromResult(RedisResult.Create(result));
        }
        throw new NotSupportedException($"Unexpected IDatabase call: {targetMethod?.Name}");
    }
}
