using System.Runtime.ExceptionServices;

namespace Larasharp.Framework.Support;

public sealed class Clock : TimeProvider
{
    private readonly Lock gate = new();
    private readonly UlidGenerator ulidGenerator = new();
    private readonly HashSet<FrozenClockTimer> timers = [];
    private readonly HashSet<FrozenClockTimer> active = [];
    private DateTimeOffset? frozen;
    private long elapsedTicks;
    private long resumedAt = System.GetTimestamp();

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    internal Lock Gate => gate;
    internal HashSet<FrozenClockTimer> FrozenTimers => timers;
    internal HashSet<FrozenClockTimer> ActiveTimers => active;
    internal bool IsFrozenLocked => frozen.HasValue;
    internal long ElapsedTicksLocked => elapsedTicks;

    internal int PendingTimerCount
    {
        get
        {
            lock (gate)
                return timers.Count;
        }
    }

    public bool IsFrozen
    {
        get
        {
            lock (gate)
                return frozen.HasValue;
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

    public void Freeze() => Freeze(Now());

    public IDisposable FreezeScope(DateTimeOffset? instant = null)
    {
        DateTimeOffset? previous;
        lock (gate)
            previous = frozen;
        var previousUlid = ulidGenerator.CaptureExplicitState();
        Freeze(instant ?? Now());
        return new FrozenScope(this, previous, previousUlid);
    }

    public void Travel(TimeSpan offset)
    {
        bool isFrozen;
        lock (gate)
            isFrozen = frozen.HasValue;
        if (isFrozen && offset >= TimeSpan.Zero)
        {
            Advance(offset);
            return;
        }
        Freeze(Now().Add(offset));
    }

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
        long targetTicks;
        lock (gate)
        {
            var startFrozen = frozen ?? throw new InvalidOperationException("Freeze the clock first.");
            _ = startFrozen.Add(duration);
            targetTicks = elapsedTicks + duration.Ticks;
        }

        List<Exception>? errors = null;
        while (TakeDue(targetTicks) is { } timer)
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

    private FrozenClockTimer? TakeDue(long targetTicks)
    {
        lock (gate)
        {
            if (!frozen.HasValue)
                return null;
            var timer = timers.MinBy(item => item.DueTicks);
            if (timer is null || timer.DueTicks > targetTicks)
            {
                StepTo(targetTicks);
                return null;
            }
            StepTo(timer.DueTicks);
            timer.Repeat();
            return timer;
        }
    }

    private void StepTo(long ticks)
    {
        if (ticks <= elapsedTicks)
            return;
        var delta = ticks - elapsedTicks;
        elapsedTicks = ticks;
        frozen = frozen!.Value.AddTicks(delta);
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        ArgumentNullException.ThrowIfNull(callback);
        FrozenClockTimer timer;
        lock (gate)
        {
            if (!frozen.HasValue)
                return base.CreateTimer(callback, state, dueTime, period);
            timer = new FrozenClockTimer(this, callback, state);
        }
        timer.Change(dueTime, period);
        return timer;
    }

    public EntityId<T> NewId<T>() => new(Guid.CreateVersion7(Now()));

    public Ulid NewUlid()
    {
        DateTimeOffset? instant;
        lock (gate)
            instant = frozen;
        return instant is { } value ? ulidGenerator.New(value) : Ulid.New();
    }

    public UlidId<T> NewUlidId<T>() => new(NewUlid());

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

    internal ITimer CreateSystemTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
        base.CreateTimer(callback, state, dueTime, period);

    private sealed class FrozenScope(Clock clock, DateTimeOffset? previous, UlidGenerator.ExplicitState previousUlid) : IDisposable
    {
        private int disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0)
                return;
            if (previous.HasValue)
                clock.Freeze(previous.Value);
            else
                clock.Resume();
            clock.ulidGenerator.RestoreExplicitState(previousUlid);
        }
    }
}
