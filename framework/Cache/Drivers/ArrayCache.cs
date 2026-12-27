using Larasharp.Framework.Cache.Contracts;
using Larasharp.Framework.Foundation.Contracts;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Internal;
using System.Diagnostics.Metrics;
using System.Globalization;

namespace Larasharp.Framework.Cache.Drivers;

public sealed class ArrayCache : ICacheDriver, ISingleServerOnly, IDisposable
{
    private readonly ISystemClock? clock;
    private readonly Lock gate = new();
    private readonly MemoryCache cache;
    private readonly MemoryCache locks;
    private readonly bool hasSizeLimit;
    private bool disposed;

    public StoreReach Reach => StoreReach.Process;
    public string SingleServerReason => "ArrayCache stores cache entries and locks in process memory.";
    public string SingleServerFix => "Set CACHE_STORE to a shared cache or register a shared ICacheDriver.";

    [ActivatorUtilitiesConstructor]
    public ArrayCache(TimeProvider? time = null, IMeterFactory? meters = null)
        : this(CreateOptions(time), meters)
    {
    }

    public ArrayCache(MemoryCacheOptions options, IMeterFactory? meters = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        clock = options.Clock;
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

    public Task<CacheEntry?> ExecuteAsync(CacheOperation operation, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(operation);
        cancellationToken.ThrowIfCancellationRequested();
        operation.Validate();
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

    private sealed record Stored(string Value, DateTimeOffset Expires)
    {
        internal CacheEntry? Read(DateTimeOffset now) => Expires > now ? new CacheEntry(Value, Expires - now) : null;
    }

    private CacheEntry? Apply(CacheOperation operation)
    {
        var target = operation.IsData ? cache : locks;
        var key = (operation.Scope, operation.Key);
        var now = clock?.UtcNow ?? DateTimeOffset.UtcNow;
        target.TryGetValue(key, out Stored? stored);
        var current = stored?.Read(now);

        switch (operation.Verb)
        {
            case CacheVerb.Clear:
                ClearScope(target, operation.Scope);
                return null;
            case CacheVerb.Get:
                return current;
            case CacheVerb.Release or CacheVerb.Replace when current?.Value != operation.Expected:
            case CacheVerb.Add when current is not null:
                return null;
            case CacheVerb.Release or CacheVerb.Forget:
                target.Remove(key);
                return current;
            default:
                return Write(target, operation, now, current);
        }
    }

    private CacheEntry? Write(MemoryCache target, CacheOperation operation, DateTimeOffset now, CacheEntry? current)
    {
        var key = (operation.Scope, operation.Key);
        var lifetime = operation.Lifetime;
        var value = operation.Value;
        if (operation.Verb == CacheVerb.Increment && current is not null)
        {
            value = checked(ReadCounter(current.Value) + ReadCounter(value)).ToString(CultureInfo.InvariantCulture);
            lifetime = current.Remaining;
        }
        if (lifetime is not { } ttl)
            return null;
        using (var entry = target.CreateEntry(key))
        {
            entry.Value = new Stored(value, now + ttl);
            entry.AbsoluteExpiration = now + ttl;
            if (operation.IsData && hasSizeLimit)
                entry.Size = 1;
        }
        return target.TryGetValue(key, out _) ? new CacheEntry(value, ttl) : null;
    }

    /// <summary>Accepts only the text that a counter writes itself, as the other drivers do. For example, <c>007</c> and <c>+5</c> are no counters.</summary>
    private static long ReadCounter(string text) =>
        long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number)
        && number.ToString(CultureInfo.InvariantCulture) == text
            ? number
            : throw new FormatException(CacheOperation.InvalidCounter);

    private static void ClearScope(MemoryCache target, string scope)
    {
        foreach (var item in target.Keys.ToArray())
        {
            if (item is ValueTuple<string, string> tuple && tuple.Item1 == scope)
                target.Remove(item);
        }
    }

    private static MemoryCacheOptions CreateOptions(TimeProvider? time) =>
        time is null ? new MemoryCacheOptions() : new MemoryCacheOptions { Clock = new TimeProviderClock(time) };

    private sealed class TimeProviderClock(TimeProvider time) : ISystemClock
    {
        public DateTimeOffset UtcNow => time.GetUtcNow();
    }
}
