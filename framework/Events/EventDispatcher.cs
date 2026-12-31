using Larasharp.Framework.Events.Contracts;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Queue;

namespace Larasharp.Framework.Events;

/// <summary>
/// The <c>Event</c> service. Listener discovery happens once per registry version; the C# <c>event</c> keyword is not used.
/// </summary>
public sealed class EventDispatcher : IEventDispatcher
{
    private readonly EventDeferralScope deferral = new();
    private readonly RuntimeListeners runtimeListeners;
    private readonly RuntimeListeners subscriberListeners = new();
    private readonly QueueManager queue;
    private readonly IEventDispatchInterceptor[] interceptors;
    private readonly DispatchScope? scope;
    private bool attachingSubscribers;

    /// <summary>
    /// Initializes a new instance of the <see cref="EventDispatcher"/> class from the registry's listeners and DI subscribers.
    /// Listeners come from the queue's services when registered there, otherwise from their parameterless constructor.
    /// </summary>
    /// <param name="queue">The queue for queued listeners.</param>
    public EventDispatcher(QueueManager queue)
        : this(queue, ResolveInterceptors(queue), ResolveRuntimeListeners(queue))
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="EventDispatcher"/> class with explicit dispatch interceptors.
    /// </summary>
    /// <param name="queue">The queue for queued listeners.</param>
    /// <param name="interceptors">Interceptors notified before listeners execute.</param>
    public EventDispatcher(QueueManager queue, IEnumerable<IEventDispatchInterceptor> interceptors)
        : this(queue, interceptors, ResolveRuntimeListeners(queue))
    {
    }

    internal EventDispatcher(QueueManager queue, IEnumerable<IEventDispatchInterceptor> interceptors, RuntimeListeners runtimeListeners)
    {
        ArgumentNullException.ThrowIfNull(interceptors);
        ArgumentNullException.ThrowIfNull(runtimeListeners);
        this.queue = queue;
        this.interceptors = [.. interceptors];
        this.runtimeListeners = runtimeListeners;
        scope = queue.Jobs.Services?.GetService(typeof(DispatchScope)) as DispatchScope;
        if (queue.Jobs.Services?.GetService(typeof(IEnumerable<IEventSubscriber>)) is IEnumerable<IEventSubscriber> subscribers)
        {
            attachingSubscribers = true;
            try
            {
                foreach (var subscriber in subscribers)
                    subscriber.Subscribe(this);
            }
            finally
            {
                attachingSubscribers = false;
            }
        }
    }

    private RuntimeListeners TargetListeners => attachingSubscribers ? subscriberListeners : runtimeListeners;

    private static IEnumerable<IEventDispatchInterceptor> ResolveInterceptors(QueueManager queue)
    {
        ArgumentNullException.ThrowIfNull(queue);
        return queue.Jobs.Services?.GetService(typeof(IEnumerable<IEventDispatchInterceptor>)) as IEnumerable<IEventDispatchInterceptor>
            ?? [];
    }

    private static RuntimeListeners ResolveRuntimeListeners(QueueManager queue)
    {
        ArgumentNullException.ThrowIfNull(queue);
        return queue.Jobs.Services?.GetService(typeof(RuntimeListeners)) as RuntimeListeners
            ?? new RuntimeListeners();
    }

    /// <summary>Gets every discovered registration ordered by event and listener name.</summary>
    public IReadOnlyList<ListenerEntry> Entries =>
        Array.AsReadOnly(Catalog.Entries);

    private ListenerCatalog Catalog => ListenerCatalog.For(queue.Jobs.Registry);

    /// <summary>Registers a runtime async closure listener for <typeparamref name="TEvent"/>.</summary>
    public EventDispatcher Listen<TEvent>(Func<TEvent, CancellationToken, Task> handler)
        where TEvent : class
    {
        TargetListeners.AddTyped(handler);
        return this;
    }

    /// <summary>Registers a runtime synchronous closure listener for <typeparamref name="TEvent"/>.</summary>
    public EventDispatcher Listen<TEvent>(Action<TEvent> handler)
        where TEvent : class
    {
        ArgumentNullException.ThrowIfNull(handler);
        return Listen<TEvent>((value, _) => { handler(value); return Task.CompletedTask; });
    }

    /// <summary>Registers a wildcard listener matching event short or full type names using <c>*</c>.</summary>
    public EventDispatcher Listen(string pattern, Func<string, object, CancellationToken, Task> handler)
    {
        TargetListeners.AddWildcard(pattern, handler);
        return this;
    }

    /// <summary>Registers all handlers defined by <paramref name="subscriber"/>.</summary>
    public EventDispatcher Subscribe(IEventSubscriber subscriber)
    {
        ArgumentNullException.ThrowIfNull(subscriber);
        subscriber.Subscribe(this);
        return this;
    }

    /// <summary>Removes runtime closure listeners registered for <typeparamref name="TEvent"/>.</summary>
    public EventDispatcher Forget<TEvent>()
        where TEvent : class => Forget(typeof(TEvent));

    /// <summary>Removes runtime closure listeners registered for <paramref name="eventType"/>.</summary>
    public EventDispatcher Forget(Type eventType)
    {
        runtimeListeners.RemoveTyped(eventType);
        subscriberListeners.RemoveTyped(eventType);
        return this;
    }

    /// <summary>Removes all registered wildcard listeners.</summary>
    public EventDispatcher ForgetWildcards()
    {
        runtimeListeners.ClearWildcards();
        subscriberListeners.ClearWildcards();
        return this;
    }

    /// <summary>Checks whether any discovered or runtime listener matches <typeparamref name="TEvent"/>.</summary>
    public bool HasListeners<TEvent>()
        where TEvent : class => HasListeners(typeof(TEvent));

    /// <summary>Checks whether any discovered or runtime listener matches <paramref name="eventType"/>.</summary>
    public bool HasListeners(Type eventType)
    {
        ArgumentNullException.ThrowIfNull(eventType);
        return Catalog.Match(eventType).Length > 0 || runtimeListeners.HasMatch(eventType) || subscriberListeners.HasMatch(eventType);
    }

    /// <inheritdoc />
    public Task DispatchAsync(object value, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (deferral.TryCapture(value))
            return Task.CompletedTask;
        cancellationToken.ThrowIfCancellationRequested();
        var concrete = value.GetType();
        var entries = Catalog.Match(concrete);
        Validate(entries, concrete);
        if (concrete.IsDefined(typeof(AfterCommitAttribute), true) && AmbientTransaction.Current is { } transaction)
        {
            AfterCommit(transaction, (dispatcher, token) => dispatcher.DeliverAllAsync(entries, concrete, value, token));
            return Task.CompletedTask;
        }
        return DeliverAllAsync(entries, concrete, value, cancellationToken);
    }

    /// <inheritdoc />
    public Task DeferAsync(Func<Task> work, CancellationToken cancellationToken, params Type[] events) =>
        deferral.DeferAsync(work, DispatchAsync, events, cancellationToken);

    /// <inheritdoc />
    public Task<TResult> DeferAsync<TResult>(Func<Task<TResult>> work, CancellationToken cancellationToken, params Type[] events) =>
        deferral.DeferAsync(work, DispatchAsync, events, cancellationToken);

    private void Validate(ListenerEntry[] entries, Type concrete)
    {
        if (concrete.IsDefined(typeof(InlineEventAttribute), true) && entries.Any(entry => entry.Queued))
            throw new InvalidOperationException($"Cannot queue a listener for {concrete.Name}.");
        foreach (var entry in entries)
        {
            if (!entry.Queued)
                continue;
            _ = queue.Jobs.Registry.Resolve(JobRegistry.NameOf(concrete));
            _ = queue.Jobs.Registry.Resolve(JobRegistry.NameOf(entry.Event));
        }
    }

    private async Task DeliverAllAsync(ListenerEntry[] entries, Type concrete, object value, CancellationToken cancellationToken)
    {
        var eventName = concrete.Name;
        var listenerCount = entries.Length + runtimeListeners.CountMatches(concrete) + subscriberListeners.CountMatches(concrete);
        using var activity = EventTelemetry.StartDispatch(eventName, listenerCount);
        try
        {
            foreach (var interceptor in interceptors)
            {
                if (value is IStoppableEvent { IsPropagationStopped: true })
                    return;
                cancellationToken.ThrowIfCancellationRequested();
                await interceptor.OnDispatchedAsync(value, cancellationToken).ConfigureAwait(false);
            }
            foreach (var entry in entries)
            {
                if (value is IStoppableEvent { IsPropagationStopped: true })
                    return;
                cancellationToken.ThrowIfCancellationRequested();
                await DeliverAsync(entry, value, cancellationToken).ConfigureAwait(false);
            }
            if (value is IStoppableEvent { IsPropagationStopped: true })
                return;
            await subscriberListeners.DeliverAsync(concrete, value, cancellationToken).ConfigureAwait(false);
            if (value is IStoppableEvent { IsPropagationStopped: true })
                return;
            await runtimeListeners.DeliverAsync(concrete, value, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            EventTelemetry.ListenerFailed(activity, eventName, error);
            throw;
        }
    }

    private Task DeliverAsync(ListenerEntry entry, object value, CancellationToken cancellationToken)
    {
        if (entry.Queued)
            return EnqueueAsync(entry, value, cancellationToken);
        if (entry.AfterCommit && AmbientTransaction.Current is { } transaction)
        {
            AfterCommit(transaction, (dispatcher, token) =>
                value is IStoppableEvent { IsPropagationStopped: true }
                    ? Task.CompletedTask
                    : dispatcher.InvokeAsync(entry, value, token));
            return Task.CompletedTask;
        }
        return InvokeAsync(entry, value, cancellationToken);
    }

    /// <summary>Delivers after the commit in the isolation scope of the dispatch. A dispatch whose services ended by then gets new ones.</summary>
    private void AfterCommit(ITransactionContext transaction, Func<EventDispatcher, CancellationToken, Task> deliver) =>
        transaction.AfterCommit(queue.ScheduledJobs.KeepIsolation(token => scope is { Ended: true }
            ? queue.ScheduledJobs.RunAsync(live => deliver(live.Jobs.Services!.GetRequiredService<EventDispatcher>(), token))
            : deliver(this, token)));

    private Task EnqueueAsync(ListenerEntry entry, object value, CancellationToken cancellationToken)
    {
        string? dynamicConnection = null;
        string? dynamicQueue = null;
        TimeSpan? dynamicDelay = null;
        IReadOnlyList<TimeSpan>? backoff = null;
        DateTimeOffset? retryUntil = null;
        if (entry.HasQueuedHooks)
        {
            var listener = queue.Jobs.Create(entry.Listener);
            if (!ListenerTypes.ShouldQueue(listener, entry.Event, value))
                return Task.CompletedTask;
            dynamicConnection = ListenerTypes.ViaConnection(listener, entry.Event, value);
            dynamicQueue = ListenerTypes.ViaQueue(listener, entry.Event, value);
            dynamicDelay = ListenerTypes.Delay(listener, entry.Event, value);
            backoff = ListenerTypes.Backoff(listener, entry.Event);
            retryUntil = ListenerTypes.RetryUntil(listener, entry.Event, value, queue.ScheduledJobs.Time.GetUtcNow());
        }

        if (dynamicDelay < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(value), dynamicDelay, "Queued listener delay must not be negative.");

        var delay = dynamicDelay ?? (entry.QueueOptions is { DelaySeconds: > 0 } opts ? TimeSpan.FromSeconds(opts.DelaySeconds) : TimeSpan.Zero);
        var options = new DispatchOptions
        {
            Connection = dynamicConnection ?? entry.Connection,
            Queue = dynamicQueue ?? entry.Queue,
            Delay = delay,
            AfterCommit = entry.AfterCommit,
        };
        return queue.Jobs.DispatchAsync(QueuedListenerJob.For(entry, value, backoff, retryUntil), options, cancellationToken);
    }

    private Task InvokeAsync(ListenerEntry entry, object value, CancellationToken cancellationToken) =>
        ListenerTypes.InvokeAsync(queue.Jobs.Create(entry.Listener), entry.Event, value, cancellationToken);
}
