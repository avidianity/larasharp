using Larasharp.Framework.Cache;
using Larasharp.Framework.Cache.Contracts;
using System.Diagnostics;
using System.Globalization;

namespace Larasharp.Framework.Testing.DriverChecks;

internal static class CacheDriverContract
{
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan ShortWindow = TimeSpan.FromSeconds(30);
    private static readonly string[] InvalidCounters =
    [
        "abc", "1.5", "", " 5", "5 ", "5\n", "+5", "007", "-0", "0x10", "1_000",
        "9223372036854775808", "-9223372036854775809", "10000000000000000000",
    ];

    public static async Task VerifyAsync(
        Func<ICacheDriver> createDriver,
        Func<TimeSpan, Task>? advanceTime,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(createDriver);
        var driver = createDriver() ?? throw new InvalidOperationException("Cache driver factory returned null.");
        var id = Guid.NewGuid().ToString("N");

        try
        {
            await VerifyInvalidWritesAsync(driver, id, cancellationToken).ConfigureAwait(false);
            await VerifyClockSkewAndScopeBoundaryAsync(driver, id, cancellationToken).ConfigureAwait(false);

            foreach (var scope in new[] { "data:" + id, "locks:" + id, "claim:" + id })
                await VerifyScopeOperationsAsync(driver, id, scope, advanceTime, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            using var cleanup = ContractAssert.CleanupTokenSource();
            var ct = cleanup.Token;
            await driver.ExecuteAsync(new("data:" + id, "*", CacheVerb.Clear), ct).ConfigureAwait(false);
            await driver.ExecuteAsync(new(id + ":b", "c", CacheVerb.Forget), ct).ConfigureAwait(false);
            await driver.ExecuteAsync(new("locks:" + id, "key", CacheVerb.Forget), ct).ConfigureAwait(false);
            await driver.ExecuteAsync(new("claim:" + id, "key", CacheVerb.Forget), ct).ConfigureAwait(false);
        }
    }

    private static async Task VerifyClockSkewAndScopeBoundaryAsync(ICacheDriver driver, string id, CancellationToken cancellationToken)
    {
        var first = new CacheStore(driver, id, () => DateTimeOffset.UnixEpoch);
        var fast = new CacheStore(driver, id, () => DateTimeOffset.UnixEpoch.AddSeconds(40));
        var slow = new CacheStore(driver, id, () => DateTimeOffset.UnixEpoch.AddSeconds(-40));

        ContractAssert.That(await first.AddAsync("claim", "one", ShortWindow, cancellationToken).ConfigureAwait(false),
            "cache.add.exclusive", "First AddAsync must succeed on an absent key.");
        ContractAssert.That(!await fast.AddAsync("claim", "two", ShortWindow, cancellationToken).ConfigureAwait(false),
            "cache.clock.skew", "A client with a fast clock must not steal an active claim.");

        ContractAssert.Equal(1L, await ContractAssert.RunAsync(() => first.IncrementAsync("hits", ShortWindow, cancellationToken), "cache.increment.start").ConfigureAwait(false), "cache.increment.start");
        ContractAssert.Equal(2L, await ContractAssert.RunAsync(() => fast.IncrementAsync("hits", Window, cancellationToken), "cache.clock.skew").ConfigureAwait(false), "cache.clock.skew");
        ContractAssert.Equal(3L, await ContractAssert.RunAsync(() => slow.IncrementAsync("hits", Window, cancellationToken), "cache.clock.skew").ConfigureAwait(false), "cache.clock.skew");

        var hitsLeft = await driver.ExecuteAsync(new("data:" + id, "hits", CacheVerb.Get), cancellationToken).ConfigureAwait(false);
        ContractAssert.That(hitsLeft is not null, "cache.get.existing", "Incremented counter must be readable.");
        ContractAssert.InRange(hitsLeft!.Remaining, TimeSpan.FromTicks(1), ShortWindow, "cache.increment.keeps_window");

        ContractAssert.That(
            await driver.ExecuteAsync(new(id + ":b", "c", CacheVerb.Add, "one", Window), cancellationToken).ConfigureAwait(false) is not null,
            "cache.scope.isolation", $"Add in scope '{id}:b' with key 'c' must succeed.");
        ContractAssert.That(
            await driver.ExecuteAsync(new(id, "b:c", CacheVerb.Get), cancellationToken).ConfigureAwait(false) is null,
            "cache.scope.isolation", "Scope and key pairs with the same joined text must not collide.");
    }

    private static async Task VerifyScopeOperationsAsync(
        ICacheDriver driver,
        string id,
        string scope,
        Func<TimeSpan, Task>? advanceTime,
        CancellationToken cancellationToken)
    {
        Task<CacheEntry?> Run(CacheVerb verb, string value = "", TimeSpan? ttl = null, string? expected = null) =>
            driver.ExecuteAsync(new CacheOperation(scope, "key", verb, value, ttl, expected), cancellationToken);

        var hits = await Task.WhenAll(Enumerable.Range(0, 200).Select(_ => Run(CacheVerb.Increment, "1", Window))).ConfigureAwait(false);
        var ordered = hits.Select(hit =>
        {
            ContractAssert.That(hit is not null, "cache.increment.concurrent", $"Parallel increment in '{scope}' returned null.");
            ContractAssert.InRange(hit!.Remaining, TimeSpan.FromTicks(1), Window, "cache.increment.remaining");
            return ContractAssert.ParseInt(hit.Value, "cache.increment.concurrent");
        }).Order().ToArray();
        ContractAssert.That(ordered.SequenceEqual(Enumerable.Range(1, 200)),
            "cache.increment.concurrent", $"200 parallel increments in '{scope}' must produce 1..200.");

        ContractAssert.Equal("199", (await Run(CacheVerb.Increment, "-1").ConfigureAwait(false))?.Value, "cache.decrement.live");
        await Run(CacheVerb.Forget).ConfigureAwait(false);
        ContractAssert.That(await Run(CacheVerb.Increment, "-1").ConfigureAwait(false) is null,
            "cache.decrement.absent", $"Decrement without lifetime on absent key in '{scope}' must return null.");

        var claims = await Task.WhenAll(Enumerable.Range(0, 50).Select(_ => Run(CacheVerb.Add, "owner", Window))).ConfigureAwait(false);
        ContractAssert.Equal(1, claims.Count(static entry => entry is not null), "cache.add.concurrent");

        ContractAssert.That(await Run(CacheVerb.Replace, "new", Window, "foreign").ConfigureAwait(false) is null,
            "cache.replace.owner", $"Foreign owner must not replace entry in '{scope}'.");
        ContractAssert.That(await Run(CacheVerb.Release, expected: "foreign").ConfigureAwait(false) is null,
            "cache.release.owner", $"Foreign owner must not release entry in '{scope}'.");
        ContractAssert.Equal("new", (await Run(CacheVerb.Replace, "new", Window, "owner").ConfigureAwait(false))?.Value, "cache.replace.owner");
        ContractAssert.Equal("new", (await Run(CacheVerb.Release, expected: "new").ConfigureAwait(false))?.Value, "cache.release.owner");

        var maximum = long.MaxValue.ToString(CultureInfo.InvariantCulture);
        await Run(CacheVerb.Put, maximum, Window).ConfigureAwait(false);
        _ = await ContractAssert.ThrowsAsync<OverflowException>(() => Run(CacheVerb.Increment, "1", Window), "cache.increment.overflow").ConfigureAwait(false);
        ContractAssert.Equal(maximum, (await Run(CacheVerb.Get).ConfigureAwait(false))?.Value, "cache.increment.overflow");

        await driver.ExecuteAsync(new CacheOperation("data:" + id, "*", CacheVerb.Clear), cancellationToken).ConfigureAwait(false);
        var expectedAfterClear = scope.StartsWith("data:", StringComparison.Ordinal) ? null : maximum;
        ContractAssert.Equal(expectedAfterClear, (await Run(CacheVerb.Get).ConfigureAwait(false))?.Value, "cache.clear.scope");

        await Run(CacheVerb.Put, "1", TimeSpan.FromMilliseconds(50)).ConfigureAwait(false);
        await WaitForExpiryAsync(() => Run(CacheVerb.Get), advanceTime, scope, cancellationToken).ConfigureAwait(false);
        ContractAssert.That(await Run(CacheVerb.Increment, "-1").ConfigureAwait(false) is null,
            "cache.expiry.decrement", $"Decrement after expiry in '{scope}' must return null.");
        ContractAssert.Equal("1", (await Run(CacheVerb.Increment, "1", Window).ConfigureAwait(false))?.Value, "cache.expiry.restart");
        ContractAssert.Equal("1", (await Run(CacheVerb.Forget).ConfigureAwait(false))?.Value, "cache.forget.returns_value");
    }

    private static async Task WaitForExpiryAsync(
        Func<Task<CacheEntry?>> read,
        Func<TimeSpan, Task>? advanceTime,
        string scope,
        CancellationToken cancellationToken)
    {
        if (advanceTime is not null)
        {
            await advanceTime(TimeSpan.FromMilliseconds(100)).ConfigureAwait(false);
            ContractAssert.That(await read().ConfigureAwait(false) is null,
                "cache.expiry", $"Entry in '{scope}' did not expire after advancing time.");
            return;
        }

        var deadline = Stopwatch.StartNew();
        while (deadline.Elapsed < TimeSpan.FromSeconds(5))
        {
            if (await read().ConfigureAwait(false) is null)
                return;
            await Task.Delay(25, cancellationToken).ConfigureAwait(false);
        }

        ContractAssert.That(false, "cache.expiry", $"Entry in '{scope}' did not expire within 5 seconds.");
    }

    private static async Task VerifyInvalidWritesAsync(ICacheDriver driver, string id, CancellationToken cancellationToken)
    {
        var scope = "data:" + id;
        _ = await ContractAssert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => driver.ExecuteAsync(new(scope, "long", CacheVerb.Put, "value", TimeSpan.FromDays(2300 * 365)), cancellationToken),
            "cache.ttl.range").ConfigureAwait(false);
        ContractAssert.That(
            await driver.ExecuteAsync(new(scope, "long", CacheVerb.Get), cancellationToken).ConfigureAwait(false) is null,
            "cache.ttl.range", "Rejected TTL must not leave an entry behind.");

        foreach (var value in InvalidCounters)
        {
            await driver.ExecuteAsync(new(scope, "bad", CacheVerb.Put, value, Window), cancellationToken).ConfigureAwait(false);
            foreach (var ttl in new TimeSpan?[] { null, Window })
            {
                var error = await ContractAssert.ThrowsAsync<FormatException>(
                    () => driver.ExecuteAsync(new(scope, "bad", CacheVerb.Increment, "1", ttl), cancellationToken),
                    "cache.increment.non_integer").ConfigureAwait(false);
                ContractAssert.Equal("Cache counter is not an integer.", error.Message, "cache.increment.non_integer");
                ContractAssert.Equal(
                    value,
                    (await driver.ExecuteAsync(new(scope, "bad", CacheVerb.Get), cancellationToken).ConfigureAwait(false))?.Value,
                    "cache.increment.non_integer");
            }
        }
    }
}
