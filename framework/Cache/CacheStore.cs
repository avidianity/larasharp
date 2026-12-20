using Larasharp.Framework.Cache.Contracts;
using Larasharp.Framework.Foundation;
using System.Globalization;
using System.Security.Cryptography;

namespace Larasharp.Framework.Cache;

public sealed class CacheStore
{
    private readonly ICacheDriver backend;
    private readonly string scope;
    private readonly Func<DateTimeOffset> clock;

    public CacheStore(ICacheDriver backend, string scope, Func<DateTimeOffset> clock)
    {
        ArgumentNullException.ThrowIfNull(backend);
        ArgumentException.ThrowIfNullOrWhiteSpace(scope);
        ArgumentNullException.ThrowIfNull(clock);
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
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(factory);
        ValidateTtl(ttl);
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

    private void ValidateTtl(TimeSpan ttl)
    {
        var now = clock();
        if ((now + ttl).ToUnixTimeMilliseconds() <= now.ToUnixTimeMilliseconds())
        {
            throw new ArgumentOutOfRangeException(nameof(ttl));
        }
    }

    private async Task<string?> RunAsync(string verb, string key, string value = "", TimeSpan? ttl = null, bool locks = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(value);
        await DriverLifecycle.InitializeAsync(backend, CancellationToken.None).ConfigureAwait(false);
        var now = clock();
        var until = now + ttl.GetValueOrDefault();
        var start = now.ToUnixTimeMilliseconds();
        var end = until.ToUnixTimeMilliseconds();
        if (ttl.HasValue && end <= start)
        {
            throw new ArgumentOutOfRangeException(nameof(ttl));
        }

        return await backend.ExecuteAsync(new CacheOperation((locks ? "locks:" : "data:") + scope, key, verb, value, start, end))
            .ConfigureAwait(false);
    }
}
