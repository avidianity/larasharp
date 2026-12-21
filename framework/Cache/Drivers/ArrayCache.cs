using Larasharp.Framework.Cache.Contracts;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Internal;
using System.Diagnostics.Metrics;
using System.Globalization;

namespace Larasharp.Framework.Cache.Drivers;

public sealed class ArrayCache : ICacheDriver, IDisposable
{
    private readonly Lock gate = new();
    private readonly MemoryCache cache;
    private readonly bool hasSizeLimit;
    private bool disposed;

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
        }
    }

    private string? Apply(CacheOperation operation)
    {
        var key = (operation.Scope, operation.Key);
        var now = operation.Now;
        var entry = ReadLive(key, now);

        switch (operation.Verb)
        {
            case "clear":
                ClearScope(operation.Scope);
                return null;
            case "get":
                return entry?.Value;
            case "release" when entry?.Value != operation.Value:
            case "add" when entry is not null:
                return null;
            case "release":
            case "forget":
                cache.Remove(key);
                return entry?.Value;
            case "increment" when entry is not null:
                var delta = long.Parse(operation.Value, CultureInfo.InvariantCulture);
                var next = checked(long.Parse(entry.Value, CultureInfo.InvariantCulture) + delta);
                operation = entry with { Value = next.ToString(CultureInfo.InvariantCulture) };
                break;
            case "put":
            case "add":
            case "increment":
                break;
            default:
                throw new ArgumentException("Unknown cache operation.", nameof(operation));
        }

        Store(key, operation, now);
        return operation.Value;
    }

    private CacheOperation? ReadLive((string Scope, string Key) key, long now)
    {
        if (!cache.TryGetValue(key, out CacheOperation? entry) || entry is null)
            return null;
        if (entry.Until > now)
            return entry;
        cache.Remove(key);
        return null;
    }

    private void ClearScope(string scope)
    {
        foreach (var item in cache.Keys.ToArray())
        {
            if (item is ValueTuple<string, string> tuple && tuple.Item1 == scope)
                cache.Remove(item);
        }
    }

    private void Store((string Scope, string Key) key, CacheOperation operation, long now)
    {
        var ttl = TimeSpan.FromMilliseconds(Math.Max(1L, operation.Until - now));
        using var entry = cache.CreateEntry(key);
        entry.Value = operation;
        entry.AbsoluteExpirationRelativeToNow = ttl;
        if (hasSizeLimit)
            entry.Size = 1;
    }

    private static MemoryCacheOptions CreateOptions(TimeProvider? time) =>
        time is null ? new MemoryCacheOptions() : new MemoryCacheOptions { Clock = new TimeProviderClock(time) };

    private sealed class TimeProviderClock(TimeProvider time) : ISystemClock
    {
        public DateTimeOffset UtcNow => time.GetUtcNow();
    }
}
