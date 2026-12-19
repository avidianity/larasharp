using System.Globalization;

namespace Larasharp.Platform.Jobs;

/// <summary>What one scheduler pass did with a due job.</summary>
/// <param name="Name">The scheduled job name.</param>
/// <param name="Minute">The due minute in UTC.</param>
/// <param name="Dispatched">Whether the job was pushed.</param>
/// <param name="Reason">Why it was skipped, or empty.</param>
public sealed record ScheduleRun(string Name, DateTimeOffset Minute, bool Dispatched, string Reason);

/// <summary>A row of <c>schedule:list</c>.</summary>
/// <param name="Expression">The cron expression.</param>
/// <param name="Name">The scheduled job name.</param>
/// <param name="Next">The next due minute in UTC.</param>
public sealed record ScheduleEntry(string Expression, string Name, DateTimeOffset? Next);

/// <summary>Runs <c>schedule:run</c> and <c>schedule:work</c>: due jobs are pushed onto the queue, never run here.</summary>
/// <param name="schedule">The schedule.</param>
/// <param name="queue">The queue.</param>
public sealed class Scheduler(Schedule schedule, QueueManager queue)
{
    /// <summary>Lists scheduled jobs with their next due minute.</summary>
    /// <returns>The entries.</returns>
    public IReadOnlyList<ScheduleEntry> List()
    {
        ArgumentNullException.ThrowIfNull(schedule);
        ArgumentNullException.ThrowIfNull(queue);
        var now = queue.Runtime.Time.GetUtcNow();
        return [.. schedule.Jobs.Select(job => new ScheduleEntry(job.Expression.Text, job.Name, job.Expression.Next(now)))];
    }

    /// <summary>Dispatches every job due in the current UTC minute, once.</summary>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>One result per due job.</returns>
    public async Task<IReadOnlyList<ScheduleRun>> RunAsync(CancellationToken cancellationToken)
    {
        var now = queue.Runtime.Time.GetUtcNow();
        var minute = new DateTimeOffset(now.Year, now.Month, now.Day, now.Hour, now.Minute, 0, TimeSpan.Zero);
        var runs = new List<ScheduleRun>();
        foreach (var job in schedule.Jobs.Where(job => job.Expression.IsDue(minute)))
        {
            var run = await RunOneAsync(job, minute, cancellationToken).ConfigureAwait(false);
            if (run.Dispatched)
                JobsLog.Scheduled(queue.Runtime.Logger, run.Name, minute);
            else
                JobsLog.Skipped(queue.Runtime.Logger, run.Name, minute, run.Reason);
            runs.Add(run);
        }
        return runs;
    }

    /// <summary>Runs a pass at the start of every minute until cancelled.</summary>
    /// <param name="cancellationToken">Cancelled to stop.</param>
    /// <returns>A task that completes when stopped.</returns>
    public async Task WorkAsync(CancellationToken cancellationToken)
    {
        var time = queue.Runtime.Time;
        while (!cancellationToken.IsCancellationRequested)
        {
            await RunAsync(cancellationToken).ConfigureAwait(false);
            var now = time.GetUtcNow();
            var next = new DateTimeOffset(now.Year, now.Month, now.Day, now.Hour, now.Minute, 0, TimeSpan.Zero).AddMinutes(1);
            try
            {
                await Task.Delay(next - now, time, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
        }
    }

    private async Task<ScheduleRun> RunOneAsync(ScheduledJob job, DateTimeOffset minute, CancellationToken cancellationToken)
    {
        var atomics = queue.Runtime.Atomics;
        var connection = queue.Connection(job.Options.Connection);
        var payload = queue.Package(job.Job, connection, job.Options.Queue);
        var owner = payload.Id.ToString();
        var stamp = minute.ToString("yyyyMMddHHmm", CultureInfo.InvariantCulture);
        if (job.OneServer && !await atomics.LockAsync($"schedule:{job.Name}:{stamp}", owner, TimeSpan.FromHours(1), cancellationToken)
                .ConfigureAwait(false))
            return new ScheduleRun(job.Name, minute, false, "another scheduler ran it");
        if (job.OverlapExpiry is { } expiry)
        {
            var overlap = new JobLock($"schedule-overlap:{job.Name}", owner, expiry);
            if (!await atomics.LockAsync(overlap.Key, owner, expiry, cancellationToken).ConfigureAwait(false))
                return new ScheduleRun(job.Name, minute, false, "previous run still going");
            payload = payload with { Overlap = overlap };
        }
        var dispatched = await queue.SendAsync(payload, connection, job.Options, cancellationToken).ConfigureAwait(false);
        if (!dispatched && payload.Overlap is { } held)
            await atomics.UnlockAsync(held.Key, held.Owner, cancellationToken).ConfigureAwait(false);
        return new ScheduleRun(job.Name, minute, dispatched, dispatched ? "" : "unique job pending");
    }
}
