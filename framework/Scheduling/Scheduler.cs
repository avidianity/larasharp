using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Drivers;
using Larasharp.Framework.Queue.Locks;
using System.Globalization;

namespace Larasharp.Framework.Scheduling;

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
        return [.. schedule.Jobs.Select(job => new ScheduleEntry(job.Expression.Text, job.Name, job.Expression.Next(now, job.Zone)))];
    }

    /// <summary>Dispatches every job due in the current UTC minute, once.</summary>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>One result per due job.</returns>
    public Task<IReadOnlyList<ScheduleRun>> RunAsync(CancellationToken cancellationToken) =>
        RunMinuteAsync(FloorMinute(queue.Runtime.Time.GetUtcNow()), cancellationToken);

    /// <summary>Runs a pass at the start of every minute until cancelled.</summary>
    /// <param name="cancellationToken">Cancelled to stop.</param>
    /// <returns>A task that completes when stopped.</returns>
    public async Task WorkAsync(CancellationToken cancellationToken)
    {
        var time = queue.Runtime.Time;
        while (!cancellationToken.IsCancellationRequested)
        {
            var lastMinute = FloorMinute(time.GetUtcNow());
            try
            {
                await RunMinuteAsync(lastMinute, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            if (cancellationToken.IsCancellationRequested)
                return;
            var next = lastMinute.AddMinutes(1);
            if (!await WaitUntilAsync(next, time, cancellationToken).ConfigureAwait(false))
                return;
        }
    }

    private async Task<IReadOnlyList<ScheduleRun>> RunMinuteAsync(DateTimeOffset minute, CancellationToken cancellationToken)
    {
        var runs = new List<ScheduleRun>();
        foreach (var job in schedule.Jobs.Where(job => job.Expression.IsDue(minute, job.Zone)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            ScheduleRun run;
            try
            {
                run = await RunOneAsync(job, minute, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                JobsLog.ScheduleFailed(queue.Runtime.Logger, job.Name, minute, exception);
                runs.Add(new ScheduleRun(job.Name, minute, false, "dispatch failed"));
                if (cancellationToken.IsCancellationRequested)
                    return runs;
                continue;
            }
            if (run.Dispatched)
                JobsLog.Scheduled(queue.Runtime.Logger, run.Name, minute);
            else
                JobsLog.Skipped(queue.Runtime.Logger, run.Name, minute, run.Reason);
            runs.Add(run);
        }
        return runs;
    }

    private static DateTimeOffset FloorMinute(DateTimeOffset time) =>
        new(time.Year, time.Month, time.Day, time.Hour, time.Minute, 0, TimeSpan.Zero);

    private static async Task<bool> WaitUntilAsync(DateTimeOffset next, TimeProvider time, CancellationToken cancellationToken)
    {
        while (true)
        {
            var remaining = next - time.GetUtcNow();
            if (remaining <= TimeSpan.Zero)
                return true;
            try
            {
                await Task.Delay(remaining, time, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return false;
            }
        }
    }

    /// <summary>Clears stored overlap locks for scheduled jobs, like Laravel's <c>schedule:clear-cache</c>.</summary>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The scheduled job names whose overlap locks were cleared.</returns>
    public async Task<IReadOnlyList<string>> ClearLocksAsync(CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(schedule);
        ArgumentNullException.ThrowIfNull(queue);
        var names = schedule.Jobs.Where(job => job.OverlapExpiry is not null)
            .Select(job => job.Name)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        foreach (var name in names)
            await queue.Runtime.Atomics.ForgetAsync($"schedule-overlap:{name}", cancellationToken).ConfigureAwait(false);
        return names;
    }

    private async Task<ScheduleRun> RunOneAsync(ScheduledJob job, DateTimeOffset minute, CancellationToken cancellationToken)
    {
        if (!await job.ShouldRunAsync(queue.Runtime.Services, cancellationToken).ConfigureAwait(false))
            return new ScheduleRun(job.Name, minute, false, "skipped by filter");
        if (job.Callback is { } callback)
            return await RunInlineAsync(job, minute, callback, cancellationToken).ConfigureAwait(false);
        var connection = queue.Connection(job.Options.Connection);
        var payload = queue.Package(job.Job!, connection, job.Options.Queue);
        var server = await ClaimServerAsync(job, minute, payload.Id.ToString(), cancellationToken).ConfigureAwait(false);
        if (job.OneServer && server is null)
            return new ScheduleRun(job.Name, minute, false, "another scheduler ran it");
        return await DispatchClaimedAsync(job, minute, connection, payload, server, cancellationToken).ConfigureAwait(false);
    }

    private async Task<ScheduleRun> RunInlineAsync(
        ScheduledJob job, DateTimeOffset minute, Func<IServiceProvider?, CancellationToken, Task> callback, CancellationToken cancellationToken)
    {
        var owner = Guid.CreateVersion7(queue.Runtime.Time.GetUtcNow()).ToString();
        var server = await ClaimServerAsync(job, minute, owner, cancellationToken).ConfigureAwait(false);
        if (job.OneServer && server is null)
            return new ScheduleRun(job.Name, minute, false, "another scheduler ran it");
        JobLock? overlap = null;
        var releaseServer = true;
        try
        {
            if (job.OverlapExpiry is { } expiry)
            {
                overlap = await ClaimOverlapAsync(job, owner, expiry, cancellationToken).ConfigureAwait(false);
                if (overlap is null)
                {
                    releaseServer = false;
                    return new ScheduleRun(job.Name, minute, false, "previous run still going");
                }
            }
            releaseServer = false;
            await queue.Runtime.RunAsync(queue, scoped => callback(scoped.Runtime.Services, cancellationToken))
                .ConfigureAwait(false);
            return new ScheduleRun(job.Name, minute, true, "");
        }
        finally
        {
            await ReleaseLocksAsync(overlap, releaseServer ? server : null).ConfigureAwait(false);
        }
    }

    private async Task<ScheduleRun> DispatchClaimedAsync(
        ScheduledJob job, DateTimeOffset minute, QueueConnection connection, JobPayload payload, JobLock? server, CancellationToken cancellationToken)
    {
        var dispatched = false;
        var releaseServer = true;
        var releaseLocks = true;
        try
        {
            if (job.OverlapExpiry is { } expiry)
            {
                if (await ClaimOverlapAsync(job, payload.Id.ToString(), expiry, cancellationToken).ConfigureAwait(false) is not { } overlap)
                {
                    releaseServer = false;
                    return new ScheduleRun(job.Name, minute, false, "previous run still going");
                }
                payload = payload with { Overlap = overlap };
            }
            if (connection.Driver is SyncQueueDriver)
                releaseServer = false;
            dispatched = await queue.SendAsync(payload, connection, job.Options, cancellationToken, server).ConfigureAwait(false);
            releaseServer = !dispatched;
            return new ScheduleRun(job.Name, minute, dispatched, dispatched ? "" : "unique job pending");
        }
        catch (Exception error) when (queue.LockRollsBack(connection, error))
        {
            releaseLocks = false;
            throw;
        }
        finally
        {
            if (releaseLocks)
                await ReleaseLocksAsync(dispatched ? null : payload.Overlap, releaseServer ? server : null).ConfigureAwait(false);
        }
    }

    private async Task<JobLock?> ClaimOverlapAsync(ScheduledJob job, string owner, TimeSpan expiry, CancellationToken cancellationToken)
    {
        var overlap = new JobLock($"schedule-overlap:{job.Name}", owner, expiry);
        return await queue.Runtime.Atomics.LockAsync(overlap.Key, overlap.Owner, expiry, cancellationToken).ConfigureAwait(false)
            ? overlap
            : null;
    }

    private async Task<JobLock?> ClaimServerAsync(ScheduledJob job, DateTimeOffset minute, string owner, CancellationToken cancellationToken)
    {
        if (!job.OneServer)
            return null;
        var stamp = minute.ToString("yyyyMMddHHmm", CultureInfo.InvariantCulture);
        var claimed = new JobLock($"schedule:{job.Name}:{stamp}", owner, TimeSpan.FromHours(1));
        return await queue.Runtime.Atomics.LockAsync(claimed.Key, claimed.Owner, claimed.Ttl, cancellationToken).ConfigureAwait(false)
            ? claimed
            : null;
    }

    private Task ReleaseLocksAsync(JobLock? overlap, JobLock? server) =>
        queue.UnlockAllAsync(CancellationToken.None, overlap, server);
}
