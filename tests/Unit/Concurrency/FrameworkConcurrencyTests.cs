using Larasharp.Framework.Foundation;
using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Larasharp.Framework.Authentication;
using Larasharp.Framework.Authentication.Drivers;
using WebSocketBroadcastOptions = Larasharp.Framework.Broadcasting.WebSocketBroadcastOptions;
using Larasharp.Framework.Broadcasting.Server;
using Larasharp.Framework.Cache;
using Larasharp.Framework.Cache.Drivers;
using Larasharp.Framework.Context;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Drivers;
using Larasharp.Framework.Queue.Middleware;
using Larasharp.Framework.Support;
using Larasharp.Framework.Telemetry;
using Larasharp.Tests.Support.Core;
using Larasharp.Tests.Support.Database;
using Microsoft.Extensions.Caching.Memory;
using Xunit;

namespace Larasharp.Tests.Unit.Concurrency;

public sealed class FrameworkConcurrencyTests
{
    private const int Contention = 16;
    private static readonly Secret JwtSecret = new("0123456789abcdef0123456789abcdef");
    private static readonly string[] DatabaseRaceStates = ["disposed", "connected", "ode"];
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task JwtRefreshRotationAllowsSingleWinnerUnderContention()
    {
        using var cache = new ArrayCache();
        var guard = CreateContendedJwtGuard(cache);
        var issued = await guard.IssueAsync(new AuthUser("user-contended"), null, Token);

        var rotated = await ConcurrencyHarness.RunContendedAsync(
            Contention,
            _ => guard.RefreshAsync(issued.RefreshToken!, Token),
            Token);

        var winner = Assert.Single(rotated, item => item is not null);
        Assert.Equal(Contention - 1, rotated.Count(item => item is null));
        Assert.NotEqual(issued.RefreshToken, winner!.RefreshToken);
        Assert.Null(await guard.RefreshAsync(issued.RefreshToken!, Token));

        var secondRound = await ConcurrencyHarness.RunContendedAsync(
            Contention,
            _ => guard.RefreshAsync(winner.RefreshToken!, Token),
            Token);
        Assert.Single(secondRound, item => item is not null);
    }

    [Fact]
    public async Task ArrayCacheSizeLimitPreservesExclusiveCacheLockContention()
    {
        using var cache = new ArrayCache(new MemoryCacheOptions { SizeLimit = 4 });
        var store = new CacheStore(cache, "lock-stress", () => DateTimeOffset.UnixEpoch);
        var ttl = TimeSpan.FromMinutes(1);

        for (var i = 0; i < 8; i++)
            await store.PutAsync($"fill-{i}", $"val-{i}", ttl, TestContext.Current.CancellationToken);
        Assert.True(cache.Count <= 4);

        var firstRound = await ConcurrencyHarness.RunContendedAsync(
            Contention,
            _ => store.Lock("k", ttl).AcquireAsync(),
            Token);

        var firstOwner = Assert.Single(firstRound, handle => handle is not null);
        Assert.Equal(Contention - 1, firstRound.Count(handle => handle is null));
        await firstOwner!.DisposeAsync();

        var secondRound = await ConcurrencyHarness.RunContendedAsync(
            Contention,
            _ => store.Lock("k", ttl).AcquireAsync(),
            Token);

        var secondOwner = Assert.Single(secondRound, handle => handle is not null);
        Assert.Equal(Contention - 1, secondRound.Count(handle => handle is null));
        await secondOwner!.DisposeAsync();
    }

    [Fact]
    public async Task CacheStoreFlexibleExecutesSingleBackgroundRefreshUnderStaleStampede()
    {
        var now = DateTimeOffset.UnixEpoch.AddHours(1);
        using var cache = new ArrayCache();
        var store = new CacheStore(cache, "flex-stress", () => now);
        var fresh = TimeSpan.FromSeconds(10);
        var stale = TimeSpan.FromSeconds(60);

        Assert.Equal(100, await store.FlexibleAsync("rate", fresh, stale, () => Task.FromResult(100)));
        now = now.AddSeconds(15);

        var factoryCalls = 0;
        var refreshStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFactory = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var backgroundTasks = new ConcurrentBag<Task>();

        var responses = await ConcurrencyHarness.RunContendedAsync(
            Contention,
            _ => store.FlexibleAsync(
                "rate",
                fresh,
                stale,
                () =>
                {
                    Interlocked.Increment(ref factoryCalls);
                    refreshStarted.TrySetResult();
                    return releaseFactory.Task;
                },
                onBackgroundRefresh: task => backgroundTasks.Add(task)),
            Token);

        Assert.All(responses, value => Assert.Equal(100, value));
        await refreshStarted.Task.WaitAsync(TimeSpan.FromSeconds(60), Token);
        releaseFactory.SetResult(200);
        await Task.WhenAll(backgroundTasks).WaitAsync(TimeSpan.FromSeconds(60), Token);

        Assert.Equal(1, Volatile.Read(ref factoryCalls));
        Assert.Equal(200, await store.FlexibleAsync("rate", fresh, stale, () => Task.FromResult(999)));
    }

    [Fact]
    public async Task BroadcastWebSocketHubHandlesConcurrentFanOutAndSubscriptionChurn()
    {
        var hub = new BroadcastWebSocketHub(new WebSocketBroadcastOptions { Key = "stress-key", Secret = new("stress-secret") });
        await using var hubLifetime = hub.ConfigureAwait(false);

        var steadySockets = Enumerable.Range(0, 4).Select(_ => new ChannelWebSocket()).ToArray();
        var churnSockets = Enumerable.Range(0, 8).Select(_ => new ChannelWebSocket()).ToArray();
        var allSockets = steadySockets.Concat(churnSockets).ToArray();
        var connections = allSockets.Select(socket => hub.HandleConnectionAsync(socket, "stress-key", Token)).ToArray();

        try
        {
            foreach (var socket in steadySockets)
                await SubscribeAndWaitAsync(socket, "news", Token);
            foreach (var socket in churnSockets)
                await SubscribeAndWaitAsync(socket, "churn", Token);

            await ConcurrencyHarness.RunContendedAsync(Contention, async index =>
            {
                if (index < churnSockets.Length)
                {
                    var socket = churnSockets[index];
                    socket.EnqueueIncoming(UnsubscribeFrame("churn"));
                    socket.EnqueueIncoming(SubscribeFrame("news"));
                    socket.EnqueueIncoming(UnsubscribeFrame("news"));
                    if (index % 2 == 0)
                        socket.CloseGracefully();
                    else
                        socket.AbortConnection();
                    return;
                }

                var seq = index - churnSockets.Length;
                await hub.BroadcastAsync(["news", "churn"], "Tick", $"{{\"seq\":{seq}}}", null, Token).ConfigureAwait(false);
            }, Token);

            await hub.BroadcastAsync(["news"], "FinalSentinel", "{\"done\":true}", null, Token);

            foreach (var socket in steadySockets)
            {
                await socket.WaitForOutboundAsync("FinalSentinel", TimeSpan.FromSeconds(60), Token);
                Assert.False(socket.HadConcurrentSend);
                Assert.Equal(8, socket.Outbound.Count(frame => frame.Contains("\"Tick\"", StringComparison.Ordinal)));
            }

            foreach (var socket in steadySockets)
                socket.CloseGracefully();
            await Task.WhenAll(connections).WaitAsync(TimeSpan.FromSeconds(60), Token);
            Assert.Equal(0, hub.ConnectedCount);
            Assert.All(allSockets, socket => Assert.False(socket.HadConcurrentSend));
        }
        finally
        {
            foreach (var socket in allSockets)
                socket.Dispose();
        }
    }

    [Fact]
    public async Task DatabaseManagerConnectionAndDisposeRaceCleanlyWithoutLeaks()
    {
        for (var round = 0; round < 4; round++)
        {
            var createdSources = new ConcurrentBag<FakeDbDataSource>();
            var driver = new FakeDbDataSource.FakeDriver((_, useReadReplica) =>
            {
                var source = new FakeDbDataSource(useReadReplica ? "read" : "write");
                createdSources.Add(source);
                return source;
            });
            var manager = new DatabaseManager(
                new Dictionary<string, IDatabaseDriver>(StringComparer.Ordinal) { ["fake"] = driver },
                new FakeConnectionOptions("default", HasReader: true));
            await using var managerLifetime = manager.ConfigureAwait(false);

            var outcomes = await ConcurrencyHarness.RunContendedAsync(Contention, async index =>
            {
                if (index == 0)
                {
                    await manager.DisposeAsync().ConfigureAwait(false);
                    return "disposed";
                }

                try
                {
                    var connection = manager.Connection();
                    Assert.Equal("default", connection.Name);
                    return "connected";
                }
                catch (ObjectDisposedException)
                {
                    return "ode";
                }
            }, Token);

            Assert.All(outcomes, state => Assert.Contains(state, DatabaseRaceStates));
            Assert.All(createdSources, source => Assert.True(source.Disposed));
            Assert.Throws<ObjectDisposedException>(() => manager.Connection());
        }
    }

    [Fact]
    public async Task JobRegistryAndThrottlesExceptionsPreserveExactStateUnderContention()
    {
        var registry = new JobRegistry().Add(typeof(RegistryMarker0));
        var dynamicTypes = new[]
        {
            typeof(RegistryMarker1), typeof(RegistryMarker2), typeof(RegistryMarker3), typeof(RegistryMarker4),
            typeof(RegistryMarker5), typeof(RegistryMarker6), typeof(RegistryMarker7), typeof(RegistryMarker8),
        };
        var initialVersion = registry.Version;

        await ConcurrencyHarness.RunContendedAsync(Contention, index =>
        {
            if (index < dynamicTypes.Length)
                registry.Add(dynamicTypes[index]);
            else
                Assert.Equal(typeof(RegistryMarker0), registry.Resolve(JobRegistry.NameOf(typeof(RegistryMarker0))));
            return Task.CompletedTask;
        }, Token);

        Assert.Equal(initialVersion + dynamicTypes.Length, registry.Version);
        foreach (var type in dynamicTypes)
            Assert.Equal(type, registry.Resolve(JobRegistry.NameOf(type)));

        var clock = new Clock();
        clock.Freeze(new DateTimeOffset(2030, 6, 1, 0, 0, 0, TimeSpan.Zero));
        var atomics = new MemoryAtomicStore(clock);
        var queue = new QueueManager(new QueueSetup
        {
            Connections = [new QueueConnection("sync", new SyncQueueDriver())],
            Default = "sync",
            Registry = registry,
            Time = clock,
            Atomics = atomics,
        });
        var window = TimeSpan.FromMinutes(5);
        var retryDelay = TimeSpan.FromSeconds(10);
        var countingMiddleware = new ThrottlesExceptions("stress-key", maxExceptions: 100, window) { RetryAfter = retryDelay };
        var firstContexts = await RunThrottleBurstAsync(
            countingMiddleware,
            queue,
            "job",
            () => Task.FromException(new IOException("downstream")));

        Assert.All(firstContexts, ctx => Assert.Equal(retryDelay, ctx.ReleaseDelay));
        var snapshot = await atomics.ReadCountAsync("throttle:stress-key", Token);
        Assert.NotNull(snapshot);
        Assert.Equal(Contention, snapshot.Value);

        var gatingMiddleware = new ThrottlesExceptions("stress-key", maxExceptions: Contention, window) { RetryAfter = retryDelay };
        var proceeded = 0;
        var throttledContexts = await RunThrottleBurstAsync(
            gatingMiddleware,
            queue,
            "throttled",
            () =>
            {
                Interlocked.Increment(ref proceeded);
                return Task.CompletedTask;
            });

        Assert.Equal(0, Volatile.Read(ref proceeded));
        Assert.All(throttledContexts, ctx => Assert.True(ctx.ReleaseDelay > TimeSpan.Zero));
    }

    [Fact]
    public async Task TimeboxIsolatesEarlyReturnAndFullWaitCallsUnderContention()
    {
        var clock = new Clock();
        clock.Freeze(DateTimeOffset.UnixEpoch);
        var timebox = new Timebox(clock);
        var minimum = TimeSpan.FromMilliseconds(200);

        var ready = 0;
        var allReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var earlyTasks = new List<Task<string>>();
        var paddedTasks = new List<Task<string>>();

        for (var i = 0; i < Contention; i++)
        {
            var index = i;
            var isEarly = index % 2 == 0;
            var task = Task.Run(async () =>
            {
                if (Interlocked.Increment(ref ready) == Contention)
                    allReady.TrySetResult();
                await release.Task.WaitAsync(Token).ConfigureAwait(false);
                return await timebox.CallAsync(async (box, _) =>
                {
                    if (isEarly)
                    {
                        box.ReturnEarly();
                        Assert.True(box.ShouldReturnEarly);
                        return $"early-{index}";
                    }

                    Assert.False(box.ShouldReturnEarly);
                    await Task.Yield();
                    Assert.False(box.ShouldReturnEarly);
                    return $"wait-{index}";
                }, minimum, Token).ConfigureAwait(false);
            }, Token);

            if (isEarly)
                earlyTasks.Add(task);
            else
                paddedTasks.Add(task);
        }

        await allReady.Task.WaitAsync(TimeSpan.FromSeconds(60), Token);
        release.SetResult();

        var earlyResults = await Task.WhenAll(earlyTasks).WaitAsync(TimeSpan.FromSeconds(60), Token);
        Assert.Equal(Contention / 2, earlyResults.Length);
        Assert.All(earlyResults, value => Assert.StartsWith("early-", value, StringComparison.Ordinal));

        // Wait deterministically until every padded call has entered Clock's frozen timer queue before advancing time.
        var deadline = Environment.TickCount64 + 60_000;
        while (clock.PendingTimerCount < Contention / 2 && Environment.TickCount64 < deadline)
            await Task.Yield();
        Assert.Equal(Contention / 2, clock.PendingTimerCount);
        Assert.All(paddedTasks, task => Assert.False(task.IsCompleted));
        Assert.False(timebox.ShouldReturnEarly);

        clock.Advance(minimum);
        var paddedResults = await Task.WhenAll(paddedTasks).WaitAsync(TimeSpan.FromSeconds(60), Token);
        Assert.Equal(Contention / 2, paddedResults.Length);
        Assert.All(paddedResults, value => Assert.StartsWith("wait-", value, StringComparison.Ordinal));
    }

    [Fact]
    public async Task TelemetryProviderForceFlushAndDisposeRaceWithoutDeadlocks()
    {
        for (var round = 0; round < 4; round++)
        {
            using var provider = new TelemetryProvider(new TelemetryOptions(false, new Uri("http://127.0.0.1:4317")));
            _ = provider.Logger;

            var outcomes = await ConcurrencyHarness.RunContendedAsync(Contention, index =>
            {
                if (index < 4)
                {
                    provider.Dispose();
                    return Task.FromResult("disposed");
                }

                if (index < 12)
                {
                    _ = provider.TryForceFlush(50);
                    return Task.FromResult("try-flushed");
                }

                try
                {
                    _ = provider.ForceFlush(50);
                    return Task.FromResult("flushed");
                }
                catch (ObjectDisposedException)
                {
                    return Task.FromResult("ode");
                }
            }, Token);

            Assert.Equal(Contention, outcomes.Length);
            Assert.False(provider.TryForceFlush(50));
            Assert.Throws<ObjectDisposedException>(() => provider.ForceFlush(50));
        }
    }

    [Fact]
    public async Task ContextRepositoryIsolatesOverlappingVisibleAndHiddenKeysAcrossConcurrentScopes()
    {
        var context = new ContextRepository();
        context
            .Add("outer", "root")
            .AddHidden("outer_secret", "root-secret")
            .Push("trail", "root");

        var mutated = 0;
        var allMutated = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await ConcurrencyHarness.RunContendedAsync(Contention, index => context.ScopeAsync(async () =>
        {
            context
                .Add("tenant", $"tenant-{index}")
                .Add("worker", index)
                .AddHidden("secret", $"hidden-{index}")
                .Push("trail", $"step-{index}")
                .Increment("hits", index + 1);

            if (Interlocked.Increment(ref mutated) == Contention)
                allMutated.TrySetResult();
            await allMutated.Task.WaitAsync(TimeSpan.FromSeconds(60), Token).ConfigureAwait(false);

            Assert.Equal("root", context.Get<string>("outer"));
            Assert.Equal("root-secret", context.GetHidden<string>("outer_secret"));
            Assert.Equal($"tenant-{index}", context.Get<string>("tenant"));
            Assert.Equal(index, context.Get<int>("worker"));
            Assert.Equal($"hidden-{index}", context.GetHidden<string>("secret"));
            Assert.Equal(index + 1, context.Get<long>("hits"));
            Assert.True(context.StackContains("trail", "root"));
            Assert.True(context.StackContains("trail", $"step-{index}"));
            var other = (index + 1) % Contention;
            Assert.False(context.StackContains("trail", $"step-{other}"));
        }), Token);

        Assert.Equal("root", context.Get<string>("outer"));
        Assert.Equal("root-secret", context.GetHidden<string>("outer_secret"));
        Assert.False(context.Has("tenant"));
        Assert.False(context.Has("worker"));
        Assert.False(context.Has("hits"));
        Assert.False(context.HasHidden("secret"));
        Assert.True(context.StackContains("trail", "root"));
        Assert.False(context.StackContains("trail", "step-0"));
    }

    private static JwtAuthGuard CreateContendedJwtGuard(ArrayCache cache)
    {
        var clock = new Clock();
        clock.Freeze(DateTimeOffset.UnixEpoch.AddYears(60));
        var options = new JwtOptions { SigningKey = JwtSigningKey.FromSymmetric(JwtSecret) };
        var store = new CacheTokenRevocationStore(new CacheStore(cache, "jwt-stress", clock.Now));
        return new JwtAuthGuard(new JwtTokenService(options, clock), store, options, clock);
    }

    private static Task<JobContext[]> RunThrottleBurstAsync(
        ThrottlesExceptions middleware,
        QueueManager queue,
        string prefix,
        Func<Task> proceed) =>
        ConcurrencyHarness.RunContendedAsync(Contention, async index =>
        {
            var payload = new JobPayload { Id = Guid.NewGuid(), Job = $"{prefix}-{index}", Data = "{}", Queue = "default", Attempts = 1 };
            var context = new JobContext(payload, "sync", queue.Runtime, Token, canRelease: true, isFinalAttempt: false);
            await middleware.HandleAsync(context, proceed).ConfigureAwait(false);
            return context;
        }, Token);

    private static string SubscribeFrame(string channel) =>
        JsonSerializer.Serialize(new { @event = "pusher:subscribe", data = new { channel } });

    private static string UnsubscribeFrame(string channel) =>
        JsonSerializer.Serialize(new { @event = "pusher:unsubscribe", data = new { channel } });

    private static async Task SubscribeAndWaitAsync(ChannelWebSocket socket, string channel, CancellationToken ct)
    {
        socket.EnqueueIncoming(SubscribeFrame(channel));
        await socket.WaitForOutboundAsync($"\"channel\":\"{channel}\"", TimeSpan.FromSeconds(5), ct).ConfigureAwait(false);
    }

    private static class RegistryMarker0;
    private static class RegistryMarker1;
    private static class RegistryMarker2;
    private static class RegistryMarker3;
    private static class RegistryMarker4;
    private static class RegistryMarker5;
    private static class RegistryMarker6;
    private static class RegistryMarker7;
    private static class RegistryMarker8;

    private sealed class ChannelWebSocket : WebSocket
    {
        private readonly Channel<string?> incoming = Channel.CreateUnbounded<string?>();
        private readonly ConcurrentQueue<string> outbound = new();
        private readonly ConcurrentQueue<(string Fragment, TaskCompletionSource Waiter)> waiters = new();
        private readonly CancellationTokenSource abortSource = new();
        private WebSocketState state = WebSocketState.Open;
        private int activeSends;

        public IReadOnlyCollection<string> Outbound => outbound;
        public bool HadConcurrentSend { get; private set; }
        public override WebSocketCloseStatus? CloseStatus => null;
        public override string? CloseStatusDescription => null;
        public override WebSocketState State => state;
        public override string? SubProtocol => null;

        public void EnqueueIncoming(string frame) => incoming.Writer.TryWrite(frame);

        public void CloseGracefully()
        {
            incoming.Writer.TryWrite(null);
            incoming.Writer.TryComplete();
        }

        public void AbortConnection()
        {
            state = WebSocketState.Aborted;
            abortSource.Cancel();
            incoming.Writer.TryComplete();
        }

        public Task WaitForOutboundAsync(string fragment, TimeSpan timeout, CancellationToken cancellationToken)
        {
            if (outbound.Any(item => item.Contains(fragment, StringComparison.Ordinal)))
                return Task.CompletedTask;
            var waiter = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            waiters.Enqueue((fragment, waiter));
            if (outbound.Any(item => item.Contains(fragment, StringComparison.Ordinal)))
                waiter.TrySetResult();
            return waiter.Task.WaitAsync(timeout, cancellationToken);
        }

        public override void Abort() => AbortConnection();

        public override Task CloseAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken)
        {
            state = WebSocketState.Closed;
            return Task.CompletedTask;
        }

        public override Task CloseOutputAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken)
        {
            state = WebSocketState.CloseSent;
            return Task.CompletedTask;
        }

        public override void Dispose()
        {
            abortSource.Cancel();
            abortSource.Dispose();
            incoming.Writer.TryComplete();
        }

        public override async Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> buffer, CancellationToken cancellationToken)
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, abortSource.Token);
            try
            {
                if (!await incoming.Reader.WaitToReadAsync(linked.Token).ConfigureAwait(false)
                    || !incoming.Reader.TryRead(out var next)
                    || next is null)
                {
                    state = WebSocketState.CloseReceived;
                    return new WebSocketReceiveResult(0, WebSocketMessageType.Close, endOfMessage: true, WebSocketCloseStatus.NormalClosure, "bye");
                }

                var bytes = Encoding.UTF8.GetBytes(next);
                bytes.CopyTo(buffer.Array!, buffer.Offset);
                return new WebSocketReceiveResult(bytes.Length, WebSocketMessageType.Text, endOfMessage: true);
            }
            catch (OperationCanceledException) when (abortSource.IsCancellationRequested)
            {
                throw new WebSocketException(WebSocketError.ConnectionClosedPrematurely, "aborted");
            }
        }

        public override Task SendAsync(ArraySegment<byte> buffer, WebSocketMessageType messageType, bool endOfMessage, CancellationToken cancellationToken)
        {
            if (Interlocked.Increment(ref activeSends) > 1)
                HadConcurrentSend = true;
            try
            {
                var text = Encoding.UTF8.GetString(buffer.Array!, buffer.Offset, buffer.Count);
                outbound.Enqueue(text);
                NotifyWaiters(text);
                return Task.CompletedTask;
            }
            finally
            {
                Interlocked.Decrement(ref activeSends);
            }
        }

        private void NotifyWaiters(string text)
        {
            foreach (var (fragment, waiter) in waiters)
            {
                if (text.Contains(fragment, StringComparison.Ordinal))
                    waiter.TrySetResult();
            }
        }
    }
}
