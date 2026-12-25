using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Drivers;
using Larasharp.Framework.Queue.Locks;
using Larasharp.Framework.Queue.Workers;

namespace Larasharp.Framework.Scheduling;

/// <summary>Runs <c>schedule:run</c>, <c>schedule:work</c>, <c>schedule:test</c>, and <c>schedule:interrupt</c>.</summary>
/// <param name="schedule">The schedule.</param>
/// <param name="queue">The queue.</param>
/// <param name="exceptions">Optional application exception handler for task failures.</param>
public sealed class Scheduler(Schedule schedule, QueueManager queue, IApplicationExceptionHandler? exceptions = null)
{
    internal const string FailedReason = "dispatch failed";
    internal const string ClaimedReason = "another scheduler ran it";

    private readonly ScheduleLocks locks = new(queue, schedule);
    private readonly ScopedTasks scoped = new(queue, schedule, exceptions);

    /// <summary>Lists scheduled entries with their next due time in UTC.</summary>
    public IReadOnlyList<ScheduleEntry> List() => List(sortByNext: false, displayTimeZone: null);

    /// <summary>Lists scheduled entries, optionally sorted by next due time and converted to <paramref name="displayTimeZone"/>.</summary>
    /// <remarks>A task that runs on the local time of each scope has no next due time here. <see cref="ListAsync"/> finds it.</remarks>
    public IReadOnlyList<ScheduleEntry> List(bool sortByNext, TimeZoneInfo? displayTimeZone = null)
    {
        ArgumentNullException.ThrowIfNull(schedule);
        ArgumentNullException.ThrowIfNull(queue);
        var now = queue.Runtime.Time.GetUtcNow();
        return List(sortByNext, displayTimeZone, job => job.IsPerScope && !job.HasOwnZone ? null : job.NextDue(now));
    }

    /// <summary>Lists scheduled entries like <see cref="List(bool, TimeZoneInfo?)"/>, with the first due time in any active scope for a task that runs in each scope.</summary>
    public async Task<IReadOnlyList<ScheduleEntry>> ListAsync(bool sortByNext, TimeZoneInfo? displayTimeZone, CancellationToken cancellationToken)
    {
        if (!schedule.Jobs.Any(static job => job.IsPerScope))
            return List(sortByNext, displayTimeZone);
        var now = queue.Runtime.Time.GetUtcNow();
        var nextInScopes = await scoped.NextDueAsync(now, cancellationToken).ConfigureAwait(false);
        return List(sortByNext, displayTimeZone, job => job.IsPerScope ? nextInScopes(job) : job.NextDue(now));
    }

    private ScheduleEntry[] List(bool sortByNext, TimeZoneInfo? displayTimeZone, Func<ScheduledJob, DateTimeOffset?> nextDue)
    {
        var entries = schedule.Jobs.Select(job => ScheduleEntry.Of(job, nextDue(job), displayTimeZone, job.IsPerScope ? $"each {scoped.Label}" : null));
        return [.. sortByNext ? entries.OrderBy(entry => entry.Next ?? DateTimeOffset.MaxValue) : entries];
    }

    /// <summary>Dispatches every task due in the current minute, looping across sub-minute ticks when configured.</summary>
    public async Task<IReadOnlyList<ScheduleRun>> RunAsync(CancellationToken cancellationToken)
    {
        RefuseInsideScope();
        var now = queue.Runtime.Time.GetUtcNow();
        var minute = ScheduleObservability.FloorMinute(now);
        if (!HasSubMinuteTasks())
            return await RunDueAsync(schedule.Jobs, minute, cancellationToken).ConfigureAwait(false);

        var baseline = await ScheduleObservability.ReadInterruptAsync(queue, cancellationToken).ConfigureAwait(false);
        return await RunMinuteWithSubMinuteAsync(now, minute, baseline, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Immediately runs a single scheduled entry by name, like Laravel's <c>schedule:test</c>.</summary>
    /// <returns>One result, or one for each active scope of a task that runs in each scope. Null when no entry has the name.</returns>
    public async Task<IReadOnlyList<ScheduleRun>?> TestAsync(string name, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        RefuseInsideScope();
        var target = schedule.Jobs.FirstOrDefault(job => string.Equals(job.Name, name.Trim(), StringComparison.Ordinal));
        if (target is null)
            return null;
        var tick = ScheduleObservability.FloorSecond(queue.Runtime.Time.GetUtcNow());
        return target.IsPerScope
            ? await scoped.RunAsync([target], tick, force: true, cancellationToken).ConfigureAwait(false)
            : await RunJobsAsync([target], tick, ScheduleTrigger.Manual, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Signals running <c>schedule:work</c> and sub-minute <c>schedule:run</c> loops to stop gracefully.</summary>
    public async Task InterruptAsync(CancellationToken cancellationToken)
    {
        var key = queue.Runtime.ForInstance(ScheduleObservability.InterruptKey);
        var nowMs = queue.Runtime.Time.GetUtcNow().ToUnixTimeMilliseconds();
        var current = await queue.Runtime.Atomics.GetAsync(key, cancellationToken).ConfigureAwait(false);
        var next = current is { } existing && existing >= nowMs ? existing + 1 : nowMs;
        await queue.Runtime.Atomics.SetAsync(key, next, TimeSpan.FromHours(24), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Runs a pass at the start of every minute until cancelled or interrupted.</summary>
    public async Task WorkAsync(CancellationToken cancellationToken)
    {
        RefuseInsideScope();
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
            await RunDueAsync(schedule.Jobs.Where(job => !hasSubMinute || job.RepeatSeconds is null), minute, cancellationToken).ConfigureAwait(false);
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
        RefuseInsideScope();
        var jobs = schedule.Jobs.Where(job => job.OverlapExpiry is not null).DistinctBy(job => (job.Name, job.IsPerScope)).ToArray();
        foreach (var job in jobs)
            await locks.ClearOverlapAsync(job, scoped, cancellationToken).ConfigureAwait(false);
        return [.. jobs.Select(job => job.Name).Distinct(StringComparer.Ordinal)];
    }

    /// <summary>A scheduler inside one scope would run the tasks of the whole application there.</summary>
    private void RefuseInsideScope()
    {
        if (queue.Runtime.Isolation is { } scope)
            throw new InvalidOperationException($"The scheduler runs outside of isolation scopes, but the current scope is '{scope}'.");
    }

    private bool HasSubMinuteTasks() => schedule.Jobs.Any(job => job.RepeatSeconds is not null);

    private async Task<IReadOnlyList<ScheduleRun>> RunMinuteWithSubMinuteAsync(
        DateTimeOffset startedAt, DateTimeOffset minute, long? interruptBaseline, CancellationToken cancellationToken)
    {
        var time = queue.Runtime.Time;
        var minuteJobs = schedule.Jobs.Where(job => job.RepeatSeconds is null);
        var runs = new List<ScheduleRun>(await RunDueAsync(minuteJobs, minute, cancellationToken).ConfigureAwait(false));
        var subMinuteJobs = schedule.Jobs.Where(job => job.RepeatSeconds is not null).ToArray();
        var minuteEnd = minute.AddMinutes(1);
        var afterMinuteJobs = ScheduleObservability.FloorSecond(time.GetUtcNow());
        var startedSecond = ScheduleObservability.FloorSecond(startedAt);
        var tick = afterMinuteJobs > startedSecond ? afterMinuteJobs : startedSecond;
        while (tick < minuteEnd && !cancellationToken.IsCancellationRequested)
        {
            if (await ScheduleObservability.IsInterruptedAsync(queue, interruptBaseline, cancellationToken).ConfigureAwait(false))
                return runs;
            runs.AddRange(await RunDueAsync(subMinuteJobs, tick, cancellationToken).ConfigureAwait(false));
            var nextTick = ScheduleObservability.NextSubMinuteTick(subMinuteJobs, tick, minuteEnd);
            if (nextTick >= minuteEnd)
                break;
            if (!await ScheduleObservability.WaitUntilAsync(nextTick, time, cancellationToken).ConfigureAwait(false))
                return runs;
            tick = nextTick;
        }
        return runs;
    }

    private async Task<IReadOnlyList<ScheduleRun>> RunDueAsync(IEnumerable<ScheduledJob> candidates, DateTimeOffset tick, CancellationToken cancellationToken)
    {
        var jobs = candidates.ToLookup(static job => job.IsPerScope);
        var once = await RunJobsAsync(jobs[false].Where(job => job.IsDueAt(tick)), tick, ScheduleTrigger.Due, cancellationToken).ConfigureAwait(false);
        var inScopes = await scoped.RunAsync([.. jobs[true]], tick, force: false, cancellationToken).ConfigureAwait(false);
        return [.. once, .. inScopes];
    }

    internal async Task<IReadOnlyList<ScheduleRun>> RunJobsAsync(
        IEnumerable<ScheduledJob> jobs, DateTimeOffset tick, ScheduleTrigger trigger, CancellationToken cancellationToken)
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
                run = await RunOneAsync(job, tick, trigger, started, cancellationToken).ConfigureAwait(false);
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
                runs.Add(new ScheduleRun(job.Name, tick, false, FailedReason));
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
        ScheduledJob job, DateTimeOffset tick, ScheduleTrigger trigger, long started, CancellationToken cancellationToken)
    {
        if (trigger != ScheduleTrigger.Manual && !job.RunsInMaintenanceMode && await Worker.IsInMaintenanceAsync(queue, cancellationToken).ConfigureAwait(false))
            return new ScheduleRun(job.Name, tick, false, "application is in maintenance mode");
        if (trigger != ScheduleTrigger.Manual && !await job.ShouldRunAsync(queue.Runtime.Services, tick, cancellationToken).ConfigureAwait(false))
            return new ScheduleRun(job.Name, tick, false, "skipped by filter");
        if (job.Callback is { } callback)
            return await RunInlineAsync(job, tick, trigger, callback, started, cancellationToken).ConfigureAwait(false);
        var connection = queue.Connection(job.Options.Connection);
        var payload = queue.Package(job.JobFactory!(), connection, job.Options.Queue);
        var claim = await locks.ClaimTickAsync(job, tick, trigger, payload.Id.ToString(), cancellationToken).ConfigureAwait(false);
        return claim.Granted
            ? await DispatchClaimedAsync(job, tick, connection, payload, claim.Lock, started, cancellationToken).ConfigureAwait(false)
            : new ScheduleRun(job.Name, tick, false, ClaimedReason);
    }

    private async Task<ScheduleRun> RunInlineAsync(
        ScheduledJob job, DateTimeOffset tick, ScheduleTrigger trigger, Func<IServiceProvider?, CancellationToken, Task> callback, long started, CancellationToken cancellationToken)
    {
        var owner = Guid.CreateVersion7(queue.Runtime.Time.GetUtcNow()).ToString();
        var claim = await locks.ClaimTickAsync(job, tick, trigger, owner, cancellationToken).ConfigureAwait(false);
        if (!claim.Granted)
            return new ScheduleRun(job.Name, tick, false, ClaimedReason);
        JobLock? overlap = null;
        var releaseServer = true;
        try
        {
            if (job.OverlapExpiry is { } expiry)
            {
                overlap = await locks.ClaimOverlapAsync(job, owner, expiry, cancellationToken).ConfigureAwait(false);
                if (overlap is null)
                {
                    releaseServer = false;
                    return new ScheduleRun(job.Name, tick, false, "previous run still going");
                }
            }
            releaseServer = false;
            await ScheduleObservability.NotifyStartingAsync(queue, job, tick, cancellationToken).ConfigureAwait(false);
            await queue.Runtime.RunAsync(queue, async scopedQueue =>
            {
                await job.RunBeforeAsync(scopedQueue.Runtime.Services, cancellationToken).ConfigureAwait(false);
                await callback(scopedQueue.Runtime.Services, cancellationToken).ConfigureAwait(false);
                await job.RunOnSuccessAsync(scopedQueue.Runtime.Services, queue.Runtime.Logger, tick, cancellationToken).ConfigureAwait(false);
                await job.RunAfterAsync(scopedQueue.Runtime.Services, queue.Runtime.Logger, tick, cancellationToken).ConfigureAwait(false);
            }).ConfigureAwait(false);
            await ScheduleObservability.NotifyFinishedAsync(queue, job, tick, queue.Runtime.Time.GetElapsedTime(started), cancellationToken).ConfigureAwait(false);
            return new ScheduleRun(job.Name, tick, true, "");
        }
        finally
        {
            await locks.ReleaseAsync(overlap, releaseServer ? claim.Lock : null).ConfigureAwait(false);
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
                if (await locks.ClaimOverlapAsync(job, payload.Id.ToString(), expiry, cancellationToken).ConfigureAwait(false) is not { } overlap)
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
                await locks.ReleaseAsync(dispatched ? null : payload.Overlap, releaseServer ? server : null).ConfigureAwait(false);
        }
    }
}
