using System.Globalization;
using System.Security.Cryptography;

namespace Larasharp.Platform.Drivers;

internal sealed record Operation(string Scope, string Key, string Verb, string Value, long Now, long Until);

public abstract class CacheBackend
{
    internal abstract Task<string?> ExecuteAsync(Operation operation);
}

public sealed class CacheStore
{
    private readonly CacheBackend backend;
    private readonly string scope;
    private readonly Func<DateTimeOffset> clock;

    public CacheStore(CacheBackend backend, string scope, Func<DateTimeOffset> clock)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(scope);
        this.backend = backend;
        this.scope = scope;
        this.clock = clock;
    }

    public Task<string?> GetAsync(string key) => RunAsync("get", key);

    public Task PutAsync(string key, string value, TimeSpan ttl) => RunAsync("put", key, value, ttl);

    public async Task<bool> ForgetAsync(string key) =>
        await RunAsync("forget", key).ConfigureAwait(false) != null;

    public async Task<bool> AddAsync(string key, string value, TimeSpan ttl) =>
        await RunAsync("add", key, value, ttl).ConfigureAwait(false) != null;

    public async Task<long> IncrementAsync(string key, TimeSpan ttl)
    {
        var result = await RunAsync("increment", key, "1", ttl).ConfigureAwait(false);
        return long.Parse(result ?? "0", CultureInfo.InvariantCulture);
    }

    public async Task<string> RememberAsync(string key, TimeSpan ttl, Func<Task<string>> factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        var hit = await GetAsync(key).ConfigureAwait(false);
        if (hit != null)
        {
            return hit;
        }

        var value = await factory().ConfigureAwait(false);
        await PutAsync(key, value, ttl).ConfigureAwait(false);
        return value;
    }

    public async Task<string?> AcquireAsync(string key, TimeSpan ttl)
    {
        var owner = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        return await RunAsync("add", key, owner, ttl, true).ConfigureAwait(false);
    }

    public async Task<bool> ReleaseAsync(string key, string owner) =>
        await RunAsync("release", key, owner, locks: true).ConfigureAwait(false) != null;

    public Task ClearAsync() => RunAsync("clear", "*");

    private Task<string?> RunAsync(string verb, string key, string value = "", TimeSpan? ttl = null, bool locks = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(value);
        var now = clock();
        var until = now + ttl.GetValueOrDefault();
        var start = now.ToUnixTimeMilliseconds();
        var end = until.ToUnixTimeMilliseconds();
        if (ttl.HasValue && end <= start)
        {
            throw new ArgumentOutOfRangeException(nameof(ttl));
        }

        return backend.ExecuteAsync(new Operation((locks ? "locks:" : "data:") + scope, key, verb, value, start, end));
    }
}

public sealed class NullCache : CacheBackend
{
    internal override Task<string?> ExecuteAsync(Operation operation) => Task.FromResult<string?>(null);
}

public sealed class ArrayCache : CacheBackend
{
    private readonly Dictionary<(string Scope, string Key), Operation> entries = [];

    internal override Task<string?> ExecuteAsync(Operation operation)
    {
        lock (entries)
        {
            return Task.FromResult(Apply(operation));
        }
    }

    private string? Apply(Operation operation)
    {
        var key = (operation.Scope, operation.Key);
        if (entries.TryGetValue(key, out var entry) && entry.Until <= operation.Now)
        {
            entries.Remove(key);
            entry = null;
        }

        switch (operation.Verb)
        {
            case "clear":
                foreach (var item in entries.Keys.Where(item => item.Scope == operation.Scope).ToArray())
                {
                    entries.Remove(item);
                }

                return null;
            case "get":
                return entry?.Value;
            case "release" when entry?.Value != operation.Value:
            case "add" when entry != null:
                return null;
            case "release":
            case "forget":
                entries.Remove(key);
                return entry?.Value;
            case "increment" when entry != null:
                var next = checked(long.Parse(entry.Value, CultureInfo.InvariantCulture) + 1);
                operation = entry with { Value = next.ToString(CultureInfo.InvariantCulture) };
                break;
        }

        entries[key] = operation;
        return operation.Value;
    }
}
