using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Locks;
using System.Globalization;

namespace Larasharp.Framework.Scheduling;

/// <summary>Claims and releases the overlap and one-server locks of scheduled tasks in the current isolation scope.</summary>
internal sealed class ScheduleLocks(QueueManager queue)
{
    public async Task<JobLock?> ClaimOverlapAsync(ScheduledJob job, string owner, TimeSpan expiry, CancellationToken cancellationToken) =>
        await ClaimAsync(new JobLock(queue.Runtime.Isolate(OverlapKey(job)), owner, expiry), cancellationToken).ConfigureAwait(false);

    public async Task<JobLock?> ClaimServerAsync(ScheduledJob job, DateTimeOffset tick, string owner, CancellationToken cancellationToken)
    {
        if (!job.OneServer)
            return null;
        var isSubMinute = job.RepeatSeconds is not null;
        var stamp = tick.ToString(isSubMinute ? "yyyyMMddHHmmss" : "yyyyMMddHHmm", CultureInfo.InvariantCulture);
        var ttl = isSubMinute ? TimeSpan.FromMinutes(2) : TimeSpan.FromHours(1);
        return await ClaimAsync(new JobLock(queue.Runtime.Isolate($"schedule:{job.Name}:{stamp}"), owner, ttl), cancellationToken).ConfigureAwait(false);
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

    private static string OverlapKey(ScheduledJob job) => $"schedule-overlap:{job.Name}";

    private async Task<JobLock?> ClaimAsync(JobLock claimed, CancellationToken cancellationToken) =>
        await queue.Runtime.Atomics.LockAsync(claimed.Key, claimed.Owner, claimed.Ttl, cancellationToken).ConfigureAwait(false) ? claimed : null;
}
