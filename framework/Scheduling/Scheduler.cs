using Larasharp.Framework.Configuration;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Queue;
using System.Diagnostics;

namespace Larasharp.Framework.Scheduling;

/// <summary>Runs <c>schedule:run</c>, <c>schedule:work</c>, <c>schedule:test</c>, and <c>schedule:interrupt</c>.</summary>
/// <param name="schedule">The schedule.</param>
/// <param name="queue">The queue.</param>
/// <param name="exceptions">Optional application exception handler for task failures.</param>
public sealed partial class Scheduler(Schedule schedule, QueueManager queue, IApplicationExceptionHandler? exceptions = null)
{
    internal const string FailedReason = "dispatch failed";
    internal const string MaintenanceReason = "application is in maintenance mode";
    internal const string ClaimedReason = "another scheduler ran it";

    private readonly SchedulePruner pruner = new(queue);
    private readonly ScheduleLocks locks = new(queue, schedule);
    private readonly ScopedTasks scoped = new(queue, schedule, exceptions);

    internal string DisplayName(string name) =>
        schedule.Jobs.FirstOrDefault(job => string.Equals(job.Name, name, StringComparison.Ordinal))?.CommandName ?? name;

    /// <summary>Lists scheduled entries with their next due time in UTC.</summary>
    public IReadOnlyList<ScheduleEntry> List() => List(sortByNext: false, displayTimeZone: null);

    /// <summary>Lists scheduled entries, optionally sorted by next due time and converted to <paramref name="displayTimeZone"/>.</summary>
    /// <remarks>A task that runs on the local time of each scope has no next due time here. <see cref="ListAsync"/> finds it.</remarks>
    public IReadOnlyList<ScheduleEntry> List(bool sortByNext, TimeZoneInfo? displayTimeZone = null)
    {
        ArgumentNullException.ThrowIfNull(schedule);
        ArgumentNullException.ThrowIfNull(queue);
        var now = queue.ScheduledJobs.Time.GetUtcNow();
        return List(sortByNext, displayTimeZone, job => job.IsPerScope && !job.HasOwnZone ? null : job.NextDue(now));
    }

    /// <summary>Lists scheduled entries like <see cref="List(bool, TimeZoneInfo?)"/>, with the first due time in any active scope for a task that runs in each scope.</summary>
    public async Task<IReadOnlyList<ScheduleEntry>> ListAsync(bool sortByNext, TimeZoneInfo? displayTimeZone, CancellationToken cancellationToken)
    {
        if (!schedule.Jobs.Any(static job => job.IsPerScope))
            return List(sortByNext, displayTimeZone);
        var now = queue.ScheduledJobs.Time.GetUtcNow();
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
        CheckLocks();
        var now = queue.ScheduledJobs.Time.GetUtcNow();
        var minute = ScheduleObservability.FloorMinute(now);
        if (!HasSubMinuteTasks())
        {
            var runs = await RunDueAsync(schedule.Jobs, minute, cancellationToken).ConfigureAwait(false);
            pruner.Start(cancellationToken);
            await pruner.FinishPassAsync().ConfigureAwait(false);
            return runs;
        }

        var baseline = await ScheduleObservability.ReadInterruptBaselineAsync(queue, now, cancellationToken).ConfigureAwait(false);
        using var pruneStop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var completed = false;
        try
        {
            var results = await RunMinuteWithSubMinuteAsync(now, minute, baseline, pruneStop.Token, cancellationToken).ConfigureAwait(false);
            completed = true;
            return results;
        }
        finally
        {
            if (!completed)
                await pruneStop.CancelAsync().ConfigureAwait(false);
            await pruner.FinishPassAsync().ConfigureAwait(false);
        }
    }

    /// <summary>Immediately runs a single scheduled entry by name, like Laravel's <c>schedule:test</c>.</summary>
    /// <returns>One result, or one for each active scope of a task that runs in each scope. Null when no entry has the name.</returns>
    public async Task<IReadOnlyList<ScheduleRun>?> TestAsync(string name, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        RefuseInsideScope();
        CheckLocks();
        var target = schedule.Jobs.FirstOrDefault(job => string.Equals(job.Name, name.Trim(), StringComparison.Ordinal));
        if (target is null)
            return null;
        var tick = ScheduleObservability.FloorSecond(queue.ScheduledJobs.Time.GetUtcNow());
        return target.IsPerScope
            ? await scoped.RunAsync([target], tick, force: true, cancellationToken).ConfigureAwait(false)
            : await RunJobsAsync([target], new SchedulePass(tick, ScheduleTrigger.Manual), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Signals running <c>schedule:work</c> and sub-minute <c>schedule:run</c> loops to stop gracefully.</summary>
    public async Task InterruptAsync(CancellationToken cancellationToken)
    {
        var key = queue.ScheduledJobs.ForInstance(ScheduleObservability.InterruptKey);
        var nowMs = queue.ScheduledJobs.Time.GetUtcNow().ToUnixTimeMilliseconds();
        var current = await queue.ScheduledJobs.Atomics.GetAsync(key, cancellationToken).ConfigureAwait(false);
        var next = current is { } existing && existing >= nowMs ? existing + 1 : nowMs;
        await queue.ScheduledJobs.Atomics.SetAsync(key, next, TimeSpan.FromHours(24), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Runs a pass at the start of every minute until cancelled or interrupted.</summary>
    public async Task WorkAsync(CancellationToken cancellationToken)
    {
        RefuseInsideScope();
        CheckLocks();
        var time = queue.ScheduledJobs.Time;
        var baseline = await ScheduleObservability.ReadInterruptBaselineAsync(queue, time.GetUtcNow(), cancellationToken).ConfigureAwait(false);
        DateTimeOffset? nextMinute = null;
        using var pruneStop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                if (await ScheduleObservability.IsInterruptedAsync(queue, baseline, cancellationToken).ConfigureAwait(false))
                    return;
                var now = time.GetUtcNow();
                var currentMinute = ScheduleObservability.FloorMinute(now);
                var minute = ScheduleObservability.ResolveWorkMinute(currentMinute, nextMinute);
                if (!await RunWorkPassAsync(now, currentMinute, minute, baseline, pruneStop.Token, cancellationToken).ConfigureAwait(false))
                    return;
                if (cancellationToken.IsCancellationRequested || await ScheduleObservability.IsInterruptedAsync(queue, baseline, cancellationToken).ConfigureAwait(false))
                    return;
                nextMinute = minute.AddMinutes(1);
                if (!await ScheduleObservability.WaitUntilAsync(nextMinute.Value, time, cancellationToken).ConfigureAwait(false))
                    return;
            }
        }
        finally
        {
            await pruneStop.CancelAsync().ConfigureAwait(false);
            await pruner.FinishPassAsync().ConfigureAwait(false);
        }
    }

    private async Task<bool> RunWorkPassAsync(
        DateTimeOffset now, DateTimeOffset currentMinute, DateTimeOffset minute, ScheduleObservability.InterruptBaseline baseline,
        CancellationToken pruneToken, CancellationToken cancellationToken)
    {
        try
        {
            var hasSubMinute = HasSubMinuteTasks();
            var repeat = hasSubMinute && minute == currentMinute;
            _ = repeat
                ? await RunMinuteWithSubMinuteAsync(now, minute, baseline, pruneToken, cancellationToken).ConfigureAwait(false)
                : await RunDueAsync(schedule.Jobs.Where(job => !hasSubMinute || job.RepeatSeconds is null), minute, cancellationToken).ConfigureAwait(false);
            if (!repeat)
                pruner.Start(pruneToken);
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
        return [.. jobs.Select(job => job.CommandName ?? job.Name).Distinct(StringComparer.Ordinal)];
    }

    /// <summary>A scheduler inside one scope would run the tasks of the whole application there.</summary>
    private void RefuseInsideScope()
    {
        if (queue.ScheduledJobs.Isolation is { } scope)
            throw new InvalidOperationException($"The scheduler runs outside of isolation scopes, but the current scope is '{scope}'.");
    }

    private void CheckLocks()
    {
        var store = queue.ScheduledJobs.Atomics;
        var warn = false;
        foreach (var job in schedule.Jobs)
        {
            if (job.OneServer)
            {
                store.RequireReach($"The task '{job.CommandName ?? job.Name}' uses OnOneServer", StoreReach.Machine);
                warn |= store.Reach == StoreReach.Machine;
            }
            if (job.OverlapExpiry is not null)
                store.RequireReach($"The task '{job.CommandName ?? job.Name}' uses WithoutOverlapping", StoreReach.Machine);
        }
        if (warn)
            LogMachineLocks(queue.Jobs.Services?.GetService<ILogger<Scheduler>>() ?? queue.ScheduledJobs.Logger, store.GetType().Name);
    }

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "OnOneServer works only on this machine because the lock store '{Store}' reaches no other server.")]
    private static partial void LogMachineLocks(ILogger logger, string store);

    private bool HasSubMinuteTasks() => schedule.Jobs.Any(job => job.RepeatSeconds is not null);

    private async Task<IReadOnlyList<ScheduleRun>> RunMinuteWithSubMinuteAsync(
        DateTimeOffset startedAt, DateTimeOffset minute, ScheduleObservability.InterruptBaseline interruptBaseline,
        CancellationToken pruneToken, CancellationToken cancellationToken)
    {
        var time = queue.ScheduledJobs.Time;
        var minuteJobs = schedule.Jobs.Where(job => job.RepeatSeconds is null);
        var runs = new List<ScheduleRun>(await RunDueAsync(minuteJobs, minute, cancellationToken).ConfigureAwait(false));
        pruner.Start(pruneToken);
        var subMinuteJobs = schedule.Jobs.Where(job => job.RepeatSeconds is not null).ToArray();
        var minuteEnd = minute.AddMinutes(1);
        if (time.GetUtcNow() >= minuteEnd)
            return runs;
        var startedSecond = ScheduleObservability.FloorSecond(startedAt);
        var tick = startedSecond < minute ? minute : startedSecond;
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
        var once = await RunJobsAsync(jobs[false].Where(job => job.IsDueAt(tick)), new SchedulePass(tick, ScheduleTrigger.Due), cancellationToken).ConfigureAwait(false);
        var inScopes = await scoped.RunAsync([.. jobs[true]], tick, force: false, cancellationToken).ConfigureAwait(false);
        return [.. once, .. inScopes];
    }

    internal async Task<IReadOnlyList<ScheduleRun>> RunJobsAsync(
        IEnumerable<ScheduledJob> jobs, SchedulePass pass, CancellationToken cancellationToken)
    {
        var tick = pass.Tick;
        var runs = new List<ScheduleRun>();
        foreach (var job in jobs)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var started = queue.ScheduledJobs.Time.GetTimestamp();
            using var activity = SchedulingTelemetry.StartTask(job.Name, job.DisplayExpression, tick);
            var failure = new ScheduleFailure(queue, exceptions, job, tick);
            ScheduleRun run;
            try
            {
                run = await RunOneAsync(job, pass, started, failure, cancellationToken).ConfigureAwait(false);
                pass.Settle();
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                var elapsed = queue.ScheduledJobs.Time.GetElapsedTime(started);
                SchedulingTelemetry.Failed(activity, job.Name, elapsed, exception);
                await failure.ReportAsync(exception).ConfigureAwait(false);
                await job.RunOnFailureAsync(queue.Jobs.Services, exception, failure, cancellationToken).ConfigureAwait(false);
                await job.RunAfterAsync(queue.Jobs.Services, failure, cancellationToken).ConfigureAwait(false);
                await ScheduleObservability.NotifyFailedAsync(queue, job, tick, elapsed, exception, cancellationToken).ConfigureAwait(false);
                runs.Add(new ScheduleRun(job.Name, tick, false, FailedReason));
                if (cancellationToken.IsCancellationRequested)
                    return runs;
                continue;
            }
            if (run.Dispatched)
            {
                SchedulingTelemetry.Executed(job.Name, queue.ScheduledJobs.Time.GetElapsedTime(started));
                ScheduleLog.WriteRun(queue.ScheduledJobs.Logger, job, run);
            }
            else
            {
                await ReportSkippedAsync(activity, job, run, cancellationToken).ConfigureAwait(false);
            }
            runs.Add(failure.Failed ? run with { Reason = FailedReason } : run);
        }
        return runs;
    }

    internal async Task ReportSkippedAsync(Activity? activity, ScheduledJob job, ScheduleRun run, CancellationToken cancellationToken)
    {
        SchedulingTelemetry.Skipped(activity, job.Name, run.Reason);
        await ScheduleObservability.NotifySkippedAsync(queue, job, run.Minute, run.Reason, cancellationToken).ConfigureAwait(false);
        ScheduleLog.WriteRun(queue.ScheduledJobs.Logger, job, run);
    }

    /// <summary>Says whether maintenance mode stops a task. A missed task is checked before it leaves the store.</summary>
    internal static async Task<bool> IsStoppedByMaintenanceAsync(QueueManager queue, ScheduledJob job, CancellationToken cancellationToken) =>
        !job.RunsInMaintenanceMode && await queue.Jobs.Services.IsInMaintenanceAsync(cancellationToken).ConfigureAwait(false);

    private async Task<ScheduleRun> RunOneAsync(ScheduledJob job, SchedulePass pass, long started, ScheduleFailure failure, CancellationToken cancellationToken)
    {
        var tick = pass.Tick;
        if (pass.Trigger == ScheduleTrigger.Due && await IsStoppedByMaintenanceAsync(queue, job, cancellationToken).ConfigureAwait(false))
            return new ScheduleRun(job.Name, tick, false, MaintenanceReason);
        if ((pass.Trigger == ScheduleTrigger.Due && !job.IsInWindow(tick))
            || (pass.Trigger != ScheduleTrigger.Manual && !await job.PassesFiltersAsync(queue.Jobs.Services, cancellationToken).ConfigureAwait(false)))
            return new ScheduleRun(job.Name, tick, false, "skipped by filter");
        return await new ScheduledTaskStart(queue, schedule, failure).RunAsync(job, pass, started, cancellationToken).ConfigureAwait(false);
    }
}
