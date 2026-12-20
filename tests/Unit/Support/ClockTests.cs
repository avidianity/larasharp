using Larasharp.Framework.Authorization;
using Larasharp.Framework.Support;
using Larasharp.Tests.Support.Core;
using System.Globalization;
using Xunit;

namespace Larasharp.Tests.Unit.Support;

public sealed class ClockTests
{
    [Fact(DisplayName = "Larasharp.Tests.Unit.CoreTests.MidnightAndIds")]
    public void MidnightAndIds()
    {
        using var fixture = new Fixture();
        var clock = fixture.Clock;
        Assert.Equal(TimeSpan.Zero, clock.Now().Offset);
        Assert.Equal(new DateOnly(2031, 2, 2), clock.Today());
        clock.Advance(TimeSpan.FromSeconds(1));
        var date = clock.Today().ToString("O", CultureInfo.InvariantCulture);
        Assert.Equal(new DateOnly(2031, 2, 3), DateOnly.ParseExact(date, "O", CultureInfo.InvariantCulture));
        var id = clock.NewId<Actor>();
        Assert.Equal(7, id.Value.Version);
        Assert.NotEqual(id, clock.NewId<Actor>());
        Assert.Throws<ArgumentException>(() => new EntityId<Actor>(Guid.Empty));
        Assert.NotEqual(typeof(LegacyId<Actor>), typeof(LegacyId<SystemActor>));
    }

    [Fact]
    public async Task FrozenTimeControlsDelaysAndCancellation()
    {
        var clock = new Clock();
        clock.Freeze(DateTimeOffset.UnixEpoch);
        var minute = TimeSpan.FromMinutes(1);
        var delay = Task.Delay(minute, clock, TestContext.Current.CancellationToken);
        using var cancel = new CancellationTokenSource(minute * 2, clock);
        clock.Advance(minute);
        Assert.True(delay.IsCompletedSuccessfully);
        await delay.ConfigureAwait(true);
        Assert.False(cancel.IsCancellationRequested);
        clock.Advance(minute);
        Assert.True(cancel.IsCancellationRequested);
    }

    [Fact]
    public async Task TimersRepeatChangeAndStop()
    {
        var clock = new Clock();
        clock.Freeze(DateTimeOffset.UnixEpoch);
        var tick = TimeSpan.FromSeconds(1);
        var calls = 0;
        var timer = clock.CreateTimer(_ => calls++, null, tick, tick);
        clock.Advance(tick * 3);
        Assert.Equal(3, calls);
        Assert.True(timer.Change(tick, Timeout.InfiniteTimeSpan));
        clock.Advance(tick * 2);
        Assert.Equal(4, calls);
        Assert.True(timer.Change(tick, tick));
        await timer.DisposeAsync();
        Assert.False(timer.Change(tick, tick));
        clock.Advance(tick);
        Assert.Equal(4, calls);
        clock.Resume();
        Assert.Throws<InvalidOperationException>(() => clock.Advance(tick));
    }

    [Fact]
    public async Task ResumeTransfersPendingTimersToRealTime()
    {
        var clock = new Clock();
        clock.Freeze(DateTimeOffset.UnixEpoch);
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var tick = TimeSpan.FromMilliseconds(10);
        var never = Timeout.InfiniteTimeSpan;
        await using var timer = clock.CreateTimer(_ => ready.TrySetResult(), null, tick, never);
        Assert.Throws<ArgumentOutOfRangeException>(() => timer.Change(TimeSpan.FromSeconds(-2), never));
        Assert.True(timer.Change(never, never));
        clock.Advance(tick);
        Assert.False(ready.Task.IsCompleted);
        Assert.True(timer.Change(tick, never));
        clock.Resume();
        await ready.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.True(timer.Change(never, never));
        clock.Resume();
    }

    [Fact]
    public void ElapsedTimeTracksFrozenTimeAcrossClockTransitions()
    {
        var clock = new Clock();
        clock.Freeze(DateTimeOffset.UnixEpoch);
        var start = clock.GetTimestamp();
        var interval = TimeSpan.FromMinutes(1) + TimeSpan.FromTicks(1);
        clock.Advance(interval);
        Assert.Equal(interval, clock.GetElapsedTime(start));
        clock.Freeze(DateTimeOffset.UnixEpoch);
        Assert.Equal(interval, clock.GetElapsedTime(start));
        clock.Resume();
        Assert.True(clock.GetElapsedTime(start) >= interval);
        clock.Freeze(DateTimeOffset.UnixEpoch);
        Assert.True(clock.GetElapsedTime(start) >= interval);
    }

    [Fact]
    public async Task DisposeAsyncAfterResumeDisposesRealTimeTimerCleanly()
    {
        var clock = new Clock();
        clock.Freeze(DateTimeOffset.UnixEpoch);
        var timer = clock.CreateTimer(_ => { }, null, TimeSpan.FromMinutes(1), Timeout.InfiniteTimeSpan);
        clock.Resume();
        await timer.DisposeAsync();
        Assert.False(timer.Change(TimeSpan.FromSeconds(1), Timeout.InfiniteTimeSpan));
        await timer.DisposeAsync();
    }

    [Fact]
    public async Task ZeroDueTimeWhileFrozenFiresImmediately()
    {
        var clock = new Clock();
        clock.Freeze(DateTimeOffset.UnixEpoch);
        var calls = 0;
        await using var oneshot = clock.CreateTimer(_ => calls++, null, TimeSpan.Zero, Timeout.InfiniteTimeSpan);
        Assert.Equal(1, calls);

        using var cts = new CancellationTokenSource(TimeSpan.Zero, clock);
        Assert.True(cts.IsCancellationRequested);

        var tick = TimeSpan.FromSeconds(5);
        var repeatingCalls = 0;
        await using var repeating = clock.CreateTimer(_ => repeatingCalls++, null, tick, Timeout.InfiniteTimeSpan);
        Assert.Equal(0, repeatingCalls);
        Assert.True(repeating.Change(TimeSpan.Zero, tick));
        Assert.Equal(1, repeatingCalls);
        clock.Advance(tick);
        Assert.Equal(2, repeatingCalls);
    }

    [Fact]
    public async Task ChangeAfterResumeAndRefreezeReschedulesOnFrozenClock()
    {
        var clock = new Clock();
        clock.Freeze(DateTimeOffset.UnixEpoch);
        var calls = 0;
        await using var timer = clock.CreateTimer(_ => calls++, null, TimeSpan.FromMinutes(10), Timeout.InfiniteTimeSpan);
        clock.Resume();
        clock.Freeze(DateTimeOffset.UnixEpoch);
        Assert.True(timer.Change(TimeSpan.FromSeconds(5), Timeout.InfiniteTimeSpan));
        Assert.Equal(0, calls);
        clock.Advance(TimeSpan.FromSeconds(5));
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task ResumeAfterFreezingFarBackwardClampsOutOfRangeDelay()
    {
        var clock = new Clock();
        var start = new DateTimeOffset(2031, 6, 1, 0, 0, 0, TimeSpan.Zero);
        clock.Freeze(start);
        await using var timer1 = clock.CreateTimer(_ => { }, null, TimeSpan.FromMinutes(1), Timeout.InfiniteTimeSpan);
        await using var timer2 = clock.CreateTimer(_ => { }, null, TimeSpan.FromMinutes(2), Timeout.InfiniteTimeSpan);
        clock.Freeze(start.AddDays(-60));
        clock.Resume();
        Assert.True(timer1.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan));
        Assert.True(timer2.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan));
    }
}
