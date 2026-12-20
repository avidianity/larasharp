namespace Larasharp.Framework.Events;

/// <summary>One listener registration, as shown by <c>event:list</c>.</summary>
/// <param name="Event">The event type.</param>
/// <param name="Listener">The listener type.</param>
/// <param name="Queued">Whether it runs on the queue.</param>
public sealed record ListenerEntry(Type Event, Type Listener, bool Queued)
{
    /// <summary>Gets a value indicating whether the listener waits for the ambient transaction to commit.</summary>
    public bool AfterCommit { get; init; }
}
