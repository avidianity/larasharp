using System.Text.Json;
using System.Text.Json.Serialization;

namespace Larasharp.Platform.Jobs;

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
}

/// <summary>A lock held on behalf of a job until it finishes.</summary>
/// <param name="Key">The lock key.</param>
/// <param name="Owner">The owner token.</param>
/// <param name="Ttl">How long the lock lasts if the job never finishes.</param>
public sealed record JobLock(string Key, string Owner, TimeSpan Ttl);

internal static class PayloadJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static string Write(JobPayload payload) => JsonSerializer.Serialize(payload, Options);

    public static JobPayload Read(string json) =>
        JsonSerializer.Deserialize<JobPayload>(json, Options) ?? throw new JsonException("Empty job payload.");
}
