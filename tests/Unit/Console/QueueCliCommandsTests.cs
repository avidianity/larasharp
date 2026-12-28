using Larasharp.Framework.Bootstrap;
using Larasharp.App.Bootstrap;
using Larasharp.Framework.Bootstrap.Console.Commands;
using Larasharp.Framework.Console;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Batches;
using Larasharp.Framework.Queue.Commands;
using Larasharp.Framework.Queue.Contracts;
using Larasharp.Framework.Queue.Locks;
using Larasharp.Framework.Support;
using Larasharp.Framework.Testing;
using System.Globalization;
using Xunit;

namespace Larasharp.Tests.Unit.Console;

public sealed class QueueCliCommandsTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private static readonly DateTimeOffset BaseTime = new(2031, 6, 1, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task RetryFiltersByQueueForAllEmptyIdsAndSpecificIds()
    {
        var (clock, queue, driver, failed) = CreateHarness();
        var emailPayload = CreatePayload("emails");
        var defaultPayload = CreatePayload("default");
        await failed.LogAsync(new FailedJob(emailPayload.Id, "fake", "emails", emailPayload, "boom", clock.Now()), Token);
        await failed.LogAsync(new FailedJob(defaultPayload.Id, "fake", "default", defaultPayload, "boom", clock.Now()), Token);

        var (wrongExit, wrongOut, wrongErr) = await RunAsync(queue, (q, stdout, stderr) =>
            JobCommands.RetryAsync(q, [defaultPayload.Id.ToString()], "emails", stdout, stderr, Token));
        Assert.Equal(1, wrongExit);
        Assert.Empty(wrongOut);
        Assert.Contains("emails", wrongErr, StringComparison.Ordinal);
        Assert.Empty(driver.Payloads);

        var (emptyExit, emptyOut, emptyErr) = await RunAsync(queue, (q, stdout, stderr) =>
            JobCommands.RetryAsync(q, [], "emails", stdout, stderr, Token));
        Assert.Equal(0, emptyExit);
        Assert.Empty(emptyErr);
        Assert.Contains(emailPayload.Id.ToString(), emptyOut, StringComparison.Ordinal);
        Assert.Equal(emailPayload.Id, Assert.Single(driver.Payloads).Id);

        var (noneExit, noneOut, noneErr) = await RunAsync(queue, (q, stdout, stderr) =>
            JobCommands.RetryAsync(q, ["all"], "emails", stdout, stderr, Token));
        Assert.Equal(1, noneExit);
        Assert.Empty(noneOut);
        Assert.Contains("emails", noneErr, StringComparison.Ordinal);

        var (allExit, allOut, allErr) = await RunAsync(queue, (q, stdout, stderr) =>
            JobCommands.RetryAsync(q, ["all"], "default", stdout, stderr, Token));
        Assert.Equal(0, allExit);
        Assert.Empty(allErr);
        Assert.Contains(defaultPayload.Id.ToString(), allOut, StringComparison.Ordinal);
        Assert.Equal(2, driver.Payloads.Count);
        Assert.Empty(await failed.ListAsync(null, Token));
    }

    [Fact]
    public async Task RetryWrapsPushAndForgetInTransactionWhenStoreSharesTransaction()
    {
        var clock = new Clock();
        clock.Freeze(BaseTime);
        var registry = new JobRegistry().Add(typeof(SampleJob));
        var driver = new QueueFake(registry);
        var failed = new TransactionalFailedJobStore(driver);
        var queue = new QueueManager(new QueueSetup
        {
            Connections = [new QueueConnection("fake", driver)],
            Default = "fake",
            Registry = registry,
            Atomics = new MemoryAtomicStore(clock),
            Failed = failed,
            Time = clock,
        });

        var okPayload = CreatePayload("default");
        await failed.LogAsync(new FailedJob(okPayload.Id, "fake", "default", okPayload, "boom", clock.Now()), Token);
        var (okExit, okOut, okErr) = await RunAsync(queue, (q, stdout, stderr) =>
            JobCommands.RetryAsync(q, [okPayload.Id.ToString()], stdout, stderr, Token));
        Assert.Equal(0, okExit);
        Assert.Empty(okErr);
        Assert.Contains(okPayload.Id.ToString(), okOut, StringComparison.Ordinal);
        Assert.Equal(1, failed.TransactionCount);
        Assert.Single(driver.Payloads);
        Assert.Empty(await failed.ListAsync(null, Token));

        var blockedPayload = CreatePayload("default") with
        {
            Unique = new JobLock("unique:tx", "owner-1", TimeSpan.FromMinutes(5)),
            Overlap = new JobLock("overlap:tx", "owner-1", TimeSpan.FromMinutes(5)),
        };
        Assert.True(await queue.Runtime.Atomics.LockAsync("unique:tx", "other", TimeSpan.FromMinutes(5), Token));
        await failed.LogAsync(new FailedJob(blockedPayload.Id, "fake", "default", blockedPayload, "boom", clock.Now()), Token);
        var (blockedExit, _, blockedErr) = await RunAsync(queue, (q, stdout, stderr) =>
            JobCommands.RetryAsync(q, [blockedPayload.Id.ToString()], stdout, stderr, Token));
        Assert.Equal(1, blockedExit);
        Assert.Contains("unique lock", blockedErr, StringComparison.Ordinal);
        Assert.True(await queue.Runtime.Atomics.LockAsync("overlap:tx", "verify-free", TimeSpan.FromMinutes(5), Token));
        Assert.Single(await failed.ListAsync(blockedPayload.Id, Token));

        var rollbackPayload = CreatePayload("default") with
        {
            Unique = new JobLock("unique:rollback", "owner-2", TimeSpan.FromMinutes(5)),
            Overlap = new JobLock("overlap:rollback", "owner-2", TimeSpan.FromMinutes(5)),
        };
        await failed.LogAsync(new FailedJob(rollbackPayload.Id, "fake", "default", rollbackPayload, "boom", clock.Now()), Token);
        failed.ThrowOnForget = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => RunAsync(queue, (q, stdout, stderr) =>
            JobCommands.RetryAsync(q, [rollbackPayload.Id.ToString()], stdout, stderr, Token)));
        Assert.True(await queue.Runtime.Atomics.LockAsync("unique:rollback", "verify-free", TimeSpan.FromMinutes(5), Token));
        Assert.True(await queue.Runtime.Atomics.LockAsync("overlap:rollback", "verify-free", TimeSpan.FromMinutes(5), Token));
    }

    [Fact]
    public async Task ClearDeletesTargetQueueAndReportsUnknownConnection()
    {
        var (_, queue, driver, _) = CreateHarness();
        await queue.DispatchAsync(new SampleJob(), new DispatchOptions { Queue = "emails" }, Token);
        await queue.DispatchAsync(new SampleJob(), new DispatchOptions { Queue = "default" }, Token);

        var (exit, output, error) = await RunAsync(queue, (q, stdout, stderr) =>
            JobCommands.ClearAsync(q, "fake", "emails", stdout, stderr, Token));
        Assert.Equal(0, exit);
        Assert.Empty(error);
        Assert.Equal("Cleared queue [emails] on connection [fake].", output.Trim());
        Assert.Equal(0, await driver.SizeAsync("emails", Token));
        Assert.Equal(1, await driver.SizeAsync("default", Token));

        var (defaultExit, defaultOut, _) = await RunAsync(queue, (q, stdout, _) =>
            JobCommands.ClearAsync(q, null, null, stdout, Token));
        Assert.Equal(0, defaultExit);
        Assert.Equal("Cleared queue [default] on connection [fake].", defaultOut.Trim());
        Assert.Equal(0, await driver.SizeAsync("default", Token));

        var (badExit, badOut, _) = await RunAsync(queue, (q, stdout, _) =>
            JobCommands.ClearAsync(q, "missing", null, stdout, Token));
        Assert.Equal(1, badExit);
        Assert.DoesNotContain("missing", badOut, StringComparison.Ordinal);
        Assert.Contains("Registered: fake.", badOut, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PruneBatchesValidatesDurationChecksStoreAndPrunesOldBatches()
    {
        var (clock, queue, fake, _) = CreateHarness(withBatches: true);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => RunAsync(queue, (q, stdout, stderr) =>
            JobCommands.PruneBatchesAsync(q, TimeSpan.FromSeconds(-1), stdout, stderr, Token)));

        var batchId = await queue.BatchAsync(new BatchDispatch("old", [new SampleJob()]), new DispatchOptions(), Token);
        IBatchStore store = fake;
        await store.RecordSuccessAsync(batchId, Guid.NewGuid(), Token);
        clock.Advance(TimeSpan.FromHours(48));

        var (exit, output, error) = await RunAsync(queue, (q, stdout, stderr) =>
            JobCommands.PruneBatchesAsync(q, TimeSpan.FromHours(24), stdout, stderr, Token));
        Assert.Equal(0, exit);
        Assert.Empty(error);
        Assert.Equal("1 batches pruned.", output.Trim());
        Assert.Null(await fake.FindAsync(batchId, Token));

        var (_, noBatchQueue, _, _) = CreateHarness(withBatches: false);
        var (noStoreExit, noStoreOut, noStoreErr) = await RunAsync(noBatchQueue, (q, stdout, stderr) =>
            JobCommands.PruneBatchesAsync(q, TimeSpan.FromHours(24), stdout, stderr, Token));
        Assert.Equal(1, noStoreExit);
        Assert.Empty(noStoreOut);
        Assert.Contains("No batch store", noStoreErr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MonitorReportsOkAlertAndInvalidTargets()
    {
        var (_, queue, _, _) = CreateHarness();
        await queue.DispatchAsync(new SampleJob(), new DispatchOptions { Queue = "default" }, Token);
        await queue.DispatchAsync(new SampleJob(), new DispatchOptions { Queue = "emails" }, Token);
        await queue.DispatchAsync(new SampleJob(), new DispatchOptions { Queue = "emails" }, Token);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => RunAsync(queue, (q, stdout, stderr) =>
            JobCommands.MonitorAsync(q, ["default"], -1, stdout, stderr, Token)));

        var (emptyExit, emptyOut, emptyErr) = await RunAsync(queue, (q, stdout, stderr) =>
            JobCommands.MonitorAsync(q, [], 10, stdout, stderr, Token));
        Assert.Equal(1, emptyExit);
        Assert.Empty(emptyOut);
        Assert.Contains("No queues", emptyErr, StringComparison.Ordinal);

        var (okExit, okOut, okErr) = await RunAsync(queue, (q, stdout, stderr) =>
            JobCommands.MonitorAsync(q, ["default", "fake:emails"], 2, stdout, stderr, Token));
        Assert.Equal(0, okExit);
        Assert.Empty(okErr);
        Assert.Contains("fake\tdefault\t1\tOK", okOut, StringComparison.Ordinal);
        Assert.Contains("fake\temails\t2\tOK", okOut, StringComparison.Ordinal);

        var (alertExit, alertOut, alertErr) = await RunAsync(queue, (q, stdout, stderr) =>
            JobCommands.MonitorAsync(q, ["default", "fake:emails"], 1, stdout, stderr, Token));
        Assert.Equal(1, alertExit);
        Assert.Empty(alertErr);
        Assert.Contains("fake\tdefault\t1\tOK", alertOut, StringComparison.Ordinal);
        Assert.Contains("fake\temails\t2\tALERT", alertOut, StringComparison.Ordinal);

        var (badExit, _, badErr) = await RunAsync(queue, (q, stdout, stderr) =>
            JobCommands.MonitorAsync(q, ["", ":emails", "fake:", "missing:default"], 10, stdout, stderr, Token));
        Assert.Equal(1, badExit);
        Assert.Contains("Invalid queue monitor target", badErr, StringComparison.Ordinal);
        Assert.DoesNotContain("missing", badErr, StringComparison.Ordinal);
        Assert.Contains("Registered: fake.", badErr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RetryBatchRetriesFailedJobsAndReportsMissingOrInvalidBatches()
    {
        var (clock, queue, fake, failed) = CreateHarness(withBatches: true);
        var (_, noBatchQueue, _, _) = CreateHarness(withBatches: false);

        var (noStoreExit, _, noStoreErr) = await RunAsync(noBatchQueue, (q, stdout, stderr) =>
            JobCommands.RetryBatchAsync(q, Guid.NewGuid().ToString(), stdout, stderr, Token));
        Assert.Equal(1, noStoreExit);
        Assert.Contains("No batch store", noStoreErr, StringComparison.Ordinal);

        var (badGuidExit, _, badGuidErr) = await RunAsync(queue, (q, stdout, stderr) =>
            JobCommands.RetryBatchAsync(q, "not-a-guid", stdout, stderr, Token));
        Assert.Equal(1, badGuidExit);
        Assert.Contains("not-a-guid", badGuidErr, StringComparison.Ordinal);

        var missingId = Guid.NewGuid();
        var (missingExit, _, missingErr) = await RunAsync(queue, (q, stdout, stderr) =>
            JobCommands.RetryBatchAsync(q, missingId.ToString(), stdout, stderr, Token));
        Assert.Equal(1, missingExit);
        Assert.Contains(missingId.ToString(), missingErr, StringComparison.Ordinal);

        var cleanBatchId = await queue.BatchAsync(new BatchDispatch("clean", [new SampleJob()]), new DispatchOptions(), Token);
        var (cleanExit, cleanOut, cleanErr) = await RunAsync(queue, (q, stdout, stderr) =>
            JobCommands.RetryBatchAsync(q, cleanBatchId.ToString(), stdout, stderr, Token));
        Assert.Equal(0, cleanExit);
        Assert.Empty(cleanErr);
        Assert.Contains("no failed jobs", cleanOut, StringComparison.Ordinal);

        await fake.ClearAsync("default", Token);
        var failedBatchId = await queue.BatchAsync(new BatchDispatch("broken", [new SampleJob(), new SampleJob()]), new DispatchOptions(), Token);
        var failedJob = fake.Payloads.First(payload => payload.BatchId == failedBatchId);
        await fake.ClearAsync("default", Token);
        IBatchStore store = fake;
        await store.RecordFailureAsync(failedBatchId, failedJob.Id, cancel: false, Token);
        await failed.LogAsync(new FailedJob(failedJob.Id, "fake", "default", failedJob with { Attempts = 3, Exceptions = 2 }, "boom", clock.Now()), Token);

        var (retryExit, retryOut, retryErr) = await RunAsync(queue, (q, stdout, stderr) =>
            JobCommands.RetryBatchAsync(q, failedBatchId.ToString(), stdout, stderr, Token));
        Assert.Equal(0, retryExit);
        Assert.Empty(retryErr);
        Assert.Contains($"Retrying {failedJob.Id}.", retryOut, StringComparison.Ordinal);
        var pushed = Assert.Single(fake.Payloads);
        Assert.Equal(failedJob.Id, pushed.Id);
        Assert.Equal(0, pushed.Attempts);
        Assert.Equal(0, pushed.Exceptions);
        Assert.Empty(await failed.ListAsync(null, Token));
    }

    [Fact]
    public async Task AppQueueCommandsExposeSignaturesRunThroughKernelAndPreserveDiagnostics()
    {
        var root = Directory.CreateTempSubdirectory("queue cli commands ");
        try
        {
            var project = ProjectRoot.Find(AppContext.BaseDirectory);
            File.Copy(Path.Combine(project, ".env.example"), Path.Combine(root.FullName, ".env.example"));
            EnvironmentFile.Initialize(root.FullName);
            var kernel = Application.Configure().CreateConsole(root.FullName);

            foreach (var (cmd, expected) in new[]
            {
                ("queue:clear", "{connection?} {--queue=}"),
                ("queue:prune-batches", "{--hours=24}"),
                ("queue:monitor", "{queues} {--max=100}"),
                ("queue:retry-batch", "{id}"),
                ("queue:retry", "{id} {more?*} {--queue=}"),
            })
            {
                using var helpOut = new StringWriter(CultureInfo.InvariantCulture);
                using var helpErr = new StringWriter(CultureInfo.InvariantCulture);
                Assert.Equal(0, await kernel.RunAsync(["help", cmd], helpOut, helpErr));
                Assert.Contains(expected, helpOut.ToString(), StringComparison.Ordinal);
            }

            foreach (var (args, expectedExit, expectedOut) in new (string[] Args, int Exit, string ExpectedOut)[]
            {
                (["queue:clear", "null"], 0, "Cleared queue [default] on connection [null]."),
                (["queue:clear", "null", "--queue=emails"], 0, "Cleared queue [emails] on connection [null]."),
                (["queue:clear", "null", "--queue="], 1, ""),
                (["queue:clear", "missing"], 1, ""),
                (["queue:monitor", "null:default", "--max=10"], 0, "null\tdefault\t0\tOK"),
                (["queue:monitor", "null:default", "--max=-1"], 1, ""),
                (["queue:monitor", "missing:default"], 1, ""),
                (["queue:prune-batches", "--hours=24"], 1, ""),
                (["queue:prune-batches", "--hours=-1"], 1, ""),
                (["queue:retry-batch", "bad-id"], 1, ""),
                (["queue:retry", "bad-1", "bad-2"], 1, ""),
                (["queue:retry", "bad-1,bad-2", "--queue=emails"], 1, ""),
                (["queue:retry", "all", "--queue="], 1, ""),
            })
            {
                using var stdout = new StringWriter(CultureInfo.InvariantCulture);
                using var stderr = new StringWriter(CultureInfo.InvariantCulture);
                Assert.Equal(expectedExit, await kernel.RunAsync(args, stdout, stderr));
                if (expectedExit == 0)
                {
                    Assert.Contains(expectedOut, stdout.ToString(), StringComparison.Ordinal);
                    Assert.Empty(stderr.ToString());
                }
                else
                {
                    Assert.Equal(RuntimeCommands.Message("failed"), stderr.ToString().Trim());
                }
            }

            // Direct command invocation preserves stderr diagnostics on the thrown exception.
            var (_, queue, _, _) = CreateHarness();
            var retryCommand = new QueueRetryCommand(queue);
            var retryArgs = new Arguments();
            retryArgs.Add("id", "bad-guid");
            using var retryOut = new StringWriter(CultureInfo.InvariantCulture);
            var retryEx = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                retryCommand.HandleAsync(retryArgs, retryOut, Token));
            Assert.Contains("bad-guid", retryEx.Message, StringComparison.Ordinal);

            var forgetCommand = new QueueForgetCommand(queue);
            var forgetArgs = new Arguments();
            forgetArgs.Add("id", "bad-forget-guid");
            using var forgetOut = new StringWriter(CultureInfo.InvariantCulture);
            var forgetEx = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                forgetCommand.HandleAsync(forgetArgs, forgetOut, Token));
            Assert.Contains("bad-forget-guid", forgetEx.Message, StringComparison.Ordinal);

            // RuntimeCommands preserves the underlying exception as InnerException while keeping generic CLI stderr.
            var reported = new List<Exception>();
            var exceptionConfig = new ExceptionConfiguration();
            exceptionConfig.Report<Exception>(ex => reported.Add(ex)).Stop();
            var registry = CommandRegistry.Create(root.FullName)
                .UseExceptionHandler(new ExceptionHandler(exceptionConfig));
            RuntimeCommands.Register(registry, Application.Configure(), root.FullName);
            using var wrappedOut = new StringWriter(CultureInfo.InvariantCulture);
            using var wrappedErr = new StringWriter(CultureInfo.InvariantCulture);
            Assert.Equal(1, await registry.RunAsync(["queue:retry", "bad-guid"], wrappedOut, wrappedErr));
            Assert.Equal(RuntimeCommands.Message("failed"), wrappedErr.ToString().Trim());
            var wrapped = Assert.IsType<InvalidDataException>(Assert.Single(reported));
            Assert.Equal(RuntimeCommands.Message("failed"), wrapped.Message);
            var inner = Assert.IsType<InvalidOperationException>(wrapped.InnerException);
            Assert.Contains("bad-guid", inner.Message, StringComparison.Ordinal);
        }
        finally
        {
            root.Delete(true);
        }
    }

    private static (Clock Clock, QueueManager Queue, QueueFake Driver, JobCommandsTests.InMemoryFailedJobStore Failed) CreateHarness(bool withBatches = false)
    {
        var clock = new Clock();
        clock.Freeze(BaseTime);
        var registry = new JobRegistry().Add(typeof(SampleJob));
        var driver = new QueueFake(registry, null, clock);
        var failed = new JobCommandsTests.InMemoryFailedJobStore();
        var queue = new QueueManager(new QueueSetup
        {
            Connections = [new QueueConnection("fake", driver)],
            Default = "fake",
            Registry = registry,
            Atomics = new MemoryAtomicStore(clock),
            Failed = failed,
            Batches = withBatches ? driver : null,
            Time = clock,
        });
        return (clock, queue, driver, failed);
    }

    private static JobPayload CreatePayload(string queueName) => new()
    {
        Id = Guid.NewGuid(),
        Job = JobRegistry.NameOf(typeof(SampleJob)),
        Data = JobRegistry.Serialize(new SampleJob()),
        Queue = queueName,
        Attempts = 2,
    };

    private static Task<(int Exit, string Output, string Error)> RunAsync(
        QueueManager queue, Func<QueueManager, StringWriter, StringWriter, Task<int>> command) =>
        JobCommandsTests.RunWithAsync(queue, command);

    private sealed class SampleJob : Job
    {
        public override Task HandleAsync(JobContext context, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class TransactionalFailedJobStore(IQueueDriver sharedDriver) : JobCommandsTests.InMemoryFailedJobStore, IFailedJobStore
    {
        public int TransactionCount { get; private set; }
        public bool ThrowOnForget { get; set; }

        public bool SharesTransaction(IQueueDriver driver) => ReferenceEquals(driver, sharedDriver);

        public async Task RunInTransactionAsync(Func<CancellationToken, Task> work, CancellationToken cancellationToken)
        {
            TransactionCount++;
            await work(cancellationToken).ConfigureAwait(false);
        }

        public override Task<int> ForgetAsync(Guid? id, CancellationToken cancellationToken) =>
            ThrowOnForget ? throw new InvalidOperationException("forget failed") : base.ForgetAsync(id, cancellationToken);
    }
}
