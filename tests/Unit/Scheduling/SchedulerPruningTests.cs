using Larasharp.Framework.Scheduling;
using Larasharp.Tests.Support.Queue;
using Xunit;

namespace Larasharp.Tests.Unit.Scheduling;

public sealed class SchedulerPruningTests
{
    private static CancellationToken Token => Harness.Token;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task RunWaitsForTheSweepBeforeDisposingTheStore(bool subMinute) => Harness.RunAsync(Harness.Memory, async harness =>
    {
        harness.Time.Advance(TimeSpan.FromSeconds(59));
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var store = new DelegatingAtomicStore(harness.CreateAtomics())
        {
            OnPrune = _ =>
            {
                started.SetResult();
                return release.Task;
            },
        };
        var schedule = new Schedule();
        var job = schedule.Call("tick", _ => Task.CompletedTask);
        if (subMinute)
            job.EverySecond();
        else
            job.EveryMinute();

        var run = new Scheduler(schedule, harness.Manager(atomics: store)).RunAsync(Token);
        await started.Task.WaitAsync(Timeout, Token).ConfigureAwait(true);
        try
        {
            Assert.False(run.IsCompleted);
        }
        finally
        {
            release.SetResult(0);
        }
        Assert.Single(await run.WaitAsync(Timeout, Token).ConfigureAwait(true));
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task MinuteOnlyPassPrunesExpiredClaims(bool work) => Harness.RunAsync(Harness.Memory, async harness =>
    {
        var pruned = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var store = new DelegatingAtomicStore(harness.CreateAtomics())
        {
            OnPrune = _ =>
            {
                pruned.SetResult();
                return Task.FromResult(0);
            },
        };
        var schedule = new Schedule();
        schedule.Call("minute", _ => Task.CompletedTask).EveryMinute().OnOneServer();
        var scheduler = new Scheduler(schedule, harness.Manager(atomics: store));
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var pass = work ? scheduler.WorkAsync(stop.Token) : scheduler.RunAsync(stop.Token);
        try
        {
            await pruned.Task.WaitAsync(Timeout, Token).ConfigureAwait(true);
        }
        finally
        {
            await stop.CancelAsync().ConfigureAwait(true);
            await pass.WaitAsync(Timeout, Token).ConfigureAwait(true);
        }
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task FailedOrBlockedPruneDoesNotDelayTicksOrTheNextPass(bool block) => Harness.RunAsync(Harness.Memory, async harness =>
    {
        harness.Time.Advance(TimeSpan.FromSeconds(58));
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var ticks = 0;
        var store = new DelegatingAtomicStore(harness.CreateAtomics())
        {
            OnPrune = async token =>
            {
                Interlocked.Increment(ref calls);
                started.TrySetResult();
                if (!block)
                    throw new IOException("prune failed");
                using var registration = token.Register(() => cancelled.TrySetResult());
                await Task.Delay(System.Threading.Timeout.InfiniteTimeSpan, token).ConfigureAwait(true);
                return 0;
            },
        };
        var schedule = new Schedule();
        schedule.Call("tick", _ =>
        {
            ticks++;
            return Task.CompletedTask;
        }).EverySecond();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var work = new Scheduler(schedule, harness.Manager(atomics: store)).WorkAsync(stop.Token);
        try
        {
            await started.Task.WaitAsync(Timeout, Token).ConfigureAwait(true);
            Assert.Equal(1, ticks);
            harness.Time.Advance(TimeSpan.FromSeconds(1));
            Assert.Equal(2, ticks);
            harness.Time.Advance(TimeSpan.FromSeconds(1));
            Assert.Equal(3, ticks);
            if (block)
                Assert.Equal(1, calls);
        }
        finally
        {
            await stop.CancelAsync().ConfigureAwait(true);
            await work.WaitAsync(Timeout, Token).ConfigureAwait(true);
        }
        if (block)
            await cancelled.Task.WaitAsync(Timeout, Token).ConfigureAwait(true);
    });

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public Task DrainsInFlightPruneOnStop(bool interrupt, bool subMinuteRun) => Harness.RunAsync(Harness.Memory, async harness =>
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var allowCleanup = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var store = new DelegatingAtomicStore(harness.CreateAtomics())
        {
            OnPrune = async token =>
            {
                started.TrySetResult();
                try
                {
                    await Task.Delay(System.Threading.Timeout.InfiniteTimeSpan, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    cancelled.TrySetResult();
                    await allowCleanup.Task.ConfigureAwait(false);
                    throw;
                }
                return 0;
            },
        };
        var schedule = new Schedule();
        var job = schedule.Call("minute", _ => Task.CompletedTask);
        _ = subMinuteRun ? job.EverySecond() : job.EveryMinute();
        var scheduler = new Scheduler(schedule, harness.Manager(atomics: store));
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var pass = subMinuteRun ? (Task)scheduler.RunAsync(stop.Token) : scheduler.WorkAsync(stop.Token);
        try
        {
            await started.Task.WaitAsync(Timeout, Token).ConfigureAwait(true);
            if (interrupt)
            {
                await scheduler.InterruptAsync(Token).ConfigureAwait(true);
                harness.Time.Advance(TimeSpan.FromMinutes(1));
            }
            else
            {
                await stop.CancelAsync().ConfigureAwait(true);
            }
            await cancelled.Task.WaitAsync(Timeout, Token).ConfigureAwait(true);
            Assert.False(pass.IsCompleted);
            allowCleanup.SetResult();
            await pass.WaitAsync(Timeout, Token).ConfigureAwait(true);
        }
        finally
        {
            allowCleanup.TrySetResult();
            await stop.CancelAsync().ConfigureAwait(true);
        }
    });
}
