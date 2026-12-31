using Larasharp.Framework.Foundation.Drivers;
using Larasharp.Framework.Cache.Contracts;
using System.Globalization;
using System.Security.Cryptography;

namespace Larasharp.Framework.Cache;

public sealed partial class CacheStore
{
    internal const string DataScopePrefix = "data:";
    internal const string LocksScopePrefix = "locks:";
    internal const string RememberLocksScopePrefix = "locks::remember:";
    internal const string FlexibleLocksScopePrefix = "locks::flexible:";
    /// <summary>The one verb that every scope may use, because only the holder of a lock knows its owner token.</summary>
    private const CacheVerb ReleaseVerb = CacheVerb.Release;
    private readonly ICacheDriver backend;
    private readonly string scope;
    private readonly Func<DateTimeOffset> clock;
    private readonly TimeProvider time;
    private readonly CacheStoreServices? services;

    public CacheStore(ICacheDriver backend, string scope, Func<DateTimeOffset> clock, TimeProvider? time = null)
        : this(backend, scope, clock, time, services: null)
    {
    }

    internal CacheStore(ICacheDriver backend, string scope, Func<DateTimeOffset> clock, TimeProvider? time, CacheStoreServices? services)
    {
        ArgumentNullException.ThrowIfNull(backend);
        ArgumentException.ThrowIfNullOrWhiteSpace(scope);
        ArgumentNullException.ThrowIfNull(clock);
        this.backend = backend;
        this.scope = scope;
        this.clock = clock;
        this.time = time ?? TimeProvider.System;
        this.services = services;
    }

    /// <summary>Checks whether an operation failed because the backing store was unavailable.</summary>
    public bool IsUnavailable(Exception error) => backend.IsUnavailable(error);

    internal long Now => clock().ToUnixTimeMilliseconds();

    public CacheStore Scoped(string segment)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(segment);
        return new(backend, $"{scope}:{segment}", clock, time, services);
    }

    public Task<string?> GetAsync(string key) => GetAsync(key, CancellationToken.None);

    public Task<string?> GetAsync(string key, CancellationToken cancellationToken) =>
        RunAsync(CacheVerb.Get, key, cancellationToken: cancellationToken);

    public Task<bool> HasAsync(string key) => HasAsync(key, CancellationToken.None);

    public async Task<bool> HasAsync(string key, CancellationToken cancellationToken) =>
        await GetAsync(key, cancellationToken).ConfigureAwait(false) is not null;

    public Task<bool> MissingAsync(string key) => MissingAsync(key, CancellationToken.None);

    public async Task<bool> MissingAsync(string key, CancellationToken cancellationToken) =>
        await GetAsync(key, cancellationToken).ConfigureAwait(false) is null;

    public Task PutAsync(string key, string value, TimeSpan ttl) => PutAsync(key, value, ttl, CancellationToken.None);

    public Task PutAsync(string key, string value, TimeSpan ttl, CancellationToken cancellationToken) =>
        RunAsync(CacheVerb.Put, key, value, ttl, cancellationToken: cancellationToken);

    public Task<bool> ForgetAsync(string key) => ForgetAsync(key, CancellationToken.None);

    public async Task<bool> ForgetAsync(string key, CancellationToken cancellationToken) =>
        await RunAsync(CacheVerb.Forget, key, cancellationToken: cancellationToken).ConfigureAwait(false) != null;

    public Task<string?> PullAsync(string key) => PullAsync(key, CancellationToken.None);

    public Task<string?> PullAsync(string key, CancellationToken cancellationToken) =>
        RunAsync(CacheVerb.Forget, key, cancellationToken: cancellationToken);

    public Task<bool> AddAsync(string key, string value, TimeSpan ttl) => AddAsync(key, value, ttl, CancellationToken.None);

    public async Task<bool> AddAsync(string key, string value, TimeSpan ttl, CancellationToken cancellationToken) =>
        await RunAsync(CacheVerb.Add, key, value, ttl, cancellationToken: cancellationToken).ConfigureAwait(false) != null;

    public Task<long> IncrementAsync(string key, TimeSpan ttl) => IncrementAsync(key, 1, ttl, CancellationToken.None);
    public Task<long> IncrementAsync(string key, TimeSpan ttl, CancellationToken cancellationToken) => IncrementAsync(key, 1, ttl, cancellationToken);
    public Task<long> IncrementAsync(string key, long amount, TimeSpan ttl) => IncrementAsync(key, amount, ttl, CancellationToken.None);

    public async Task<long> IncrementAsync(string key, long amount, TimeSpan ttl, CancellationToken cancellationToken)
    {
        var result = await RunAsync(CacheVerb.Increment, key, amount.ToString(CultureInfo.InvariantCulture), ttl, cancellationToken: cancellationToken).ConfigureAwait(false);
        return long.Parse(result ?? "0", CultureInfo.InvariantCulture);
    }

    public Task<long> DecrementAsync(string key, TimeSpan ttl) => IncrementAsync(key, -1, ttl, CancellationToken.None);
    public Task<long> DecrementAsync(string key, TimeSpan ttl, CancellationToken cancellationToken) => IncrementAsync(key, -1, ttl, cancellationToken);
    public Task<long> DecrementAsync(string key, long amount, TimeSpan ttl) => IncrementAsync(key, checked(-amount), ttl, CancellationToken.None);
    public Task<long> DecrementAsync(string key, long amount, TimeSpan ttl, CancellationToken cancellationToken) => IncrementAsync(key, checked(-amount), ttl, cancellationToken);

    public Task<IReadOnlyDictionary<string, string?>> ManyAsync(IEnumerable<string> keys) =>
        ManyAsync(keys, CancellationToken.None);

    public async Task<IReadOnlyDictionary<string, string?>> ManyAsync(IEnumerable<string> keys, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(keys);
        var values = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var key in keys)
            values[key] = await GetAsync(key, cancellationToken).ConfigureAwait(false);
        return values;
    }

    public Task PutManyAsync(IEnumerable<KeyValuePair<string, string>> values, TimeSpan ttl) =>
        PutManyAsync(values, ttl, CancellationToken.None);

    public async Task PutManyAsync(IEnumerable<KeyValuePair<string, string>> values, TimeSpan ttl, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(values);
        CacheOperation.CheckLifetime(ttl);
        foreach (var (key, value) in values)
            await PutAsync(key, value, ttl, cancellationToken).ConfigureAwait(false);
    }

    public Task ForgetManyAsync(IEnumerable<string> keys) =>
        ForgetManyAsync(keys, CancellationToken.None);

    public async Task ForgetManyAsync(IEnumerable<string> keys, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(keys);
        foreach (var key in keys)
            await ForgetAsync(key, cancellationToken).ConfigureAwait(false);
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
        CacheOperation.CheckLifetime(ttl);
        return RememberFlight.ExecuteAsync(this, backend, scope, time, key, ttl, factory, cancellationToken);
    }

    public CacheLock Lock(string key, TimeSpan ttl)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        CacheOperation.CheckLifetime(ttl);
        return new(this, key, ttl, time, LocksScopePrefix);
    }

    internal CacheLock InternalLock(string scopePrefix, string key, TimeSpan ttl)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        CacheOperation.CheckLifetime(ttl);
        return new(this, key, ttl, time, scopePrefix);
    }

    public Task<string?> AcquireAsync(string key, TimeSpan ttl) => AcquireAsync(key, ttl, LocksScopePrefix, CancellationToken.None);

    public Task<string?> AcquireAsync(string key, TimeSpan ttl, CancellationToken cancellationToken) =>
        AcquireAsync(key, ttl, LocksScopePrefix, cancellationToken);

    internal async Task<string?> AcquireAsync(string key, TimeSpan ttl, string scopePrefix, CancellationToken cancellationToken = default)
    {
        var owner = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        return await RunAsync(CacheVerb.Add, key, owner, ttl, scopePrefix, cancellationToken).ConfigureAwait(false);
    }

    public Task<bool> ReleaseAsync(string key, string owner) => ReleaseAsync(key, owner, LocksScopePrefix, CancellationToken.None);

    public Task<bool> ReleaseAsync(string key, string owner, CancellationToken cancellationToken) =>
        ReleaseAsync(key, owner, LocksScopePrefix, cancellationToken);

    internal async Task<bool> ReleaseAsync(string key, string owner, string scopePrefix, CancellationToken cancellationToken = default) =>
        await RunAsync(ReleaseVerb, key, owner, scopePrefix: scopePrefix, cancellationToken: cancellationToken).ConfigureAwait(false) != null;

    public Task ClearAsync() => ClearAsync(CancellationToken.None);

    public Task ClearAsync(CancellationToken cancellationToken) =>
        RunAsync(CacheVerb.Clear, "*", cancellationToken: cancellationToken);

    public async Task<int> PruneAsync(CancellationToken cancellationToken = default)
    {
        await DriverLifecycle.InitializeAsync(backend, cancellationToken).ConfigureAwait(false);
        return await backend.PruneAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task<string?> RunAsync(
        CacheVerb verb,
        string key,
        string value = "",
        TimeSpan? ttl = null,
        string scopePrefix = DataScopePrefix,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(value);
        if (ttl is { } duration)
            CacheOperation.CheckLifetime(duration, nameof(ttl));
        if (verb != ReleaseVerb)
            services?.Guard.EnsureCurrent();
        await DriverLifecycle.InitializeAsync(backend, cancellationToken).ConfigureAwait(false);
        var label = verb.Label();
        var isLock = !string.Equals(scopePrefix, DataScopePrefix, StringComparison.Ordinal);
        using var activity = CacheTelemetry.Start(label, scope, isLock);
        try
        {
            var result = await backend.ExecuteAsync(
                new CacheOperation(scopePrefix + scope, key, verb, value, ttl, verb == ReleaseVerb ? value : null),
                cancellationToken)
                .ConfigureAwait(false);
            CacheTelemetry.RecordResult(activity, label, scope, result is not null);
            return result?.Value;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            CacheTelemetry.RecordError(activity, error);
            throw;
        }
    }
}
