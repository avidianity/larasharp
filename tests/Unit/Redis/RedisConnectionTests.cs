using Larasharp.Framework.Redis;
using StackExchange.Redis;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Xunit;

namespace Larasharp.Tests.Unit.Redis;

public sealed class RedisConnectionTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public void ValidatesConstructorArgumentsAndAppliesPrefix()
    {
        var host = new InMemoryRedisHost();
        var mux = host.CreateMultiplexer();

        Assert.Throws<ArgumentException>(() => new RedisConnection(" ", mux));
        Assert.Throws<ArgumentNullException>(() => new RedisConnection("default", null!));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RedisConnection("default", mux, database: -2));
        Assert.Throws<ArgumentNullException>(() => new RedisConnection("default", mux, keyPrefix: null!));

        host.DefaultDatabase = 4;
        var raw = new RedisConnection("raw", mux);
        Assert.Equal("raw", raw.Name);
        Assert.Equal("", raw.KeyPrefix);
        Assert.Equal(4, raw.Database.Database);
        Assert.Equal(-1, host.RequestedDatabases[^1]);

        var prefixed = new RedisConnection("prefixed", mux, database: 2, keyPrefix: "app:");
        Assert.Equal("prefixed", prefixed.Name);
        Assert.Equal("app:", prefixed.KeyPrefix);
    }

    [Fact]
    public async Task ExecutesStringJsonMGetMSetAndKeyLifecycleCommands()
    {
        var host = new InMemoryRedisHost();
        var redis = new RedisConnection("default", host.CreateMultiplexer(), keyPrefix: "app:");

        Assert.True(await redis.PingAsync(Token).ConfigureAwait(true) >= TimeSpan.Zero);
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync().ConfigureAwait(true);
        await Assert.ThrowsAsync<OperationCanceledException>(() => redis.PingAsync(cancelled.Token)).ConfigureAwait(true);

        Assert.Null(await redis.GetAsync("missing").ConfigureAwait(true));
        Assert.Null(await redis.GetJsonAsync<SampleItem>("missing").ConfigureAwait(true));
        Assert.True(await redis.SetAsync("k1", "v1", TimeSpan.FromMinutes(1)).ConfigureAwait(true));
        Assert.False(await redis.SetAsync("k1", "v2", onlyIfAbsent: true).ConfigureAwait(true));
        Assert.Equal("v1", await redis.GetAsync("k1").ConfigureAwait(true));
        Assert.True(await redis.ExistsAsync("k1").ConfigureAwait(true));
        Assert.True(await redis.ExpireAsync("k1", TimeSpan.FromSeconds(45)).ConfigureAwait(true));
        Assert.Equal(TimeSpan.FromSeconds(45), await redis.TimeToLiveAsync("k1").ConfigureAwait(true));
        Assert.True(await redis.PersistAsync("k1").ConfigureAwait(true));
        Assert.Null(await redis.TimeToLiveAsync("k1").ConfigureAwait(true));

        var jsonOptions = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        var item = new SampleItem(42, "ada");
        Assert.True(await redis.SetJsonAsync("item", item, TimeSpan.FromMinutes(2), options: jsonOptions).ConfigureAwait(true));
        Assert.Equal(item, await redis.GetJsonAsync<SampleItem>("item", jsonOptions).ConfigureAwait(true));

        var typeInfo = (JsonTypeInfo<SampleItem>)JsonSerializerOptions.Default.GetTypeInfo<SampleItem>();
        Assert.Null(await redis.GetJsonAsync("missing-ti", typeInfo).ConfigureAwait(true));
        Assert.True(await redis.SetJsonAsync("item-ti", item, typeInfo, TimeSpan.FromMinutes(2)).ConfigureAwait(true));
        Assert.Equal(item, await redis.GetJsonAsync("item-ti", typeInfo).ConfigureAwait(true));
        await Assert.ThrowsAsync<ArgumentNullException>(() => redis.GetJsonAsync("item-ti", (JsonTypeInfo<SampleItem>)null!)).ConfigureAwait(true);
        await Assert.ThrowsAsync<ArgumentNullException>(() => redis.SetJsonAsync("item-ti", item, (JsonTypeInfo<SampleItem>)null!)).ConfigureAwait(true);

        // MSet / MSetNX / MGet with deduplication and empty short-circuits
        Assert.True(await redis.MSetAsync(new Dictionary<string, string>()).ConfigureAwait(true));
        Assert.Empty(await redis.MGetAsync([]).ConfigureAwait(true));
        Assert.True(await redis.MSetAsync(new Dictionary<string, string> { ["a"] = "1", ["b"] = "2" }).ConfigureAwait(true));
        Assert.False(await redis.MSetAsync(new Dictionary<string, string> { ["b"] = "9", ["c"] = "3" }, onlyIfAbsent: true).ConfigureAwait(true));
        Assert.True(await redis.MSetAsync(new Dictionary<string, string> { ["c"] = "3" }, onlyIfAbsent: true).ConfigureAwait(true));

        var batch = await redis.MGetAsync(["a", "b", "missing", "a"]).ConfigureAwait(true);
        Assert.Equal(3, batch.Count);
        Assert.Equal("1", batch["a"]);
        Assert.Equal("2", batch["b"]);
        Assert.Null(batch["missing"]);

        Assert.Equal(5, await redis.IncrementAsync("counter", 5).ConfigureAwait(true));
        Assert.Equal(3, await redis.DecrementAsync("counter", 2).ConfigureAwait(true));
        Assert.True(await redis.DeleteAsync("k1").ConfigureAwait(true));
        Assert.Equal(0, await redis.DeleteManyAsync([]).ConfigureAwait(true));
        Assert.Equal(3, await redis.DeleteManyAsync(["a", "b", "c", "a"]).ConfigureAwait(true));
    }

    [Fact]
    public async Task ExecutesHashListAndSetCommands()
    {
        var host = new InMemoryRedisHost();
        var redis = new RedisConnection("default", host.CreateMultiplexer(), keyPrefix: "ds:");

        Assert.True(await redis.HashSetAsync("h1", "f1", "v1").ConfigureAwait(true));
        Assert.True(await redis.HashSetAsync("h1", "f2", "v2").ConfigureAwait(true));
        Assert.Equal("v1", await redis.HashGetAsync("h1", "f1").ConfigureAwait(true));
        Assert.Null(await redis.HashGetAsync("h1", "missing").ConfigureAwait(true));
        var all = await redis.HashGetAllAsync("h1").ConfigureAwait(true);
        Assert.Equal(2, all.Count);
        Assert.Equal("v2", all["f2"]);
        Assert.True(await redis.HashDeleteAsync("h1", "f1").ConfigureAwait(true));

        Assert.Equal(1, await redis.ListPushLeftAsync("l1", "first").ConfigureAwait(true));
        Assert.Equal(2, await redis.ListPushRightAsync("l1", "second").ConfigureAwait(true));
        Assert.Equal(["first", "second"], await redis.ListRangeAsync("l1").ConfigureAwait(true));
        Assert.Equal("first", await redis.ListPopLeftAsync("l1").ConfigureAwait(true));
        Assert.Equal("second", await redis.ListPopRightAsync("l1").ConfigureAwait(true));
        Assert.Null(await redis.ListPopLeftAsync("l1").ConfigureAwait(true));
        Assert.Null(await redis.ListPopRightAsync("l1").ConfigureAwait(true));

        Assert.True(await redis.SetAddAsync("s1", "m1").ConfigureAwait(true));
        Assert.True(await redis.SetAddAsync("s1", "m2").ConfigureAwait(true));
        Assert.True(await redis.SetContainsAsync("s1", "m1").ConfigureAwait(true));
        Assert.Equal(2, (await redis.SetMembersAsync("s1").ConfigureAwait(true)).Count);
        Assert.True(await redis.SetRemoveAsync("s1", "m1").ConfigureAwait(true));
        Assert.False(await redis.SetContainsAsync("s1", "m1").ConfigureAwait(true));
    }

    [Fact]
    public async Task ExecutesLuaScriptsPipeliningAndTransactions()
    {
        var host = new InMemoryRedisHost
        {
            OnEvaluate = (_, keys, values) => RedisResult.Create((RedisValue)$"{keys[0]}:{values[0]}"),
            OnEvaluateSha = (_, keys, values) => RedisResult.Create((RedisValue)$"{keys[0]}#{values[0]}"),
        };
        var redis = new RedisConnection("default", host.CreateMultiplexer(), keyPrefix: "lua:");

        var evalResult = await redis.EvaluateAsync("return 1", ["k1"], [42]).ConfigureAwait(true);
        Assert.Equal("lua:k1:42", evalResult.ToString());

        const string validSha = "0123456789abcdef0123456789abcdef01234567";
        var shaResult = await redis.EvaluateShaAsync(validSha, ["k2"], ["arg"]).ConfigureAwait(true);
        Assert.Equal("lua:k2#arg", shaResult.ToString());
        Assert.Single(host.EvalShaHashes);
        Assert.Equal(20, host.EvalShaHashes[0].Length);

        Task<bool> pipeSet = null!;
        redis.Pipeline(batch => pipeSet = batch.StringSetAsync("p1", "ok"));
        Assert.True(host.BatchExecuted);
        Assert.True(await pipeSet.ConfigureAwait(true));
        Assert.Equal("ok", await redis.GetAsync("p1").ConfigureAwait(true));

        var asyncPipe = await redis.PipelineAsync(async batch =>
        {
            var set = batch.StringSetAsync("p2", "v2");
            var get = batch.StringGetAsync("p2");
            await set.ConfigureAwait(false);
            return (await get.ConfigureAwait(false)).ToString();
        }).ConfigureAwait(true);
        Assert.Equal("v2", asyncPipe);

        host.TransactionResult = true;
        Assert.True(await redis.TransactionAsync(tx => _ = tx.StringSetAsync("t1", "committed")).ConfigureAwait(true));
        host.TransactionResult = false;
        Assert.False(await redis.TransactionAsync(tx => _ = tx.StringSetAsync("t2", "aborted")).ConfigureAwait(true));
    }

    [Fact]
    public async Task ValidatesNullWhitespaceAndRangeArguments()
    {
        var host = new InMemoryRedisHost();
        var redis = new RedisConnection("default", host.CreateMultiplexer());

        await Assert.ThrowsAsync<ArgumentException>(() => redis.GetAsync(" ")).ConfigureAwait(true);
        await Assert.ThrowsAsync<ArgumentException>(() => redis.SetAsync(" ", "v")).ConfigureAwait(true);
        await Assert.ThrowsAsync<ArgumentNullException>(() => redis.SetAsync("k", null!)).ConfigureAwait(true);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => redis.SetAsync("k", "v", TimeSpan.Zero)).ConfigureAwait(true);
        await Assert.ThrowsAsync<ArgumentException>(() => redis.SetJsonAsync(" ", new SampleItem(1, "x"))).ConfigureAwait(true);
        await Assert.ThrowsAsync<ArgumentNullException>(() => redis.MGetAsync(null!)).ConfigureAwait(true);
        await Assert.ThrowsAsync<ArgumentException>(() => redis.MGetAsync(["ok", " "])).ConfigureAwait(true);
        await Assert.ThrowsAsync<ArgumentNullException>(() => redis.MSetAsync(null!)).ConfigureAwait(true);
        await Assert.ThrowsAsync<ArgumentException>(() => redis.MSetAsync(new Dictionary<string, string> { [" "] = "v" })).ConfigureAwait(true);
        await Assert.ThrowsAsync<ArgumentNullException>(() => redis.MSetAsync(new Dictionary<string, string> { ["k"] = null! })).ConfigureAwait(true);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => redis.ExpireAsync("k", TimeSpan.Zero)).ConfigureAwait(true);
        await Assert.ThrowsAsync<ArgumentException>(() => redis.HashSetAsync("k", " ", "v")).ConfigureAwait(true);
        await Assert.ThrowsAsync<ArgumentNullException>(() => redis.HashSetAsync("k", "f", null!)).ConfigureAwait(true);
        await Assert.ThrowsAsync<ArgumentException>(() => redis.EvaluateAsync(" ", [], [])).ConfigureAwait(true);
        await Assert.ThrowsAsync<ArgumentNullException>(() => redis.EvaluateAsync("return 1", null!, [])).ConfigureAwait(true);
        await Assert.ThrowsAsync<ArgumentNullException>(() => redis.EvaluateAsync("return 1", [], null!)).ConfigureAwait(true);
        await Assert.ThrowsAsync<ArgumentException>(() => redis.EvaluateAsync("return 1", ["ok", " "], [])).ConfigureAwait(true);
        await Assert.ThrowsAsync<ArgumentException>(() => redis.EvaluateShaAsync("short", [], [])).ConfigureAwait(true);
        await Assert.ThrowsAsync<ArgumentException>(() => redis.EvaluateShaAsync(new string('z', 40), [], [])).ConfigureAwait(true);
        await Assert.ThrowsAsync<ArgumentNullException>(() => redis.EvaluateShaAsync(new string('a', 40), [], null!)).ConfigureAwait(true);
        Assert.Throws<ArgumentNullException>(() => redis.Pipeline(null!));
        await Assert.ThrowsAsync<ArgumentNullException>(() => redis.PipelineAsync<int>(null!)).ConfigureAwait(true);
        await Assert.ThrowsAsync<ArgumentNullException>(() => redis.TransactionAsync(null!)).ConfigureAwait(true);
    }

    private sealed record SampleItem(int Id, string Name);
}
