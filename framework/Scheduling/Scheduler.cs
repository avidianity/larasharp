using Larasharp.Framework.Configuration.Contracts;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Drivers;
using Larasharp.Framework.Queue.Locks;
using Larasharp.Framework.Queue.Workers;
using System.Globalization;

namespace Larasharp.Framework.Scheduling;

/// <summary>Runs <c>schedule:run</c>, <c>schedule:work</c>, <c>schedule:test</c>, and <c>schedule:interrupt</c>.</summary>
/// <param name="schedule">The schedule.</param>
/// <param name="queue">The queue.</param>
/// <param name="exceptions">Optional application exception handler for task failures.</param>
/// <param name="maintenance">Optional maintenance mode store; falls back to the queue service container.</param>
public sealed class Scheduler(Schedule schedule, QueueManager queue, IApplicationExceptionHandler? exceptions = null, IMaintenanceMode? maintenance = null)
{
    /// <summary>Lists scheduled entries with their next due time in UTC.</summary>
    public IReadOnlyList<ScheduleEntry> List() => List(sortByNext: false, displayTimeZone: null);

    /// <summary>Lists scheduled entries, optionally sorted by next due time and converted to <paramref name="displayTimeZone"/>.</summary>
    public IReadOnlyList<ScheduleEntry> List(bool sortByNext, TimeZoneInfo? displayTimeZone = null)
    {
        ArgumentNullException.ThrowIfNull(schedule);
        ArgumentNullException.ThrowIfNull(queue);
        var now = queue.Runtime.Time.GetUtcNow();
        var entries = schedule.Jobs.Select(job =>
        {
            var next = job.NextDue(now);
            if (next is { } due && displayTimeZone is not null)
                next = TimeZoneInfo.ConvertTime(due, displayTimeZone);
            return new ScheduleEntry(job.DisplayExpression, job.Name, next) { Description = job.TaskDescription };
        });
        return [.. sortByNext ? entries.OrderBy(entry => entry.Next ?? DateTimeOffset.MaxValue) : entries];
    }

    /// <summary>Dispatches every task due in the current minute, looping across sub-minute ticks when configured.</summary>
    public async Task<IReadOnlyList<ScheduleRun>> RunAsync(CancellationToken cancellationToken)
    {
        var now = queue.Runtime.Time.GetUtcNow();
        var minute = ScheduleObservability.FloorMinute(now);
        if (!HasSubMinuteTasks())
            return await RunJobsAsync(schedule.Jobs.Where(job => job.IsDueAt(minute)), minute, ignoreFilters: false, cancellationToken).ConfigureAwait(false);

        var baseline = await ScheduleObservability.ReadInterruptAsync(queue, cancellationToken).ConfigureAwait(false);
        return await RunMinuteWithSubMinuteAsync(now, minute, baseline, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Immediately runs a single scheduled entry by name, like Laravel's <c>schedule:test</c>.</summary>
    public async Task<ScheduleRun?> TestAsync(string name, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var target = schedule.Jobs.FirstOrDefault(job => string.Equals(job.Name, name.Trim(), StringComparison.Ordinal));
        if (target is null)
            return null;
        var tick = ScheduleObservability.FloorSecond(queue.Runtime.Time.GetUtcNow());
        var runs = await RunJobsAsync([target], tick, ignoreFilters: true, cancellationToken).ConfigureAwait(false);
        return runs[0];
    }

    /// <summary>Signals running <c>schedule:work</c> and sub-minute <c>schedule:run</c> loops to stop gracefully.</summary>
    public async Task InterruptAsync(CancellationToken cancellationToken)
    {
        var nowMs = queue.Runtime.Time.GetUtcNow().ToUnixTimeMilliseconds();
        var current = await queue.Runtime.Atomics.GetAsync(ScheduleObservability.InterruptKey, cancellationToken).ConfigureAwait(false);
        var next = current is { } existing && existing >= nowMs ? existing + 1 : nowMs;
        await queue.Runtime.Atomics.SetAsync(ScheduleObservability.InterruptKey, next, TimeSpan.FromHours(24), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Runs a pass at the start of every minute until cancelled or interrupted.</summary>
    public async Task WorkAsync(CancellationToken cancellationToken)
    {
        var time = queue.Runtime.Time;
        var baseline = await ScheduleObservability.ReadInterruptAsync(queue, cancellationToken).ConfigureAwait(false);
        DateTimeOffset? nextMinute = null;
        while (!cancellationToken.IsCancellationRequested)
        {
            if (await ScheduleObservability.IsInterruptedAsync(queue, baseline, cancellationToken).ConfigureAwait(false))
                return;
            var now = time.GetUtcNow();
            var currentMinute = ScheduleObservability.FloorMinute(now);
            var minute = ScheduleObservability.ResolveWorkMinute(currentMinute, nextMinute);
            if (!await RunWorkPassAsync(now, currentMinute, minute, baseline, cancellationToken).ConfigureAwait(false))
                return;
            if (cancellationToken.IsCancellationRequested || await ScheduleObservability.IsInterruptedAsync(queue, baseline, cancellationToken).ConfigureAwait(false))
                return;
            nextMinute = minute.AddMinutes(1);
            if (!await ScheduleObservability.WaitUntilAsync(nextMinute.Value, time, cancellationToken).ConfigureAwait(false))
                return;
        }
    }

    private async Task<bool> RunWorkPassAsync(
        DateTimeOffset now,
        DateTimeOffset currentMinute,
        DateTimeOffset minute,
        long? baseline,
        CancellationToken cancellationToken)
    {
        try
        {
            var hasSubMinute = HasSubMinuteTasks();
            if (hasSubMinute && minute == currentMinute)
            {
                await RunMinuteWithSubMinuteAsync(now, minute, baseline, cancellationToken).ConfigureAwait(false);
                return true;
            }
            var dueJobs = schedule.Jobs.Where(job => (!hasSubMinute || job.RepeatSeconds is null) && job.IsDueAt(minute));
            await RunJobsAsync(dueJobs, minute, ignoreFilters: false, cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return false;
        }
    }

    /// <summary>Clears stored overlap locks for scheduled jobs, like Laravel's <c>schedule:clear-cache</c>.</summary>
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

    private bool HasSubMinuteTasks() => schedule.Jobs.Any(job => job.RepeatSeconds is not null);

    private async Task<IReadOnlyList<ScheduleRun>> RunMinuteWithSubMinuteAsync(
        DateTimeOffset startedAt, DateTimeOffset minute, long? interruptBaseline, CancellationToken cancellationToken)
    {
        var time = queue.Runtime.Time;
        var minuteJobs = schedule.Jobs.Where(job => job.RepeatSeconds is null && job.IsDueAt(minute));
        var runs = new List<ScheduleRun>(await RunJobsAsync(minuteJobs, minute, ignoreFilters: false, cancellationToken).ConfigureAwait(false));
        var subMinuteJobs = schedule.Jobs.Where(job => job.RepeatSeconds is not null).ToArray();
        var minuteEnd = minute.AddMinutes(1);
        var afterMinuteJobs = ScheduleObservability.FloorSecond(time.GetUtcNow());
        var startedSecond = ScheduleObservability.FloorSecond(startedAt);
        var tick = afterMinuteJobs > startedSecond ? afterMinuteJobs : startedSecond;
        while (tick < minuteEnd && !cancellationToken.IsCancellationRequested)
        {
            if (await ScheduleObservability.IsInterruptedAsync(queue, interruptBaseline, cancellationToken).ConfigureAwait(false))
                return runs;
            var due = subMinuteJobs.Where(job => job.IsDueAt(tick));
            runs.AddRange(await RunJobsAsync(due, tick, ignoreFilters: false, cancellationToken).ConfigureAwait(false));
            var nextTick = ScheduleObservability.NextSubMinuteTick(subMinuteJobs, tick, minuteEnd);
            if (nextTick >= minuteEnd)
                break;
            if (!await ScheduleObservability.WaitUntilAsync(nextTick, time, cancellationToken).ConfigureAwait(false))
                return runs;
            tick = nextTick;
        }
        return runs;
    }

    private async Task<IReadOnlyList<ScheduleRun>> RunJobsAsync(
        IEnumerable<ScheduledJob> jobs, DateTimeOffset tick, bool ignoreFilters, CancellationToken cancellationToken)
    {
        var runs = new List<ScheduleRun>();
        foreach (var job in jobs)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var started = queue.Runtime.Time.GetTimestamp();
            using var activity = SchedulingTelemetry.StartTask(job.Name, job.DisplayExpression, tick);
            ScheduleRun run;
            try
            {
                run = await RunOneAsync(job, tick, ignoreFilters, started, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                var elapsed = queue.Runtime.Time.GetElapsedTime(started);
                SchedulingTelemetry.Failed(activity, job.Name, elapsed, exception);
                await job.RunOnFailureAsync(queue.Runtime.Services, exception, queue.Runtime.Logger, tick, cancellationToken).ConfigureAwait(false);
                await job.RunAfterAsync(queue.Runtime.Services, queue.Runtime.Logger, tick, cancellationToken).ConfigureAwait(false);
                await ScheduleObservability.NotifyFailedAsync(queue, job, tick, elapsed, exception, cancellationToken).ConfigureAwait(false);
                await Worker.ReportSafelyAsync(queue.Runtime.Services, exceptions, queue.Runtime.Logger, "scheduler", exception, cancellationToken).ConfigureAwait(false);
                JobsLog.ScheduleFailed(queue.Runtime.Logger, job.Name, tick, exception);
                runs.Add(new ScheduleRun(job.Name, tick, false, "dispatch failed"));
                if (cancellationToken.IsCancellationRequested)
                    return runs;
                continue;
            }
            if (run.Dispatched)
            {
                SchedulingTelemetry.Executed(job.Name, queue.Runtime.Time.GetElapsedTime(started));
                JobsLog.Scheduled(queue.Runtime.Logger, run.Name, tick);
            }
            else
            {
                SchedulingTelemetry.Skipped(activity, job.Name, run.Reason);
                await ScheduleObservability.NotifySkippedAsync(queue, job, tick, run.Reason, cancellationToken).ConfigureAwait(false);
                JobsLog.Skipped(queue.Runtime.Logger, run.Name, tick, run.Reason);
            }
            runs.Add(run);
        }
        return runs;
    }

    private async Task<ScheduleRun> RunOneAsync(
        ScheduledJob job, DateTimeOffset tick, bool ignoreFilters, long started, CancellationToken cancellationToken)
    {
        if (!ignoreFilters && !job.RunsInMaintenanceMode && await ScheduleObservability.IsInMaintenanceAsync(queue, maintenance, cancellationToken).ConfigureAwait(false))
            return new ScheduleRun(job.Name, tick, false, "application is in maintenance mode");
        if (!ignoreFilters && !await job.ShouldRunAsync(queue.Runtime.Services, tick, cancellationToken).ConfigureAwait(false))
            return new ScheduleRun(job.Name, tick, false, "skipped by filter");
        if (job.Callback is { } callback)
            return await RunInlineAsync(job, tick, callback, started, cancellationToken).ConfigureAwait(false);
        var connection = queue.Connection(job.Options.Connection);
        var payload = queue.Package(job.JobFactory!(), connection, job.Options.Queue);
        var server = await ClaimServerAsync(job, tick, payload.Id.ToString(), cancellationToken).ConfigureAwait(false);
        return job.OneServer && server is null
            ? new ScheduleRun(job.Name, tick, false, "another scheduler ran it")
            : await DispatchClaimedAsync(job, tick, connection, payload, server, started, cancellationToken).ConfigureAwait(false);
    }

    private async Task<ScheduleRun> RunInlineAsync(
        ScheduledJob job, DateTimeOffset tick, Func<IServiceProvider?, CancellationToken, Task> callback, long started, CancellationToken cancellationToken)
    {
        var owner = Guid.CreateVersion7(queue.Runtime.Time.GetUtcNow()).ToString();
        var server = await ClaimServerAsync(job, tick, owner, cancellationToken).ConfigureAwait(false);
        if (job.OneServer && server is null)
            return new ScheduleRun(job.Name, tick, false, "another scheduler ran it");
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
                    return new ScheduleRun(job.Name, tick, false, "previous run still going");
                }
            }
            releaseServer = false;
            await ScheduleObservability.NotifyStartingAsync(queue, job, tick, cancellationToken).ConfigureAwait(false);
            await queue.Runtime.RunAsync(queue, async scoped =>
            {
                await job.RunBeforeAsync(scoped.Runtime.Services, cancellationToken).ConfigureAwait(false);
                await callback(scoped.Runtime.Services, cancellationToken).ConfigureAwait(false);
                await job.RunOnSuccessAsync(scoped.Runtime.Services, queue.Runtime.Logger, tick, cancellationToken).ConfigureAwait(false);
                await job.RunAfterAsync(scoped.Runtime.Services, queue.Runtime.Logger, tick, cancellationToken).ConfigureAwait(false);
            }).ConfigureAwait(false);
            await ScheduleObservability.NotifyFinishedAsync(queue, job, tick, queue.Runtime.Time.GetElapsedTime(started), cancellationToken).ConfigureAwait(false);
            return new ScheduleRun(job.Name, tick, true, "");
        }
        finally
        {
            await ReleaseLocksAsync(overlap, releaseServer ? server : null).ConfigureAwait(false);
        }
    }

    private async Task<ScheduleRun> DispatchClaimedAsync(
        ScheduledJob job, DateTimeOffset tick, QueueConnection connection, JobPayload payload, JobLock? server, long started, CancellationToken cancellationToken)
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
                    return new ScheduleRun(job.Name, tick, false, "previous run still going");
                }
                payload = payload with { Overlap = overlap };
            }
            await ScheduleObservability.NotifyStartingAsync(queue, job, tick, cancellationToken).ConfigureAwait(false);
            await job.RunBeforeAsync(queue.Runtime.Services, cancellationToken).ConfigureAwait(false);
            if (connection.Driver is SyncQueueDriver)
                releaseServer = false;
            dispatched = await queue.SendAsync(payload, connection, job.Options, cancellationToken, server).ConfigureAwait(false);
            releaseServer = !dispatched;
            if (dispatched)
            {
                await job.RunOnSuccessAsync(queue.Runtime.Services, queue.Runtime.Logger, tick, cancellationToken).ConfigureAwait(false);
                await job.RunAfterAsync(queue.Runtime.Services, queue.Runtime.Logger, tick, cancellationToken).ConfigureAwait(false);
                await ScheduleObservability.NotifyFinishedAsync(queue, job, tick, queue.Runtime.Time.GetElapsedTime(started), cancellationToken).ConfigureAwait(false);
            }
            return new ScheduleRun(job.Name, tick, dispatched, dispatched ? "" : "unique job pending");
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

    private async Task<JobLock?> ClaimServerAsync(ScheduledJob job, DateTimeOffset tick, string owner, CancellationToken cancellationToken)
    {
        if (!job.OneServer)
            return null;
        var isSubMinute = job.RepeatSeconds is not null;
        var stamp = tick.ToString(isSubMinute ? "yyyyMMddHHmmss" : "yyyyMMddHHmm", CultureInfo.InvariantCulture);
        var ttl = isSubMinute ? TimeSpan.FromMinutes(2) : TimeSpan.FromHours(1);
        var claimed = new JobLock($"schedule:{job.Name}:{stamp}", owner, ttl);
        return await queue.Runtime.Atomics.LockAsync(claimed.Key, claimed.Owner, claimed.Ttl, cancellationToken).ConfigureAwait(false)
            ? claimed
            : null;
    }

    private Task ReleaseLocksAsync(JobLock? overlap, JobLock? server) =>
        queue.UnlockAllAsync(CancellationToken.None, overlap, server);
}
