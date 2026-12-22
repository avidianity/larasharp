using Larasharp.Framework.Support;
using Xunit;

namespace Larasharp.Tests.Unit.Support;

public sealed class TimeboxTests
{
    [Fact]
    public async Task PadsFastCallbacksAndSkipsDelayWhenDurationElapsedOrReturningEarly()
    {
        var clock = new Clock();
        clock.Freeze(DateTimeOffset.UnixEpoch);
        var timebox = new Timebox(clock);
        var min = TimeSpan.FromMilliseconds(200);

        var padded = timebox.CallAsync((_, _) => Task.FromResult("ok"), min, TestContext.Current.CancellationToken);
        Assert.False(padded.IsCompleted);
        clock.Advance(TimeSpan.FromMilliseconds(199));
        Assert.False(padded.IsCompleted);
        clock.Advance(TimeSpan.FromMilliseconds(1));
        Assert.Equal("ok", await padded.ConfigureAwait(true));

        var early = await timebox.CallAsync((box, _) =>
        {
            box.ReturnEarly();
            Assert.True(box.ShouldReturnEarly);
            return Task.FromResult("fast");
        }, min, TestContext.Current.CancellationToken);
        Assert.Equal("fast", early);

        var dontEarly = timebox.CallAsync((box, _) =>
        {
            box.ReturnEarly().DontReturnEarly();
            Assert.False(box.ShouldReturnEarly);
            return Task.CompletedTask;
        }, min, TestContext.Current.CancellationToken);
        Assert.False(dontEarly.IsCompleted);
        clock.Advance(min);
        await dontEarly.ConfigureAwait(true);

        var slow = await timebox.CallAsync((_, _) =>
        {
            clock.Advance(TimeSpan.FromMilliseconds(250));
            return Task.FromResult(42);
        }, min, TestContext.Current.CancellationToken);
        Assert.Equal(42, slow);
    }

    [Fact]
    public async Task PadsThrownExceptionsAndRespectsCancellationAndGuards()
    {
        var clock = new Clock();
        clock.Freeze(DateTimeOffset.UnixEpoch);
        var timebox = new Timebox(clock);
        var min = TimeSpan.FromMilliseconds(100);

        var failing = timebox.CallAsync<int>(
            (_, _) => Task.FromException<int>(new InvalidOperationException("boom")),
            min,
            TestContext.Current.CancellationToken);
        Assert.False(failing.IsCompleted);
        clock.Advance(min);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => failing);
        Assert.Equal("boom", error.Message);

        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            timebox.CallAsync((_, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                return Task.CompletedTask;
            }, min, cts.Token));

        var defaultClockBox = new Timebox();
        await defaultClockBox.CallAsync((_, _) => Task.CompletedTask, TimeSpan.Zero, TestContext.Current.CancellationToken);

        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            timebox.CallAsync((Func<Timebox, CancellationToken, Task>)null!, min, TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            timebox.CallAsync<int>(null!, min, TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            timebox.CallAsync((_, _) => Task.CompletedTask, TimeSpan.FromMilliseconds(-1), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task IsolatesConcurrentCallsAndPreservesCallbackExceptionsWhenDelayIsCancelled()
    {
        var clock = new Clock();
        clock.Freeze(DateTimeOffset.UnixEpoch);
        var shared = new Timebox(clock);
        var min = TimeSpan.FromMilliseconds(200);
        var ct = TestContext.Current.CancellationToken;

        // Standalone early return toggles cleanly without CallAsync.
        Assert.False(shared.ShouldReturnEarly);
        shared.ReturnEarly();
        Assert.True(shared.ShouldReturnEarly);
        shared.DontReturnEarly();
        Assert.False(shared.ShouldReturnEarly);

        // Concurrent CallAsync invocations do not interfere on early-return state.
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var paddedCall = shared.CallAsync(async (_, _) =>
        {
            await gate.Task.ConfigureAwait(false);
            return "padded";
        }, min, ct);

        var earlyCall = shared.CallAsync((box, _) =>
        {
            box.ReturnEarly();
            return Task.FromResult("early");
        }, min, ct);

        Assert.Equal("early", await earlyCall.ConfigureAwait(true));
        gate.SetResult();
        Assert.False(paddedCall.IsCompleted);
        clock.Advance(min);
        Assert.Equal("padded", await paddedCall.ConfigureAwait(true));

        // Cancellation during the padding delay must never mask an exception thrown by the callback.
        using var delayCancel = new CancellationTokenSource();
        var failing = shared.CallAsync<int>(
            (_, _) => Task.FromException<int>(new InvalidOperationException("original-error")),
            min,
            delayCancel.Token);
        Assert.False(failing.IsCompleted);
        await delayCancel.CancelAsync();
        var preserved = await Assert.ThrowsAsync<InvalidOperationException>(() => failing);
        Assert.Equal("original-error", preserved.Message);
    }
}
