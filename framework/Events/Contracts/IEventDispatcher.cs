namespace Larasharp.Framework.Events.Contracts;

/// <summary>Dispatches events to listeners.</summary>
public interface IEventDispatcher
{
    /// <summary>Awaits inline listeners in order and queues the others.</summary>
    /// <param name="value">The event.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>A task that completes when inline listeners are done and queued listeners are dispatched.</returns>
    Task DispatchAsync(object value, CancellationToken cancellationToken);
}
