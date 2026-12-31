using Larasharp.Framework.Redis;
using StackExchange.Redis;
using Xunit;

namespace Larasharp.Tests.Unit.Redis;

public sealed class RedisLimiterAndHashTagTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public void HashTagExtractsWrapsTagsAndValidatesClusterSafety()
    {
        Assert.Null(RedisHashTag.Extract("plain:key"));
        Assert.Null(RedisHashTag.Extract("empty:{}"));
        Assert.Null(RedisHashTag.Extract("unclosed:{tag"));
        Assert.Null(RedisHashTag.Extract("reversed:}tag{"));
        Assert.Equal("tenant-1", RedisHashTag.Extract("orders:{tenant-1}:list"));
        Assert.Equal("first", RedisHashTag.Extract("{first}:{second}"));

        Assert.Equal("{orders}", RedisHashTag.Wrap("orders"));
        Assert.Equal("{tenant}:orders", RedisHashTag.Tag("orders", "tenant"));
        Assert.Throws<ArgumentException>(() => RedisHashTag.Wrap("bad{tag}"));
        Assert.Throws<ArgumentException>(() => RedisHashTag.Tag("orders", "bad}tag"));

        Assert.True(RedisHashTag.ShareSameTag(["{t1}:a", "x:{t1}:b"]));
        Assert.False(RedisHashTag.ShareSameTag(["{t1}:a", "{t2}:b"]));
        Assert.False(RedisHashTag.ShareSameTag(["{t1}:a", "plain"]));
        Assert.False(RedisHashTag.ShareSameTag([]));
        Assert.Throws<ArgumentNullException>(() => RedisHashTag.ShareSameTag(null!));

        // Limiter key formatting preserves valid tags
        Assert.Equal("funnel:{jobs}", RedisHashTag.FormatLimiterKey("funnel", "jobs"));
        Assert.Equal("funnel:jobs:{tenant}", RedisHashTag.FormatLimiterKey("funnel", "jobs:{tenant}"));
    }

    [Theory]
    [InlineData("bad}key")]
    [InlineData("bad{key")]
    [InlineData("bad{}key")]
    [InlineData("{a}{b}")]
    [InlineData("{{nested}}")]
    public void HashTagRejectsMalformedLimiterBraces(string malformedKey) =>
        Assert.Throws<ArgumentException>(() => RedisHashTag.FormatLimiterKey("funnel", malformedKey));

    [Fact]
    public async Task FunnelRetriesAndSupportsThenAsync()
    {
        var attempts = 0;
        var host = new InMemoryRedisHost
        {
            OnEvaluate = (_, _, _) => RedisResult.Create(++attempts >= 2 ? 1 : 0),
        };
        var redis = new RedisConnection("default", host.CreateMultiplexer());

        // Validation guards
        Assert.Throws<ArgumentException>(() => redis.Funnel(" "));
        Assert.Throws<ArgumentException>(() => redis.Funnel("bad}key"));
        Assert.Throws<ArgumentOutOfRangeException>(() => redis.Funnel("api").Limit(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => redis.Funnel("api").ReleaseAfter(TimeSpan.Zero));
        Assert.Throws<ArgumentOutOfRangeException>(() => redis.Funnel("api").Block(TimeSpan.FromMilliseconds(-1)));
        Assert.Throws<ArgumentOutOfRangeException>(() => redis.Funnel("api").Block(TimeSpan.Zero, TimeSpan.Zero));
        await Assert.ThrowsAsync<ArgumentNullException>(() => redis.Funnel("api").RunAsync((Func<CancellationToken, Task>)null!, Token)).ConfigureAwait(true);
        await Assert.ThrowsAsync<ArgumentNullException>(() => redis.Funnel("api").RunAsync((Func<CancellationToken, Task<int>>)null!, Token)).ConfigureAwait(true);

        // Retries until second attempt succeeds and preserves explicit cluster tag
        var value = await redis.Funnel("api:{tenant}")
            .Limit(5)
            .ReleaseAfter(TimeSpan.FromSeconds(1))
            .Block(TimeSpan.FromSeconds(1), TimeSpan.FromMilliseconds(5))
            .RunAsync(_ => Task.FromResult("ok"), Token).ConfigureAwait(true);
        Assert.Equal("ok", value);
        Assert.Equal("funnel:api:{tenant}", host.LastEval[0].Key);

        // Non-generic RunAsync + Block without pollInterval + ThenAsync success and rejection callback
        var ran = false;
        await redis.Funnel("void").Block(TimeSpan.FromMilliseconds(5)).RunAsync(_ =>
        {
            ran = true;
            return Task.CompletedTask;
        }, Token).ConfigureAwait(true);
        Assert.True(ran);

        Assert.Equal("allowed", await redis.Funnel("ok-then")
            .ThenAsync(_ => Task.FromResult("allowed"), (_, _) => Task.FromResult("rejected"), Token).ConfigureAwait(true));
        var voidThenRan = false;
        await redis.Funnel("ok-then-void")
            .ThenAsync(_ => { voidThenRan = true; return Task.CompletedTask; }, (_, _) => Task.CompletedTask, Token).ConfigureAwait(true);
        Assert.True(voidThenRan);

        host.OnEvaluate = (_, _, _) => RedisResult.Create(0);

        var fallback = await redis.Funnel("blocked")
            .ThenAsync(_ => Task.FromResult("ran"), (_, _) => Task.FromResult("rejected"), Token).ConfigureAwait(true);
        Assert.Equal("rejected", fallback);

        var rejectedCalled = false;
        await redis.Funnel("blocked")
            .ThenAsync(_ => Task.CompletedTask, (_, _) =>
            {
                rejectedCalled = true;
                return Task.CompletedTask;
            }, Token).ConfigureAwait(true);
        Assert.True(rejectedCalled);

        await Assert.ThrowsAsync<TimeoutException>(() =>
            redis.Funnel("blocked").ThenAsync(_ => Task.FromResult(1), cancellationToken: Token)).ConfigureAwait(true);
        await Assert.ThrowsAsync<TimeoutException>(() =>
            redis.Funnel("blocked").ThenAsync(_ => Task.CompletedTask, cancellationToken: Token)).ConfigureAwait(true);
    }

    [Fact]
    public async Task FunnelReleasesSlotPreservesWorkErrorAndHandlesReleaseFailures()
    {
        var scripts = new List<string>();
        var failRelease = false;
        var host = new InMemoryRedisHost
        {
            OnEvaluate = (script, _, _) =>
            {
                scripts.Add(script);
                if (script.Contains("'ZREM'", StringComparison.Ordinal) && failRelease)
                    throw new IOException("release failed");
                return RedisResult.Create(1);
            },
        };
        var redis = new RedisConnection("default", host.CreateMultiplexer());

        Assert.Throws<ArgumentOutOfRangeException>(() => redis.Funnel("jobs").Limit(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => redis.Funnel("jobs").ReleaseAfter(TimeSpan.Zero));
        await Assert.ThrowsAsync<ArgumentNullException>(() => redis.Funnel("jobs").RunAsync((Func<CancellationToken, Task<int>>)null!, Token)).ConfigureAwait(true);

        // Normal run acquires and releases
        var result = await redis.Funnel("jobs").Limit(2).ReleaseAfter(TimeSpan.FromSeconds(5))
            .RunAsync(_ => Task.FromResult(99), Token).ConfigureAwait(true);
        Assert.Equal(99, result);
        Assert.Equal(2, scripts.Count);
        Assert.Contains("ZREM", scripts[1], StringComparison.Ordinal);

        // Work failure still releases slot and preserves work exception
        scripts.Clear();
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            redis.Funnel("jobs").RunAsync(_ => Task.FromException(new InvalidOperationException("work failed")), Token)).ConfigureAwait(true);
        Assert.Equal(2, scripts.Count);

        // Both work and release fail -> AggregateException containing both
        failRelease = true;
        var agg = await Assert.ThrowsAsync<AggregateException>(() =>
            redis.Funnel("jobs").RunAsync<int>(_ => Task.FromException<int>(new InvalidOperationException("work failed")), Token)).ConfigureAwait(true);
        Assert.Equal(2, agg.InnerExceptions.Count);
        Assert.IsType<InvalidOperationException>(agg.InnerExceptions[0]);
        Assert.IsType<IOException>(agg.InnerExceptions[1]);

        // Work succeeds but release fails -> release exception propagates
        await Assert.ThrowsAsync<IOException>(() =>
            redis.Funnel("jobs").RunAsync(_ => Task.FromResult(1), Token)).ConfigureAwait(true);

        // EVALSHA runs first and caches scripts so EVAL only executes once per script on NOSCRIPT.
        var shaHost = new InMemoryRedisHost { OnEvaluate = (_, _, _) => RedisResult.Create(1) };
        var shaRedis = new RedisConnection("sha", shaHost.CreateMultiplexer());
        for (var i = 0; i < 3; i++)
            await shaRedis.Funnel("t").RunAsync(_ => Task.CompletedTask, Token).ConfigureAwait(true);
        Assert.Equal(6, shaHost.EvalShaHashes.Count);
        Assert.Equal(2, shaHost.EvalScripts.Count);
    }

    [Fact]
    public async Task ThenAsyncPropagatesWorkTimeoutExceptionWithoutCallingOnRejected()
    {
        var host = new InMemoryRedisHost { OnEvaluate = (_, _, _) => RedisResult.Create(1) };
        var redis = new RedisConnection("default", host.CreateMultiplexer());

        var rejectedCalled = false;
        var genericEx = await Assert.ThrowsAsync<TimeoutException>(() =>
            redis.Funnel("work-timeout-generic").ThenAsync<string>(
                _ => Task.FromException<string>(new TimeoutException("downstream timeout")),
                (_, _) =>
                {
                    rejectedCalled = true;
                    return Task.FromResult("rejected");
                },
                Token)).ConfigureAwait(true);
        Assert.Equal("downstream timeout", genericEx.Message);
        Assert.False(rejectedCalled);

        var syncGenericEx = await Assert.ThrowsAsync<TimeoutException>(() =>
            redis.Funnel("work-timeout-sync").ThenAsync<string>(
                _ => throw new TimeoutException("sync downstream timeout"),
                (_, _) =>
                {
                    rejectedCalled = true;
                    return Task.FromResult("rejected");
                },
                Token)).ConfigureAwait(true);
        Assert.Equal("sync downstream timeout", syncGenericEx.Message);
        Assert.False(rejectedCalled);

        var voidEx = await Assert.ThrowsAsync<TimeoutException>(() =>
            redis.Funnel("work-timeout-void").ThenAsync(
                _ => Task.FromException(new TimeoutException("void downstream timeout")),
                (_, _) =>
                {
                    rejectedCalled = true;
                    return Task.CompletedTask;
                },
                Token)).ConfigureAwait(true);
        Assert.Equal("void downstream timeout", voidEx.Message);
        Assert.False(rejectedCalled);

        // Lock-acquisition timeout still invokes onRejected.
        host.OnEvaluate = (_, _, _) => RedisResult.Create(0);
        var fallback = await redis.Funnel("acquire-timeout")
            .ThenAsync(_ => Task.FromResult("ran"), (_, _) => Task.FromResult("rejected"), Token).ConfigureAwait(true);
        Assert.Equal("rejected", fallback);

        await redis.Funnel("acquire-timeout-void")
            .ThenAsync(_ => Task.CompletedTask, (_, _) =>
            {
                rejectedCalled = true;
                return Task.CompletedTask;
            }, Token).ConfigureAwait(true);
        Assert.True(rejectedCalled);
    }
}
