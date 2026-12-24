using Larasharp.Framework.Cache.Contracts;
using Larasharp.Framework.Foundation;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;

namespace Larasharp.Framework.Cache;

public sealed class CacheStore
{
    internal const string DataScopePrefix = "data:";
    internal const string LocksScopePrefix = "locks:";
    internal const string RememberLocksScopePrefix = "locks::remember:";
    private static readonly TimeSpan MaxFlexibleLockTtl = TimeSpan.FromSeconds(30);
    private readonly ICacheDriver backend;
    private readonly string scope;
    private readonly Func<DateTimeOffset> clock;
    private readonly TimeProvider time;

    public CacheStore(ICacheDriver backend, string scope, Func<DateTimeOffset> clock, TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(backend);
        ArgumentException.ThrowIfNullOrWhiteSpace(scope);
        ArgumentNullException.ThrowIfNull(clock);
        this.backend = backend;
        this.scope = scope;
        this.clock = clock;
        this.time = time ?? TimeProvider.System;
    }

    public CacheStore Scoped(string segment)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(segment);
        return new(backend, $"{scope}:{segment}", clock, time);
    }

    public Task<string?> GetAsync(string key) => RunAsync("get", key);

    public async Task<T?> GetAsync<T>(string key, JsonSerializerOptions? options = null) =>
        Deserialize<T>(await GetAsync(key).ConfigureAwait(false), options);

    public async Task<bool> HasAsync(string key) =>
        await GetAsync(key).ConfigureAwait(false) is not null;

    public async Task<bool> MissingAsync(string key) =>
        await GetAsync(key).ConfigureAwait(false) is null;

    public Task PutAsync(string key, string value, TimeSpan ttl) => RunAsync("put", key, value, ttl);

    public Task PutAsync<T>(string key, T value, TimeSpan ttl, JsonSerializerOptions? options = null) =>
        PutAsync(key, Serialize(value, options), ttl);

    public async Task<bool> ForgetAsync(string key) =>
        await RunAsync("forget", key).ConfigureAwait(false) != null;

    public Task<string?> PullAsync(string key) => RunAsync("forget", key);

    public async Task<T?> PullAsync<T>(string key, JsonSerializerOptions? options = null) =>
        Deserialize<T>(await PullAsync(key).ConfigureAwait(false), options);

    public async Task<bool> AddAsync(string key, string value, TimeSpan ttl) =>
        await RunAsync("add", key, value, ttl).ConfigureAwait(false) != null;

    public Task<bool> AddAsync<T>(string key, T value, TimeSpan ttl, JsonSerializerOptions? options = null) =>
        AddAsync(key, Serialize(value, options), ttl);

    public Task<long> IncrementAsync(string key, TimeSpan ttl) =>
        IncrementAsync(key, 1, ttl);

    public async Task<long> IncrementAsync(string key, long amount, TimeSpan ttl)
    {
        var result = await RunAsync("increment", key, amount.ToString(CultureInfo.InvariantCulture), ttl).ConfigureAwait(false);
        return long.Parse(result ?? "0", CultureInfo.InvariantCulture);
    }

    public Task<long> DecrementAsync(string key, TimeSpan ttl) =>
        DecrementAsync(key, 1, ttl);

    public Task<long> DecrementAsync(string key, long amount, TimeSpan ttl) =>
        IncrementAsync(key, checked(-amount), ttl);

    public async Task<IReadOnlyDictionary<string, string?>> ManyAsync(IEnumerable<string> keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        var values = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var key in keys)
            values[key] = await GetAsync(key).ConfigureAwait(false);
        return values;
    }

    public async Task PutManyAsync(IEnumerable<KeyValuePair<string, string>> values, TimeSpan ttl)
    {
        ArgumentNullException.ThrowIfNull(values);
        ArgumentOutOfRangeException.ThrowIfLessThan(ttl, TimeSpan.FromMilliseconds(1));
        foreach (var (key, value) in values)
            await PutAsync(key, value, ttl).ConfigureAwait(false);
    }

    public async Task ForgetManyAsync(IEnumerable<string> keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        foreach (var key in keys)
            await ForgetAsync(key).ConfigureAwait(false);
    }

    public Task<string> RememberAsync(string key, TimeSpan ttl, Func<Task<string>> factory) =>
        RememberAsync(key, ttl, factory, CancellationToken.None);

    public Task<string> RememberAsync(
        string key,
        TimeSpan ttl,
        Func<Task<string>> factory,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(factory);
        return RememberAsync(key, ttl, _ => factory(), cancellationToken);
    }

    public Task<string> RememberAsync(
        string key,
        TimeSpan ttl,
        Func<CancellationToken, Task<string>> factory,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(factory);
        ArgumentOutOfRangeException.ThrowIfLessThan(ttl, TimeSpan.FromMilliseconds(1));
        return RememberFlight.ExecuteAsync(this, backend, scope, time, key, ttl, factory, cancellationToken);
    }

    public Task<T> RememberAsync<T>(
        string key,
        TimeSpan ttl,
        Func<Task<T>> factory,
        JsonSerializerOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(factory);
        return RememberAsync(key, ttl, _ => factory(), options, cancellationToken);
    }

    public async Task<T> RememberAsync<T>(
        string key,
        TimeSpan ttl,
        Func<CancellationToken, Task<T>> factory,
        JsonSerializerOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(factory);
        ArgumentOutOfRangeException.ThrowIfLessThan(ttl, TimeSpan.FromMilliseconds(1));
        var raw = await RememberFlight.ExecuteAsync(
            this,
            backend,
            scope,
            time,
            key,
            ttl,
            async ct => Serialize(await factory(ct).ConfigureAwait(false), options),
            cancellationToken).ConfigureAwait(false);
        return Deserialize<T>(raw, options)!;
    }

    /// <summary>
    /// Stale-while-revalidate caching: serves fresh hits directly, serves stale hits while refreshing
    /// once under a single-flight lock, and computes synchronously on miss.
    /// </summary>
    public async Task<T> FlexibleAsync<T>(
        string key,
        TimeSpan freshTtl,
        TimeSpan staleTtl,
        Func<Task<T>> factory,
        JsonSerializerOptions? options = null,
        Action<Task>? onBackgroundRefresh = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(factory);
        ArgumentOutOfRangeException.ThrowIfLessThan(freshTtl, TimeSpan.FromMilliseconds(1));
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(staleTtl, freshTtl);
        var raw = await GetAsync(key).ConfigureAwait(false);
        if (raw is not null)
        {
            var entry = JsonSerializer.Deserialize<FlexibleEntry<T>>(raw, options)!;
            if (clock().ToUnixTimeMilliseconds() >= entry.FreshUntil)
            {
                var refresh = ScheduleRefreshFlexible(key, freshTtl, staleTtl, factory, options);
                onBackgroundRefresh?.Invoke(refresh);
            }
            return entry.Value;
        }
        return await ComputeAndStoreFlexibleAsync(key, freshTtl, staleTtl, factory, options).ConfigureAwait(false);
    }

    public CacheLock Lock(string key, TimeSpan ttl)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentOutOfRangeException.ThrowIfLessThan(ttl, TimeSpan.FromMilliseconds(1));
        return new(this, key, ttl, time, LocksScopePrefix);
    }

    internal CacheLock InternalLock(string scopePrefix, string key, TimeSpan ttl)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentOutOfRangeException.ThrowIfLessThan(ttl, TimeSpan.FromMilliseconds(1));
        return new(this, key, ttl, time, scopePrefix);
    }

    public Task<string?> AcquireAsync(string key, TimeSpan ttl) => AcquireAsync(key, ttl, LocksScopePrefix);

    internal async Task<string?> AcquireAsync(string key, TimeSpan ttl, string scopePrefix)
    {
        var owner = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        return await RunAsync("add", key, owner, ttl, scopePrefix).ConfigureAwait(false);
    }

    public Task<bool> ReleaseAsync(string key, string owner) => ReleaseAsync(key, owner, LocksScopePrefix);

    internal async Task<bool> ReleaseAsync(string key, string owner, string scopePrefix) =>
        await RunAsync("release", key, owner, scopePrefix: scopePrefix).ConfigureAwait(false) != null;

    public Task ClearAsync() => RunAsync("clear", "*");

    public async Task<int> PruneAsync(CancellationToken cancellationToken = default)
    {
        await DriverLifecycle.InitializeAsync(backend, cancellationToken).ConfigureAwait(false);
        return await backend.PruneAsync(clock(), cancellationToken).ConfigureAwait(false);
    }

    private Task ScheduleRefreshFlexible<T>(
        string key,
        TimeSpan freshTtl,
        TimeSpan staleTtl,
        Func<Task<T>> factory,
        JsonSerializerOptions? options)
    {
        if (ExecutionContext.IsFlowSuppressed())
            return Task.Run(() => RefreshFlexibleAsync(key, freshTtl, staleTtl, factory, options));
        using var suppressed = ExecutionContext.SuppressFlow();
        return Task.Run(() => RefreshFlexibleAsync(key, freshTtl, staleTtl, factory, options));
    }

    private async Task RefreshFlexibleAsync<T>(
        string key,
        TimeSpan freshTtl,
        TimeSpan staleTtl,
        Func<Task<T>> factory,
        JsonSerializerOptions? options)
    {
        var lockKey = $"flexible:{key}";
        var lockTtl = staleTtl < MaxFlexibleLockTtl ? staleTtl : MaxFlexibleLockTtl;
        string? owner = null;
        try
        {
            owner = await AcquireAsync(lockKey, lockTtl).ConfigureAwait(false);
            if (owner is null)
                return;
            var latestRaw = await GetAsync(key).ConfigureAwait(false);
            if (latestRaw is not null)
            {
                var latest = JsonSerializer.Deserialize<FlexibleEntry<T>>(latestRaw, options)!;
                if (clock().ToUnixTimeMilliseconds() < latest.FreshUntil)
                    return;
            }
            await ComputeAndStoreFlexibleAsync(key, freshTtl, staleTtl, factory, options).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // Keep serving the stale entry when a background refresh or lock operation fails.
        }
        finally
        {
            if (owner is not null)
            {
                try
                {
                    await ReleaseAsync(lockKey, owner).ConfigureAwait(false);
                }
                catch (Exception exception) when (exception is not OutOfMemoryException)
                {
                    // Ignore lock release failures; TTL expiry cleans up the lock.
                }
            }
        }
    }

    private async Task<T> ComputeAndStoreFlexibleAsync<T>(
        string key,
        TimeSpan freshTtl,
        TimeSpan staleTtl,
        Func<Task<T>> factory,
        JsonSerializerOptions? options)
    {
        var value = await factory().ConfigureAwait(false);
        var freshUntil = (clock() + freshTtl).ToUnixTimeMilliseconds();
        await PutAsync(key, new FlexibleEntry<T>(freshUntil, value), staleTtl, options).ConfigureAwait(false);
        return value;
    }

    private async Task<string?> RunAsync(
        string verb,
        string key,
        string value = "",
        TimeSpan? ttl = null,
        string scopePrefix = DataScopePrefix)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(value);
        if (ttl is { } duration)
            ArgumentOutOfRangeException.ThrowIfLessThan(duration, TimeSpan.FromMilliseconds(1), nameof(ttl));
        await DriverLifecycle.InitializeAsync(backend, CancellationToken.None).ConfigureAwait(false);
        var now = clock();
        var start = now.ToUnixTimeMilliseconds();
        var end = (now + ttl.GetValueOrDefault()).ToUnixTimeMilliseconds();
        var isLock = !string.Equals(scopePrefix, DataScopePrefix, StringComparison.Ordinal);
        using var activity = CacheTelemetry.Start(verb, scope, isLock);
        try
        {
            var result = await backend.ExecuteAsync(new CacheOperation(scopePrefix + scope, key, verb, value, start, end))
                .ConfigureAwait(false);
            CacheTelemetry.RecordResult(activity, verb, scope, result is not null);
            return result;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            CacheTelemetry.RecordError(activity, error);
            throw;
        }
    }

    private static string Serialize<T>(T value, JsonSerializerOptions? options) =>
        JsonSerializer.Serialize(value, options);

    private static T? Deserialize<T>(string? raw, JsonSerializerOptions? options) =>
        raw is null ? default : JsonSerializer.Deserialize<T>(raw, options);

    private sealed record FlexibleEntry<T>(long FreshUntil, T Value);
}
