using Larasharp.Framework.Queue.Contracts;

namespace Larasharp.Framework.Events.Contracts;

/// <summary>Optional lifecycle hooks for queued event listeners marked with <see cref="ShouldQueueAttribute"/>.</summary>
/// <typeparam name="TEvent">The event type.</typeparam>
public interface IQueuedListener<in TEvent> : IListener<TEvent>
    where TEvent : class
{
    /// <summary>Determines whether the listener should be queued for <paramref name="value"/>.</summary>
    bool ShouldQueue(TEvent value) => true;

    /// <summary>Returns an optional queue connection name overriding <see cref="ShouldQueueAttribute.Connection"/>.</summary>
    string? ViaConnection(TEvent value) => null;

    /// <summary>Returns an optional queue name overriding <see cref="ShouldQueueAttribute.Queue"/>.</summary>
    string? ViaQueue(TEvent value) => null;

    /// <summary>Returns an optional per-event delay overriding <see cref="ShouldQueueAttribute.DelaySeconds"/>.</summary>
    TimeSpan? Delay(TEvent value) => null;

    /// <summary>Gets optional retry backoff delays between attempts.</summary>
    IReadOnlyList<TimeSpan>? Backoff => null;

    /// <summary>Returns an optional deadline after which no further retry attempt starts.</summary>
    DateTimeOffset? RetryUntil(TEvent value, DateTimeOffset now) => null;

    /// <summary>Returns optional job middleware wrapping each attempt for <paramref name="value"/>.</summary>
    IReadOnlyList<IJobMiddleware> Middleware(TEvent value) => [];

    /// <summary>Runs once after all retry attempts for the queued listener have failed.</summary>
    Task FailedAsync(TEvent value, Exception exception, CancellationToken cancellationToken) => Task.CompletedTask;
}
