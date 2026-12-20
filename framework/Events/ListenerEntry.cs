namespace Larasharp.Framework.Events;

/// <summary>One listener registration, as shown by <c>event:list</c>.</summary>
/// <param name="Event">The event type.</param>
/// <param name="Listener">The listener type.</param>
/// <param name="Queued">Whether it runs on the queue.</param>
public sealed record ListenerEntry(Type Event, Type Listener, bool Queued)
{
    /// <summary>Gets a value indicating whether the listener waits for the ambient transaction to commit.</summary>
    public bool AfterCommit { get; init; }

    /// <summary>Gets the configured queue connection for queued listeners, if any.</summary>
    public string? Connection { get; init; }

    /// <summary>Gets the configured queue name for queued listeners, if any.</summary>
    public string? Queue { get; init; }

    internal ShouldQueueAttribute? QueueOptions { get; init; }

    internal bool HasQueuedHooks { get; init; }
}
