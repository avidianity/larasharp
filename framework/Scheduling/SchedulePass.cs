namespace Larasharp.Framework.Scheduling;

/// <summary>One pass over scheduled tasks: the minute or second that it works for, and why the tasks run.</summary>
/// <param name="tick">The minute or second of the pass.</param>
/// <param name="trigger">Why the tasks run.</param>
/// <param name="missedAt">When a missed task was last due.</param>
internal sealed class SchedulePass(DateTimeOffset tick, ScheduleTrigger trigger, DateTimeOffset? missedAt = null)
{
    public DateTimeOffset Tick => tick;

    public ScheduleTrigger Trigger => trigger;

    /// <summary>Gets when a missed task was last due, or null for any other task.</summary>
    public DateTimeOffset? MissedAt => missedAt;

    /// <summary>Gets a value indicating whether the scheduler that stored the task already claimed this tick.</summary>
    public bool HasClaim => missedAt >= tick;

    /// <summary>
    /// Gets a value indicating whether a task has started, may have started, or was skipped.
    /// A missed task that is not settled can safely run later.
    /// </summary>
    public bool IsSettled { get; private set; }

    public void Settle() => IsSettled = true;
}
