using Larasharp.Framework.Events;
using Larasharp.Framework.Events.Contracts;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Drivers;
using Larasharp.Framework.Queue.Locks;
using Larasharp.Framework.Support;
using Xunit;

namespace Larasharp.Tests.Unit.Events;

public sealed class EventInterceptorTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task DispatchesToExplicitAndDiResolvedInterceptorsAndRespectsStoppableEvents()
    {
        var log = new List<string>();
        await using var provider = new ServiceCollection()
            .AddSingleton<IEventDispatchInterceptor>(new RecordingInterceptor("di", log))
            .BuildServiceProvider();

        var clock = new Clock();
        var queue = new QueueManager(new QueueSetup
        {
            Connections = [new QueueConnection("sync", new SyncQueueDriver())],
            Default = "sync",
            Registry = new JobRegistry(),
            Atomics = new MemoryAtomicStore(clock),
            Time = clock,
            Services = provider,
        });

        var diDispatcher = new EventDispatcher(queue);
        diDispatcher.Listen<SampleSignal>(signal => log.Add("listener:" + signal.Name));
        await diDispatcher.DispatchAsync(new SampleSignal("one"), Token);
        Assert.Equal(["di:one", "listener:one"], log);

        // Interceptor runs before listeners even when a listener throws or stops propagation.
        log.Clear();
        var throwingDispatcher = new EventDispatcher(queue, [new RecordingInterceptor("broadcast", log)]);
        throwingDispatcher.Listen<SampleSignal>(_ => throw new InvalidOperationException("listener failed"));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            throwingDispatcher.DispatchAsync(new SampleSignal("boom"), Token));
        Assert.Equal(["broadcast:boom"], log);

        log.Clear();
        var stoppingDispatcher = new EventDispatcher(queue, [new RecordingInterceptor("broadcast", log)]);
        stoppingDispatcher.Listen<StoppableSignal>(signal =>
        {
            log.Add("listener:stop");
            signal.IsPropagationStopped = true;
        });
        await stoppingDispatcher.DispatchAsync(new StoppableSignal("stopped"), Token);
        Assert.Equal(["broadcast:stopped", "listener:stop"], log);

        log.Clear();
        var explicitDispatcher = new EventDispatcher(queue, [
            new RecordingInterceptor("first", log, stopAfter: true),
            new RecordingInterceptor("second", log),
        ]);
        await explicitDispatcher.DispatchAsync(new StoppableSignal("halt"), Token);
        Assert.Equal(["first:halt"], log);
    }

    private sealed record SampleSignal(string Name);

    private sealed class StoppableSignal(string name) : IStoppableEvent
    {
        public string Name { get; } = name;
        public bool IsPropagationStopped { get; set; }
    }

    private sealed class RecordingInterceptor(string tag, List<string> log, bool stopAfter = false) : IEventDispatchInterceptor
    {
        public Task OnDispatchedAsync(object value, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (value is SampleSignal sample)
                log.Add($"{tag}:{sample.Name}");
            else if (value is StoppableSignal stoppable)
            {
                log.Add($"{tag}:{stoppable.Name}");
                if (stopAfter)
                    stoppable.IsPropagationStopped = true;
            }
            return Task.CompletedTask;
        }
    }
}
