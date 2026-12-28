using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Support;

namespace Larasharp.Framework.Testing.DriverChecks;

internal static class AtomicStoreContract
{
    public static async Task VerifyAsync(
        Func<TimeProvider, IAtomicStore> createStore,
        bool sharedClock,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(createStore);
        var fast = new Clock();
        var slow = new Clock();
        if (!sharedClock)
        {
            fast.Freeze(DateTimeOffset.UtcNow.AddSeconds(40));
            slow.Freeze(fast.GetUtcNow().AddSeconds(-80));
        }

        var left = createStore(fast) ?? throw new InvalidOperationException("Atomic store factory returned null.");
        var right = createStore(slow) ?? throw new InvalidOperationException("Atomic store factory returned null.");
        var ttl = TimeSpan.FromSeconds(30);
        var lockKey = "job-" + Guid.NewGuid().ToString("N");
        var rateKey = "rate-" + Guid.NewGuid().ToString("N");
        var liveCounterKey = "rate-live-" + Guid.NewGuid().ToString("N");

        try
        {
            var owners = await Task.WhenAll(Enumerable.Range(0, 50).Select(i =>
                (i % 2 == 0 ? left : right).LockAsync(lockKey, Guid.NewGuid().ToString("N"), ttl, cancellationToken))).ConfigureAwait(false);
            ContractAssert.Equal(1, owners.Count(static won => won), "atomic.lock.concurrent");

            await right.UnlockAsync(lockKey, "foreign", cancellationToken).ConfigureAwait(false);
            ContractAssert.That(!await left.LockAsync(lockKey, "again", ttl, cancellationToken).ConfigureAwait(false),
                "atomic.unlock.owner", "Foreign owner must not release an active lock.");

            await left.ForgetAsync(lockKey, cancellationToken).ConfigureAwait(false);
            ContractAssert.That(await left.LockAsync(lockKey, "holder", ttl, cancellationToken).ConfigureAwait(false),
                "atomic.forget.lock", "ForgetAsync must release a lock regardless of owner.");

            await right.UnlockAsync(lockKey, "holder", cancellationToken).ConfigureAwait(false);
            ContractAssert.That(await right.LockAsync(lockKey, "new", ttl, cancellationToken).ConfigureAwait(false),
                "atomic.unlock.owner", "Matching owner must release the lock.");

            var count = await left.IncrementAsync(rateKey, ttl, cancellationToken).ConfigureAwait(false);
            ContractAssert.Equal(1L, count.Value, "atomic.increment.start");
            ContractAssert.Equal(2L, (await right.IncrementAsync(rateKey, ttl, cancellationToken).ConfigureAwait(false)).Value, "atomic.increment.clock_skew");
            ContractAssert.Equal(3L, (await left.IncrementAsync(rateKey, ttl, cancellationToken).ConfigureAwait(false)).Value, "atomic.increment.clock_skew");

            var read = await right.ReadCountAsync(rateKey, cancellationToken).ConfigureAwait(false);
            ContractAssert.That(read is not null, "atomic.read_count.live", "Live counter must be readable.");
            ContractAssert.Equal(3L, read!.Value, "atomic.read_count.live");
            ContractAssert.InRange(count.ResetAt - fast.GetUtcNow(), TimeSpan.FromTicks(1), ttl, "atomic.increment.reset_at");
            ContractAssert.InRange(read.ResetAt - slow.GetUtcNow(), TimeSpan.FromTicks(1), ttl, "atomic.read_count.reset_at");

            await right.SetAsync(rateKey, long.MaxValue, ttl, cancellationToken).ConfigureAwait(false);
            ContractAssert.Equal(long.MaxValue, await left.GetAsync(rateKey, cancellationToken).ConfigureAwait(false), "atomic.set_get");

            await left.ForgetAsync(rateKey, cancellationToken).ConfigureAwait(false);
            ContractAssert.That(await right.ReadCountAsync(rateKey, cancellationToken).ConfigureAwait(false) is null,
                "atomic.forget.counter", "ForgetAsync must delete counters.");

            ContractAssert.Equal(1L, (await left.IncrementAsync(liveCounterKey, ttl, cancellationToken).ConfigureAwait(false)).Value, "atomic.prune.keeps_live_counter");
            _ = await right.PruneAsync(cancellationToken).ConfigureAwait(false);
            ContractAssert.That(!await left.LockAsync(lockKey, "after-prune", ttl, cancellationToken).ConfigureAwait(false),
                "atomic.prune.keeps_live", "PruneAsync must not delete live locks.");
            var liveCounter = await left.ReadCountAsync(liveCounterKey, cancellationToken).ConfigureAwait(false);
            ContractAssert.That(liveCounter is not null, "atomic.prune.keeps_live_counter", "PruneAsync must not delete live counters.");
            ContractAssert.Equal(1L, liveCounter!.Value, "atomic.prune.keeps_live_counter");
        }
        finally
        {
            using var cleanup = ContractAssert.CleanupTokenSource();
            var ct = cleanup.Token;
            await left.ForgetAsync(lockKey, ct).ConfigureAwait(false);
            await left.ForgetAsync(rateKey, ct).ConfigureAwait(false);
            await left.ForgetAsync(liveCounterKey, ct).ConfigureAwait(false);
        }
    }
}
