namespace Larasharp.Framework.Support;

public sealed class Clock : TimeProvider
{
    private readonly Lock gate = new();
    private readonly HashSet<FrozenTimer> timers = [];
    private DateTimeOffset? frozen;
    private long elapsedTicks;
    private long resumedAt = System.GetTimestamp();

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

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
        lock (gate)
        {
            elapsedTicks = GetTimestamp();
            frozen = instant.ToUniversalTime();
        }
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
        lock (gate)
        {
            if (frozen is null)
                return base.CreateTimer(callback, state, dueTime, period);
            var timer = new FrozenTimer(this, callback, state);
            timer.Change(dueTime, period);
            return timer;
        }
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

    private sealed class FrozenTimer(Clock clock, TimerCallback callback, object? state) : ITimer
    {
        private bool disposed;
        private TimeSpan interval;
        private ITimer? realtime;

        internal DateTimeOffset Due { get; private set; }

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            Validate(dueTime);
            Validate(period);
            lock (clock.gate)
            {
                if (disposed)
                    return false;
                if (realtime is not null)
                    return realtime.Change(dueTime, period);
                if (clock.frozen is not { } now)
                {
                    realtime = clock.CreateTimer(callback, state, dueTime, period);
                    return true;
                }
                interval = period;
                if (dueTime == Timeout.InfiniteTimeSpan)
                    clock.timers.Remove(this);
                else
                {
                    Due = now.Add(dueTime);
                    clock.timers.Add(this);
                }
                return true;
            }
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
            Change(Due > now ? Due - now : TimeSpan.Zero, interval);
        }

        public void Dispose()
        {
            lock (clock.gate)
            {
                disposed = true;
                clock.timers.Remove(this);
                realtime?.Dispose();
            }
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return realtime?.DisposeAsync() ?? ValueTask.CompletedTask;
        }
    }
}
