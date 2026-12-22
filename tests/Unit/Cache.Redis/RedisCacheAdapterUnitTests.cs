using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Larasharp.Framework.Cache;
using Larasharp.Framework.Cache.Contracts;
using Larasharp.Framework.Cache.Drivers;
using StackExchange.Redis;
using Xunit;

namespace Larasharp.Tests.Unit.Cache.Redis;

public sealed class RedisCacheAdapterUnitTests
{
    [Fact]
    public async Task ServiceProviderValidatesDbIndexAndHonorsConfiguredDatabaseOnMultiplexer()
    {
        Assert.Throws<ArgumentNullException>(() => new RedisCacheServiceProvider().Register(null!));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RedisCacheServiceProvider(-2));

        var missingServices = new ServiceCollection();
        new RedisCacheServiceProvider().Register(missingServices);
        await using (var missingProvider = missingServices.BuildServiceProvider())
        {
            Assert.Throws<InvalidOperationException>(() => missingProvider.GetRequiredKeyedService<ICacheDriver>("redis"));
        }

        var (db, _) = CreateDatabaseStub();
        var (defaultMux, defaultMuxStub) = CreateMultiplexerStub(db);
        var defaultServices = new ServiceCollection();
        defaultServices.AddSingleton(defaultMux);
        new RedisCacheServiceProvider().Register(defaultServices);
        await using (var provider = defaultServices.BuildServiceProvider())
        {
            Assert.IsType<RedisCache>(provider.GetRequiredKeyedService<ICacheDriver>("redis"));
            Assert.Equal([-1], defaultMuxStub.RequestedDatabases);
        }

        var (numberedMux, numberedMuxStub) = CreateMultiplexerStub(db);
        var numberedServices = new ServiceCollection();
        numberedServices.AddSingleton(numberedMux);
        new RedisCacheServiceProvider(database: 7).Register(numberedServices);
        await using var numberedProvider = numberedServices.BuildServiceProvider();
        Assert.IsType<RedisCache>(numberedProvider.GetRequiredKeyedService<ICacheDriver>("redis"));
        Assert.Equal([7], numberedMuxStub.RequestedDatabases);
    }

    [Fact]
    [SuppressMessage("Security", "CA5350:Do Not Use Weak Cryptographic Algorithms", Justification = "Verifies Redis EVALSHA SHA-1 digest matches fallback script.")]
    public async Task FallsBackFromEvalShaToEvalOnNoScriptAndPropagatesNonNoScriptErrors()
    {
        var (db, stub) = CreateDatabaseStub();
        stub.ThrowNoScriptOnce = true;
        stub.NextResult = RedisResult.Create((RedisValue)"cached-value");

        var cache = new RedisCache(db);
        var result = await cache.ExecuteAsync(new CacheOperation("data:billing", "k1", "get", "", 1000, 2000));

        Assert.Equal("cached-value", result);
        Assert.Equal(1, stub.EvalShaCalls);
        Assert.Equal(1, stub.EvalCalls);
        Assert.NotNull(stub.LastHash);
        Assert.NotNull(stub.LastScript);
        Assert.Equal(20, stub.LastHash.Length);
        Assert.Equal(SHA1.HashData(Encoding.UTF8.GetBytes(stub.LastScript)), stub.LastHash);

#pragma warning disable CS0618
        stub.ForcedError = new RedisServerException("ERR syntax error");
#pragma warning restore CS0618
        var error = await Assert.ThrowsAsync<RedisServerException>(() =>
            cache.ExecuteAsync(new CacheOperation("data:billing", "k1", "get", "", 1000, 2000)));
        Assert.Equal("ERR syntax error", error.Message);
        Assert.Equal(1, stub.EvalCalls);
    }

    [Fact]
    public async Task Preserves64BitIntegersFormatsClusterHashTagsAndUsesUnlinkOnClear()
    {
        var (db, stub) = CreateDatabaseStub();
        stub.ThrowNoScriptOnce = true;
        var cache = new RedisCache(db);

        const string largePositive = "9007199254740995";
        const string largeNegative = "-9007199254740995";
        stub.NextResult = RedisResult.Create((RedisValue)largePositive);

        var incremented = await cache.ExecuteAsync(new CacheOperation("data:metrics", "counter", "increment", largePositive, 100, 500));
        Assert.Equal(largePositive, incremented);
        Assert.NotNull(stub.LastScript);
        Assert.Contains("redis.call('UNLINK', data, times)", stub.LastScript, StringComparison.Ordinal);
        Assert.Contains("redis.call('HINCRBY', data, key, value)", stub.LastScript, StringComparison.Ordinal);
        Assert.Equal(["framework:{data:metrics}:values", "framework:{data:metrics}:expiry"], stub.LastKeys);
        Assert.Equal(["counter", "increment", largePositive, "100", "500", "data"], stub.LastValues);

        stub.NextResult = RedisResult.Create((RedisValue)largeNegative);
        var decremented = await cache.ExecuteAsync(new CacheOperation("data:metrics", "counter", "increment", largeNegative, 100, 500));
        Assert.Equal(largeNegative, decremented);
        Assert.Equal(largeNegative, stub.LastValues[2]);

        stub.NextResult = RedisResult.Create(RedisValue.Null);
        Assert.Null(await cache.ExecuteAsync(new CacheOperation("data:metrics", "", "clear", "", 100, 100)));
        Assert.Equal(["framework:{data:metrics}:values", "framework:{data:metrics}:expiry"], stub.LastKeys);
        Assert.Equal("clear", stub.LastValues[1]);
        Assert.Equal("data", stub.LastValues[5]);

        stub.NextResult = RedisResult.Create((RedisValue)"owner-1");
        Assert.Equal("owner-1", await cache.ExecuteAsync(new CacheOperation("locks:metrics", "job-1", "add", "owner-1", 100, 500)));
        Assert.Equal(["framework:{locks:metrics}:values", "framework:{locks:metrics}:expiry"], stub.LastKeys);
        Assert.Equal("lease", stub.LastValues[5]);
        Assert.Equal("owner-1", await cache.ExecuteAsync(new CacheOperation("locks:metrics", "job-1", "release", "owner-1", 100, 500)));
    }

    [Theory]
    [InlineData("data:app", "release")]
    [InlineData("data:app", "unknown")]
    [InlineData("locks:app", "put")]
    [InlineData("locks:app", "get")]
    [InlineData("locks:app", "forget")]
    [InlineData("locks:app", "increment")]
    [InlineData("locks:app", "clear")]
    public async Task RejectsNullOperationAndDisallowedVerbsBeforeTouchingRedis(string scope, string verb)
    {
        var (db, stub) = CreateDatabaseStub();
        var cache = new RedisCache(db);

        await Assert.ThrowsAsync<ArgumentNullException>(() => cache.ExecuteAsync(null!));
        await Assert.ThrowsAsync<ArgumentException>(() => cache.ExecuteAsync(new CacheOperation(scope, "k", verb, "", 1, 2)));
        Assert.Equal(0, stub.EvalShaCalls);
        Assert.Equal(0, stub.EvalCalls);
    }

    private static (IDatabase Database, DatabaseStub Stub) CreateDatabaseStub()
    {
        var proxy = DispatchProxy.Create<IDatabase, DatabaseStub>();
        return (proxy, (DatabaseStub)(object)proxy);
    }

    private static (IConnectionMultiplexer Multiplexer, MultiplexerStub Stub) CreateMultiplexerStub(IDatabase database)
    {
        var proxy = DispatchProxy.Create<IConnectionMultiplexer, MultiplexerStub>();
        var stub = (MultiplexerStub)(object)proxy;
        stub.Database = database;
        return (proxy, stub);
    }

    [SuppressMessage("Performance", "CA1812:Avoid uninstantiated internal classes", Justification = "Instantiated dynamically by DispatchProxy.Create.")]
    [SuppressMessage("Performance", "CA1852:Seal internal types", Justification = "DispatchProxy requires a non-sealed proxy base class.")]
    private class MultiplexerStub : DispatchProxy
    {
        public IDatabase Database { get; set; } = null!;
        public List<int> RequestedDatabases { get; } = [];

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name == nameof(IConnectionMultiplexer.GetDatabase) && args is [int dbIndex, ..])
            {
                RequestedDatabases.Add(dbIndex);
                return Database;
            }
            throw new NotSupportedException($"Unexpected IConnectionMultiplexer call: {targetMethod?.Name}");
        }
    }

    [SuppressMessage("Performance", "CA1812:Avoid uninstantiated internal classes", Justification = "Instantiated dynamically by DispatchProxy.Create.")]
    [SuppressMessage("Performance", "CA1852:Seal internal types", Justification = "DispatchProxy requires a non-sealed proxy base class.")]
    private class DatabaseStub : DispatchProxy
    {
        public int EvalShaCalls { get; private set; }
        public int EvalCalls { get; private set; }
        public bool ThrowNoScriptOnce { get; set; }
        public Exception? ForcedError { get; set; }
        public RedisResult NextResult { get; set; } = RedisResult.Create(RedisValue.Null);
        public byte[]? LastHash { get; private set; }
        public string? LastScript { get; private set; }
        public string[] LastKeys { get; private set; } = [];
        public string[] LastValues { get; private set; } = [];

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name != nameof(IDatabase.ScriptEvaluateAsync) || args is null)
                throw new NotSupportedException($"Unexpected IDatabase call: {targetMethod?.Name}");

            LastKeys = [.. args.OfType<RedisKey[]>().First().Select(static k => k.ToString())];
            LastValues = [.. args.OfType<RedisValue[]>().First().Select(static v => v.ToString())];

            if (args[0] is byte[] hash)
            {
                EvalShaCalls++;
                LastHash = hash;
                if (ForcedError is not null)
                    return Task.FromException<RedisResult>(ForcedError);
                if (ThrowNoScriptOnce)
                {
                    ThrowNoScriptOnce = false;
#pragma warning disable CS0618
                    return Task.FromException<RedisResult>(new RedisServerException("NOSCRIPT No matching script. Please use EVAL."));
#pragma warning restore CS0618
                }
                return Task.FromResult(NextResult);
            }

            if (args[0] is string script)
            {
                EvalCalls++;
                LastScript = script;
                return Task.FromResult(NextResult);
            }

            throw new NotSupportedException("Unexpected ScriptEvaluateAsync overload.");
        }
    }
}
