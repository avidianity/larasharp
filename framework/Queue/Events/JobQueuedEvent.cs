namespace Larasharp.Framework.Queue.Events;

/// <summary>Raised when a job is dispatched onto a queue connection.</summary>
/// <param name="Connection">The connection name.</param>
/// <param name="Queue">The queue name.</param>
/// <param name="Payload">The queued job payload.</param>
/// <param name="AvailableAt">When the job becomes available.</param>
public sealed record JobQueuedEvent(string Connection, string Queue, JobPayload Payload, DateTimeOffset AvailableAt);
