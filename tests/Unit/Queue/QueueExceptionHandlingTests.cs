using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Queue.Drivers;
using Larasharp.Framework.Queue.Workers;
using Larasharp.Tests.Support.Queue;
using Xunit;

namespace Larasharp.Tests.Unit.Queue;

public sealed class QueueExceptionHandlingTests
{
    [Fact]
    public Task ReportsSyncAndWorkerJobFailuresOncePerAttemptWithoutBreakingSettlement() => Harness.RunAsync(Harness.Memory, async harness =>
    {
        var reported = new List<Exception>();
        var config = new ExceptionConfiguration();
        config.Report<Exception>(ex => reported.Add(ex)).Stop();
        harness.Register(typeof(IApplicationExceptionHandler), new ExceptionHandler(config));

        var syncQueue = harness.Manager(new SyncQueueDriver());
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            syncQueue.DispatchAsync(new FlakyJob { Name = "sync", MaxTries = 1 }, Harness.Token)).ConfigureAwait(true);
        Assert.Single(reported);

        var driver = new FakeQueueDriver();
        var queue = harness.Manager(driver);
        await queue.DispatchAsync(new FlakyJob { Name = "async", MaxTries = 1 }, Harness.Token).ConfigureAwait(true);
        var worker = new Worker(queue, new WorkerOptions { Tries = 1 });
        var outcome = await worker.RunNextAsync(Harness.Token).ConfigureAwait(true);
        Assert.Equal(JobOutcome.Failed, outcome);
        Assert.Equal(2, reported.Count);

        await queue.DispatchAsync(new ControlJob { FailItself = true }, Harness.Token).ConfigureAwait(true);
        Assert.Equal(JobOutcome.Failed, await worker.RunNextAsync(Harness.Token).ConfigureAwait(true));
        Assert.Equal(3, reported.Count);
    });

    [Fact]
    public Task WorkerLoopReportsDriverErrorsAndSurvivesFaultyExceptionHandler() => Harness.RunAsync(Harness.Memory, async harness =>
    {
        var reported = new List<Exception>();
        var config = new ExceptionConfiguration();
        config.Report<Exception>(ex => reported.Add(ex)).Stop();
        var handler = new ExceptionHandler(config);

        var failures = 0;
        var driver = new FakeQueueDriver
        {
            OnPop = () => failures++ < 1 ? throw new IOException("transient pop") : Task.CompletedTask,
        };
        var queue = harness.Manager(driver);
        var sleep = TimeSpan.FromSeconds(1);
        var worker = new Worker(queue, new WorkerOptions { StopWhenEmpty = true, Sleep = sleep }, handler);
        var run = worker.RunAsync(Harness.Token);
        harness.Time.Advance(sleep);
        Assert.Equal(WorkerStop.Empty, await run.WaitAsync(TimeSpan.FromSeconds(60), Harness.Token).ConfigureAwait(true));
        Assert.Single(reported);
        Assert.IsType<IOException>(reported[0]);

        harness.Register(typeof(IApplicationExceptionHandler), new ThrowingHandler());
        var faultyQueue = harness.Manager(new FakeQueueDriver());
        await faultyQueue.DispatchAsync(new FlakyJob { Name = "safe", MaxTries = 1 }, Harness.Token).ConfigureAwait(true);
        var faultyWorker = new Worker(faultyQueue, new WorkerOptions { Tries = 1 });
        Assert.Equal(JobOutcome.Failed, await faultyWorker.RunNextAsync(Harness.Token).ConfigureAwait(true));
    });

    private sealed class ThrowingHandler : IApplicationExceptionHandler
    {
        public Task ReportAsync(Exception exception, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("handler crashed");

        public Task ReportAsync(Exception exception, IReadOnlyDictionary<string, object?>? context, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("handler crashed");

        public bool ShouldReport(Exception exception) => true;

        public Exception Map(Exception exception) => exception;

        public IReadOnlyDictionary<string, object?> GetContext(Exception exception) => new Dictionary<string, object?>();

        public LogLevel GetLogLevel(Exception exception) => LogLevel.Error;

        public object? Render(Exception exception, object context) => null;

        public bool? ShouldRenderJson(object context, Exception exception) => null;

        public object CustomizeResponse(object response, Exception exception, object context) => response;
    }
}
