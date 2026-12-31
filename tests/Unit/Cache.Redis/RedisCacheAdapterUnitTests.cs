using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Larasharp.Framework.Cache;
using Larasharp.Framework.Cache.Contracts;
using Larasharp.Framework.Cache.Drivers;
using Larasharp.Framework.Redis;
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
            var providerCache = Assert.IsType<RedisCache>(provider.GetRequiredKeyedService<ICacheDriver>("redis"));
            Assert.Empty(defaultMuxStub.RequestedDatabases);
            await providerCache.ExecuteAsync(new("data:test", "key", CacheVerb.Get), TestContext.Current.CancellationToken);
            Assert.Equal([-1], defaultMuxStub.RequestedDatabases);
        }

        var (numberedMux, numberedMuxStub) = CreateMultiplexerStub(db);
        var numberedServices = new ServiceCollection();
        numberedServices.AddSingleton(numberedMux);
        new RedisCacheServiceProvider(database: 7).Register(numberedServices);
        await using var numberedProvider = numberedServices.BuildServiceProvider();
        var numberedProviderCache = Assert.IsType<RedisCache>(numberedProvider.GetRequiredKeyedService<ICacheDriver>("redis"));
        Assert.Empty(numberedMuxStub.RequestedDatabases);
        await numberedProviderCache.ExecuteAsync(new("data:test", "key", CacheVerb.Get), TestContext.Current.CancellationToken);
        Assert.Equal([7], numberedMuxStub.RequestedDatabases);
    }

    [Fact]
    [SuppressMessage("Security", "CA5350:Do Not Use Weak Cryptographic Algorithms", Justification = "Verifies Redis EVALSHA SHA-1 digest matches fallback script.")]
    public async Task FallsBackFromEvalShaToEvalOnNoScriptAndPropagatesNonNoScriptErrors()
    {
        var (db, stub) = CreateDatabaseStub();
        stub.ThrowNoScriptOnce = true;
        stub.NextResult = RedisResult.Create(new RedisValue[] { "cached-value", 400 });

        var cache = new RedisCache(db);
        var result = await cache.ExecuteAsync(new CacheOperation("data:billing", "k1", CacheVerb.Get, "", TimeSpan.FromMilliseconds(1000)), TestContext.Current.CancellationToken);

        Assert.Equal("cached-value", result?.Value);
        Assert.Equal(1, stub.EvalShaCalls);
        Assert.Equal(1, stub.EvalCalls);
        Assert.NotNull(stub.LastHash);
        Assert.NotNull(stub.LastScript);
        Assert.Equal(20, stub.LastHash.Length);
        Assert.Equal(SHA1.HashData(Encoding.UTF8.GetBytes(stub.LastScript)), stub.LastHash);

        stub.ForcedError = new RedisServerException(RedisErrorKind.UnknownError, CommandFlags.None, "ERR syntax error");
        var error = await Assert.ThrowsAsync<RedisServerException>(() =>
            cache.ExecuteAsync(new CacheOperation("data:billing", "k1", CacheVerb.Get, "", TimeSpan.FromMilliseconds(1000)), TestContext.Current.CancellationToken));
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
        stub.NextResult = RedisResult.Create(new RedisValue[] { largePositive, 400 });

        var incremented = await cache.ExecuteAsync(new CacheOperation("data:metrics", "counter", CacheVerb.Increment, largePositive, TimeSpan.FromMilliseconds(400)), TestContext.Current.CancellationToken);
        Assert.Equal(largePositive, incremented?.Value);
        Assert.NotNull(stub.LastScript);
        Assert.Contains("redis.call('UNLINK', data)", stub.LastScript, StringComparison.Ordinal);
        Assert.Contains("redis.call('HINCRBY', data, key, value)", stub.LastScript, StringComparison.Ordinal);
        Assert.Equal(["framework:{data:metrics}"], stub.LastKeys);
        Assert.Equal(["counter", "increment", largePositive, "400", "", "data"], stub.LastValues);

        stub.NextResult = RedisResult.Create(new RedisValue[] { largeNegative, 400 });
        var decremented = await cache.ExecuteAsync(new CacheOperation("data:metrics", "counter", CacheVerb.Increment, largeNegative, TimeSpan.FromMilliseconds(400)), TestContext.Current.CancellationToken);
        Assert.Equal(largeNegative, decremented?.Value);
        Assert.Equal(largeNegative, stub.LastValues[2]);

        stub.NextResult = RedisResult.Create(RedisValue.Null);
        Assert.Null(await cache.ExecuteAsync(new CacheOperation("data:metrics", "", CacheVerb.Clear, ""), TestContext.Current.CancellationToken));
        Assert.Equal(["framework:{data:metrics}"], stub.LastKeys);
        Assert.Equal("clear", stub.LastValues[1]);
        Assert.Equal("data", stub.LastValues[5]);

        stub.NextResult = RedisResult.Create(new RedisValue[] { "owner-1", 400 });
        Assert.Equal("owner-1", (await cache.ExecuteAsync(new CacheOperation("locks:metrics", "job-1", CacheVerb.Add, "owner-1", TimeSpan.FromMilliseconds(400)), TestContext.Current.CancellationToken))?.Value);
        Assert.Equal(["framework:13:locks:metrics:job-1"], stub.LastKeys);
        Assert.Equal("lease", stub.LastValues[5]);
        Assert.Equal("owner-1", (await cache.ExecuteAsync(new CacheOperation("locks:metrics", "job-1", CacheVerb.Release, "owner-1", TimeSpan.FromMilliseconds(400), Expected: "owner-1"), TestContext.Current.CancellationToken))?.Value);
    }

    [Theory]
    [InlineData("data:app", (CacheVerb)999)]
    [InlineData("locks:app", CacheVerb.Clear)]
    [InlineData("claims:app", CacheVerb.Clear)]
    public async Task RejectsNullOperationAndDisallowedVerbsBeforeTouchingRedis(string scope, CacheVerb verb)
    {
        var (db, stub) = CreateDatabaseStub();
        var cache = new RedisCache(db);

        await Assert.ThrowsAsync<ArgumentNullException>(() => cache.ExecuteAsync(null!, TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<ArgumentException>(() => cache.ExecuteAsync(new CacheOperation(scope, "k", verb), TestContext.Current.CancellationToken));
        Assert.Equal(0, stub.EvalShaCalls);
        Assert.Equal(0, stub.EvalCalls);
    }

    [Fact]
    public void IsUnavailableRecognizesConnectionTimeoutAndIoExceptions()
    {
        var (db, _) = CreateDatabaseStub();
        var cache = new RedisCache(db);

        Assert.True(cache.IsUnavailable(new RedisConnectionException(ConnectionFailureType.SocketFailure, CommandFlags.None, "dropped", null, CommandStatus.Unknown)));
        Assert.True(cache.IsUnavailable(new RedisTimeoutException(CommandFlags.None, "timed out", CommandStatus.WaitingToBeSent)));
        Assert.True(cache.IsUnavailable(new TimeoutException("timed out")));
        Assert.True(cache.IsUnavailable(new IOException("network error")));
        Assert.False(cache.IsUnavailable(new InvalidOperationException("bug")));
    }

    [Fact]
    public async Task RedisOperationsCeilsSubMillisecondLifetimeToOneMillisecond()
    {
        var (db, stub) = CreateDatabaseStub();
        stub.NextResult = RedisResult.Create(new RedisValue[] { "v", 1 });

        await RedisOperations.ExecuteAsync(db, "data:ttl", "k1", "put", "v", TimeSpan.FromTicks(1));
        Assert.Equal("1", stub.LastValues[3]);

        await RedisOperations.ExecuteAsync(db, "data:ttl", "k2", "put", "v", TimeSpan.FromMilliseconds(1.2));
        Assert.Equal("2", stub.LastValues[3]);

        await RedisOperations.ExecuteAsync(db, "data:ttl", "k3", "put", "v", TimeSpan.Zero);
        Assert.Equal("0", stub.LastValues[3]);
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
                    return Task.FromException<RedisResult>(new RedisServerException(RedisErrorKind.NoScript, CommandFlags.None, "NOSCRIPT No matching script. Please use EVAL."));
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
