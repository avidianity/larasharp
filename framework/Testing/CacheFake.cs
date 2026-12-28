using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Cache;
using Larasharp.Framework.Cache.Contracts;
using Larasharp.Framework.Cache.Drivers;
using System.Globalization;

namespace Larasharp.Framework.Testing;

/// <summary>Runs cache operations in memory and records full operation history for assertions.</summary>
public sealed class CacheFake : ICacheDriver, IDisposable
{
    public StoreReach Reach => StoreReach.Process;
    private readonly ArrayCache cache;
    private readonly Lock gate;
    private readonly List<CacheRecord> history;
    private readonly string? scopeSuffix;
    private readonly bool ownsCache;

    /// <summary>Initializes a new instance of the <see cref="CacheFake"/> class.</summary>
    public CacheFake() : this(null) { }

    private CacheFake(TimeProvider? time)
    {
        cache = new ArrayCache(time);
        gate = new Lock();
        history = [];
        ownsCache = true;
    }

    private CacheFake(ArrayCache cache, Lock gate, List<CacheRecord> history, string scopeSuffix)
    {
        this.cache = cache;
        this.gate = gate;
        this.history = history;
        this.scopeSuffix = scopeSuffix;
        ownsCache = false;
    }

    /// <summary>Disposes the underlying in-memory cache on the root fake instance.</summary>
    public void Dispose()
    {
        if (ownsCache)
            cache.Dispose();
    }

    /// <summary>Gets all recorded cache operations matching this fake's scope filter.</summary>
    public IReadOnlyList<CacheOperation> Operations =>
        [.. MatchingRecords().Select(entry => entry.Operation)];

    internal IReadOnlyList<(CacheOperation Operation, string? Result)> History =>
        [.. MatchingRecords().Select(entry => (entry.Operation, entry.Result))];

    /// <summary>Replaces all registered default and named cache drivers with a shared fake.</summary>
    public static CacheFake Register(IServiceCollection services) =>
        Register(services, time: null);

    internal static CacheFake Register(IServiceCollection services, TimeProvider? time) =>
        Register(fake => FakeRegistration.RegisterShared<ICacheDriver, CacheFake>(services, fake), time);

    /// <summary>Replaces a single named cache driver with a fake.</summary>
    public static CacheFake Register(IServiceCollection services, string store) =>
        Register(fake => FakeRegistration.RegisterKeyed<ICacheDriver, CacheFake>(services, store, fake));

    private static CacheFake Register(Action<CacheFake> register, TimeProvider? time = null)
    {
        var fake = new CacheFake(time);
        try
        {
            register(fake);
            return fake;
        }
        catch
        {
            fake.Dispose();
            throw;
        }
    }

    /// <summary>Returns a scoped view sharing the same backing store and history for assertions on a nested scope segment.</summary>
    public CacheFake Scoped(string segment)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(segment);
        var suffix = scopeSuffix is null ? segment : $"{scopeSuffix}:{segment}";
        return new CacheFake(cache, gate, history, suffix);
    }

    /// <inheritdoc />
    public async Task<CacheEntry?> ExecuteAsync(CacheOperation operation, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(operation);
        var result = await cache.ExecuteAsync(operation, cancellationToken).ConfigureAwait(false);
        lock (gate)
            history.Add(new CacheRecord(operation, result?.Value));
        return result;
    }

    /// <summary>Checks that a put wrote any value for the key, even if it expired or was removed later.</summary>
    public void AssertPut(string key) =>
        FakeCheck.That(HasData(CacheVerb.Put, key), $"Expected a cache write for '{key}'.");

    /// <summary>Checks that a put wrote the expected value, even if it expired or was removed later.</summary>
    public void AssertPut(string key, string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        FakeCheck.That(HasData(CacheVerb.Put, key, entry => entry.Operation.Value == value),
            $"Expected a cache write for '{key}'.");
    }

    /// <summary>Checks that a put ran the exact number of times for the key.</summary>
    public void AssertPutTimes(string key, int times)
    {
        var count = CountData(CacheVerb.Put, key);
        FakeCheck.That(count == times, $"Expected {times} cache write(s) for '{key}', found {count}.");
    }

    /// <summary>Checks that no put occurred for the key.</summary>
    public void AssertNotPut(string key) =>
        FakeCheck.That(!HasData(CacheVerb.Put, key), $"Unexpected cache write for '{key}'.");

    /// <summary>Checks that a data-scope add succeeded for the key, optionally matching the stored value.</summary>
    public void AssertAdded(string key, string? value = null) =>
        FakeCheck.That(HasData(CacheVerb.Add, key, entry => entry.Result is not null && (value is null || entry.Operation.Value == value)),
            $"Expected a cache add for '{key}'.");

    /// <summary>Checks that no data-scope add succeeded for the key.</summary>
    public void AssertNotAdded(string key) =>
        FakeCheck.That(!HasData(CacheVerb.Add, key, entry => entry.Result is not null),
            $"Unexpected cache add for '{key}'.");

    /// <summary>Checks that an increment ran for the key, optionally matching the resulting counter value.</summary>
    public void AssertIncremented(string key, long? expectedValue = null)
    {
        var expected = expectedValue?.ToString(CultureInfo.InvariantCulture);
        FakeCheck.That(HasData(CacheVerb.Increment, key, entry =>
                long.TryParse(entry.Operation.Value, CultureInfo.InvariantCulture, out var delta)
                && delta > 0
                && (expected is null || entry.Result == expected)),
            $"Expected a cache increment for '{key}'.");
    }

    /// <summary>Checks that a decrement ran for the key, optionally matching the resulting counter value.</summary>
    public void AssertDecremented(string key, long? expectedValue = null)
    {
        var expected = expectedValue?.ToString(CultureInfo.InvariantCulture);
        FakeCheck.That(HasData(CacheVerb.Increment, key, entry =>
                long.TryParse(entry.Operation.Value, CultureInfo.InvariantCulture, out var delta)
                && delta < 0
                && (expected is null || entry.Result == expected)),
            $"Expected a cache decrement for '{key}'.");
    }

    /// <summary>Checks that a forget or pull request ran for the key.</summary>
    public void AssertForgotten(string key) =>
        FakeCheck.That(HasData(CacheVerb.Forget, key), $"Expected a cache forget request for '{key}'.");

    /// <summary>Checks that no forget or pull request ran for the key.</summary>
    public void AssertNotForgotten(string key) =>
        FakeCheck.That(!HasData(CacheVerb.Forget, key), $"Unexpected cache forget request for '{key}'.");

    /// <summary>Checks that the cache scope was cleared.</summary>
    public void AssertCleared() =>
        FakeCheck.That(MatchingRecords().Any(entry => IsData(entry.Operation) && entry.Operation.Verb == CacheVerb.Clear),
            "Expected a cache clear request.");

    /// <summary>Checks that a cache lock was acquired for the key.</summary>
    public void AssertLocked(string key) =>
        FakeCheck.That(HasLock(CacheVerb.Add, key), $"Expected a cache lock acquisition for '{key}'.");

    /// <summary>Checks that a cache lock was released for the key.</summary>
    public void AssertLockReleased(string key) =>
        FakeCheck.That(HasLock(CacheVerb.Release, key), $"Expected a cache lock release for '{key}'.");

    /// <summary>Checks that no data-scope cache write (put, succeeded add, or increment) occurred.</summary>
    public void AssertNothingPut() =>
        FakeCheck.That(!MatchingRecords().Any(IsDataWrite), "Unexpected cache write.");

    private bool HasData(CacheVerb verb, string key, Func<CacheRecord, bool>? filter = null) =>
        MatchingRecords().Any(entry => IsData(entry.Operation)
            && entry.Operation.Verb == verb
            && entry.Operation.Key == key
            && (filter is null || filter(entry)));

    private int CountData(CacheVerb verb, string key) =>
        MatchingRecords().Count(entry => IsData(entry.Operation)
            && entry.Operation.Verb == verb
            && entry.Operation.Key == key);

    private bool HasLock(CacheVerb verb, string key) =>
        MatchingRecords().Any(entry => IsLock(entry.Operation)
            && entry.Operation.Verb == verb
            && entry.Operation.Key == key
            && entry.Result is not null);

    private CacheRecord[] MatchingRecords()
    {
        lock (gate)
            return scopeSuffix is null ? [.. history] : [.. history.Where(entry => MatchesScope(entry.Operation.Scope))];
    }

    private bool MatchesScope(string scope) =>
        scope.EndsWith(":" + scopeSuffix, StringComparison.Ordinal);

    private static bool IsData(CacheOperation operation) =>
        !IsLock(operation);

    private static bool IsLock(CacheOperation operation) =>
        operation.Scope.StartsWith("locks:", StringComparison.Ordinal);

    private static bool IsDataWrite(CacheRecord entry) =>
        IsData(entry.Operation) && (entry.Operation.Verb is CacheVerb.Put or CacheVerb.Increment
            || (entry.Operation.Verb == CacheVerb.Add && entry.Result is not null));

    private sealed record CacheRecord(CacheOperation Operation, string? Result);
}
