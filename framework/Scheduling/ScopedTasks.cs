using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Workers;
using Larasharp.Framework.Scheduling.Contracts;

namespace Larasharp.Framework.Scheduling;

/// <summary>Runs scheduled tasks once in each active isolation scope, a few scopes at a time.</summary>
internal sealed class ScopedTasks(QueueManager queue, IApplicationExceptionHandler? exceptions)
{
    private IScheduleScopes Scopes => queue.Runtime.Services?.GetService<IScheduleScopes>()
        ?? throw new InvalidOperationException("A scheduled task runs in each isolation scope, but no registered package provides isolation scopes.");

    internal string Label => Scopes.Label;

    /// <summary>Runs the tasks that are due at the local time of each scope. <paramref name="force"/> runs all of them.</summary>
    internal async Task<IReadOnlyList<ScheduleRun>> RunAsync(ScheduledJob[] jobs, DateTimeOffset tick, bool force, CancellationToken cancellationToken)
    {
        if (jobs.Length == 0)
            return [];
        try
        {
            var scopes = await ActiveAsync(cancellationToken).ConfigureAwait(false);
            var runs = new IReadOnlyList<ScheduleRun>[scopes.Length];
            var limit = new ParallelOptions { MaxDegreeOfParallelism = Scopes.MaxParallel, CancellationToken = cancellationToken };
            await Parallel.ForEachAsync(Enumerable.Range(0, scopes.Length), limit, async (index, _) =>
                runs[index] = await RunInScopeAsync(scopes[index], jobs, tick, force, cancellationToken).ConfigureAwait(false)).ConfigureAwait(false);
            return [.. runs.SelectMany(static run => run)];
        }
        catch (Exception error) when (IsFailure(error, cancellationToken))
        {
            return await FailAsync(jobs, null, tick, error, cancellationToken).ConfigureAwait(false);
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
        [.. (await Scopes.ListAsync(cancellationToken).ConfigureAwait(false)).Where(static scope => scope.IsActive)];

    private async Task<IReadOnlyList<ScheduleRun>> RunInScopeAsync(
        ScheduleScope scope, ScheduledJob[] jobs, DateTimeOffset tick, bool force, CancellationToken cancellationToken)
    {
        var due = jobs;
        var runs = new List<ScheduleRun>();
        try
        {
            due = [.. jobs.Select(job => Localize(job, scope.TimeZone)).Where(job => force || job.IsDueAt(tick))];
            // Each task enters the scope again, because a scope can pause or close while an earlier task runs.
            foreach (var job in due)
            {
                var ran = await Scopes.RunAsync(
                    scope,
                    async services => runs.AddRange(await services.GetRequiredService<Scheduler>().RunJobsAsync([job], tick, force, cancellationToken).ConfigureAwait(false)),
                    cancellationToken).ConfigureAwait(false);
                if (!ran)
                    runs.Add(new ScheduleRun(job.Name, tick, false, $"{Label} is no longer active"));
            }

            return [.. runs.Select(run => run with { Scope = scope.Name })];
        }
        catch (Exception error) when (IsFailure(error, cancellationToken))
        {
            var failed = await FailAsync(due[runs.Count..], scope, tick, error, cancellationToken).ConfigureAwait(false);
            return [.. runs.Select(run => run with { Scope = scope.Name }), .. failed];
        }
    }

    private async Task<IReadOnlyList<ScheduleRun>> FailAsync(
        ScheduledJob[] jobs, ScheduleScope? scope, DateTimeOffset tick, Exception error, CancellationToken cancellationToken)
    {
        var runtime = queue.Runtime;
        await Worker.ReportSafelyAsync(runtime.Services, exceptions, runtime.Logger, "scheduler", error, cancellationToken).ConfigureAwait(false);
        foreach (var job in jobs)
            JobsLog.ScheduleFailed(runtime.Logger, scope is null ? job.Name : $"{job.Name} ({scope.Name})", tick, error);
        return [.. jobs.Select(job => new ScheduleRun(job.Name, tick, false, Scheduler.FailedReason) { Scope = scope?.Name })];
    }
}
