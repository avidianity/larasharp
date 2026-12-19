using Larasharp.Framework.Queue;

namespace Larasharp.Framework.Events;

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
