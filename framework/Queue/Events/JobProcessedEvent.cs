namespace Larasharp.Framework.Queue.Events;

/// <summary>Raised after a job attempt succeeds.</summary>
/// <param name="Connection">The connection name.</param>
/// <param name="Queue">The queue name.</param>
/// <param name="Payload">The job payload.</param>
/// <param name="Attempt">The attempt number.</param>
/// <param name="Duration">How long the attempt took.</param>
public sealed record JobProcessedEvent(string Connection, string Queue, JobPayload Payload, int Attempt, TimeSpan Duration);
