using Larasharp.Framework.Events.Contracts;
using Larasharp.Framework.Queue;

namespace Larasharp.Framework.Events;

/// <summary>
/// The <c>Event</c> service. Listener discovery happens once at startup; the C# <c>event</c> keyword is not used.
/// </summary>
public sealed class EventDispatcher : IEventDispatcher
{
    private readonly Dictionary<Type, ListenerEntry[]> listeners;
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
            .GroupBy(entry => entry.Event)
            .ToDictionary(group => group.Key, group => group.OrderBy(entry => entry.Listener.FullName, StringComparer.Ordinal).ToArray());
    }

    /// <summary>Gets every registration ordered by event and listener name.</summary>
    public IReadOnlyList<ListenerEntry> Entries =>
        [.. listeners.Values.SelectMany(entries => entries).OrderBy(entry => entry.Event.FullName, StringComparer.Ordinal)];

    /// <inheritdoc />
    public async Task DispatchAsync(object value, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (!listeners.TryGetValue(value.GetType(), out var entries))
            return;
        foreach (var entry in entries)
        {
            if (entry.Queued)
                await queue.DispatchAsync(QueuedListenerJob.For(queue.Runtime.Registry, entry, value), new DispatchOptions { AfterCommit = true }, cancellationToken)
                    .ConfigureAwait(false);
            else
                await ListenerTypes.InvokeAsync(queue.Runtime.Create(entry.Listener), entry.Event, value, cancellationToken)
                    .ConfigureAwait(false);
        }
    }
}
