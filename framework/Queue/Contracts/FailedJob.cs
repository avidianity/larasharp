namespace Larasharp.Framework.Queue.Contracts;

/// <summary>A job that used up its attempts, as stored in <c>failed_jobs</c>.</summary>
/// <param name="Id">The payload ID.</param>
/// <param name="Connection">The connection it ran on.</param>
/// <param name="Queue">The queue it ran on.</param>
/// <param name="Payload">The job.</param>
/// <param name="Exception">The exception text.</param>
/// <param name="FailedAt">When it failed.</param>
public sealed record FailedJob(Guid Id, string Connection, string Queue, JobPayload Payload, string Exception, DateTimeOffset FailedAt);
