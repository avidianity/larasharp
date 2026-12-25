namespace Larasharp.Framework.Scheduling;

/// <summary>Says why a scheduled task runs now.</summary>
internal enum ScheduleTrigger
{
    /// <summary>The task is due. It respects its filters and claims its tick.</summary>
    Due,

    /// <summary>The task was due while its scope was held. It respects its filters, but not its time windows, which already counted.</summary>
    Missed,

    /// <summary>A person started the task. It ignores its filters.</summary>
    Manual,
}
