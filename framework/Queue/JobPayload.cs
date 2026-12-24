using Larasharp.Framework.Context;
using Larasharp.Framework.Queue.Locks;
using System.Text.Json.Serialization;

namespace Larasharp.Framework.Queue;

/// <summary>
/// The stored form of a job, like Laravel's queue payload.
/// <see cref="Attempts"/> stays the first property because the Redis pop script increments the first match.
/// </summary>
public sealed record JobPayload
{
    /// <summary>Gets the attempts made so far, counted when a worker reserves the job.</summary>
    [JsonPropertyOrder(-10)]
    public int Attempts { get; init; }

    /// <summary>Gets the unique payload ID, kept across retries.</summary>
    public required Guid Id { get; init; }

    /// <summary>Gets the registered job name.</summary>
    public required string Job { get; init; }

    /// <summary>Gets the job's serialized state as JSON text.</summary>
    public required string Data { get; init; }

    /// <summary>Gets the queue name.</summary>
    public string Queue { get; init; } = "default";

    /// <summary>Gets the maximum attempts, or null for the worker default.</summary>
    public int? MaxTries { get; init; }

    /// <summary>Gets the maximum unhandled exceptions before failing, or null for no separate limit.</summary>
    public int? MaxExceptions { get; init; }

    /// <summary>Gets the unhandled exceptions recorded so far for this payload.</summary>
    public int Exceptions { get; init; }

    /// <summary>Gets the backoff in whole seconds, or null for the worker default.</summary>
    public IReadOnlyList<int>? Backoff { get; init; }

    /// <summary>Gets the attempt timeout in seconds, or null for the worker default.</summary>
    public int? Timeout { get; init; }

    /// <summary>Gets a value indicating whether a timeout fails the job at once.</summary>
    public bool FailOnTimeout { get; init; }

    /// <summary>Gets the time after which no attempt starts.</summary>
    public DateTimeOffset? RetryUntil { get; init; }

    /// <summary>Gets the uniqueness lock key and owner, when the job is unique.</summary>
    public JobLock? Unique { get; init; }

    /// <summary>Gets a value indicating whether the uniqueness lock is released when processing starts.</summary>
    public bool UniqueUntilProcessing { get; init; }

    /// <summary>Gets the scheduler overlap lock key and owner, when scheduled without overlapping.</summary>
    public JobLock? Overlap { get; init; }

    /// <summary>Gets the jobs to dispatch after this one succeeds, in order.</summary>
    public IReadOnlyList<JobPayload> Chain { get; init; } = [];

    /// <summary>Gets the job to dispatch if the chain fails.</summary>
    public JobPayload? ChainCatch { get; init; }

    /// <summary>Gets the batch this job belongs to.</summary>
    public Guid? BatchId { get; init; }

    /// <summary>Gets the dispatch time.</summary>
    public DateTimeOffset CreatedAt { get; init; }

    /// <summary>Gets the W3C traceparent captured when the job was dispatched.</summary>
    public string? TraceParent { get; init; }

    /// <summary>Gets the W3C tracestate captured when the job was dispatched.</summary>
    public string? TraceState { get; init; }

    /// <summary>Gets the execution context snapshot captured when the job was dispatched.</summary>
    public ContextSnapshot? Context { get; init; }

    /// <summary>Gets the isolation scope that was active when the job was dispatched, or null. The job runs in the same scope.</summary>
    public string? Isolation { get; init; }
}
