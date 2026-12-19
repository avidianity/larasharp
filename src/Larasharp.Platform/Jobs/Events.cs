using System.Reflection;

namespace Larasharp.Platform.Jobs;

/// <summary>Handles one event type. Register listeners by putting them in a scanned assembly.</summary>
/// <typeparam name="TEvent">The event, a small past-tense record that carries IDs only.</typeparam>
public interface IListener<in TEvent>
    where TEvent : class
{
    /// <summary>Handles the event.</summary>
    /// <param name="value">The event.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>A task that completes when handled.</returns>
    Task HandleAsync(TEvent value, CancellationToken cancellationToken);
}

/// <summary>Marks a listener that runs on the queue after the commit. Queued listeners must tolerate running twice.</summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class ShouldQueueAttribute : Attribute;

/// <summary>Dispatches events to listeners.</summary>
public interface IEventDispatcher
{
    /// <summary>Awaits inline listeners in order and queues the others.</summary>
    /// <param name="value">The event.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>A task that completes when inline listeners are done and queued listeners are dispatched.</returns>
    Task DispatchAsync(object value, CancellationToken cancellationToken);
}

/// <summary>One listener registration, as shown by <c>event:list</c>.</summary>
/// <param name="Event">The event type.</param>
/// <param name="Listener">The listener type.</param>
/// <param name="Queued">Whether it runs on the queue.</param>
public sealed record ListenerEntry(Type Event, Type Listener, bool Queued);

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
                await queue.DispatchAsync(QueuedListenerJob.For(queue.Runtime.Registry, entry, value), new Dispatch { AfterCommit = true }, cancellationToken)
                    .ConfigureAwait(false);
            else
                await ListenerTypes.InvokeAsync(queue.Runtime.Create(entry.Listener), entry.Event, value, cancellationToken)
                    .ConfigureAwait(false);
        }
    }
}

/// <summary>Runs a queued listener; it stores the event's type name and JSON.</summary>
public sealed class QueuedListenerJob : Job
{
    /// <summary>Gets the listener's registered name.</summary>
    public required string Listener { get; init; }

    /// <summary>Gets the event's registered name.</summary>
    public required string Event { get; init; }

    /// <summary>Gets the event as JSON.</summary>
    public required string Data { get; init; }

    /// <inheritdoc />
    public override Task HandleAsync(JobContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var registry = context.Runtime.Registry;
        var listener = context.Runtime.Create(registry.Resolve(Listener));
        return ListenerTypes.InvokeAsync(listener, registry.Resolve(Event), registry.Deserialize(Event, Data), cancellationToken);
    }

    internal static QueuedListenerJob For(JobRegistry registry, ListenerEntry entry, object value) => new()
    {
        Listener = JobRegistry.NameOf(entry.Listener),
        Event = JobRegistry.NameOf(entry.Event),
        Data = JobRegistry.Serialize(value),
    };
}

internal static class ListenerTypes
{
    public static IEnumerable<Type> EventsOf(Type type) =>
        type.GetInterfaces()
            .Where(contract => contract.IsGenericType && contract.GetGenericTypeDefinition() == typeof(IListener<>))
            .Select(contract => contract.GetGenericArguments()[0]);

    public static Task InvokeAsync(object listener, Type handled, object value, CancellationToken cancellationToken)
    {
        var method = typeof(IListener<>).MakeGenericType(handled).GetMethod(nameof(IListener<>.HandleAsync))!;
        try
        {
            return (Task)method.Invoke(listener, [value, cancellationToken])!;
        }
        catch (TargetInvocationException exception) when (exception.InnerException is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(exception.InnerException);
            throw;
        }
    }
}
