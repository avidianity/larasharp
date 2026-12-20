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
            elapsedTicks = GetTimestamp();
            var now = instant.ToUniversalTime();
            frozen = now;
            detached = RefreezeActive(now);
        }

        if (detached is null)
            return;
        foreach (var timer in detached)
            timer.Dispose();
    }

    private List<ITimer>? RefreezeActive(DateTimeOffset now)
    {
        if (active.Count == 0)
            return null;
        var detached = new List<ITimer>(active.Count);
        foreach (var timer in active.ToArray())
        {
            if (timer.Refreeze(now) is { } previous)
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

        while (TakeDue() is { } timer)
            timer.Fire();
    }

    private FrozenTimer? TakeDue()
    {
        lock (gate)
        {
            var timer = timers.MinBy(item => item.Due);
            if (timer is null || frozen is null || timer.Due > frozen)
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
            if (frozen is null)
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
            if (frozen is not { } now)
                return;
            resumedAt = System.GetTimestamp();
            frozen = null;
            foreach (var timer in timers.ToArray())
                timer.Resume(now);
        }
    }

    private ITimer CreateSystemTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
        base.CreateTimer(callback, state, dueTime, period);

    private sealed class FrozenTimer(Clock clock, TimerCallback callback, object? state) : ITimer
    {
        private static readonly TimeSpan MaxDelay = TimeSpan.FromMilliseconds(uint.MaxValue - 1);
        private bool disposed;
        private TimeSpan interval;
        private ITimer? realtime;
        private long generation;
        private long armedAt;
        private TimeSpan armedDue;

        internal DateTimeOffset Due { get; private set; }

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
                if (clock.frozen is not { } now)
                    ChangeRealtime(dueTime, period);
                else
                    fireNow = Schedule(now, dueTime, period);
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
                if (disposed || generation != token || clock.frozen is not null)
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

        internal ITimer? Refreeze(DateTimeOffset now)
        {
            clock.active.Remove(this);
            generation++;
            var previous = realtime;
            realtime = null;
            var elapsed = System.GetElapsedTime(armedAt);
            var remaining = armedDue > elapsed ? armedDue - elapsed : TimeSpan.Zero;
            Due = now.Add(remaining);
            clock.timers.Add(this);
            return previous;
        }

        private bool Schedule(DateTimeOffset now, TimeSpan dueTime, TimeSpan period)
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
                    Due = now.Add(period);
                    clock.timers.Add(this);
                }
                else
                    clock.timers.Remove(this);
                return true;
            }
            Due = now.Add(dueTime);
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
                Due += interval;
            else
                clock.timers.Remove(this);
        }

        internal void Fire() => callback(state);

        internal void Resume(DateTimeOffset now)
        {
            clock.timers.Remove(this);
            var remaining = Due > now ? Due - now : TimeSpan.Zero;
            if (remaining > MaxDelay)
                remaining = MaxDelay;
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
