using Larasharp.Framework.Queue.Contracts;

namespace Larasharp.Framework.Queue;

/// <summary>Says whether <see cref="IJobIsolation"/> lets a job run now.</summary>
public sealed class JobAdmission
{
    private JobAdmission(Exception? reason, TimeSpan? delay, bool isInScope)
    {
        Reason = reason;
        Delay = delay;
        IsInScope = isInScope;
    }

    /// <summary>Gets the admission of a job that runs now.</summary>
    public static JobAdmission Granted { get; } = new(null, null, true);

    /// <summary>Gets why the job does not run now, or null when it runs.</summary>
    public Exception? Reason { get; }

    /// <summary>Gets how long the job waits on its queue, or null when it does not wait.</summary>
    public TimeSpan? Delay { get; }

    /// <summary>Gets a value indicating whether the isolation scope of the job is active, so that code of the job may run.</summary>
    public bool IsInScope { get; }

    /// <summary>Puts the job back on its queue without counting an attempt. The <c>sync</c> driver throws the reason.</summary>
    /// <param name="reason">Why the job cannot run now.</param>
    /// <param name="delay">The time before a worker takes the job again.</param>
    /// <param name="isInScope">Whether the isolation scope of the job is active.</param>
    public static JobAdmission Postponed(Exception reason, TimeSpan delay, bool isInScope)
    {
        ArgumentNullException.ThrowIfNull(reason);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(delay, TimeSpan.Zero);
        return new JobAdmission(reason, delay, isInScope);
    }

    /// <summary>Fails the job for good.</summary>
    /// <param name="reason">Why the job can never run.</param>
    /// <param name="isInScope">Whether the isolation scope of the job is active. Without it, the failure hook of the job does not run.</param>
    public static JobAdmission Refused(Exception reason, bool isInScope)
    {
        ArgumentNullException.ThrowIfNull(reason);
        return new JobAdmission(reason, null, isInScope);
    }
}
