using Larasharp.Framework.Authorization;
using Larasharp.Framework.Support;
using Larasharp.Tests.Support.Core;
using System.Globalization;
using Xunit;

namespace Larasharp.Tests.Unit.Support;

public sealed class ClockTests
{
    private static readonly TimeSpan OperationTimeout = TimeSpan.FromSeconds(60);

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
        await ready.Task.WaitAsync(OperationTimeout, TestContext.Current.CancellationToken);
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

    [Fact]
    public async Task RefreezingAfterResumeMovesTimersBackToFrozenClock()
    {
        var clock = new Clock();
        var start = DateTimeOffset.UnixEpoch;
        clock.Freeze(start);
        var calls = 0;
        await using var timer = clock.CreateTimer(_ => Interlocked.Increment(ref calls), null, TimeSpan.FromMilliseconds(60), Timeout.InfiniteTimeSpan);
        clock.Resume();
        clock.Freeze(start);
        Assert.Equal(1, clock.PendingTimerCount);

        await Task.Delay(TimeSpan.FromMilliseconds(100), TestContext.Current.CancellationToken);
        Assert.Equal(0, Volatile.Read(ref calls));

        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(1, Volatile.Read(ref calls));
        Assert.Equal(0, clock.PendingTimerCount);
    }

    [Fact]
    public async Task PeriodicTimerSurvivesResumeThenRefreeze()
    {
        var clock = new Clock();
        var start = DateTimeOffset.UnixEpoch;
        clock.Freeze(start);
        var calls = 0;
        var interval = TimeSpan.FromMilliseconds(60);
        await using var timer = clock.CreateTimer(_ => Interlocked.Increment(ref calls), null, interval, interval);
        clock.Resume();
        clock.Freeze(start);
        Assert.Equal(1, clock.PendingTimerCount);

        await Task.Delay(TimeSpan.FromMilliseconds(100), TestContext.Current.CancellationToken);
        Assert.Equal(0, Volatile.Read(ref calls));

        clock.Advance(interval);
        Assert.Equal(1, Volatile.Read(ref calls));
        clock.Advance(interval);
        Assert.Equal(2, Volatile.Read(ref calls));
        Assert.Equal(1, clock.PendingTimerCount);
    }

    [Fact]
    public async Task ResumedPeriodicTimerTicksAndSupportsRealtimeChange()
    {
        var clock = new Clock();
        var start = DateTimeOffset.UnixEpoch;
        clock.Freeze(start);
        var ticked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var interval = TimeSpan.FromMilliseconds(15);
        await using var timer = clock.CreateTimer(_ =>
        {
            Interlocked.Increment(ref calls);
            ticked.TrySetResult();
        }, null, TimeSpan.FromMinutes(5), interval);

        clock.Resume();
        Assert.True(timer.Change(TimeSpan.FromMilliseconds(10), interval));
        await ticked.Task.WaitAsync(OperationTimeout, TestContext.Current.CancellationToken);
        Assert.True(Volatile.Read(ref calls) >= 1);

        Assert.True(timer.Change(TimeSpan.Zero, Timeout.InfiniteTimeSpan));
        clock.Freeze(start);
        Assert.True(clock.PendingTimerCount <= 1);
    }

    [Theory]
    [InlineData(0x00)]
    [InlineData(0xC0)]
    public void EntityIdRejectsVersion7WithInvalidVariant(byte variantMask)
    {
        var bytes = Guid.CreateVersion7().ToByteArray(bigEndian: true);
        bytes[8] = (byte)((bytes[8] & 0x0F) | variantMask);
        var invalid = new Guid(bytes, bigEndian: true);
        Assert.Equal(7, invalid.Version);
        Assert.Throws<ArgumentException>(() => new EntityId<Actor>(invalid));
    }

    [Fact]
    public async Task UnfrozenClockCreatesRealTimeTimerAndFrozenTimerValidatesUpperBoundAndSyncDispose()
    {
        var clock = new Clock();
        var fired = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using (var realtime = clock.CreateTimer(_ => fired.TrySetResult(), null, TimeSpan.FromMilliseconds(10), Timeout.InfiniteTimeSpan))
        {
            await fired.Task.WaitAsync(OperationTimeout, TestContext.Current.CancellationToken);
        }

        clock.Freeze(DateTimeOffset.UnixEpoch);
        var tooLarge = TimeSpan.FromMilliseconds((double)uint.MaxValue);
        using var frozen = clock.CreateTimer(_ => { }, null, TimeSpan.FromSeconds(5), Timeout.InfiniteTimeSpan);
        Assert.Throws<ArgumentOutOfRangeException>(() => frozen.Change(tooLarge, Timeout.InfiniteTimeSpan));
        Assert.Throws<ArgumentOutOfRangeException>(() => frozen.Change(TimeSpan.FromSeconds(1), tooLarge));
        frozen.Dispose();
        Assert.Equal(0, clock.PendingTimerCount);
        Assert.False(frozen.Change(TimeSpan.FromSeconds(1), Timeout.InfiniteTimeSpan));

        var resumed = clock.CreateTimer(_ => { }, null, TimeSpan.FromMinutes(1), Timeout.InfiniteTimeSpan);
        clock.Resume();
        resumed.Dispose();
        Assert.False(resumed.Change(TimeSpan.FromSeconds(1), Timeout.InfiniteTimeSpan));
    }

    [Fact]
    public async Task RefreezingWhileFrozenPreservesMonotonicTimerDelays()
    {
        var clock = new Clock();
        var start = new DateTimeOffset(2031, 6, 1, 12, 0, 0, TimeSpan.Zero);
        clock.Freeze(start);
        var fired = 0;
        await using var frozenTimer = clock.CreateTimer(
            _ => Interlocked.Increment(ref fired),
            null,
            TimeSpan.FromSeconds(10),
            Timeout.InfiniteTimeSpan);

        clock.Freeze(start.AddHours(-2));
        clock.Advance(TimeSpan.FromSeconds(9));
        Assert.Equal(0, Volatile.Read(ref fired));

        clock.Freeze(start.AddHours(3));
        Assert.Equal(0, Volatile.Read(ref fired));
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(1, Volatile.Read(ref fired));

        var resumed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var resumeTimer = clock.CreateTimer(
            _ => resumed.TrySetResult(),
            null,
            TimeSpan.FromMilliseconds(15),
            Timeout.InfiniteTimeSpan);
        clock.Freeze(start.AddDays(-10));
        clock.Resume();
        await resumed.Task.WaitAsync(OperationTimeout, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task AdvanceFiresRemainingDueTimersWhenCallbacksThrow()
    {
        var clock = new Clock();
        clock.Freeze(DateTimeOffset.UnixEpoch);
        var ran = new List<string>();

        await using var first = ScheduleOnce(clock, 1, () => throw new InvalidOperationException("first"));
        await using var second = ScheduleOnce(clock, 2, () => ran.Add("second"));
        var single = Assert.Throws<InvalidOperationException>(() => clock.Advance(TimeSpan.FromSeconds(3)));
        Assert.Equal("first", single.Message);
        Assert.Equal(["second"], ran);

        ran.Clear();
        Action[] actions =
        [
            () => throw new InvalidOperationException("bad1"),
            () => throw new ArgumentException("bad2"),
            () => ran.Add("third"),
        ];
        var timers = actions.Select((action, index) => ScheduleOnce(clock, index + 1, action)).ToArray();
        try
        {
            var aggregate = Assert.Throws<AggregateException>(() => clock.Advance(TimeSpan.FromSeconds(4)));
            Assert.Equal(2, aggregate.InnerExceptions.Count);
            Assert.IsType<InvalidOperationException>(aggregate.InnerExceptions[0]);
            Assert.IsType<ArgumentException>(aggregate.InnerExceptions[1]);
            Assert.Equal(["third"], ran);
        }
        finally
        {
            foreach (var timer in timers)
                await timer.DisposeAsync();
        }
    }

    [Fact]
    public async Task AdvanceStepsTimeToEachDueTimerAndRunsNestedTimers()
    {
        var clock = new Clock();
        var start = new DateTimeOffset(2031, 6, 1, 0, 0, 0, TimeSpan.Zero);
        clock.Freeze(start);

        var observed = new List<(string Label, TimeSpan Offset)>();
        ITimer? nested = null;
        await using var first = clock.CreateTimer(_ =>
        {
            observed.Add(("first", clock.Now() - start));
            nested = clock.CreateTimer(
                _ => observed.Add(("nested", clock.Now() - start)),
                null,
                TimeSpan.FromSeconds(2),
                Timeout.InfiniteTimeSpan);
        }, null, TimeSpan.FromSeconds(1), Timeout.InfiniteTimeSpan);
        await using var second = clock.CreateTimer(
            _ => observed.Add(("second", clock.Now() - start)),
            null,
            TimeSpan.FromSeconds(5),
            Timeout.InfiniteTimeSpan);

        try
        {
            clock.Advance(TimeSpan.FromSeconds(10));
            Assert.Equal(start.AddSeconds(10), clock.Now());
            Assert.Equal(
            [
                ("first", TimeSpan.FromSeconds(1)),
                ("nested", TimeSpan.FromSeconds(3)),
                ("second", TimeSpan.FromSeconds(5)),
            ],
            observed);
        }
        finally
        {
            if (nested is not null)
                await nested.DisposeAsync();
        }
    }

    [Fact]
    public async Task FreezeScopeTravelAndIsFrozenManageClockState()
    {
        var clock = new Clock();
        Assert.False(clock.IsFrozen);

        clock.Freeze();
        Assert.True(clock.IsFrozen);
        clock.Resume();
        Assert.False(clock.IsFrozen);

        var t1 = new DateTimeOffset(2031, 6, 1, 12, 0, 0, TimeSpan.Zero);
        var t2 = t1.AddHours(2);
        using (var outer = clock.FreezeScope(t1))
        {
            Assert.True(clock.IsFrozen);
            Assert.Equal(t1, clock.Now());
            using (var inner = clock.FreezeScope(t2))
            {
                Assert.Equal(t2, clock.Now());
                inner.Dispose();
                inner.Dispose();
            }
            Assert.Equal(t1, clock.Now());

            var fired = 0;
            await using var timer = ScheduleOnce(clock, 5, () => fired++);
            clock.Travel(TimeSpan.FromSeconds(5));
            Assert.Equal(1, fired);
            Assert.Equal(t1.AddSeconds(5), clock.Now());

            clock.Travel(TimeSpan.FromMinutes(-1));
            Assert.Equal(t1.AddSeconds(5).AddMinutes(-1), clock.Now());
            outer.Dispose();
        }

        Assert.False(clock.IsFrozen);
        clock.Travel(TimeSpan.FromMinutes(10));
        Assert.True(clock.IsFrozen);
        clock.Resume();
    }

    private static ITimer ScheduleOnce(Clock clock, int seconds, Action action) =>
        clock.CreateTimer(_ => action(), null, TimeSpan.FromSeconds(seconds), Timeout.InfiniteTimeSpan);
}
