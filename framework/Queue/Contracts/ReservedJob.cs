namespace Larasharp.Framework.Queue.Contracts;

/// <summary>A job reserved by one worker.</summary>
/// <param name="Payload">The job, with the attempt already counted.</param>
/// <param name="Raw">The stored form the driver needs to delete or release it.</param>
/// <param name="Id">The driver's row ID, when it has one.</param>
/// <param name="ReservedAt">When the reservation started.</param>
public sealed record ReservedJob(JobPayload Payload, string Raw, long Id, DateTimeOffset ReservedAt)
{
    /// <summary>Gets the exact driver timestamp used to match the reservation.</summary>
    public long? ReservationTimestamp { get; init; }
}
