using Larasharp.Framework.Database;
using Larasharp.Framework.Events.Contracts;
using Larasharp.Framework.Queue;

namespace Larasharp.Framework.Events;

/// <summary>
/// The <c>Event</c> service. Listener discovery happens once at startup; the C# <c>event</c> keyword is not used.
/// </summary>
public sealed class EventDispatcher : IEventDispatcher
{
    private readonly AsyncLocal<Deferral?> deferral = new();
    private readonly ListenerEntry[] listeners;
    private readonly QueueManager queue;

    /// <summary>
    /// Initializes a new instance of the <see cref="EventDispatcher"/> class from the registry's listeners.
    /// Listeners come from the queue's services when registered there, otherwise from their parameterless constructor.
    /// </summary>
    /// <param name="queue">The queue for queued listeners.</param>
    public EventDispatcher(QueueManager queue)
    {
        ArgumentNullException.ThrowIfNull(queue);
        this.queue = queue;
        listeners = queue.Runtime.Registry.Types
            .SelectMany(type => ListenerTypes.EventsOf(type).Select(handled =>
            {
                var queued = type.IsDefined(typeof(ShouldQueueAttribute), false);
                return new ListenerEntry(handled, type, queued)
                {
                    AfterCommit = queued || type.IsDefined(typeof(AfterCommitAttribute), true),
                };
            }))
            .OrderBy(entry => entry.Event.FullName, StringComparer.Ordinal)
            .ThenBy(entry => entry.Listener.FullName, StringComparer.Ordinal).ToArray();
    }

    /// <summary>Gets every registration ordered by event and listener name.</summary>
    public IReadOnlyList<ListenerEntry> Entries =>
        Array.AsReadOnly(listeners);

    /// <inheritdoc />
    public Task DispatchAsync(object value, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(value);
        var concrete = value.GetType();
        if (deferral.Value?.Match(concrete) is { } scope)
        {
            scope.Add(value);
            return Task.CompletedTask;
        }
        var entries = MatchEntries(concrete);
        Validate(entries, concrete);
        if (concrete.IsDefined(typeof(AfterCommitAttribute), true) && DatabaseTransaction.Current is { } transaction)
        {
            transaction.AfterCommit(token => DeliverAllAsync(entries, value, token));
            return Task.CompletedTask;
        }
        return DeliverAllAsync(entries, value, cancellationToken);
    }

    /// <summary>Defers matching events until <paramref name="work"/> completes, then dispatches them in order.</summary>
    /// <param name="work">The work to execute while deferring events.</param>
    /// <param name="cancellationToken">A cancellation token for dispatching deferred events.</param>
    /// <param name="events">Event types to defer, or empty to defer all events.</param>
    /// <returns>A task that completes after deferred events have been dispatched.</returns>
    public async Task DeferAsync(Func<Task> work, CancellationToken cancellationToken, params Type[] events)
    {
        ArgumentNullException.ThrowIfNull(work);
        await DeferAsync(async () =>
        {
            await work().ConfigureAwait(false);
            return true;
        }, cancellationToken, events).ConfigureAwait(false);
    }

    /// <summary>Defers matching events until <paramref name="work"/> completes, then dispatches them in order.</summary>
    /// <typeparam name="TResult">The result type.</typeparam>
    /// <param name="work">The work to execute while deferring events.</param>
    /// <param name="cancellationToken">A cancellation token for dispatching deferred events.</param>
    /// <param name="events">Event types to defer, or empty to defer all events.</param>
    /// <returns>The result returned by <paramref name="work"/>.</returns>
    public async Task<TResult> DeferAsync<TResult>(Func<Task<TResult>> work, CancellationToken cancellationToken, params Type[] events)
    {
        ArgumentNullException.ThrowIfNull(work);
        ArgumentNullException.ThrowIfNull(events);
        if (events.Any(type => type is null))
            throw new ArgumentException("Event types must not contain null elements.", nameof(events));
        var previous = deferral.Value;
        var scope = new Deferral(events, previous);
        deferral.Value = scope;
        try
        {
            var result = await work().ConfigureAwait(false);
            deferral.Value = previous;
            foreach (var pending in scope.Snapshot())
                await DispatchAsync(pending, cancellationToken).ConfigureAwait(false);
            return result;
        }
        finally
        {
            deferral.Value = previous;
        }
    }

    private ListenerEntry[] MatchEntries(Type concrete) =>
        [.. listeners.Where(entry => entry.Event.IsAssignableFrom(concrete))
            .OrderByDescending(entry => entry.Event == concrete)
            .DistinctBy(entry => entry.Listener)];

    private void Validate(ListenerEntry[] entries, Type concrete)
    {
        if (concrete.IsDefined(typeof(InlineEventAttribute), true) && entries.Any(entry => entry.Queued))
            throw new InvalidOperationException($"Cannot queue a listener for {concrete.Name}.");
        foreach (var entry in entries)
        {
            if (!entry.Queued)
                continue;
            _ = queue.Runtime.Registry.Resolve(JobRegistry.NameOf(concrete));
            _ = queue.Runtime.Registry.Resolve(JobRegistry.NameOf(entry.Event));
        }
    }

    private async Task DeliverAllAsync(ListenerEntry[] entries, object value, CancellationToken cancellationToken)
    {
        foreach (var entry in entries)
            await DeliverAsync(entry, value, cancellationToken).ConfigureAwait(false);
    }

    private Task DeliverAsync(ListenerEntry entry, object value, CancellationToken cancellationToken)
    {
        if (entry.Queued)
            return queue.DispatchAsync(QueuedListenerJob.For(entry, value), new DispatchOptions { AfterCommit = true }, cancellationToken);
        if (entry.AfterCommit && DatabaseTransaction.Current is { } transaction)
        {
            transaction.AfterCommit(token => InvokeAsync(entry, value, token));
            return Task.CompletedTask;
        }
        return InvokeAsync(entry, value, cancellationToken);
    }

    private Task InvokeAsync(ListenerEntry entry, object value, CancellationToken cancellationToken) =>
        ListenerTypes.InvokeAsync(queue.Runtime.Create(entry.Listener), entry.Event, value, cancellationToken);

    private sealed class Deferral(Type[] filter, Deferral? parent)
    {
        private readonly Lock gate = new();
        private readonly List<object> events = [];

        public Deferral? Match(Type concrete) =>
            Captures(concrete) ? this : parent?.Match(concrete);

        private bool Captures(Type concrete) =>
            filter.Length == 0 || filter.Any(type => type.IsAssignableFrom(concrete));

        public void Add(object value)
        {
            lock (gate)
                events.Add(value);
        }

        public object[] Snapshot()
        {
            lock (gate)
                return [.. events];
        }
    }
}
