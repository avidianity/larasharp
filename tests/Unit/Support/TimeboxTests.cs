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
}
