using Larasharp.Framework.Events;
using Larasharp.Framework.Events.Contracts;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Drivers;
using Larasharp.Framework.Queue.Locks;
using Larasharp.Framework.Queue.Contracts;
using Larasharp.Framework.Support;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using Xunit;

namespace Larasharp.Tests.Unit.Events;

public sealed class EventAuditTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task AfterCommitListenersRespectStoppableEventPropagation()
    {
        var log = new List<string>();
        var services = new ServiceCollection()
            .AddSingleton(log)
            .AddTransient<StoppableAfterCommitListener>()
            .AddTransient<StoppingSyncListener>()
            .BuildServiceProvider();
        await using var spLifetime = services.ConfigureAwait(false);

        var dispatcher = CreateDispatcher(services, typeof(StoppableAfterCommitListener), typeof(StoppingSyncListener));
        var tx = new FakeTransaction();
        using (AmbientTransaction.Enter(tx))
        {
            await dispatcher.DispatchAsync(new StoppableCommitEvent(), Token);
        }

        await tx.CommitAsync(Token);
        Assert.Equal(["sync-stopped"], log);
    }

    [Fact]
    public async Task DiamondInterfaceHierarchyPreservesAllIncomparableHandlers()
    {
        var log = new List<string>();
        var services = new ServiceCollection()
            .AddSingleton(log)
            .AddTransient<DiamondListener>()
            .BuildServiceProvider();
        await using var spLifetime = services.ConfigureAwait(false);

        var dispatcher = CreateDispatcher(services, typeof(DiamondListener));
        await dispatcher.DispatchAsync(new DiamondEvent("order-7"), Token);

        Assert.Equal(2, log.Count);
        Assert.Contains("auditable:order-7", log);
        Assert.Contains("notifiable:order-7", log);
        Assert.DoesNotContain("base:order-7", log);
    }

    [Fact]
    public async Task NullMiddlewareListOrElementsDoNotThrowNullReferenceException()
    {
        var log = new List<string>();
        var services = new ServiceCollection()
            .AddSingleton(log)
            .AddTransient<NullMiddlewareQueuedListener>()
            .BuildServiceProvider();
        await using var spLifetime = services.ConfigureAwait(false);

        var dispatcher = CreateDispatcher(services, typeof(NullMiddlewareQueuedListener), typeof(NullMiddlewareEvent));
        await dispatcher.DispatchAsync(new NullMiddlewareEvent("ok"), Token);

        Assert.Equal(["mw-before", "handled:ok", "mw-after"], log);
    }

    [Fact]
    public async Task TelemetryListenerCountIncludesRuntimeTypedAndWildcardListeners()
    {
        var activities = new ConcurrentQueue<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == "Larasharp.Events",
            Sample = (ref _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activities.Enqueue,
        };
        ActivitySource.AddActivityListener(listener);

        var log = new List<string>();
        var services = new ServiceCollection()
            .AddSingleton(log)
            .AddTransient<DiamondListener>()
            .BuildServiceProvider();
        await using var spLifetime = services.ConfigureAwait(false);

        var dispatcher = CreateDispatcher(services, typeof(DiamondListener));
        dispatcher.Listen<DiamondEvent>(_ => { });
        dispatcher.Listen("Diamond*", (_, _, _) => Task.CompletedTask);

        await dispatcher.DispatchAsync(new DiamondEvent("counted"), Token);

        var dispatchSpan = Assert.Single(activities, a => a.DisplayName == "event.dispatch DiamondEvent");
        // 2 catalog handlers (IAuditable + INotifiable) + 1 typed runtime + 1 wildcard runtime = 4.
        Assert.Equal(4, dispatchSpan.GetTagItem("event.listeners.count"));
    }

    private static EventDispatcher CreateDispatcher(IServiceProvider services, params Type[] types)
    {
        var clock = new Clock();
        var registry = new JobRegistry();
        registry.Add(typeof(QueuedListenerJob));
        foreach (var type in types)
            registry.Add(type);
        var queue = new QueueManager(new QueueSetup
        {
            Connections = [new QueueConnection("sync", new SyncQueueDriver())],
            Default = "sync",
            Registry = registry,
            Atomics = new MemoryAtomicStore(clock),
            Time = clock,
            Services = services,
        });
        return new EventDispatcher(queue);
    }

    private interface IBaseDiamondEvent
    {
        string Id { get; }
    }

    private interface IAuditableDiamondEvent : IBaseDiamondEvent;

    private interface INotifiableDiamondEvent : IBaseDiamondEvent;

    private sealed record DiamondEvent(string Id) : IAuditableDiamondEvent, INotifiableDiamondEvent;

    [SuppressMessage("Performance", "CA1812:Avoid uninstantiated internal classes", Justification = "Activated via DI by EventDispatcher.")]
    private sealed class DiamondListener(List<string> log)
        : IListener<IBaseDiamondEvent>, IListener<IAuditableDiamondEvent>, IListener<INotifiableDiamondEvent>
    {
        public Task HandleAsync(IBaseDiamondEvent value, CancellationToken cancellationToken)
        {
            log.Add("base:" + value.Id);
            return Task.CompletedTask;
        }

        public Task HandleAsync(IAuditableDiamondEvent value, CancellationToken cancellationToken)
        {
            log.Add("auditable:" + value.Id);
            return Task.CompletedTask;
        }

        public Task HandleAsync(INotifiableDiamondEvent value, CancellationToken cancellationToken)
        {
            log.Add("notifiable:" + value.Id);
            return Task.CompletedTask;
        }
    }

    private sealed class StoppableCommitEvent : IStoppableEvent
    {
        public bool IsPropagationStopped { get; private set; }
        public void StopPropagation() => IsPropagationStopped = true;
    }

    [AfterCommit]
    [SuppressMessage("Performance", "CA1812:Avoid uninstantiated internal classes", Justification = "Activated via DI by EventDispatcher.")]
    private sealed class StoppableAfterCommitListener(List<string> log) : IListener<StoppableCommitEvent>
    {
        public Task HandleAsync(StoppableCommitEvent value, CancellationToken cancellationToken)
        {
            log.Add("after-commit-ran");
            return Task.CompletedTask;
        }
    }

    [SuppressMessage("Performance", "CA1812:Avoid uninstantiated internal classes", Justification = "Activated via DI by EventDispatcher.")]
    private sealed class StoppingSyncListener(List<string> log) : IListener<StoppableCommitEvent>
    {
        public Task HandleAsync(StoppableCommitEvent value, CancellationToken cancellationToken)
        {
            log.Add("sync-stopped");
            value.StopPropagation();
            return Task.CompletedTask;
        }
    }

    private sealed record NullMiddlewareEvent(string Label);

    [ShouldQueue]
    [SuppressMessage("Performance", "CA1812:Avoid uninstantiated internal classes", Justification = "Activated via DI by EventDispatcher.")]
    private sealed class NullMiddlewareQueuedListener(List<string> log) : IQueuedListener<NullMiddlewareEvent>
    {
        public IReadOnlyList<IJobMiddleware> Middleware(NullMiddlewareEvent value) =>
            [null!, new RecordingMiddleware(log), null!];

        public Task HandleAsync(NullMiddlewareEvent value, CancellationToken cancellationToken)
        {
            log.Add("handled:" + value.Label);
            return Task.CompletedTask;
        }
    }

    private sealed class RecordingMiddleware(List<string> log) : IJobMiddleware
    {
        public async Task HandleAsync(JobContext context, Func<Task> next)
        {
            log.Add("mw-before");
            await next().ConfigureAwait(false);
            log.Add("mw-after");
        }
    }

    private sealed class FakeTransaction : ITransactionContext
    {
        private readonly Queue<Func<CancellationToken, Task>> pending = new();
        public object? Resource => null;
        public void AfterCommit(Func<CancellationToken, Task> callback) => pending.Enqueue(callback);
        public void AfterRollback(Func<CancellationToken, Task> callback) => _ = callback;

        public async Task CommitAsync(CancellationToken cancellationToken)
        {
            while (pending.TryDequeue(out var next))
                await next(cancellationToken).ConfigureAwait(false);
        }
    }
}
