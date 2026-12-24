using Larasharp.Framework.Queue.Attributes;
using Larasharp.Framework.Queue.Locks;
using Larasharp.Framework.Queue.Workers;
using System.Diagnostics;

namespace Larasharp.Framework.Queue;

internal static class JobPackager
{
    public static JobPayload Package(
        Job job, QueueConnection connection, string? queue, JobRuntime runtime, bool deferRetryUntil = false)
    {
        var now = runtime.Time.GetUtcNow();
        var settings = EffectiveSettings.From(job);
        var timeout = ValidateJob(job, settings, connection);
        var backoff = BackoffSeconds(settings.Backoff, nameof(job));
        var id = Guid.CreateVersion7(now);
        var name = JobRegistry.NameOf(job.GetType());
        _ = runtime.Registry.Resolve(name);
        var current = Activity.Current;
        var snapshot = runtime.Context?.Dehydrate();
        return new JobPayload
        {
            Id = id,
            Job = name,
            Data = JobRegistry.Serialize(job),
            Queue = queue ?? connection.Queue,
            MaxTries = settings.Tries,
            MaxExceptions = settings.MaxExceptions,
            Backoff = backoff,
            Timeout = timeout,
            FailOnTimeout = settings.FailOnTimeout,
            RetryUntil = deferRetryUntil ? null : job.RetryUntil(now, runtime.Registry),
            Unique = job.UniqueId is { } unique
                ? new JobLock(runtime.Isolate($"unique:{name}:{unique}"), id.ToString(), settings.UniqueFor)
                : null,
            UniqueUntilProcessing = job.UniqueUntilProcessing,
            CreatedAt = now,
            TraceParent = current?.Id,
            TraceState = current?.TraceStateString,
            Context = snapshot is { IsEmpty: false } ? snapshot : null,
            Isolation = runtime.Isolation,
        };
    }

    private static int? ValidateJob(Job job, EffectiveSettings settings, QueueConnection connection)
    {
        if (settings.Tries is { } maxTries)
            ArgumentOutOfRangeException.ThrowIfNegative(maxTries, nameof(job));
        if (settings.MaxExceptions is { } maxErrors)
            ArgumentOutOfRangeException.ThrowIfLessThan(maxErrors, 1, nameof(job));
        if (job.UniqueId is not null)
            ArgumentOutOfRangeException.ThrowIfLessThan(settings.UniqueFor, TimeSpan.FromMilliseconds(1), nameof(job));
        if (settings.Timeout is not { } limit)
            return null;
        if (limit <= TimeSpan.Zero)
            throw new ArgumentException("Job timeout must be positive.", nameof(job));
        var seconds = Math.Ceiling(limit.TotalSeconds);
        if (seconds >= connection.RetryAfter.TotalSeconds || seconds > int.MaxValue)
            throw new ArgumentException($"Job timeout must stay below retry_after ({connection.RetryAfter}).", nameof(job));
        return (int)seconds;
    }

    private static List<int>? BackoffSeconds(IReadOnlyList<TimeSpan>? backoff, string paramName)
    {
        if (backoff is null)
            return null;
        var seconds = new List<int>(backoff.Count);
        foreach (var delay in backoff)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(delay, TimeSpan.Zero, paramName);
            var rounded = Math.Ceiling(delay.TotalSeconds);
            if (rounded > int.MaxValue)
                throw new ArgumentOutOfRangeException(paramName, delay, "Job backoff delay is too large.");
            seconds.Add((int)rounded);
        }
        return seconds;
    }

    private sealed record EffectiveSettings(
        int? Tries,
        int? MaxExceptions,
        TimeSpan? Timeout,
        IReadOnlyList<TimeSpan>? Backoff,
        bool FailOnTimeout,
        TimeSpan UniqueFor)
    {
        public static EffectiveSettings From(Job job)
        {
            var meta = JobMetadata.For(job.GetType());
            return new EffectiveSettings(
                Tries: job.Tries ?? meta.Tries,
                MaxExceptions: job.MaxExceptions ?? meta.MaxExceptions,
                Timeout: job.Timeout ?? meta.Timeout,
                Backoff: job.Backoff ?? meta.Backoff,
                FailOnTimeout: meta.OverridesFailOnTimeout ? job.FailOnTimeout : job.FailOnTimeout || meta.HasFailOnTimeoutAttribute,
                UniqueFor: meta.OverridesUniqueFor ? job.UniqueFor : meta.UniqueFor ?? job.UniqueFor);
        }
    }
}
