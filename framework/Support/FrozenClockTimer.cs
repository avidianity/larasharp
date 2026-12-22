namespace Larasharp.Framework.Support;

internal sealed class FrozenClockTimer(Clock clock, TimerCallback callback, object? state) : ITimer
{
    private bool disposed;
    private TimeSpan interval;
    private ITimer? realtime;
    private long generation;
    private long armedAt;
    private TimeSpan armedDue;

    internal long DueTicks { get; private set; }

    public bool Change(TimeSpan dueTime, TimeSpan period)
    {
        Validate(dueTime);
        Validate(period);
        var fireNow = false;
        ITimer? previous;
        lock (clock.Gate)
        {
            if (disposed)
                return false;
            generation++;
            previous = realtime;
            realtime = null;
            if (!clock.IsFrozenLocked)
                ChangeRealtime(dueTime, period);
            else
                fireNow = Schedule(clock.ElapsedTicksLocked, dueTime, period);
        }
        previous?.Dispose();
        if (fireNow)
            Fire();
        return true;
    }

    private void ChangeRealtime(TimeSpan dueTime, TimeSpan period)
    {
        clock.ActiveTimers.Remove(this);
        interval = period;
        if (dueTime != Timeout.InfiniteTimeSpan)
            ArmRealtime(dueTime, period);
    }

    private void ArmRealtime(TimeSpan dueTime, TimeSpan period)
    {
        var token = ++generation;
        armedAt = TimeProvider.System.GetTimestamp();
        armedDue = dueTime;
        interval = period;
        clock.ActiveTimers.Add(this);
        realtime = clock.CreateSystemTimer(OnRealtimeTick, token, dueTime, period);
    }

    private void OnRealtimeTick(object? tokenBox)
    {
        var token = (long)tokenBox!;
        lock (clock.Gate)
        {
            if (disposed || generation != token || clock.IsFrozenLocked)
                return;
            if (interval > TimeSpan.Zero)
            {
                armedAt = TimeProvider.System.GetTimestamp();
                armedDue = interval;
            }
            else
                clock.ActiveTimers.Remove(this);
        }
        Fire();
    }

    internal ITimer? Refreeze(long nowTicks)
    {
        clock.ActiveTimers.Remove(this);
        generation++;
        var previous = realtime;
        realtime = null;
        var elapsed = TimeProvider.System.GetElapsedTime(armedAt);
        var remaining = armedDue > elapsed ? armedDue - elapsed : TimeSpan.Zero;
        DueTicks = nowTicks + remaining.Ticks;
        clock.FrozenTimers.Add(this);
        return previous;
    }

    private bool Schedule(long nowTicks, TimeSpan dueTime, TimeSpan period)
    {
        interval = period;
        if (dueTime == Timeout.InfiniteTimeSpan)
        {
            clock.FrozenTimers.Remove(this);
            return false;
        }
        if (dueTime == TimeSpan.Zero)
        {
            if (period > TimeSpan.Zero)
            {
                DueTicks = nowTicks + period.Ticks;
                clock.FrozenTimers.Add(this);
            }
            else
                clock.FrozenTimers.Remove(this);
            return true;
        }
        DueTicks = nowTicks + dueTime.Ticks;
        clock.FrozenTimers.Add(this);
        return false;
    }

    private static void Validate(TimeSpan value)
    {
        if (value != Timeout.InfiniteTimeSpan && (value < TimeSpan.Zero || value.TotalMilliseconds > uint.MaxValue - 1))
            throw new ArgumentOutOfRangeException(nameof(value));
    }

    internal void Repeat()
    {
        if (interval > TimeSpan.Zero)
            DueTicks += interval.Ticks;
        else
            clock.FrozenTimers.Remove(this);
    }

    internal void Fire() => callback(state);

    internal void Resume(long nowTicks)
    {
        clock.FrozenTimers.Remove(this);
        var remaining = DueTicks > nowTicks ? TimeSpan.FromTicks(DueTicks - nowTicks) : TimeSpan.Zero;
        ArmRealtime(remaining, interval);
    }

    public void Dispose() => Detach()?.Dispose();

    public ValueTask DisposeAsync() => Detach()?.DisposeAsync() ?? ValueTask.CompletedTask;

    private ITimer? Detach()
    {
        lock (clock.Gate)
        {
            disposed = true;
            generation++;
            clock.FrozenTimers.Remove(this);
            clock.ActiveTimers.Remove(this);
            var timer = realtime;
            realtime = null;
            return timer;
        }
    }
}
