using Larasharp.Framework.Events.Contracts;
using Larasharp.Framework.Queue;

namespace Larasharp.Framework.Events;

/// <summary>
/// The <c>Event</c> service. Listener discovery happens once at startup; the C# <c>event</c> keyword is not used.
/// </summary>
public sealed class EventDispatcher : IEventDispatcher
{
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
                new ListenerEntry(handled, type, type.IsDefined(typeof(ShouldQueueAttribute), false))))
            .OrderBy(entry => entry.Event.FullName, StringComparer.Ordinal)
            .ThenBy(entry => entry.Listener.FullName, StringComparer.Ordinal).ToArray();
    }

    /// <summary>Gets every registration ordered by event and listener name.</summary>
    public IReadOnlyList<ListenerEntry> Entries =>
        Array.AsReadOnly(listeners);

    /// <inheritdoc />
    public async Task DispatchAsync(object value, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(value);
        var concrete = value.GetType();
        var entries = listeners.Where(entry => entry.Event.IsAssignableFrom(concrete))
            .OrderByDescending(entry => entry.Event == concrete)
            .DistinctBy(entry => entry.Listener);
        foreach (var entry in entries)
        {
            if (entry.Queued && concrete.IsDefined(typeof(InlineEventAttribute), true))
                throw new InvalidOperationException($"Cannot queue a listener for {concrete.Name}.");
            if (entry.Queued)
                await queue.DispatchAsync(QueuedListenerJob.For(entry, value), new DispatchOptions { AfterCommit = true }, cancellationToken)
                    .ConfigureAwait(false);
            else
                await ListenerTypes.InvokeAsync(queue.Runtime.Create(entry.Listener), entry.Event, value, cancellationToken)
                    .ConfigureAwait(false);
        }
    }
}
