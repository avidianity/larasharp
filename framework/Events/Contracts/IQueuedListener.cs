namespace Larasharp.Framework.Events.Contracts;

/// <summary>Optional lifecycle hooks for queued event listeners marked with <see cref="ShouldQueueAttribute"/>.</summary>
/// <typeparam name="TEvent">The event type.</typeparam>
public interface IQueuedListener<in TEvent> : IListener<TEvent>
    where TEvent : class
{
    /// <summary>Determines whether the listener should be queued for <paramref name="value"/>.</summary>
    bool ShouldQueue(TEvent value) => true;

    /// <summary>Returns an optional per-event delay overriding <see cref="ShouldQueueAttribute.DelaySeconds"/>.</summary>
    TimeSpan? Delay(TEvent value) => null;

    /// <summary>Gets optional retry backoff delays between attempts.</summary>
    IReadOnlyList<TimeSpan>? Backoff => null;

    /// <summary>Runs once after all retry attempts for the queued listener have failed.</summary>
    Task FailedAsync(TEvent value, Exception exception, CancellationToken cancellationToken) => Task.CompletedTask;
}
