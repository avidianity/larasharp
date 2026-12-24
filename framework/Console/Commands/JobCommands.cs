using Larasharp.Framework.Events;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Failures;
using Larasharp.Framework.Queue.Workers;
using Larasharp.Framework.Scheduling;
using System.Globalization;

namespace Larasharp.Framework.Console.Commands;

/// <summary>
/// Handlers behind the queue, scheduler and event commands. The host parses arguments and calls these.
/// Each returns the process exit code: 0 on success and 1 on failure.
/// </summary>
public static class JobCommands
{
    /// <summary>Runs <c>queue:work</c> until shutdown, restart, a limit or a timeout.</summary>
    public static async Task<int> WorkAsync(QueueManager queue, WorkerOptions options, CancellationToken cancellationToken)
    {
        var stop = await new Worker(queue, options).RunAsync(cancellationToken).ConfigureAwait(false);
        return stop == WorkerStop.TimedOut ? 1 : 0;
    }

    /// <summary>Runs <c>queue:restart</c>.</summary>
    public static async Task<int> RestartAsync(QueueManager queue, TextWriter output, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(queue);
        ArgumentNullException.ThrowIfNull(output);
        await queue.RestartWorkersAsync(cancellationToken).ConfigureAwait(false);
        await Line(output, "Broadcasting queue restart signal.", cancellationToken).ConfigureAwait(false);
        return 0;
    }

    /// <summary>Runs <c>queue:failed</c>: one tab-separated line per failed job, oldest first.</summary>
    public static async Task<int> FailedAsync(QueueManager queue, TextWriter output, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(queue);
        ArgumentNullException.ThrowIfNull(output);
        if (queue.Failed is NullFailedJobStore)
        {
            await Line(output, "No failed-job store is configured.", cancellationToken).ConfigureAwait(false);
            return 0;
        }
        var failed = await queue.Failed.ListAsync(null, cancellationToken).ConfigureAwait(false);
        if (failed.Count == 0)
            await Line(output, "No failed jobs found.", cancellationToken).ConfigureAwait(false);
        foreach (var job in failed)
            await Row(output, [job.Id, job.Connection, job.Queue, job.Payload.Job,
                job.FailedAt.ToString("u", CultureInfo.InvariantCulture)], cancellationToken).ConfigureAwait(false);
        return 0;
    }

    /// <summary>Runs <c>queue:retry</c>: pushes failed jobs back with their attempts reset, then forgets them.</summary>
    public static Task<int> RetryAsync(
        QueueManager queue, IReadOnlyList<string> ids, TextWriter output, TextWriter error, CancellationToken cancellationToken) =>
        QueueRetryCommands.RetryAsync(queue, ids, null, output, error, cancellationToken);

    /// <summary>Runs <c>queue:retry</c> with an optional queue name filter.</summary>
    public static Task<int> RetryAsync(
        QueueManager queue, IReadOnlyList<string> ids, string? queueName, TextWriter output, TextWriter error, CancellationToken cancellationToken) =>
        QueueRetryCommands.RetryAsync(queue, ids, queueName, output, error, cancellationToken);

    /// <summary>Runs <c>queue:forget</c>.</summary>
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

    /// <summary>Runs <c>queue:clear</c>: deletes every queued job from the target queue.</summary>
    public static Task<int> ClearAsync(
        QueueManager queue, string? connection, string? queueName, TextWriter output, CancellationToken cancellationToken) =>
        ClearAsync(queue, connection, queueName, output, output, cancellationToken);

    /// <summary>Runs <c>queue:clear</c> with separate output and error writers.</summary>
    public static async Task<int> ClearAsync(
        QueueManager queue, string? connection, string? queueName, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(queue);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);
        if (!QueueRetryCommands.TryConnection(queue, connection, out var target))
        {
            await Line(error, $"Unknown queue connection [{connection}].", cancellationToken).ConfigureAwait(false);
            return 1;
        }
        var targetQueue = string.IsNullOrWhiteSpace(queueName) ? target.Queue : queueName;
        await target.Driver.ClearAsync(targetQueue, cancellationToken).ConfigureAwait(false);
        await Line(output, $"Cleared queue [{targetQueue}] on connection [{target.Name}].", cancellationToken).ConfigureAwait(false);
        return 0;
    }

    /// <summary>Runs <c>queue:prune-batches</c>: deletes finished batches older than <paramref name="olderThan"/>.</summary>
    public static async Task<int> PruneBatchesAsync(
        QueueManager queue, TimeSpan olderThan, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(queue);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);
        if (olderThan < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(olderThan), "Retention duration must be non-negative.");
        if (queue.Batches is null)
        {
            await Line(error, "No batch store is configured.", cancellationToken).ConfigureAwait(false);
            return 1;
        }
        var deleted = await queue.Batches.PruneAsync(queue.Runtime.Time.GetUtcNow() - olderThan, cancellationToken).ConfigureAwait(false);
        await Line(output, string.Create(CultureInfo.InvariantCulture, $"{deleted} batches pruned."), cancellationToken).ConfigureAwait(false);
        return 0;
    }

    /// <summary>Runs <c>queue:monitor</c>: prints queue sizes and returns 1 when any queue exceeds <paramref name="max"/>.</summary>
    public static async Task<int> MonitorAsync(
        QueueManager queue, IReadOnlyList<string> targets, long max, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(queue);
        ArgumentNullException.ThrowIfNull(targets);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);
        if (max < 0)
            throw new ArgumentOutOfRangeException(nameof(max), "Maximum queue size must be non-negative.");
        if (targets.Count == 0)
        {
            await Line(error, "No queues specified to monitor.", cancellationToken).ConfigureAwait(false);
            return 1;
        }
        var code = 0;
        foreach (var raw in targets)
        {
            if (!await MonitorTargetAsync(queue, raw, max, output, error, cancellationToken).ConfigureAwait(false))
                code = 1;
        }
        return code;
    }

    /// <summary>Runs <c>queue:retry-batch</c>: retries every failed job recorded on the specified batch.</summary>
    public static async Task<int> RetryBatchAsync(
        QueueManager queue, string batchId, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(queue);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);
        if (queue.Batches is null)
        {
            await Line(error, "No batch store is configured.", cancellationToken).ConfigureAwait(false);
            return 1;
        }
        if (!Guid.TryParse(batchId, out var parsed))
        {
            await Line(error, $"Invalid batch ID [{batchId}].", cancellationToken).ConfigureAwait(false);
            return 1;
        }
        var batch = await queue.Batches.FindAsync(parsed, cancellationToken).ConfigureAwait(false);
        if (batch is null)
        {
            await Line(error, $"Unable to find batch with ID [{parsed}].", cancellationToken).ConfigureAwait(false);
            return 1;
        }
        if (batch.FailedJobIds.Count == 0)
        {
            await Line(output, $"Batch [{parsed}] has no failed jobs to retry.", cancellationToken).ConfigureAwait(false);
            return 0;
        }
        return await RetryAsync(queue, [.. batch.FailedJobIds.Select(id => id.ToString())], null, output, error, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Runs <c>schedule:run</c>: one pass for the current minute.</summary>
    public static async Task<int> ScheduleRunAsync(Scheduler scheduler, TextWriter output, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scheduler);
        ArgumentNullException.ThrowIfNull(output);
        var runs = await scheduler.RunAsync(cancellationToken).ConfigureAwait(false);
        return await ScheduleRunsAsync(output, runs, cancellationToken).ConfigureAwait(false);
    }

    internal static Task<int> ScheduleRunsAsync(TextWriter output, IReadOnlyList<ScheduleRun> runs, CancellationToken cancellationToken) =>
        LinesAsync(output, runs, "No scheduled jobs are ready to run.", static run =>
        {
            var name = run.Scope is null ? run.Name : $"{run.Name} for {run.Scope}";
            return run.Dispatched ? $"Dispatched {name}." : $"Skipped {name}: {run.Reason}.";
        }, cancellationToken);

    /// <summary>Runs <c>schedule:list</c>.</summary>
    public static async Task<int> ScheduleListAsync(Scheduler scheduler, TextWriter output, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scheduler);
        ArgumentNullException.ThrowIfNull(output);
        foreach (var entry in await scheduler.ListAsync(sortByNext: false, displayTimeZone: null, cancellationToken).ConfigureAwait(false))
            await Row(output, [entry.Expression, entry.Name,
                entry.Next?.ToString("u", CultureInfo.InvariantCulture) ?? "never"], cancellationToken).ConfigureAwait(false);
        return 0;
    }

    /// <summary>Runs <c>schedule:clear-cache</c>.</summary>
    public static async Task<int> ScheduleClearCacheAsync(Scheduler scheduler, TextWriter output, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scheduler);
        ArgumentNullException.ThrowIfNull(output);
        var cleared = await scheduler.ClearLocksAsync(cancellationToken).ConfigureAwait(false);
        return await LinesAsync(output, cleared, "No scheduled overlap locks configured.",
            name => $"Cleared overlap lock for {name}.", cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Runs <c>event:list</c>.</summary>
    public static Task<int> EventListAsync(EventDispatcher events, TextWriter output, CancellationToken cancellationToken) =>
        EventListAsync(events, null, output, cancellationToken);

    /// <summary>Runs <c>event:list</c> with an optional case-insensitive event name filter.</summary>
    public static async Task<int> EventListAsync(
        EventDispatcher events, string? eventFilter, TextWriter output, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(output);
        var filter = string.IsNullOrWhiteSpace(eventFilter) ? null : eventFilter.Trim();
        foreach (var entry in events.Entries)
        {
            if (filter is not null
                && !entry.Event.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)
                && (entry.Event.FullName is null || !entry.Event.FullName.Contains(filter, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }
            await Row(output, [entry.Event.FullName, entry.Listener.FullName, FormatListenerMode(entry)], cancellationToken).ConfigureAwait(false);
        }
        return 0;
    }

    private static string FormatListenerMode(ListenerEntry entry)
    {
        if (!entry.Queued)
            return entry.AfterCommit ? "after-commit" : "inline";
        return (entry.Connection, entry.Queue) switch
        {
            ({ Length: > 0 } conn, { Length: > 0 } q) => $"queued ({conn}:{q})",
            ({ Length: > 0 } conn, _) => $"queued ({conn})",
            (_, { Length: > 0 } q) => $"queued ({q})",
            _ => "queued",
        };
    }

    private static async Task<bool> MonitorTargetAsync(
        QueueManager queue, string raw, long max, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        if (!TryParseTarget(raw, out var connectionName, out var queueName))
        {
            await Line(error, $"Invalid queue monitor target [{raw}].", cancellationToken).ConfigureAwait(false);
            return false;
        }
        if (!QueueRetryCommands.TryConnection(queue, connectionName, out var target))
        {
            await Line(error, $"Unknown queue connection [{connectionName}].", cancellationToken).ConfigureAwait(false);
            return false;
        }
        var size = await queue.SizeAsync(queueName, target.Name, cancellationToken).ConfigureAwait(false);
        var alert = size > max;
        await Row(output, [target.Name, queueName, size.ToString(CultureInfo.InvariantCulture), alert ? "ALERT" : "OK"], cancellationToken).ConfigureAwait(false);
        return !alert;
    }

    private static bool TryParseTarget(string raw, out string? connection, out string queueName)
    {
        var trimmed = (raw ?? string.Empty).Trim();
        var colon = trimmed.IndexOf(':', StringComparison.Ordinal);
        if (colon < 0)
        {
            connection = null;
            queueName = trimmed;
            return queueName.Length > 0;
        }
        connection = trimmed[..colon].Trim();
        queueName = trimmed[(colon + 1)..].Trim();
        return connection.Length > 0 && queueName.Length > 0;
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
}
