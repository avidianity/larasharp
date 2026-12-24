using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Http;
using Larasharp.Framework.Http.Contracts;
using Larasharp.Framework.Http.Exceptions;
using Larasharp.Framework.Http.Idempotency;
using Larasharp.Framework.Http.RateLimiting;
using Larasharp.Framework.Http.Routing;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Contracts;
using Larasharp.Framework.Queue.Drivers;
using Larasharp.Framework.Queue.Locks;
using Larasharp.Framework.Queue.Middleware;
using Larasharp.Framework.Support;
using Microsoft.Extensions.Options;
using System.Text;
using Xunit;

namespace Larasharp.Tests.Unit.Foundation;

public sealed class IsolationScopeHttpQueueTests
{
    [Fact]
    public async Task RateLimiterIdempotencyAndSignedUrlsIsolatePerScope()
    {
        var time = new Clock();
        var scope = new MutableIsolationScope();
        var throttleSpy = new RecordingThrottleStore();
        var limiter = new RequestLimiter(time, throttleSpy, scope);
        var ct = TestContext.Current.CancellationToken;

        await limiter.HitAsync("api", "user:42", 1, ct);
        Assert.Equal("user:42", throttleSpy.LastCaller);

        scope.Current = "tenant-a";
        Assert.Equal(0, await limiter.HitAsync("api", "user:42", 1, ct));
        await Assert.ThrowsAsync<HttpException>(() => limiter.HitAsync("api", "user:42", 1, ct));

        scope.Current = "tenant-b";
        Assert.Equal(0, await limiter.HitAsync("api", "user:42", 1, ct));

        var httpOptions = Options.Create(new HttpOptions());
        var claimSpy = new RecordingClaimStore();
        var idempotency = new IdempotencyStore(time, httpOptions, claimSpy, scope);
        scope.Current = null;
        await idempotency.ClaimAsync("same-key", "fp1", ct);
        Assert.Equal("same-key", claimSpy.LastKey);

        var realIdempotency = new IdempotencyStore(time, httpOptions, store: null, scope);
        scope.Current = "tenant-a";
        var ownerA = Assert.IsType<IdempotencyOwner>(await realIdempotency.ClaimAsync("k1", "fp", ct));
        await realIdempotency.CompleteAsync(ownerA, new StoredResponse(200, "application/json", null, Encoding.UTF8.GetBytes("{\"t\":\"a\"}")));

        scope.Current = "tenant-b";
        var ownerB = Assert.IsType<IdempotencyOwner>(await realIdempotency.ClaimAsync("k1", "fp", ct));
        Assert.NotEqual(ownerA.Key, ownerB.Key);

        var signedOptions = new SignedUrlOptions { Key = new Secret("base64:" + Convert.ToBase64String(new byte[32])) };
        var signer = new SignedUrlGenerator(signedOptions, time, isolationScope: scope);
        scope.Current = "tenant-a";
        var urlA = signer.Sign(new Uri("/items/1", UriKind.Relative), absolute: false);
        Assert.True(signer.HasValidSignature(urlA, absolute: false));
        scope.Current = "tenant-b";
        Assert.False(signer.HasValidSignature(urlA, absolute: false));
    }

    [Fact]
    public async Task QueueLocksScopeAtPackageAndMiddlewareWhileRestartStaysGlobal()
    {
        var time = new Clock();
        var scope = new MutableIsolationScope();
        var atomics = new RecordingAtomicStore(new MemoryAtomicStore(time));
        var registry = new JobRegistry().Add(typeof(ScopedUniqueJob));
        var queue = new QueueManager(new QueueSetup
        {
            Connections = [new QueueConnection("sync", new SyncQueueDriver()), new QueueConnection("null", new NullQueueDriver())],
            Default = "null",
            Registry = registry,
            Time = time,
            Atomics = atomics,
            IsolationScope = scope,
        });
        var ct = TestContext.Current.CancellationToken;

        scope.Current = null;
        var unscopedPayload = queue.Package(new ScopedUniqueJob("u1"), queue.Connection("null"), null);
        Assert.Equal($"unique:{JobRegistry.NameOf(typeof(ScopedUniqueJob))}:u1", unscopedPayload.Unique!.Key);

        scope.Current = "tenant-a";
        var payloadA = queue.Package(new ScopedUniqueJob("u1"), queue.Connection("null"), null);
        scope.Current = "tenant-b";
        var payloadB = queue.Package(new ScopedUniqueJob("u1"), queue.Connection("null"), null);
        Assert.NotEqual(payloadA.Unique!.Key, payloadB.Unique!.Key);

        Assert.True(await atomics.LockAsync(payloadA.Unique.Key, payloadA.Unique.Owner, payloadA.Unique.Ttl, ct));
        Assert.True(await atomics.LockAsync(payloadB.Unique.Key, payloadB.Unique.Owner, payloadB.Unique.Ttl, ct));

        scope.Current = null;
        await queue.UnlockAllAsync(ct, payloadA.Unique);
        Assert.True(await atomics.LockAsync(payloadA.Unique.Key, "new-owner", payloadA.Unique.Ttl, ct));

        scope.Current = "tenant-a";
        await queue.RestartWorkersAsync(ct);
        Assert.Equal("queue:restart", atomics.LastSetKey);
        scope.Current = "tenant-b";
        Assert.NotNull(await queue.RestartSignalAsync(ct));

        var overlap = new WithoutOverlapping("shared-op");
        var rate = new RateLimited("shared-rate", 1, TimeSpan.FromMinutes(1));
        var throttle = new ThrottlesExceptions("shared-err", 1, TimeSpan.FromMinutes(1));
        var contextA = new JobContext(payloadA, "null", queue.Runtime, ct);
        var contextB = new JobContext(payloadB, "null", queue.Runtime, ct);

        scope.Current = "tenant-a";
        await rate.HandleAsync(contextA, () => Task.CompletedTask);
        await rate.HandleAsync(contextA, () => Task.CompletedTask);
        Assert.NotNull(contextA.ReleaseDelay);

        scope.Current = "tenant-b";
        await rate.HandleAsync(contextB, () => Task.CompletedTask);
        Assert.Null(contextB.ReleaseDelay);

        scope.Current = "tenant-a";
        var throttleContextA = new JobContext(payloadA, "null", queue.Runtime, ct);
        await throttle.HandleAsync(throttleContextA, () => throw new InvalidOperationException("boom"));
        Assert.NotNull(throttleContextA.ReleaseDelay);
        var blockedA = new JobContext(payloadA, "null", queue.Runtime, ct);
        var ranA = false;
        await throttle.HandleAsync(blockedA, () => { ranA = true; return Task.CompletedTask; });
        Assert.False(ranA);
        Assert.NotNull(blockedA.ReleaseDelay);

        scope.Current = "tenant-b";
        var ranB = false;
        await throttle.HandleAsync(contextB, () => { ranB = true; return Task.CompletedTask; });
        Assert.True(ranB);

        scope.Current = "tenant-a";
        await overlap.HandleAsync(contextA, async () =>
        {
            scope.Current = "tenant-b";
            var enteredB = false;
            await overlap.HandleAsync(contextB, () => { enteredB = true; return Task.CompletedTask; }).ConfigureAwait(false);
            Assert.True(enteredB);
            scope.Current = null;
        });
    }

    private sealed class MutableIsolationScope : IIsolationScope
    {
        public string? Current { get; set; }

        public Func<Func<Task>, Task> Capture()
        {
            var captured = Current;
            return work =>
            {
                Current = captured;
                return work();
            };
        }
    }

    private sealed class ScopedUniqueJob(string id) : Job
    {
        public string Id { get; } = id;
        protected internal override string UniqueId => Id;
        public override Task HandleAsync(JobContext context, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class RecordingThrottleStore : IThrottleStore
    {
        private readonly Dictionary<(string, string), long> counts = new();
        public string? LastCaller { get; private set; }
        public ValueTask<(long Count, DateTimeOffset ResetAt)> IncrementAsync(string limiter, string caller, TimeSpan window, CancellationToken cancellationToken = default)
        {
            LastCaller = caller;
            var key = (limiter, caller);
            var next = counts.GetValueOrDefault(key) + 1;
            counts[key] = next;
            return ValueTask.FromResult((next, DateTimeOffset.UtcNow + window));
        }
        public ValueTask DecrementAsync(string limiter, string caller, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
    }

    private sealed class RecordingClaimStore : IIdempotencyClaimStore
    {
        public string? LastKey { get; private set; }
        public Task<IdempotencyClaim> ClaimAsync(string key, string fingerprint, CancellationToken cancellationToken)
        {
            LastKey = key;
            return Task.FromResult<IdempotencyClaim>(new IdempotencyOwner(key, fingerprint, Guid.NewGuid()));
        }
        public Task CompleteAsync(IdempotencyOwner owner, StoredResponse response) => Task.CompletedTask;
        public Task AbandonAsync(IdempotencyOwner owner) => Task.CompletedTask;
        public Task ReleaseAsync(IdempotencyOwner owner) => Task.CompletedTask;
    }

    private sealed class RecordingAtomicStore(IAtomicStore inner) : IAtomicStore
    {
        public string? LastSetKey { get; private set; }
        public Task<bool> LockAsync(string key, string owner, TimeSpan ttl, CancellationToken cancellationToken) => inner.LockAsync(key, owner, ttl, cancellationToken);
        public Task UnlockAsync(string key, string owner, CancellationToken cancellationToken) => inner.UnlockAsync(key, owner, cancellationToken);
        public Task<AtomicCount> IncrementAsync(string key, TimeSpan window, CancellationToken cancellationToken) => inner.IncrementAsync(key, window, cancellationToken);
        public Task ForgetAsync(string key, CancellationToken cancellationToken) => inner.ForgetAsync(key, cancellationToken);
        public Task SetAsync(string key, long value, TimeSpan ttl, CancellationToken cancellationToken)
        {
            LastSetKey = key;
            return inner.SetAsync(key, value, ttl, cancellationToken);
        }
        public Task<long?> GetAsync(string key, CancellationToken cancellationToken) => inner.GetAsync(key, cancellationToken);
        public Task<AtomicCount?> ReadCountAsync(string key, CancellationToken cancellationToken) => inner.ReadCountAsync(key, cancellationToken);
        public Task<int> PruneAsync(DateTimeOffset before, CancellationToken cancellationToken) => inner.PruneAsync(before, cancellationToken);
    }
}
