namespace Larasharp.Framework.Queue.Drivers;

/// <summary>
/// The <c>sync</c> driver: <see cref="QueueManager"/> runs each job at once in the caller, once, ignoring delay.
/// A failure runs the job's failed hook and propagates to the caller, as in Laravel.
/// </summary>
public sealed class SyncQueueDriver : NullQueueDriver
{
    /// <inheritdoc />
    public override Task PushAsync(JobPayload payload, DateTimeOffset availableAt, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("The sync driver runs jobs through QueueManager.DispatchAsync.");
}
