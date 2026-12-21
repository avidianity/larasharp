namespace Larasharp.Framework.Queue.Events;

/// <summary>Raised when a job attempt throws an unhandled exception.</summary>
/// <param name="Connection">The connection name.</param>
/// <param name="Queue">The queue name.</param>
/// <param name="Payload">The job payload.</param>
/// <param name="Attempt">The attempt number.</param>
/// <param name="Exception">The thrown exception.</param>
public sealed record JobExceptionOccurredEvent(
    string Connection, string Queue, JobPayload Payload, int Attempt, Exception Exception);
