using Larasharp.Framework.Cache.Contracts;
using Larasharp.Framework.Foundation.Contracts;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Internal;
using System.Diagnostics.Metrics;
using System.Globalization;

namespace Larasharp.Framework.Cache.Drivers;

public sealed class ArrayCache : ICacheDriver, ISingleServerOnly, IDisposable
{
    private readonly Lock gate = new();
    private readonly MemoryCache cache;
    private readonly MemoryCache locks;
    private readonly bool hasSizeLimit;
    private bool disposed;

    public string SingleServerReason => "ArrayCache stores cache entries and locks in process memory.";
    public string SingleServerFix => "Set CACHE_STORE=redis or CACHE_STORE=database (PostgreSQL), or register a shared ICacheDriver.";

    [ActivatorUtilitiesConstructor]
    public ArrayCache(TimeProvider? time = null, IMeterFactory? meters = null)
        : this(CreateOptions(time), meters)
    {
    }

    public ArrayCache(MemoryCacheOptions options, IMeterFactory? meters = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        hasSizeLimit = options.SizeLimit.HasValue;
        cache = new MemoryCache(options, loggerFactory: null, meterFactory: meters);
        locks = new MemoryCache(new MemoryCacheOptions { Clock = options.Clock });
    }

    internal int Count
    {
        get
        {
            lock (gate)
            {
                ObjectDisposedException.ThrowIf(disposed, this);
                return cache.Count;
            }
        }
    }

    public Task<string?> ExecuteAsync(CacheOperation operation)
    {
        ArgumentNullException.ThrowIfNull(operation);
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            return Task.FromResult(Apply(operation));
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed)
                return;
            disposed = true;
            cache.Dispose();
            locks.Dispose();
        }
    }

    private string? Apply(CacheOperation operation)
    {
        var isLock = operation.Scope.StartsWith("locks:", StringComparison.Ordinal);
        var target = isLock ? locks : cache;
        var key = (operation.Scope, operation.Key);
        var now = operation.Now;
        var entry = ReadLive(target, key, now);

        switch (operation.Verb)
        {
            case "clear":
                ClearScope(target, operation.Scope);
                return null;
            case "get":
                return entry?.Value;
            case "release" when entry?.Value != operation.Value:
            case "add" when entry is not null:
                return null;
            case "release":
            case "forget":
                target.Remove(key);
                return entry?.Value;
            case "increment" when entry is not null:
                operation = Increment(entry, operation.Value);
                break;
            case "put":
            case "add":
            case "increment":
                break;
            default:
                throw new ArgumentException("Unknown cache operation.", nameof(operation));
        }

        return Write(target, key, operation, now, applySizeLimit: !isLock && hasSizeLimit);
    }

    private static CacheOperation Increment(CacheOperation entry, string rawDelta)
    {
        var delta = long.Parse(rawDelta, CultureInfo.InvariantCulture);
        var next = checked(long.Parse(entry.Value, CultureInfo.InvariantCulture) + delta);
        return entry with { Value = next.ToString(CultureInfo.InvariantCulture) };
    }

    private static string? Write(MemoryCache target, (string Scope, string Key) key, CacheOperation operation, long now, bool applySizeLimit)
    {
        Store(target, key, operation, now, applySizeLimit);
        return applySizeLimit && operation.Verb is "add" or "put" or "increment" && !target.TryGetValue(key, out _)
            ? null
            : operation.Value;
    }

    private static CacheOperation? ReadLive(MemoryCache target, (string Scope, string Key) key, long now)
    {
        if (!target.TryGetValue(key, out CacheOperation? entry) || entry is null)
            return null;
        if (entry.Until > now)
            return entry;
        target.Remove(key);
        return null;
    }

    private static void ClearScope(MemoryCache target, string scope)
    {
        foreach (var item in target.Keys.ToArray())
        {
            if (item is ValueTuple<string, string> tuple && tuple.Item1 == scope)
                target.Remove(item);
        }
    }

    private static void Store(MemoryCache target, (string Scope, string Key) key, CacheOperation operation, long now, bool applySizeLimit)
    {
        var ttl = TimeSpan.FromMilliseconds(Math.Max(1L, operation.Until - now));
        using var entry = target.CreateEntry(key);
        entry.Value = operation;
        entry.AbsoluteExpirationRelativeToNow = ttl;
        if (applySizeLimit)
            entry.Size = 1;
    }

    private static MemoryCacheOptions CreateOptions(TimeProvider? time) =>
        time is null ? new MemoryCacheOptions() : new MemoryCacheOptions { Clock = new TimeProviderClock(time) };

    private sealed class TimeProviderClock(TimeProvider time) : ISystemClock
    {
        public DateTimeOffset UtcNow => time.GetUtcNow();
    }
}
