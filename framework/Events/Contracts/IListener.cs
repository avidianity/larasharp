namespace Larasharp.Framework.Events.Contracts;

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
