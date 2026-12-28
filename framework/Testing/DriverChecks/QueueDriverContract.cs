using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Batches;
using Larasharp.Framework.Queue.Contracts;

namespace Larasharp.Framework.Testing.DriverChecks;

internal static class QueueDriverContract
{
    private static readonly TimeSpan Lease = TimeSpan.FromMinutes(1);

    public static async Task VerifyAsync(
        Func<IQueueDriver> createDriver,
        Func<IFailedJobStore>? createFailedJobs,
        Func<IBatchStore>? createBatches,
        Func<TimeSpan, Task>? advanceTime,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(createDriver);
        var driver = createDriver() ?? throw new InvalidOperationException("Queue driver factory returned null.");
        var wait = advanceTime ?? (delay => Task.Delay(delay, cancellationToken));
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var high = "contract-high-" + suffix;
        var low = "contract-low-" + suffix;

        try
        {
            await VerifyOrderAndSizeAsync(driver, low, cancellationToken).ConfigureAwait(false);
            await VerifyPriorityAndDelayAsync(driver, high, low, wait, cancellationToken).ConfigureAwait(false);
            await VerifyReservationExpiryAndOwnershipAsync(driver, low, wait, cancellationToken).ConfigureAwait(false);
            await VerifyReleaseAndPostponeAsync(driver, low, wait, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            await driver.ClearAsync(high, cancellationToken).ConfigureAwait(false);
            await driver.ClearAsync(low, cancellationToken).ConfigureAwait(false);
        }

        if (createFailedJobs is not null)
            await VerifyFailedJobsAsync(createFailedJobs, cancellationToken).ConfigureAwait(false);
        if (createBatches is not null)
            await VerifyBatchesAsync(createBatches, cancellationToken).ConfigureAwait(false);
    }

    private static async Task VerifyOrderAndSizeAsync(IQueueDriver driver, string queue, CancellationToken cancellationToken)
    {
        var first = new JobPayload { Id = Guid.NewGuid(), Queue = queue, Job = "contract.first", Data = """{"step":1}""" };
        var second = new JobPayload { Id = Guid.NewGuid(), Queue = queue, Job = "contract.second", Data = """{"step":2}""" };

        await driver.PushAsync(first, TimeSpan.Zero, cancellationToken).ConfigureAwait(false);
        await driver.PushAsync(second, TimeSpan.Zero, cancellationToken).ConfigureAwait(false);
        ContractAssert.Equal(2L, await driver.SizeAsync(queue, cancellationToken).ConfigureAwait(false), "queue.size");

        var reserved = await PopExpectedAsync(driver, queue, 1, "queue.pop.ready", "PopAsync must return a ready job.", cancellationToken).ConfigureAwait(false);
        ContractAssert.Equal(first.Id, reserved.Payload.Id, "queue.pop.order");
        ContractAssert.Equal(first.Data, reserved.Payload.Data, "queue.pop.payload");

        await driver.DeleteAsync(reserved, cancellationToken).ConfigureAwait(false);
        ContractAssert.Equal(1L, await driver.SizeAsync(queue, cancellationToken).ConfigureAwait(false), "queue.delete");

        await driver.ClearAsync(queue, cancellationToken).ConfigureAwait(false);
        ContractAssert.Equal(0L, await driver.SizeAsync(queue, cancellationToken).ConfigureAwait(false), "queue.clear");
    }

    private static async Task VerifyPriorityAndDelayAsync(
        IQueueDriver driver, string high, string low, Func<TimeSpan, Task> wait, CancellationToken cancellationToken)
    {
        var delayed = new JobPayload { Id = Guid.NewGuid(), Queue = high, Job = "contract.later", Data = "{}" };
        var lowJob = new JobPayload { Id = Guid.NewGuid(), Queue = low, Job = "contract.low", Data = "{}" };
        var highJob = new JobPayload { Id = Guid.NewGuid(), Queue = high, Job = "contract.high", Data = "{}" };

        var shortDelay = TimeSpan.FromMilliseconds(120);
        await driver.PushAsync(delayed, shortDelay, cancellationToken).ConfigureAwait(false);
        await driver.PushAsync(lowJob, TimeSpan.Zero, cancellationToken).ConfigureAwait(false);
        await driver.PushAsync(highJob, TimeSpan.Zero, cancellationToken).ConfigureAwait(false);

        await PopAndDeleteAsync(driver, [high, low], highJob.Id, "queue.priority", "High-priority job must be popped first.", cancellationToken).ConfigureAwait(false);
        await PopAndDeleteAsync(driver, [high, low], lowJob.Id, "queue.priority", "Lower-priority job must be popped after higher-priority queue empties.", cancellationToken).ConfigureAwait(false);

        ContractAssert.That(await driver.PopAsync([high, low], Lease, cancellationToken).ConfigureAwait(false) is null,
            "queue.delay", "Delayed job must not be popped before its delay elapses.");

        await wait(TimeSpan.FromMilliseconds(180)).ConfigureAwait(false);
        await PopAndDeleteAsync(driver, [high, low], delayed.Id, "queue.delay.ready", "Delayed job must be popped once its delay elapses.", cancellationToken).ConfigureAwait(false);
    }

    private static async Task PopAndDeleteAsync(
        IQueueDriver driver, IReadOnlyList<string> queues, Guid expectedId, string rule, string detail, CancellationToken cancellationToken)
    {
        var job = await driver.PopAsync(queues, Lease, cancellationToken).ConfigureAwait(false);
        ContractAssert.That(job is not null, rule, detail);
        ContractAssert.Equal(expectedId, job!.Payload.Id, rule);
        await driver.DeleteAsync(job, cancellationToken).ConfigureAwait(false);
    }

    private static async Task VerifyReservationExpiryAndOwnershipAsync(
        IQueueDriver driver, string queue, Func<TimeSpan, Task> wait, CancellationToken cancellationToken)
    {
        var payload = await PushAsync(driver, queue, "contract.lease", "{}", TimeSpan.Zero, cancellationToken).ConfigureAwait(false);
        _ = payload;

        var shortLease = TimeSpan.FromMilliseconds(120);
        var first = await driver.PopAsync([queue], shortLease, cancellationToken).ConfigureAwait(false);
        ContractAssert.That(first is not null, "queue.lease.claim", "Ready job must be claimable.");
        ContractAssert.That(await driver.PopAsync([queue], shortLease, cancellationToken).ConfigureAwait(false) is null,
            "queue.lease.exclusive", "A reserved job must not be claimed again before its lease expires.");

        await wait(TimeSpan.FromMilliseconds(180)).ConfigureAwait(false);
        var next = await driver.PopAsync([queue], shortLease, cancellationToken).ConfigureAwait(false);
        ContractAssert.That(next is not null, "queue.lease.reclaim", "Expired reservation must be reclaimable.");
        ContractAssert.Equal(2, next!.Payload.Attempts, "queue.lease.attempts");

        ContractAssert.That(!await driver.DeleteOwnedAsync(first!, cancellationToken).ConfigureAwait(false),
            "queue.delete_owned.stale", "A stale reservation must not delete a reclaimed job.");
        ContractAssert.That(await driver.DeleteOwnedAsync(next, cancellationToken).ConfigureAwait(false),
            "queue.delete_owned.current", "The active reservation must delete its owned job.");
        ContractAssert.Equal(0L, await driver.SizeAsync(queue, cancellationToken).ConfigureAwait(false), "queue.delete_owned.current");
    }

    private static async Task VerifyReleaseAndPostponeAsync(
        IQueueDriver driver, string queue, Func<TimeSpan, Task> wait, CancellationToken cancellationToken)
    {
        var payload = await PushAsync(driver, queue, "contract.postpone", """{"note":"\"attempts\":7"}""", TimeSpan.Zero, cancellationToken).ConfigureAwait(false);

        var reserved = await PopExpectedAsync(driver, queue, 1, "queue.postpone", "Ready job must be claimable before postpone.", cancellationToken).ConfigureAwait(false);
        await driver.PostponeAsync(reserved, TimeSpan.FromMilliseconds(120), cancellationToken).ConfigureAwait(false);
        await driver.PostponeAsync(reserved, TimeSpan.Zero, cancellationToken).ConfigureAwait(false);
        ContractAssert.That(await driver.PopAsync([queue], Lease, cancellationToken).ConfigureAwait(false) is null,
            "queue.postpone.delay", "Postponed job with a delay must not be popped immediately.");

        await wait(TimeSpan.FromMilliseconds(180)).ConfigureAwait(false);
        var again = await PopExpectedAsync(driver, queue, 1, "queue.postpone.attempts", "Postponed job must return to the queue.", cancellationToken).ConfigureAwait(false);
        ContractAssert.Equal(payload.Data, again.Payload.Data, "queue.postpone.payload");

        await driver.ReleaseAsync(again, TimeSpan.FromSeconds(30), cancellationToken).ConfigureAwait(false);
        ContractAssert.That(await driver.PopAsync([queue], Lease, cancellationToken).ConfigureAwait(false) is null,
            "queue.release.delay", "Released job with a delay must not be popped immediately.");
        ContractAssert.Equal(1L, await driver.SizeAsync(queue, cancellationToken).ConfigureAwait(false), "queue.release.delay");

        await driver.ClearAsync(queue, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<JobPayload> PushAsync(
        IQueueDriver driver, string queue, string job, string data, TimeSpan delay, CancellationToken cancellationToken)
    {
        var payload = new JobPayload { Id = Guid.NewGuid(), Queue = queue, Job = job, Data = data };
        await driver.PushAsync(payload, delay, cancellationToken).ConfigureAwait(false);
        return payload;
    }

    private static async Task<ReservedJob> PopExpectedAsync(
        IQueueDriver driver, string queue, int expectedAttempts, string rule, string detail, CancellationToken cancellationToken)
    {
        var reserved = await driver.PopAsync([queue], Lease, cancellationToken).ConfigureAwait(false);
        ContractAssert.That(reserved is not null, rule, detail);
        ContractAssert.Equal(expectedAttempts, reserved!.Payload.Attempts, rule);
        return reserved;
    }

    private static async Task VerifyFailedJobsAsync(Func<IFailedJobStore> createFailedJobs, CancellationToken cancellationToken)
    {
        var store = createFailedJobs() ?? throw new InvalidOperationException("Failed job store factory returned null.");
        var payload = new JobPayload { Id = Guid.NewGuid(), Queue = "default", Job = "contract.failed", Data = """{"x":1}""" };
        var failed = new FailedJob(payload.Id, "contract", "default", payload, "boom", DateTimeOffset.UtcNow);

        try
        {
            await store.LogAsync(failed, cancellationToken).ConfigureAwait(false);
            var byId = await store.ListAsync(failed.Id, cancellationToken).ConfigureAwait(false);
            ContractAssert.Equal(1, byId.Count, "queue.failed.log");
            ContractAssert.Equal(failed.Id, byId[0].Id, "queue.failed.log");

            var all = await store.ListAsync(null, cancellationToken).ConfigureAwait(false);
            ContractAssert.That(all.Any(item => item.Id == failed.Id),
                "queue.failed.list_all", "ListAsync(null) must include logged failed jobs.");

            ContractAssert.That(await store.ForgetLoggedAsync(byId[0], cancellationToken).ConfigureAwait(false),
                "queue.failed.forget_logged", "ForgetLoggedAsync must remove the exact logged entry.");
            ContractAssert.That(!await store.ForgetLoggedAsync(byId[0], cancellationToken).ConfigureAwait(false),
                "queue.failed.forget_logged.idempotent", "Repeating ForgetLoggedAsync must return false.");

            await store.LogAsync(failed, cancellationToken).ConfigureAwait(false);
            ContractAssert.Equal(1, await store.ForgetAsync(failed.Id, cancellationToken).ConfigureAwait(false), "queue.failed.forget");
            ContractAssert.Equal(0, (await store.ListAsync(failed.Id, cancellationToken).ConfigureAwait(false)).Count, "queue.failed.forget");
        }
        finally
        {
            _ = await store.ForgetAsync(failed.Id, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task VerifyBatchesAsync(Func<IBatchStore> createBatches, CancellationToken cancellationToken)
    {
        var store = createBatches() ?? throw new InvalidOperationException("Batch store factory returned null.");
        var id = Guid.NewGuid();
        var firstJob = Guid.NewGuid();
        var secondJob = Guid.NewGuid();

        await store.CreateAsync(id, "contract-batch", 2, new BatchOptions { AllowFailures = true }, cancellationToken).ConfigureAwait(false);
        var created = await store.FindAsync(id, cancellationToken).ConfigureAwait(false);
        ContractAssert.That(created is not null, "queue.batches.create", "FindAsync must return a created batch.");
        ContractAssert.Equal(2, created!.PendingJobs, "queue.batches.create");

        _ = await store.RecordFailureAsync(id, firstJob, cancel: false, cancellationToken).ConfigureAwait(false);
        _ = await store.RecordFailureAsync(id, firstJob, cancel: false, cancellationToken).ConfigureAwait(false);
        var afterFailure = await store.FindAsync(id, cancellationToken).ConfigureAwait(false);
        ContractAssert.Equal(1, afterFailure!.FailedJobs, "queue.batches.record_failure.idempotent");

        _ = await store.RecordSuccessAsync(id, firstJob, cancellationToken).ConfigureAwait(false);
        var afterRetry = await store.FindAsync(id, cancellationToken).ConfigureAwait(false);
        ContractAssert.Equal(0, afterRetry!.FailedJobs, "queue.batches.record_success");
        ContractAssert.Equal(1, afterRetry.PendingJobs, "queue.batches.record_success");

        _ = await store.RecordSuccessAsync(id, secondJob, cancellationToken).ConfigureAwait(false);
        var finished = await store.FindAsync(id, cancellationToken).ConfigureAwait(false);
        ContractAssert.Equal(0, finished!.PendingJobs, "queue.batches.finish");
        ContractAssert.That(finished.FinishedAt is not null, "queue.batches.finish", "Finished batch must set FinishedAt.");

        var cancelId = Guid.NewGuid();
        await store.CreateAsync(cancelId, "contract-cancel", 1, new BatchOptions(), cancellationToken).ConfigureAwait(false);
        await store.CancelAsync(cancelId, cancellationToken).ConfigureAwait(false);
        var cancelled = await store.FindAsync(cancelId, cancellationToken).ConfigureAwait(false);
        ContractAssert.That(cancelled?.CancelledAt is not null, "queue.batches.cancel", "Cancelled batch must set CancelledAt.");
    }
}
