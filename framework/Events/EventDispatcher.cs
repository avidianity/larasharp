using Larasharp.Framework.Events.Contracts;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Queue;

namespace Larasharp.Framework.Events;

/// <summary>
/// The <c>Event</c> service. Listener discovery happens once per registry; the C# <c>event</c> keyword is not used.
/// </summary>
public sealed class EventDispatcher : IEventDispatcher
{
    private readonly EventDeferralScope deferral = new();
    private readonly ListenerCatalog catalog;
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
        catalog = ListenerCatalog.For(queue.Runtime.Registry);
    }

    /// <summary>Gets every registration ordered by event and listener name.</summary>
    public IReadOnlyList<ListenerEntry> Entries =>
        Array.AsReadOnly(catalog.Entries);

    /// <inheritdoc />
    public Task DispatchAsync(object value, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (deferral.TryCapture(value))
            return Task.CompletedTask;
        cancellationToken.ThrowIfCancellationRequested();
        var concrete = value.GetType();
        var entries = catalog.Match(concrete);
        Validate(entries, concrete);
        if (concrete.IsDefined(typeof(AfterCommitAttribute), true) && AmbientTransaction.Current is { } transaction)
        {
            transaction.AfterCommit(token => DeliverAllAsync(entries, value, token));
            return Task.CompletedTask;
        }
        return DeliverAllAsync(entries, value, cancellationToken);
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
            _ = queue.Runtime.Registry.Resolve(JobRegistry.NameOf(concrete));
            _ = queue.Runtime.Registry.Resolve(JobRegistry.NameOf(entry.Event));
        }
    }

    private async Task DeliverAllAsync(ListenerEntry[] entries, object value, CancellationToken cancellationToken)
    {
        foreach (var entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await DeliverAsync(entry, value, cancellationToken).ConfigureAwait(false);
        }
    }

    private Task DeliverAsync(ListenerEntry entry, object value, CancellationToken cancellationToken)
    {
        if (entry.Queued)
            return EnqueueAsync(entry, value, cancellationToken);
        if (entry.AfterCommit && AmbientTransaction.Current is { } transaction)
        {
            transaction.AfterCommit(token => InvokeAsync(entry, value, token));
            return Task.CompletedTask;
        }
        return InvokeAsync(entry, value, cancellationToken);
    }

    private Task EnqueueAsync(ListenerEntry entry, object value, CancellationToken cancellationToken)
    {
        TimeSpan? dynamicDelay = null;
        IReadOnlyList<TimeSpan>? backoff = null;
        if (entry.HasQueuedHooks)
        {
            var listener = queue.Runtime.Create(entry.Listener);
            if (!ListenerTypes.ShouldQueue(listener, entry.Event, value))
                return Task.CompletedTask;
            dynamicDelay = ListenerTypes.Delay(listener, entry.Event, value);
            backoff = ListenerTypes.Backoff(listener, entry.Event);
        }

        if (dynamicDelay < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(value), dynamicDelay, "Queued listener delay must not be negative.");

        var delay = dynamicDelay ?? (entry.QueueOptions is { DelaySeconds: > 0 } opts ? TimeSpan.FromSeconds(opts.DelaySeconds) : TimeSpan.Zero);
        var options = new DispatchOptions
        {
            Connection = entry.Connection,
            Queue = entry.Queue,
            Delay = delay,
            AfterCommit = entry.AfterCommit,
        };
        return queue.DispatchAsync(QueuedListenerJob.For(entry, value, backoff), options, cancellationToken);
    }

    private Task InvokeAsync(ListenerEntry entry, object value, CancellationToken cancellationToken) =>
        ListenerTypes.InvokeAsync(queue.Runtime.Create(entry.Listener), entry.Event, value, cancellationToken);
}
