using Larasharp.App.Bootstrap;
using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Bootstrap.Console.Commands;
using Larasharp.Framework.Cache;
using Larasharp.Framework.Cache.Drivers;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Configuration.Contracts;
using Larasharp.Framework.Console;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Workers;
using Larasharp.Framework.Scheduling;
using Larasharp.Tests.Support;
using Larasharp.Tests.Support.Bootstrap;
using Larasharp.Tests.Support.Queue;
using System.Globalization;
using Xunit;

namespace Larasharp.Tests.Unit.Scheduling;

public sealed class MaintenanceSchedulingAndWorkerTests
{
    [Theory]
    [InlineData("file")]
    [InlineData("cache")]
    public Task SchedulerRunAndWorkSkipTasksInMaintenanceModeUnlessEvenInMaintenanceMode(string driver) =>
        RunWithMaintenanceModeAsync(driver, async (harness, mode) =>
        {
            await mode.ActivateAsync(new MaintenancePayload(Message: "Down"), Harness.Token).ConfigureAwait(true);

            var normalRuns = 0;
            var allowedRuns = 0;
            var schedule = new Schedule();
            schedule.Call("normal", _ =>
            {
                normalRuns++;
                return Task.CompletedTask;
            }).EveryMinute();
            schedule.Call("allowed", _ =>
            {
                allowedRuns++;
                return Task.CompletedTask;
            }).EveryMinute().EvenInMaintenanceMode();

            var queue = harness.Manager();
            var scheduler = new Scheduler(schedule, queue);

            // schedule:run skips normal task and runs EvenInMaintenanceMode() task.
            var downRuns = await scheduler.RunAsync(Harness.Token).ConfigureAwait(true);
            Assert.Equal(0, normalRuns);
            Assert.Equal(1, allowedRuns);
            Assert.Contains(downRuns, run => run.Name == "normal" && !run.Dispatched && run.Reason == "application is in maintenance mode");
            Assert.Contains(downRuns, run => run.Name == "allowed" && run.Dispatched);

            // schedule:work also skips normal task while down and runs allowed task.
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(Harness.Token);
            schedule.Call("stopper", _ => stop.CancelAsync()).EveryMinute().EvenInMaintenanceMode();
            await scheduler.WorkAsync(stop.Token).WaitAsync(TimeSpan.FromSeconds(10), Harness.Token).ConfigureAwait(true);
            Assert.Equal(0, normalRuns);
            Assert.Equal(2, allowedRuns);

            // After up, normal task resumes.
            await mode.DeactivateAsync(Harness.Token).ConfigureAwait(true);
            harness.Time.Advance(TimeSpan.FromMinutes(1));
            var liveRuns = await scheduler.RunAsync(Harness.Token).ConfigureAwait(true);
            Assert.Equal(1, normalRuns);
            Assert.Contains(liveRuns, run => run.Name == "normal" && run.Dispatched);
        });

    [Theory]
    [InlineData("file")]
    [InlineData("cache")]
    public Task WorkerFinishesCurrentJobPausesDuringMaintenanceResumesAfterUpAndHonorsForce(string driver) =>
        RunWithMaintenanceModeAsync(driver, async (harness, mode) =>
        {
            var queue = harness.Manager();

            var job1Started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var job1Release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var job1Done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var job2Done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            harness.Register(typeof(MaintenanceJobGate), new MaintenanceJobGate(job1Started, job1Release.Task, job1Done, job2Done));

            await queue.DispatchAsync(new GatedMaintenanceJob { Step = 1 }, Harness.Token).ConfigureAwait(true);
            await queue.DispatchAsync(new GatedMaintenanceJob { Step = 2 }, Harness.Token).ConfigureAwait(true);

            var pausedPollObserved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            harness.Register(typeof(IMaintenanceMode), new ObservingMaintenanceMode(mode, () =>
            {
                if (job1Done.Task.IsCompleted)
                    pausedPollObserved.TrySetResult();
            }));

            using var stop = CancellationTokenSource.CreateLinkedTokenSource(Harness.Token);
            var worker = new Worker(queue, new WorkerOptions { Sleep = TimeSpan.FromSeconds(1) });
            var loop = worker.RunAsync(stop.Token);

            // Wait for job 1 to start, then activate maintenance mode while it is running.
            await job1Started.Task.WaitAsync(TimeSpan.FromSeconds(5), Harness.Token).ConfigureAwait(true);
            await mode.ActivateAsync(new MaintenancePayload(Message: "Down"), Harness.Token).ConfigureAwait(true);

            // Job 1 must finish cleanly, then the worker must complete at least one paused poll without taking job 2.
            job1Release.SetResult();
            await job1Done.Task.WaitAsync(TimeSpan.FromSeconds(5), Harness.Token).ConfigureAwait(true);
            await Task.WhenAny(pausedPollObserved.Task, job2Done.Task).WaitAsync(TimeSpan.FromSeconds(5), Harness.Token).ConfigureAwait(true);
            Assert.True(pausedPollObserved.Task.IsCompleted);
            Assert.Contains("step:1", harness.Journal.Entries);
            Assert.DoesNotContain("step:2", harness.Journal.Entries);
            Assert.False(job2Done.Task.IsCompleted);

            // Deactivate maintenance mode and advance sleep -> worker resumes and processes job 2.
            await mode.DeactivateAsync(Harness.Token).ConfigureAwait(true);
            await harness.Time.AdvanceUntilAsync(
                TimeSpan.FromSeconds(2), () => job2Done.Task.IsCompleted, TimeSpan.FromSeconds(5), Harness.Token).ConfigureAwait(true);
            Assert.Contains("step:2", harness.Journal.Entries);

            await stop.CancelAsync().ConfigureAwait(true);
            Assert.Equal(WorkerStop.Cancelled, await loop.WaitAsync(TimeSpan.FromSeconds(5), Harness.Token).ConfigureAwait(true));

            // With Force = true, worker processes jobs even during maintenance mode.
            await mode.ActivateAsync(new MaintenancePayload(Message: "DownAgain"), Harness.Token).ConfigureAwait(true);
            await queue.DispatchAsync(new RecordJob { Name = "forced-job" }, Harness.Token).ConfigureAwait(true);
            var forcedWorker = new Worker(queue, new WorkerOptions { Force = true, StopWhenEmpty = true, Sleep = TimeSpan.Zero });
            Assert.Equal(JobOutcome.Succeeded, await forcedWorker.RunNextAsync(Harness.Token).ConfigureAwait(true));
            Assert.Contains("forced-job:1", harness.Journal.Entries);
        });

    private static async Task RunWithMaintenanceModeAsync(string driver, Func<Harness, IMaintenanceMode, Task> test)
    {
        var workspace = Directory.CreateTempSubdirectory("larasharp-maint-");
        try
        {
            await Harness.RunAsync(Harness.Memory, async harness =>
            {
                harness.Time.Freeze(new DateTimeOffset(2026, 12, 20, 10, 0, 0, TimeSpan.Zero));
                using var cache = new ArrayCache(harness.Time);
                IMaintenanceMode mode = driver == "cache"
                    ? new CacheMaintenanceMode(cache, "demo:production", harness.Time.Now, harness.Time)
                    : new FileMaintenanceMode(workspace.FullName);

                harness.Register(typeof(IMaintenanceMode), mode);
                await test(harness, mode).ConfigureAwait(true);
            }).ConfigureAwait(true);
        }
        finally
        {
            workspace.Delete(true);
        }
    }

    [Fact]
    public async Task QueueWorkCommandAcceptsForceFlag()
    {
        var workspace = RuntimeProcess.CreateWorkspace("queue-force ");
        try
        {
            TestEnvFile.Write(workspace.FullName, new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["QUEUE_CONNECTION"] = "sync",
            });
            var definition = ApplicationDefinition.Create(typeof(Application).Assembly);
            var line = CommandRegistry.Create(workspace.FullName);
            RuntimeCommands.Register(line, definition, workspace.FullName);
            using var output = new StringWriter(CultureInfo.InvariantCulture);
            using var error = new StringWriter(CultureInfo.InvariantCulture);
            var exit = await line.RunAsync(
                ["queue:work", "--stop-when-empty", "--once", "--force"],
                output,
                error,
                null,
                Harness.Token);
            Assert.Equal(0, exit);
        }
        finally
        {
            workspace.Delete(true);
        }
    }

    [Fact]
    public Task PausedWorkerSleepsAtLeastOneSecondAndOnceOrStopWhenEmptyPausesBeforeExit() =>
        RunWithMaintenanceModeAsync("cache", async (harness, mode) =>
        {
            await mode.ActivateAsync(new MaintenancePayload(Message: "Down"), Harness.Token).ConfigureAwait(true);
            var queue = harness.Manager();

            // --stop-when-empty with Sleep=0 pauses 1s before exiting with WorkerStop.Empty.
            var stopEmpty = new Worker(queue, new WorkerOptions { StopWhenEmpty = true, Sleep = TimeSpan.Zero })
                .RunAsync(Harness.Token);
            await Task.Yield();
            Assert.False(stopEmpty.IsCompleted);
            harness.Time.Advance(TimeSpan.FromMilliseconds(999));
            await Task.Yield();
            Assert.False(stopEmpty.IsCompleted);
            harness.Time.Advance(TimeSpan.FromMilliseconds(1));
            Assert.Equal(WorkerStop.Empty, await stopEmpty.WaitAsync(TimeSpan.FromSeconds(5), Harness.Token).ConfigureAwait(true));

            // Shutdown interrupts the maintenance pause at once.
            using var shutdown = CancellationTokenSource.CreateLinkedTokenSource(Harness.Token);
            var longRunning = new Worker(queue, new WorkerOptions { Sleep = TimeSpan.Zero }).RunAsync(shutdown.Token);
            await Task.Yield();
            Assert.False(longRunning.IsCompleted);
            await shutdown.CancelAsync().ConfigureAwait(true);
            Assert.Equal(WorkerStop.Cancelled, await longRunning.WaitAsync(TimeSpan.FromSeconds(5), Harness.Token).ConfigureAwait(true));
        });

    [Fact]
    public Task WorkerRunNextAsyncReturnsNoneDuringMaintenanceAndRunsWithForce() =>
        RunWithMaintenanceModeAsync("cache", async (harness, mode) =>
        {
            var queue = harness.Manager();
            await mode.ActivateAsync(new MaintenancePayload(Message: "Down"), Harness.Token).ConfigureAwait(true);
            await queue.DispatchAsync(new RecordJob { Name = "run-next" }, Harness.Token).ConfigureAwait(true);

            var paused = new Worker(queue, new WorkerOptions { Sleep = TimeSpan.Zero });
            Assert.Equal(JobOutcome.None, await paused.RunNextAsync(Harness.Token).ConfigureAwait(true));
            Assert.Empty(harness.Journal.Entries);

            var forced = new Worker(queue, new WorkerOptions { Force = true, Sleep = TimeSpan.Zero });
            Assert.Equal(JobOutcome.Succeeded, await forced.RunNextAsync(Harness.Token).ConfigureAwait(true));
            Assert.Contains("run-next:1", harness.Journal.Entries);
        });

    private sealed class ObservingMaintenanceMode(IMaintenanceMode inner, Action onActive) : IMaintenanceMode
    {
        public async ValueTask<bool> IsActiveAsync(CancellationToken cancellationToken = default)
        {
            var active = await inner.IsActiveAsync(cancellationToken).ConfigureAwait(false);
            if (active)
                onActive();
            return active;
        }

        public ValueTask<MaintenancePayload?> CurrentAsync(CancellationToken cancellationToken = default) => inner.CurrentAsync(cancellationToken);
        public Task ActivateAsync(MaintenancePayload payload, CancellationToken cancellationToken = default) => inner.ActivateAsync(payload, cancellationToken);
        public Task DeactivateAsync(CancellationToken cancellationToken = default) => inner.DeactivateAsync(cancellationToken);
    }

    private sealed class MaintenanceJobGate(
        TaskCompletionSource job1Started,
        Task job1Release,
        TaskCompletionSource job1Done,
        TaskCompletionSource job2Done)
    {
        public TaskCompletionSource Job1Started => job1Started;
        public Task Job1Release => job1Release;
        public TaskCompletionSource Job1Done => job1Done;
        public TaskCompletionSource Job2Done => job2Done;
    }

    private sealed class GatedMaintenanceJob : Job
    {
        public int Step { get; init; }

        public override async Task HandleAsync(JobContext context, CancellationToken cancellationToken)
        {
            var journal = context.Services!.GetRequiredService<Journal>();
            var gate = context.Services!.GetRequiredService<MaintenanceJobGate>();
            if (Step == 1)
            {
                gate.Job1Started.TrySetResult();
                await gate.Job1Release.WaitAsync(cancellationToken).ConfigureAwait(false);
                journal.Add("step:1");
                gate.Job1Done.TrySetResult();
            }
            else
            {
                journal.Add("step:2");
                gate.Job2Done.TrySetResult();
            }
        }
    }
}
