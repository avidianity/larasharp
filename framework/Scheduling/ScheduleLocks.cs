using Larasharp.Framework.Foundation;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Locks;
using Larasharp.Framework.Scheduling.Contracts;
using System.Globalization;

namespace Larasharp.Framework.Scheduling;

/// <summary>Claims and releases the overlap and tick locks of scheduled tasks in the current isolation scope.</summary>
internal sealed class ScheduleLocks(QueueManager queue, Schedule schedule)
{
    public async Task<JobLock?> ClaimOverlapAsync(ScheduledJob job, string owner, TimeSpan expiry, CancellationToken cancellationToken) =>
        await ClaimAsync(new JobLock(queue.Runtime.Isolate(OverlapKey(job)), owner, expiry), cancellationToken).ConfigureAwait(false);

    /// <summary>
    /// Claims one tick of a task, so no other scheduler runs it.
    /// A task on one server or in each scope has one claim for all installations.
    /// Any other task has one claim for each named installation.
    /// </summary>
    public async Task<TickClaim> ClaimTickAsync(
        ScheduledJob job, SchedulePass pass, string owner, CancellationToken cancellationToken)
    {
        if (pass.HasClaim || (!job.OneServer && (pass.Trigger == ScheduleTrigger.Manual || !queue.Runtime.HasInstance)))
            return new TickClaim(Granted: true, Lock: null);
        var claimed = await ClaimAsync(new JobLock(queue.Runtime.Isolate(TickKey(job, pass.Tick)), owner, Lifetime(job)), cancellationToken).ConfigureAwait(false);
        return new TickClaim(claimed is not null, claimed);
    }

    /// <summary>
    /// Stores a task that is due in a held scope, unless another scheduler already ran or stored it.
    /// The claim of the tick stays, so a scheduler that sees the scope open again does not run the same tick too.
    /// </summary>
    public async Task<bool> TryStoreMissedAsync(
        IMissedTasks missed, ScheduleScope scope, ScheduledJob job, DateTimeOffset tick, CancellationToken cancellationToken)
    {
        var claim = new JobLock(IsolationKey.Scope(TickKey(job, tick), scope.Key), Guid.CreateVersion7(tick).ToString(), Lifetime(job));
        if (await ClaimAsync(claim, cancellationToken).ConfigureAwait(false) is null)
            return false;
        try
        {
            await missed.AddAsync(scope.Key, TaskKey(job), tick, CancellationToken.None).ConfigureAwait(false);
            return true;
        }
        catch
        {
            await queue.UnlockAllAsync(CancellationToken.None, claim).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Gets the name of a task with its number among the tasks of the same name.</summary>
    public string TaskKey(ScheduledJob job) => $"{job.Name}:{Occurrence(job)}";

    private string TickKey(ScheduledJob job, DateTimeOffset tick)
    {
        var isSubMinute = job.RepeatSeconds is not null;
        var stamp = tick.ToString(isSubMinute ? "yyyyMMddHHmmss" : "yyyyMMddHHmm", CultureInfo.InvariantCulture);
        var name = job.OneServer ? job.Name : TaskKey(job);
        return $"schedule:{(job.OneServer || job.IsPerScope ? name : queue.Runtime.ForInstance(name))}:{stamp}";
    }

    public Task ReleaseAsync(JobLock? overlap, JobLock? server) =>
        queue.UnlockAllAsync(CancellationToken.None, overlap, server);

    public async Task ClearOverlapAsync(ScheduledJob job, ScopedTasks scoped, CancellationToken cancellationToken)
    {
        var key = OverlapKey(job);
        IReadOnlyList<string> keys = job.IsPerScope ? await scoped.KeysAsync(key, cancellationToken).ConfigureAwait(false) : [queue.Runtime.Isolate(key)];
        foreach (var stored in keys)
            await queue.Runtime.Atomics.ForgetAsync(stored, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The runs of a scope and of a task on one server exclude each other in all installations.
    /// Any other task runs in each installation, so there only its own runs exclude each other.
    /// </summary>
    private string OverlapKey(ScheduledJob job)
    {
        var key = $"schedule-overlap:{job.Name}";
        return job.IsPerScope || job.OneServer ? key : queue.Runtime.ForInstance(key);
    }

    /// <summary>A claim outlives the longest catch-up of a slow scheduler.</summary>
    private static TimeSpan Lifetime(ScheduledJob job)
    {
        if (job.RepeatSeconds is not null)
            return TimeSpan.FromMinutes(2);
        return TimeSpan.FromHours(job.OneServer ? 1 : 2);
    }

    /// <summary>Tasks can share a name, and each of them needs its own claim.</summary>
    private int Occurrence(ScheduledJob job) =>
        schedule.Jobs.Take(job.Position).Count(other => string.Equals(other.Name, job.Name, StringComparison.Ordinal));

    /// <summary>A stop does not interrupt the claim itself, because the store could then keep a claim that nobody knows of.</summary>
    private async Task<JobLock?> ClaimAsync(JobLock claimed, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return await queue.Runtime.Atomics.LockAsync(claimed.Key, claimed.Owner, claimed.Ttl, CancellationToken.None).ConfigureAwait(false) ? claimed : null;
    }
}
