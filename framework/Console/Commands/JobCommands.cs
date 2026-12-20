using Larasharp.Framework.Queue.Contracts;
using Larasharp.Framework.Events;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Workers;
using Larasharp.Framework.Scheduling;
using System.Globalization;
using System.Text.Json;

namespace Larasharp.Framework.Console.Commands;

/// <summary>
/// Handlers behind the queue, scheduler and event commands. The host parses arguments and calls these.
/// Each returns the process exit code: 0 on success and 1 on failure.
/// </summary>
public static class JobCommands
{
    /// <summary>Runs <c>queue:work</c> until shutdown, restart, a limit or a timeout.</summary>
    /// <param name="queue">The queue.</param>
    /// <param name="options">The worker options.</param>
    /// <param name="cancellationToken">Cancelled on SIGTERM to stop after the current job.</param>
    /// <returns>1 when a job timed out and the process must exit, otherwise 0.</returns>
    public static async Task<int> WorkAsync(QueueManager queue, WorkerOptions options, CancellationToken cancellationToken)
    {
        var stop = await new Worker(queue, options).RunAsync(cancellationToken).ConfigureAwait(false);
        return stop == WorkerStop.TimedOut ? 1 : 0;
    }

    /// <summary>Runs <c>queue:restart</c>.</summary>
    /// <param name="queue">The queue.</param>
    /// <param name="output">Standard output.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>0.</returns>
    public static async Task<int> RestartAsync(QueueManager queue, TextWriter output, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(queue);
        ArgumentNullException.ThrowIfNull(output);
        await queue.RestartWorkersAsync(cancellationToken).ConfigureAwait(false);
        await Line(output, "Broadcasting queue restart signal.", cancellationToken).ConfigureAwait(false);
        return 0;
    }

    /// <summary>Runs <c>queue:failed</c>: one tab-separated line per failed job, oldest first.</summary>
    /// <param name="queue">The queue.</param>
    /// <param name="output">Standard output.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>0.</returns>
    public static async Task<int> FailedAsync(QueueManager queue, TextWriter output, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(queue);
        ArgumentNullException.ThrowIfNull(output);
        var failed = await queue.Failed.ListAsync(null, cancellationToken).ConfigureAwait(false);
        if (failed.Count == 0)
            await Line(output, "No failed jobs found.", cancellationToken).ConfigureAwait(false);
        foreach (var job in failed)
            await Row(output, [job.Id, job.Connection, job.Queue, job.Payload.Job,
                job.FailedAt.ToString("u", CultureInfo.InvariantCulture)], cancellationToken).ConfigureAwait(false);
        return 0;
    }

    /// <summary>Runs <c>queue:retry</c>: pushes failed jobs back with their attempts reset, then forgets them.</summary>
    /// <param name="queue">The queue.</param>
    /// <param name="ids">Failed job IDs, or <c>all</c>.</param>
    /// <param name="output">Standard output.</param>
    /// <param name="error">Standard error.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>1 when an ID is unknown, otherwise 0.</returns>
    public static async Task<int> RetryAsync(
        QueueManager queue, IReadOnlyList<string> ids, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(queue);
        ArgumentNullException.ThrowIfNull(ids);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);
        if (ids.Count == 0)
        {
            await Line(error, "No failed job IDs specified.", cancellationToken).ConfigureAwait(false);
            return 1;
        }
        if (ids is ["all"])
            return await RetryAllAsync(queue, output, error, cancellationToken).ConfigureAwait(false);
        var code = 0;
        var seen = new HashSet<Guid>();
        foreach (var id in ids)
        {
            if (!await RetryIdAsync(queue, id, seen, output, error, cancellationToken).ConfigureAwait(false))
                code = 1;
        }
        return code;
    }

    /// <summary>Runs <c>queue:forget</c>.</summary>
    /// <param name="queue">The queue.</param>
    /// <param name="id">The failed job ID.</param>
    /// <param name="output">Standard output.</param>
    /// <param name="error">Standard error.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>1 when the ID is unknown, otherwise 0.</returns>
    public static async Task<int> ForgetAsync(QueueManager queue, string id, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(queue);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);
        if (!Guid.TryParse(id, out var parsed))
        {
            await Line(error, $"Invalid failed job ID [{id}].", cancellationToken).ConfigureAwait(false);
            return 1;
        }
        if (await queue.Failed.ForgetAsync(parsed, cancellationToken).ConfigureAwait(false) == 0)
        {
            await Line(error, $"No failed job matches the given ID [{id}].", cancellationToken).ConfigureAwait(false);
            return 1;
        }
        await Line(output, "Failed job deleted successfully.", cancellationToken).ConfigureAwait(false);
        return 0;
    }

    /// <summary>Runs <c>queue:flush</c>, or <c>queue:prune-failed</c> when <paramref name="olderThan"/> is set.</summary>
    /// <param name="queue">The queue.</param>
    /// <param name="olderThan">Keep failures newer than this, or null to delete all.</param>
    /// <param name="output">Standard output.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>0.</returns>
    public static async Task<int> PruneFailedAsync(QueueManager queue, TimeSpan? olderThan, TextWriter output, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(queue);
        ArgumentNullException.ThrowIfNull(output);
        if (olderThan is { } limit && limit < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(olderThan), "Retention duration must be non-negative.");
        var deleted = olderThan is { } age
            ? await queue.Failed.PruneAsync(queue.Runtime.Time.GetUtcNow() - age, cancellationToken).ConfigureAwait(false)
            : await queue.Failed.ForgetAsync(null, cancellationToken).ConfigureAwait(false);
        await Line(output, string.Create(CultureInfo.InvariantCulture, $"{deleted} failed jobs deleted."), cancellationToken).ConfigureAwait(false);
        return 0;
    }

    /// <summary>Runs <c>schedule:run</c>: one pass for the current minute.</summary>
    /// <param name="scheduler">The scheduler.</param>
    /// <param name="output">Standard output.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>0.</returns>
    public static async Task<int> ScheduleRunAsync(Scheduler scheduler, TextWriter output, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scheduler);
        ArgumentNullException.ThrowIfNull(output);
        var runs = await scheduler.RunAsync(cancellationToken).ConfigureAwait(false);
        return await LinesAsync(output, runs, "No scheduled jobs are ready to run.",
            run => run.Dispatched ? $"Dispatched {run.Name}." : $"Skipped {run.Name}: {run.Reason}.", cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Runs <c>schedule:list</c>.</summary>
    /// <param name="scheduler">The scheduler.</param>
    /// <param name="output">Standard output.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>0.</returns>
    public static async Task<int> ScheduleListAsync(Scheduler scheduler, TextWriter output, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scheduler);
        ArgumentNullException.ThrowIfNull(output);
        foreach (var entry in scheduler.List())
            await Row(output, [entry.Expression, entry.Name,
                entry.Next?.ToString("u", CultureInfo.InvariantCulture) ?? "never"], cancellationToken).ConfigureAwait(false);
        return 0;
    }

    /// <summary>Runs <c>schedule:clear-cache</c>.</summary>
    /// <param name="scheduler">The scheduler.</param>
    /// <param name="output">Standard output.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>0.</returns>
    public static async Task<int> ScheduleClearCacheAsync(Scheduler scheduler, TextWriter output, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scheduler);
        ArgumentNullException.ThrowIfNull(output);
        var cleared = await scheduler.ClearLocksAsync(cancellationToken).ConfigureAwait(false);
        return await LinesAsync(output, cleared, "No scheduled overlap locks configured.",
            name => $"Cleared overlap lock for {name}.", cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Runs <c>event:list</c>.</summary>
    /// <param name="events">The dispatcher.</param>
    /// <param name="output">Standard output.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>0.</returns>
    public static async Task<int> EventListAsync(EventDispatcher events, TextWriter output, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(output);
        foreach (var entry in events.Entries)
            await Row(output, [entry.Event.FullName, entry.Listener.FullName,
                entry.Queued ? "queued" : entry.AfterCommit ? "after-commit" : "inline"], cancellationToken).ConfigureAwait(false);
        return 0;
    }

    private static async Task<int> LinesAsync<T>(
        TextWriter writer, IReadOnlyList<T> items, string empty, Func<T, string> format, CancellationToken cancellationToken)
    {
        if (items.Count == 0)
            await Line(writer, empty, cancellationToken).ConfigureAwait(false);
        foreach (var item in items)
            await Line(writer, format(item), cancellationToken).ConfigureAwait(false);
        return 0;
    }

    private static Task Row(TextWriter writer, object?[] cells, CancellationToken cancellationToken) =>
        Line(writer, string.Join('\t', cells), cancellationToken);

    private static Task Line(TextWriter writer, string text, CancellationToken cancellationToken) =>
        writer.WriteLineAsync(text.AsMemory(), cancellationToken);

    private static async Task<int> RetryAllAsync(
        QueueManager queue, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        var found = await queue.Failed.ListAsync(null, cancellationToken).ConfigureAwait(false);
        if (found.Count == 0)
        {
            await Line(error, "No retryable failed jobs found.", cancellationToken).ConfigureAwait(false);
            return 1;
        }
        var code = 0;
        foreach (var job in found)
        {
            if (!await RetryOneAsync(queue, job, output, error, cancellationToken).ConfigureAwait(false))
                code = 1;
        }
        return code;
    }

    private static async Task<bool> RetryIdAsync(
        QueueManager queue, string id, HashSet<Guid> seen, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(id, out var parsed))
        {
            await Line(error, $"Invalid failed job ID [{id}].", cancellationToken).ConfigureAwait(false);
            return false;
        }
        if (!seen.Add(parsed))
            return true;
        var found = await queue.Failed.ListAsync(parsed, cancellationToken).ConfigureAwait(false);
        if (found.Count == 0)
        {
            await Line(error, $"Unable to find failed job with ID [{parsed}].", cancellationToken).ConfigureAwait(false);
            return false;
        }
        var ok = true;
        foreach (var job in found)
        {
            if (!await RetryOneAsync(queue, job, output, error, cancellationToken).ConfigureAwait(false))
                ok = false;
        }
        return ok;
    }

    private static async Task<bool> RetryOneAsync(
        QueueManager queue, FailedJob job, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        QueueConnection connection;
        try
        {
            connection = queue.Connection(job.Connection);
        }
        catch (ArgumentException)
        {
            await Line(error, $"Unable to retry failed job with ID [{job.Id}] because queue connection [{job.Connection}] is not configured.", cancellationToken).ConfigureAwait(false);
            return false;
        }
        var payload = job.Payload with { Attempts = 0, RetryUntil = RefreshRetryUntil(queue, job.Payload) };
        var lockedOverlap = false;
        if (payload.Overlap is { } overlap)
        {
            if (!await queue.Runtime.Atomics.LockAsync(overlap.Key, overlap.Owner, overlap.Ttl, cancellationToken).ConfigureAwait(false))
            {
                await Line(error, $"Unable to retry failed job with ID [{job.Id}] because an overlap lock is already held.", cancellationToken).ConfigureAwait(false);
                return false;
            }
            lockedOverlap = true;
        }
        var pushed = false;
        try
        {
            pushed = await queue.PushAsync(payload, connection, TimeSpan.Zero, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            if (lockedOverlap && !pushed)
                await queue.UnlockAllAsync(CancellationToken.None, payload.Overlap).ConfigureAwait(false);
        }
        if (!pushed)
        {
            await Line(error, $"Unable to retry failed job with ID [{job.Id}] because a unique lock is already held.", cancellationToken).ConfigureAwait(false);
            return false;
        }
        await queue.Failed.ForgetAsync(job.Id, cancellationToken).ConfigureAwait(false);
        await Line(output, $"Retrying {job.Id}.", cancellationToken).ConfigureAwait(false);
        return true;
    }

    private static DateTimeOffset? RefreshRetryUntil(QueueManager queue, JobPayload payload)
    {
        var now = queue.Runtime.Time.GetUtcNow();
        try
        {
            if (queue.Runtime.Registry.Deserialize(payload.Job, payload.Data) is Job job)
                return job.RetryUntil(now, queue.Runtime.Registry);
        }
        catch (Exception error) when (error is KeyNotFoundException or InvalidOperationException or JsonException)
        {
            // Keep existing RetryUntil if the job type cannot be resolved or deserialized.
        }
        return payload.RetryUntil;
    }
}
