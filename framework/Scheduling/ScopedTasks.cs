using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Scheduling.Contracts;

namespace Larasharp.Framework.Scheduling;

/// <summary>Runs scheduled tasks once in each active isolation scope, a few scopes at a time.</summary>
internal sealed class ScopedTasks(QueueManager queue, Schedule schedule, IApplicationExceptionHandler? exceptions)
{
    private readonly ScheduleLocks locks = new(queue, schedule);

    private IScheduleScopes Scopes => queue.Jobs.Services?.GetService<IScheduleScopes>()
        ?? throw new InvalidOperationException("A scheduled task runs in each isolation scope, but no registered package provides isolation scopes.");

    private IMissedTasks? MissedTasks => queue.Jobs.Services?.GetService<IMissedTasks>();

    internal string Label => Scopes.Label;

    /// <summary>Runs the tasks that are due at the local time of each scope. <paramref name="force"/> runs all of them.</summary>
    internal async Task<IReadOnlyList<ScheduleRun>> RunAsync(ScheduledJob[] jobs, DateTimeOffset tick, bool force, CancellationToken cancellationToken)
    {
        if (jobs.Length == 0)
            return [];
        try
        {
            var missed = force || jobs.All(static job => job.RepeatSeconds is not null) || MissedTasks is not { } store
                ? Enumerable.Empty<string>().ToLookup(static task => task, StringComparer.Ordinal)
                : await store.ListAsync(cancellationToken).ConfigureAwait(false);
            var scopes = await ActiveAsync(cancellationToken).ConfigureAwait(false);
            var runs = new IReadOnlyList<ScheduleRun>[scopes.Length];
            var limit = new ParallelOptions { MaxDegreeOfParallelism = Scopes.MaxParallel, CancellationToken = cancellationToken };
            await Parallel.ForEachAsync(Enumerable.Range(0, scopes.Length), limit, async (index, _) =>
                runs[index] = await RunInScopeAsync(scopes[index], jobs, missed[scopes[index].Key].ToHashSet(StringComparer.Ordinal), tick, force, cancellationToken).ConfigureAwait(false)).ConfigureAwait(false);
            return [.. runs.SelectMany(static run => run)];
        }
        catch (Exception error) when (IsFailure(error, cancellationToken))
        {
            return await FailAsync(jobs, null, tick, error).ConfigureAwait(false);
        }
    }

    /// <summary>Finds the first due time of a task in any active scope with a known time zone.</summary>
    internal async Task<Func<ScheduledJob, DateTimeOffset?>> NextDueAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var zones = (await ActiveAsync(cancellationToken).ConfigureAwait(false)).Select(static scope => scope.TimeZone).Distinct(StringComparer.Ordinal).ToArray();
        return job => zones.Where(zone => job.HasOwnZone || TimeZoneInfo.TryFindSystemTimeZoneById(zone, out _)).Min(zone => Localize(job, zone).NextDue(now));
    }

    /// <summary>Gets a key as each scope sees it, also for scopes that do not run work at the moment.</summary>
    internal async Task<IReadOnlyList<string>> KeysAsync(string key, CancellationToken cancellationToken) =>
        [.. (await Scopes.ListAsync(cancellationToken).ConfigureAwait(false)).Select(scope => IsolationKey.Scope(key, scope.Key))];

    private static bool IsFailure(Exception error, CancellationToken cancellationToken) =>
        error is not OutOfMemoryException && !(error is OperationCanceledException && cancellationToken.IsCancellationRequested);

    private static ScheduledJob Localize(ScheduledJob job, string timeZone) =>
        job.HasOwnZone ? job : job.InZone(TimeZoneInfo.FindSystemTimeZoneById(timeZone));

    private async Task<ScheduleScope[]> ActiveAsync(CancellationToken cancellationToken) =>
        [.. (await Scopes.ListAsync(cancellationToken).ConfigureAwait(false)).Where(static scope => scope.State != ScheduleScopeState.Inactive)];

    private async Task<IReadOnlyList<ScheduleRun>> RunInScopeAsync(
        ScheduleScope scope, ScheduledJob[] jobs, HashSet<string> missed, DateTimeOffset tick, bool force, CancellationToken cancellationToken)
    {
        var due = jobs;
        var runs = new List<ScheduleRun>();
        try
        {
            due = [.. jobs.Select(job => Localize(job, scope.TimeZone)).Where(job => force || job.IsDueAt(tick) || IsMissed(job))];
            // Each task enters the scope again, because a scope can pause or close while an earlier task runs.
            foreach (var job in due)
            {
                var state = scope.State == ScheduleScopeState.Held ? scope.State : await Scopes.RunAsync(scope, async services =>
                    runs.AddRange(await RunInsideAsync(services.GetRequiredService<Scheduler>(), scope, job, tick, force, IsMissed(job), cancellationToken).ConfigureAwait(false)),
                    cancellationToken).ConfigureAwait(false);
                if (state == ScheduleScopeState.Inactive)
                    runs.Add(new ScheduleRun(job.Name, tick, false, $"{Label} is no longer active"));
                else if (state == ScheduleScopeState.Held)
                    runs.Add(new ScheduleRun(job.Name, tick, false, await HoldAsync(scope, job, tick, force).ConfigureAwait(false)));
            }

            return [.. runs.Select(run => run with { Scope = scope.Name })];
        }
        catch (Exception error) when (IsFailure(error, cancellationToken))
        {
            var failed = await FailAsync(due[runs.Count..], scope, tick, error).ConfigureAwait(false);
            return [.. runs.Select(run => run with { Scope = scope.Name }), .. failed];
        }

        bool IsMissed(ScheduledJob job) => job.RepeatSeconds is null && missed.Contains(locks.TaskKey(job));
    }

    /// <summary>Runs a task inside its scope. A stored task runs instead of the due one, so both together are one run.</summary>
    private async Task<IReadOnlyList<ScheduleRun>> RunInsideAsync(
        Scheduler scheduler, ScheduleScope scope, ScheduledJob job, DateTimeOffset tick, bool force, bool isMissed, CancellationToken cancellationToken)
    {
        using var output = new ScheduleOutput(scope: scope.Name);
        if (isMissed)
        {
            if (await Scheduler.IsStoppedByMaintenanceAsync(queue, job, cancellationToken).ConfigureAwait(false))
                return [await WaitForMaintenanceAsync(scheduler, scope, job, tick, cancellationToken).ConfigureAwait(false)];
            cancellationToken.ThrowIfCancellationRequested();

            // A stop does not interrupt the take, because the store could then lose the task.
            if (await MissedTasks!.TakeAsync(scope.Key, locks.TaskKey(job), CancellationToken.None).ConfigureAwait(false) is { } dueAt)
                return await RunMissedAsync(scheduler, scope, job, tick, dueAt, cancellationToken).ConfigureAwait(false);
            if (!job.IsDueAt(tick))
                return [new ScheduleRun(job.Name, tick, false, Scheduler.ClaimedReason)];
        }
        var pass = new SchedulePass(tick, force ? ScheduleTrigger.Manual : ScheduleTrigger.Due);
        return await scheduler.RunJobsAsync([job], pass, cancellationToken).ConfigureAwait(false);
    }

    private async Task<ScheduleRun> WaitForMaintenanceAsync(
        Scheduler scheduler, ScheduleScope scope, ScheduledJob job, DateTimeOffset tick, CancellationToken cancellationToken)
    {
        var run = new ScheduleRun(job.Name, tick, false, Scheduler.MaintenanceReason);
        if (await locks.ReportsWaitAsync(scope, job, tick).ConfigureAwait(false))
        {
            using var activity = SchedulingTelemetry.StartTask(job.Name, job.DisplayExpression, tick);
            await scheduler.ReportSkippedAsync(activity, job, run, cancellationToken).ConfigureAwait(false);
        }
        return run;
    }

    /// <summary>Runs a task that this scheduler took from the store, and puts it back when it certainly did not start.</summary>
    private async Task<IReadOnlyList<ScheduleRun>> RunMissedAsync(
        Scheduler scheduler, ScheduleScope scope, ScheduledJob job, DateTimeOffset tick, DateTimeOffset dueAt, CancellationToken cancellationToken)
    {
        var pass = new SchedulePass(tick, ScheduleTrigger.Missed, dueAt);
        try
        {
            return await scheduler.RunJobsAsync([job], pass, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            if (!pass.IsSettled)
                await MissedTasks!.AddAsync(scope.Key, locks.TaskKey(job), dueAt, CancellationToken.None).ConfigureAwait(false);
        }
    }

    /// <summary>Stores a due task of a held scope for later, and returns the reason why it does not run now.</summary>
    private async Task<string> HoldAsync(ScheduleScope scope, ScheduledJob job, DateTimeOffset tick, bool force)
    {
        // A task that repeats within a minute runs again soon after, so it has nothing to catch up on.
        if (force || job.RepeatSeconds is not null || !job.IsDueAt(tick) || !job.IsInWindow(tick) || MissedTasks is not { } missed)
            return $"{Label} is held";
        return await locks.TryStoreMissedAsync(missed, scope, job, tick).ConfigureAwait(false)
            ? $"{Label} is held, so the task runs later"
            : Scheduler.ClaimedReason;
    }

    private async Task<IReadOnlyList<ScheduleRun>> FailAsync(
        ScheduledJob[] jobs, ScheduleScope? scope, DateTimeOffset tick, Exception error)
    {
        var runtime = queue.ScheduledJobs;
        foreach (var job in jobs)
            await ScheduleOutput.FailedAsync(job, scope?.Name).ConfigureAwait(false);
        await ScheduleFailure.ReportAsync(queue, error, exceptions).ConfigureAwait(false);
        foreach (var job in jobs)
            ScheduleLog.ScheduleFailed(runtime.Logger, scope is null ? job.Name : $"{job.Name} ({scope.Name})", tick, error);
        return [.. jobs.Select(job => new ScheduleRun(job.Name, tick, false, Scheduler.FailedReason) { Scope = scope?.Name })];
    }
}
