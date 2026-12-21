namespace Larasharp.Framework.Queue.Events;

/// <summary>Raised after a job fails permanently.</summary>
/// <param name="Connection">The connection name.</param>
/// <param name="Queue">The queue name.</param>
/// <param name="Payload">The job payload.</param>
/// <param name="Attempt">The attempt number.</param>
/// <param name="Exception">The terminal exception.</param>
public sealed record JobFailedEvent(
    string Connection, string Queue, JobPayload Payload, int Attempt, Exception Exception);
