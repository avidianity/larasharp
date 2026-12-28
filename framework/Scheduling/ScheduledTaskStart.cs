using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Drivers;
using Larasharp.Framework.Queue.Locks;

namespace Larasharp.Framework.Scheduling;

/// <summary>Claims a scheduled task, and then runs its callback or dispatches its job.</summary>
internal sealed class ScheduledTaskStart(QueueManager queue, Schedule schedule)
{
    private readonly ScheduleLocks locks = new(queue, schedule);

    public async Task<ScheduleRun> RunAsync(ScheduledJob job, SchedulePass pass, long started, CancellationToken cancellationToken)
    {
        if (job.Callback is { } callback)
            return await RunInlineAsync(job, pass, callback, started, cancellationToken).ConfigureAwait(false);
        var connection = queue.Connection(job.Options.Connection);
        var payload = queue.ScheduledJobs.Package(job.JobFactory!(), connection, job.Options.Queue);
        var claim = await locks.ClaimTickAsync(job, pass, payload.Id.ToString()).ConfigureAwait(false);
        return claim.Granted
            ? await DispatchClaimedAsync(job, pass, connection, payload, claim.Lock, started, cancellationToken).ConfigureAwait(false)
            : new ScheduleRun(job.Name, pass.Tick, false, Scheduler.ClaimedReason);
    }

    private async Task<ScheduleRun> RunInlineAsync(
        ScheduledJob job, SchedulePass pass, Func<IServiceProvider?, CancellationToken, Task> callback, long started, CancellationToken cancellationToken)
    {
        var tick = pass.Tick;
        var owner = Guid.CreateVersion7(queue.ScheduledJobs.Time.GetUtcNow()).ToString();
        var claim = await locks.ClaimTickAsync(job, pass, owner).ConfigureAwait(false);
        if (!claim.Granted)
            return new ScheduleRun(job.Name, tick, false, Scheduler.ClaimedReason);
        JobLock? overlap = null;
        var releaseServer = true;
        try
        {
            if (job.OverlapExpiry is { } expiry)
            {
                overlap = await locks.ClaimOverlapAsync(job, pass, owner, expiry).ConfigureAwait(false);
                if (overlap is null)
                {
                    releaseServer = false;
                    return new ScheduleRun(job.Name, tick, false, "previous run still going");
                }
            }
            await ScheduleObservability.NotifyStartingAsync(queue, job, tick, cancellationToken).ConfigureAwait(false);
            await queue.ScheduledJobs.RunAsync(async scopedQueue =>
            {
                await job.RunBeforeAsync(scopedQueue.Jobs.Services, cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                releaseServer = false;
                pass.Settle();
                await callback(scopedQueue.Jobs.Services, cancellationToken).ConfigureAwait(false);
                await job.RunOnSuccessAsync(scopedQueue.Jobs.Services, queue.ScheduledJobs.Logger, tick, cancellationToken).ConfigureAwait(false);
                await job.RunAfterAsync(scopedQueue.Jobs.Services, queue.ScheduledJobs.Logger, tick, cancellationToken).ConfigureAwait(false);
            }).ConfigureAwait(false);
            await ScheduleObservability.NotifyFinishedAsync(queue, job, tick, queue.ScheduledJobs.Time.GetElapsedTime(started), cancellationToken).ConfigureAwait(false);
            return new ScheduleRun(job.Name, tick, true, "");
        }
        finally
        {
            await locks.ReleaseAsync(overlap, releaseServer ? claim.Lock : null).ConfigureAwait(false);
        }
    }

    private async Task<ScheduleRun> DispatchClaimedAsync(
        ScheduledJob job, SchedulePass pass, QueueConnection connection, JobPayload payload, JobLock? server, long started, CancellationToken cancellationToken)
    {
        var tick = pass.Tick;
        var dispatched = false;
        var releaseServer = true;
        var releaseLocks = true;
        try
        {
            if (job.OverlapExpiry is { } expiry)
            {
                if (await locks.ClaimOverlapAsync(job, pass, payload.Id.ToString(), expiry).ConfigureAwait(false) is not { } overlap)
                {
                    releaseServer = false;
                    return new ScheduleRun(job.Name, tick, false, "previous run still going");
                }
                payload = payload with { Overlap = overlap };
            }
            await ScheduleObservability.NotifyStartingAsync(queue, job, tick, cancellationToken).ConfigureAwait(false);
            await job.RunBeforeAsync(queue.Jobs.Services, cancellationToken).ConfigureAwait(false);

            // A job that runs inside the push must see a stop. A stop does not interrupt any other push, which could still store the job.
            var runsInPush = connection.Driver is SyncQueueDriver;
            dispatched = await queue.ScheduledJobs.SendAsync(payload, connection, job.Options, server, () =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                releaseServer = !runsInPush;
                pass.Settle();
            }, runsInPush ? cancellationToken : CancellationToken.None).ConfigureAwait(false);
            releaseServer = !dispatched;
            if (dispatched)
            {
                await job.RunOnSuccessAsync(queue.Jobs.Services, queue.ScheduledJobs.Logger, tick, cancellationToken).ConfigureAwait(false);
                await job.RunAfterAsync(queue.Jobs.Services, queue.ScheduledJobs.Logger, tick, cancellationToken).ConfigureAwait(false);
                await ScheduleObservability.NotifyFinishedAsync(queue, job, tick, queue.ScheduledJobs.Time.GetElapsedTime(started), cancellationToken).ConfigureAwait(false);
            }
            return new ScheduleRun(job.Name, tick, dispatched, dispatched ? "" : "unique job pending");
        }
        catch (Exception error) when (queue.ScheduledJobs.LockRollsBack(connection, error))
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
