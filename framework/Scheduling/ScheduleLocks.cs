using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Locks;
using System.Globalization;

namespace Larasharp.Framework.Scheduling;

/// <summary>Claims and releases the overlap and tick locks of scheduled tasks in the current isolation scope.</summary>
internal sealed class ScheduleLocks(QueueManager queue, Schedule schedule)
{
    public async Task<JobLock?> ClaimOverlapAsync(ScheduledJob job, string owner, TimeSpan expiry, CancellationToken cancellationToken) =>
        await ClaimAsync(new JobLock(queue.Runtime.Isolate(OverlapKey(job)), owner, expiry), cancellationToken).ConfigureAwait(false);

    /// <summary>
    /// Claims one tick of a task, so no other scheduler runs it.
    /// A task on one server has one claim for all installations, and any other task has one claim for each named installation.
    /// </summary>
    public async Task<TickClaim> ClaimTickAsync(ScheduledJob job, DateTimeOffset tick, bool manual, string owner, CancellationToken cancellationToken)
    {
        if (!job.OneServer && (manual || !queue.Runtime.HasInstance))
            return new TickClaim(Granted: true, Lock: null);
        var isSubMinute = job.RepeatSeconds is not null;
        var stamp = tick.ToString(isSubMinute ? "yyyyMMddHHmmss" : "yyyyMMddHHmm", CultureInfo.InvariantCulture);
        var name = job.OneServer ? job.Name : queue.Runtime.ForInstance($"{job.Name}:{Occurrence(job)}");
        var claimed = await ClaimAsync(
            new JobLock(queue.Runtime.Isolate($"schedule:{name}:{stamp}"), owner, Lifetime(job)), cancellationToken).ConfigureAwait(false);
        return new TickClaim(claimed is not null, claimed);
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

    private async Task<JobLock?> ClaimAsync(JobLock claimed, CancellationToken cancellationToken) =>
        await queue.Runtime.Atomics.LockAsync(claimed.Key, claimed.Owner, claimed.Ttl, cancellationToken).ConfigureAwait(false) ? claimed : null;
}
