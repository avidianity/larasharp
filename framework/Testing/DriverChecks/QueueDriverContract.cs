using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Batches;
using Larasharp.Framework.Queue.Contracts;
using System.Diagnostics;

namespace Larasharp.Framework.Testing.DriverChecks;

internal static class QueueDriverContract
{
    private static readonly TimeSpan Lease = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan LongDelay = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan ShortDelay = TimeSpan.FromMilliseconds(50);
    private static readonly TimeSpan ReadyPollLimit = TimeSpan.FromSeconds(10);
    private static readonly DateTimeOffset FixedTime = new(2026, 12, 28, 10, 0, 0, TimeSpan.Zero);

    public static async Task VerifyAsync(
        Func<IQueueDriver> createDriver,
        Func<IFailedJobStore>? createFailedJobs,
        Func<IBatchStore>? createBatches,
        Func<TimeSpan, Task>? advanceTime,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(createDriver);
        var driver = createDriver() ?? throw new InvalidOperationException("Queue driver factory returned null.");
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var high = "contract-high-" + suffix;
        var low = "contract-low-" + suffix;

        try
        {
            await VerifyOrderSizeAndClearAsync(driver, high, low, cancellationToken).ConfigureAwait(false);
            await VerifyPriorityAndDelayAsync(driver, high, low, advanceTime, cancellationToken).ConfigureAwait(false);
            await VerifyReservationExpiryAndOwnershipAsync(driver, low, advanceTime, cancellationToken).ConfigureAwait(false);
            await VerifyReleaseAndPostponeAsync(driver, low, advanceTime, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            using var cleanup = ContractAssert.CleanupTokenSource();
            await driver.ClearAsync(high, cleanup.Token).ConfigureAwait(false);
            await driver.ClearAsync(low, cleanup.Token).ConfigureAwait(false);
        }

        if (createFailedJobs is not null)
            await VerifyFailedJobsAsync(createFailedJobs, cancellationToken).ConfigureAwait(false);
        if (createBatches is not null)
            await VerifyBatchesAsync(createBatches, cancellationToken).ConfigureAwait(false);
    }

    private static async Task VerifyOrderSizeAndClearAsync(IQueueDriver driver, string otherQueue, string queue, CancellationToken cancellationToken)
    {
        var first = CreateRichPayload(queue, "contract.first", """{"step":1}""");
        var second = CreateRichPayload(queue, "contract.second", """{"step":2}""");
        var survivor = CreateRichPayload(otherQueue, "contract.survivor", """{"keep":true}""");

        await driver.PushAsync(first, TimeSpan.Zero, cancellationToken).ConfigureAwait(false);
        await driver.PushAsync(second, TimeSpan.Zero, cancellationToken).ConfigureAwait(false);
        await driver.PushAsync(survivor, TimeSpan.Zero, cancellationToken).ConfigureAwait(false);
        ContractAssert.Equal(2L, await driver.SizeAsync(queue, cancellationToken).ConfigureAwait(false), "queue.size");

        var reserved = await PopExpectedAsync(driver, queue, 1, "queue.pop.ready", "PopAsync must return a ready job.", cancellationToken).ConfigureAwait(false);
        ContractAssert.Equal(first.Id, reserved.Payload.Id, "queue.pop.order");
        AssertPayloadEqual(first, reserved.Payload, 1, "queue.pop.payload");

        await driver.DeleteAsync(reserved, cancellationToken).ConfigureAwait(false);
        ContractAssert.Equal(1L, await driver.SizeAsync(queue, cancellationToken).ConfigureAwait(false), "queue.delete");

        await driver.ClearAsync(queue, cancellationToken).ConfigureAwait(false);
        ContractAssert.Equal(0L, await driver.SizeAsync(queue, cancellationToken).ConfigureAwait(false), "queue.clear");
        ContractAssert.Equal(1L, await driver.SizeAsync(otherQueue, cancellationToken).ConfigureAwait(false), "queue.clear.isolation");
        await PopAndDeleteAsync(driver, [otherQueue], survivor.Id, "queue.clear.isolation", "ClearAsync must not clear other queues.", cancellationToken).ConfigureAwait(false);
    }

    private static async Task VerifyPriorityAndDelayAsync(
        IQueueDriver driver, string high, string low, Func<TimeSpan, Task>? advanceTime, CancellationToken cancellationToken)
    {
        var lowJob = CreateRichPayload(low, "contract.low", "{}");
        var highJob = CreateRichPayload(high, "contract.high", "{}");

        await driver.PushAsync(lowJob, TimeSpan.Zero, cancellationToken).ConfigureAwait(false);
        await driver.PushAsync(highJob, TimeSpan.Zero, cancellationToken).ConfigureAwait(false);
        await PopAndDeleteAsync(driver, [high, low], highJob.Id, "queue.priority", "High-priority job must be popped first.", cancellationToken).ConfigureAwait(false);
        await PopAndDeleteAsync(driver, [high, low], lowJob.Id, "queue.priority", "Lower-priority job must be popped after higher-priority queue empties.", cancellationToken).ConfigureAwait(false);

        var longDelayed = CreateRichPayload(high, "contract.later.long", "{}");
        await driver.PushAsync(longDelayed, LongDelay, cancellationToken).ConfigureAwait(false);
        ContractAssert.That(await driver.PopAsync([high, low], Lease, cancellationToken).ConfigureAwait(false) is null,
            "queue.delay", "Delayed job must not be popped before its delay elapses.");
        await driver.ClearAsync(high, cancellationToken).ConfigureAwait(false);

        var shortDelayed = CreateRichPayload(high, "contract.later.short", "{}");
        await driver.PushAsync(shortDelayed, ShortDelay, cancellationToken).ConfigureAwait(false);
        var ready = await WaitForPopAsync(driver, [high, low], Lease, advanceTime, "queue.delay.ready", "Delayed job must be popped once its delay elapses.", cancellationToken).ConfigureAwait(false);
        ContractAssert.Equal(shortDelayed.Id, ready.Payload.Id, "queue.delay.ready");
        await driver.DeleteAsync(ready, cancellationToken).ConfigureAwait(false);
    }

    private static async Task VerifyReservationExpiryAndOwnershipAsync(
        IQueueDriver driver, string queue, Func<TimeSpan, Task>? advanceTime, CancellationToken cancellationToken)
    {
        var heldPayload = CreateRichPayload(queue, "contract.lease.held", "{}");
        await driver.PushAsync(heldPayload, TimeSpan.Zero, cancellationToken).ConfigureAwait(false);
        var held = await driver.PopAsync([queue], Lease, cancellationToken).ConfigureAwait(false);
        ContractAssert.That(held is not null, "queue.lease.claim", "Ready job must be claimable.");
        ContractAssert.That(await driver.PopAsync([queue], Lease, cancellationToken).ConfigureAwait(false) is null,
            "queue.lease.exclusive", "A reserved job must not be claimed again before its lease expires.");
        await driver.DeleteAsync(held!, cancellationToken).ConfigureAwait(false);

        var expiringPayload = CreateRichPayload(queue, "contract.lease.expiring", "{}");
        await driver.PushAsync(expiringPayload, TimeSpan.Zero, cancellationToken).ConfigureAwait(false);
        var first = await driver.PopAsync([queue], ShortDelay, cancellationToken).ConfigureAwait(false);
        ContractAssert.That(first is not null, "queue.lease.claim", "Ready job must be claimable.");

        var next = await WaitForPopAsync(driver, [queue], ShortDelay, advanceTime, "queue.lease.reclaim", "Expired reservation must be reclaimable.", cancellationToken).ConfigureAwait(false);
        ContractAssert.Equal(2, next.Payload.Attempts, "queue.lease.attempts");

        ContractAssert.That(!await driver.DeleteOwnedAsync(first!, cancellationToken).ConfigureAwait(false),
            "queue.delete_owned.stale", "A stale reservation must not delete a reclaimed job.");
        ContractAssert.That(await driver.DeleteOwnedAsync(next, cancellationToken).ConfigureAwait(false),
            "queue.delete_owned.current", "The active reservation must delete its owned job.");
        ContractAssert.Equal(0L, await driver.SizeAsync(queue, cancellationToken).ConfigureAwait(false), "queue.delete_owned.current");
    }

    private static async Task VerifyReleaseAndPostponeAsync(
        IQueueDriver driver, string queue, Func<TimeSpan, Task>? advanceTime, CancellationToken cancellationToken)
    {
        var heldPayload = CreateRichPayload(queue, "contract.postpone.long", "{}");
        await driver.PushAsync(heldPayload, TimeSpan.Zero, cancellationToken).ConfigureAwait(false);
        var held = await PopExpectedAsync(driver, queue, 1, "queue.postpone", "Ready job must be claimable before postpone.", cancellationToken).ConfigureAwait(false);
        await driver.PostponeAsync(held, LongDelay, cancellationToken).ConfigureAwait(false);
        await driver.PostponeAsync(held, TimeSpan.Zero, cancellationToken).ConfigureAwait(false);
        ContractAssert.That(await driver.PopAsync([queue], Lease, cancellationToken).ConfigureAwait(false) is null,
            "queue.postpone.delay", "Postponed job with a delay must not be popped immediately.");
        await driver.ClearAsync(queue, cancellationToken).ConfigureAwait(false);

        var payload = CreateRichPayload(queue, "contract.postpone", """{"note":"\"attempts\":7"}""") with
        {
            RetryUntil = advanceTime is null ? FixedTime.AddHours(1) : null,
        };
        await driver.PushAsync(payload, TimeSpan.Zero, cancellationToken).ConfigureAwait(false);
        var reserved = await PopExpectedAsync(driver, queue, 1, "queue.postpone", "Ready job must be claimable before postpone.", cancellationToken).ConfigureAwait(false);
        await driver.PostponeAsync(reserved, ShortDelay, cancellationToken).ConfigureAwait(false);
        await driver.PostponeAsync(reserved, TimeSpan.Zero, cancellationToken).ConfigureAwait(false);

        var again = await WaitForPopAsync(driver, [queue], Lease, advanceTime, "queue.postpone.attempts", "Postponed job must return to the queue.", cancellationToken).ConfigureAwait(false);
        ContractAssert.Equal(1, again.Payload.Attempts, "queue.postpone.attempts");
        AssertPayloadEqual(payload, again.Payload, 1, "queue.postpone.payload");

        await driver.ReleaseAsync(again, LongDelay, cancellationToken).ConfigureAwait(false);
        ContractAssert.That(await driver.PopAsync([queue], Lease, cancellationToken).ConfigureAwait(false) is null,
            "queue.release.delay", "Released job with a delay must not be popped immediately.");
        ContractAssert.Equal(1L, await driver.SizeAsync(queue, cancellationToken).ConfigureAwait(false), "queue.release.delay");

        await driver.ClearAsync(queue, cancellationToken).ConfigureAwait(false);
    }

    private static async Task PopAndDeleteAsync(
        IQueueDriver driver, IReadOnlyList<string> queues, Guid expectedId, string rule, string detail, CancellationToken cancellationToken)
    {
        var job = await driver.PopAsync(queues, Lease, cancellationToken).ConfigureAwait(false);
        ContractAssert.That(job is not null, rule, detail);
        ContractAssert.Equal(expectedId, job!.Payload.Id, rule);
        await driver.DeleteAsync(job, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<ReservedJob> PopExpectedAsync(
        IQueueDriver driver, string queue, int expectedAttempts, string rule, string detail, CancellationToken cancellationToken)
    {
        var reserved = await driver.PopAsync([queue], Lease, cancellationToken).ConfigureAwait(false);
        ContractAssert.That(reserved is not null, rule, detail);
        ContractAssert.Equal(expectedAttempts, reserved!.Payload.Attempts, rule);
        return reserved;
    }

    private static async Task<ReservedJob> WaitForPopAsync(
        IQueueDriver driver,
        IReadOnlyList<string> queues,
        TimeSpan lease,
        Func<TimeSpan, Task>? advanceTime,
        string rule,
        string detail,
        CancellationToken cancellationToken)
    {
        if (advanceTime is not null)
        {
            await advanceTime(TimeSpan.FromMilliseconds(100)).ConfigureAwait(false);
            var popped = await driver.PopAsync(queues, lease, cancellationToken).ConfigureAwait(false);
            ContractAssert.That(popped is not null, rule, detail);
            return popped!;
        }

        var deadline = Stopwatch.StartNew();
        while (deadline.Elapsed < ReadyPollLimit)
        {
            var popped = await driver.PopAsync(queues, lease, cancellationToken).ConfigureAwait(false);
            if (popped is not null)
                return popped;
            await Task.Delay(25, cancellationToken).ConfigureAwait(false);
        }

        throw new TestAssertionException($"Contract rule '{rule}' failed: {detail}");
    }

    private static JobPayload CreateRichPayload(string queue, string job, string data) => new()
    {
        Id = Guid.NewGuid(),
        Queue = queue,
        Job = job,
        Data = data,
        MaxTries = 5,
        MaxExceptions = 2,
        Exceptions = 1,
        Backoff = [5, 15],
        Timeout = 90,
        FailOnTimeout = true,
        RetryUntil = FixedTime.AddHours(1),
        BatchId = Guid.NewGuid(),
        CreatedAt = FixedTime,
        TraceParent = "00-4bf92f3577b34da6a3ce929d0e0e4736-00f067aa0ba902b7-01",
        TraceState = "vendor=1",
        Isolation = "tenant-a",
    };

    private static void AssertPayloadEqual(JobPayload expected, JobPayload actual, int expectedAttempts, string rule)
    {
        ContractAssert.Equal(expected.Id, actual.Id, rule);
        ContractAssert.Equal(expected.Job, actual.Job, rule);
        ContractAssert.Equal(expected.Queue, actual.Queue, rule);
        ContractAssert.Equal(expected.Data, actual.Data, rule);
        ContractAssert.Equal(expectedAttempts, actual.Attempts, rule);
        ContractAssert.Equal(expected.MaxTries, actual.MaxTries, rule);
        ContractAssert.Equal(expected.MaxExceptions, actual.MaxExceptions, rule);
        ContractAssert.Equal(expected.Exceptions, actual.Exceptions, rule);
        ContractAssert.That(
            (expected.Backoff is null && actual.Backoff is null)
            || (expected.Backoff is not null && actual.Backoff is not null && expected.Backoff.SequenceEqual(actual.Backoff)),
            rule, "JobPayload.Backoff must roundtrip.");
        ContractAssert.Equal(expected.Timeout, actual.Timeout, rule);
        ContractAssert.Equal(expected.FailOnTimeout, actual.FailOnTimeout, rule);
        ContractAssert.Equal(expected.RetryUntil, actual.RetryUntil, rule);
        ContractAssert.Equal(expected.BatchId, actual.BatchId, rule);
        ContractAssert.Equal(expected.CreatedAt, actual.CreatedAt, rule);
        ContractAssert.Equal(expected.TraceParent, actual.TraceParent, rule);
        ContractAssert.Equal(expected.TraceState, actual.TraceState, rule);
        ContractAssert.Equal(expected.Isolation, actual.Isolation, rule);
    }

    private static async Task VerifyFailedJobsAsync(Func<IFailedJobStore> createFailedJobs, CancellationToken cancellationToken)
    {
        var store = createFailedJobs() ?? throw new InvalidOperationException("Failed job store factory returned null.");
        var payload = CreateRichPayload("default", "contract.failed", """{"x":1}""") with { Attempts = 3 };
        var failed = new FailedJob(payload.Id, "contract", "default", payload, "boom", FixedTime);

        try
        {
            await store.LogAsync(failed, cancellationToken).ConfigureAwait(false);
            var byId = await store.ListAsync(failed.Id, cancellationToken).ConfigureAwait(false);
            ContractAssert.Equal(1, byId.Count, "queue.failed.log");
            AssertFailedJobEqual(failed, byId[0], "queue.failed.payload");

            var all = await store.ListAsync(null, cancellationToken).ConfigureAwait(false);
            var listed = all.FirstOrDefault(item => item.Id == failed.Id);
            ContractAssert.That(listed is not null, "queue.failed.list_all", "ListAsync(null) must include logged failed jobs.");
            AssertFailedJobEqual(failed, listed!, "queue.failed.list_all");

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
            using var cleanup = ContractAssert.CleanupTokenSource();
            _ = await store.ForgetAsync(failed.Id, cleanup.Token).ConfigureAwait(false);
        }
    }

    private static void AssertFailedJobEqual(FailedJob expected, FailedJob actual, string rule)
    {
        ContractAssert.Equal(expected.Id, actual.Id, rule);
        ContractAssert.Equal(expected.Connection, actual.Connection, rule);
        ContractAssert.Equal(expected.Queue, actual.Queue, rule);
        ContractAssert.Equal(expected.Exception, actual.Exception, rule);
        ContractAssert.Equal(expected.FailedAt, actual.FailedAt, rule);
        AssertPayloadEqual(expected.Payload, actual.Payload, expected.Payload.Attempts, rule);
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
