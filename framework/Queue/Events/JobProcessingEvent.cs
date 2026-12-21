namespace Larasharp.Framework.Queue.Events;

/// <summary>Raised immediately before a job attempt runs.</summary>
/// <param name="Connection">The connection name.</param>
/// <param name="Queue">The queue name.</param>
/// <param name="Payload">The job payload.</param>
/// <param name="Attempt">The attempt number.</param>
public sealed record JobProcessingEvent(string Connection, string Queue, JobPayload Payload, int Attempt);
