using System.Runtime.ExceptionServices;

namespace Larasharp.Framework.Support;

public sealed class Clock : TimeProvider
{
    private readonly Lock gate = new();
    private readonly HashSet<FrozenTimer> timers = [];
    private readonly HashSet<FrozenTimer> active = [];
    private DateTimeOffset? frozen;
    private long elapsedTicks;
    private long resumedAt = System.GetTimestamp();

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    internal int PendingTimerCount
    {
        get
        {
            lock (gate)
                return timers.Count;
        }
    }

    public override long GetTimestamp()
    {
        lock (gate)
            return frozen.HasValue ? elapsedTicks : elapsedTicks + System.GetElapsedTime(resumedAt).Ticks;
    }

    public override DateTimeOffset GetUtcNow() => Now();

    public DateTimeOffset Now()
    {
        lock (gate)
            return frozen ?? DateTimeOffset.UtcNow;
    }

    public DateOnly Today() => DateOnly.FromDateTime(Now().UtcDateTime);

    public void Freeze(DateTimeOffset instant)
    {
        List<ITimer>? detached;
        lock (gate)
        {
            var nowTicks = GetTimestamp();
            elapsedTicks = nowTicks;
            frozen = instant.ToUniversalTime();
            detached = RefreezeActive(nowTicks);
        }

        if (detached is null)
            return;
        foreach (var timer in detached)
            timer.Dispose();
    }

    private List<ITimer>? RefreezeActive(long nowTicks)
    {
        if (active.Count == 0)
            return null;
        var detached = new List<ITimer>(active.Count);
        foreach (var timer in active.ToArray())
        {
            if (timer.Refreeze(nowTicks) is { } previous)
                detached.Add(previous);
        }
        return detached;
    }

    public void Advance(TimeSpan duration)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(duration, TimeSpan.Zero);
        lock (gate)
        {
            frozen = (frozen ?? throw new InvalidOperationException("Freeze the clock first.")).Add(duration);
            elapsedTicks += duration.Ticks;
        }

        List<Exception>? errors = null;
        while (TakeDue() is { } timer)
        {
            try
            {
                timer.Fire();
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                (errors ??= []).Add(error);
            }
        }
        if (errors is [var single])
            ExceptionDispatchInfo.Throw(single);
        if (errors is { Count: > 1 })
            throw new AggregateException(errors);
    }

    private FrozenTimer? TakeDue()
    {
        lock (gate)
        {
            var timer = timers.MinBy(item => item.DueTicks);
            if (timer is null || !frozen.HasValue || timer.DueTicks > elapsedTicks)
                return null;
            timer.Repeat();
            return timer;
        }
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        ArgumentNullException.ThrowIfNull(callback);
        FrozenTimer timer;
        lock (gate)
        {
            if (!frozen.HasValue)
                return base.CreateTimer(callback, state, dueTime, period);
            timer = new FrozenTimer(this, callback, state);
        }
        timer.Change(dueTime, period);
        return timer;
    }

    public EntityId<T> NewId<T>() => new(Guid.CreateVersion7(Now()));

    public void Resume()
    {
        lock (gate)
        {
            if (!frozen.HasValue)
                return;
            resumedAt = System.GetTimestamp();
            frozen = null;
            foreach (var timer in timers.ToArray())
                timer.Resume(elapsedTicks);
        }
    }

    private ITimer CreateSystemTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
        base.CreateTimer(callback, state, dueTime, period);

    private sealed class FrozenTimer(Clock clock, TimerCallback callback, object? state) : ITimer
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
            lock (clock.gate)
            {
                if (disposed)
                    return false;
                generation++;
                previous = realtime;
                realtime = null;
                if (!clock.frozen.HasValue)
                    ChangeRealtime(dueTime, period);
                else
                    fireNow = Schedule(clock.elapsedTicks, dueTime, period);
            }
            previous?.Dispose();
            if (fireNow)
                Fire();
            return true;
        }

        private void ChangeRealtime(TimeSpan dueTime, TimeSpan period)
        {
            clock.active.Remove(this);
            interval = period;
            if (dueTime != Timeout.InfiniteTimeSpan)
                ArmRealtime(dueTime, period);
        }

        private void ArmRealtime(TimeSpan dueTime, TimeSpan period)
        {
            var token = ++generation;
            armedAt = System.GetTimestamp();
            armedDue = dueTime;
            interval = period;
            clock.active.Add(this);
            realtime = clock.CreateSystemTimer(OnRealtimeTick, token, dueTime, period);
        }

        private void OnRealtimeTick(object? tokenBox)
        {
            var token = (long)tokenBox!;
            lock (clock.gate)
            {
                if (disposed || generation != token || clock.frozen.HasValue)
                    return;
                if (interval > TimeSpan.Zero)
                {
                    armedAt = System.GetTimestamp();
                    armedDue = interval;
                }
                else
                    clock.active.Remove(this);
            }
            Fire();
        }

        internal ITimer? Refreeze(long nowTicks)
        {
            clock.active.Remove(this);
            generation++;
            var previous = realtime;
            realtime = null;
            var elapsed = System.GetElapsedTime(armedAt);
            var remaining = armedDue > elapsed ? armedDue - elapsed : TimeSpan.Zero;
            DueTicks = nowTicks + remaining.Ticks;
            clock.timers.Add(this);
            return previous;
        }

        private bool Schedule(long nowTicks, TimeSpan dueTime, TimeSpan period)
        {
            interval = period;
            if (dueTime == Timeout.InfiniteTimeSpan)
            {
                clock.timers.Remove(this);
                return false;
            }
            if (dueTime == TimeSpan.Zero)
            {
                if (period > TimeSpan.Zero)
                {
                    DueTicks = nowTicks + period.Ticks;
                    clock.timers.Add(this);
                }
                else
                    clock.timers.Remove(this);
                return true;
            }
            DueTicks = nowTicks + dueTime.Ticks;
            clock.timers.Add(this);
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
                clock.timers.Remove(this);
        }

        internal void Fire() => callback(state);

        internal void Resume(long nowTicks)
        {
            clock.timers.Remove(this);
            var remaining = DueTicks > nowTicks ? TimeSpan.FromTicks(DueTicks - nowTicks) : TimeSpan.Zero;
            ArmRealtime(remaining, interval);
        }

        public void Dispose() => Detach()?.Dispose();

        public ValueTask DisposeAsync() => Detach()?.DisposeAsync() ?? ValueTask.CompletedTask;

        private ITimer? Detach()
        {
            lock (clock.gate)
            {
                disposed = true;
                generation++;
                clock.timers.Remove(this);
                clock.active.Remove(this);
                var timer = realtime;
                realtime = null;
                return timer;
            }
        }
    }
}
